using System.IO.Pipes;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Safety;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>
/// Elevated broker server. Listens on a named pipe, validates each signed,
/// allow-listed, non-replayed request, re-checks it against the safety engine, and
/// executes only catalogued operations. Runs as its own elevated process so the UI
/// never holds admin privileges.
/// </summary>
public sealed class BrokerService : IAsyncDisposable
{
    private readonly OperationCatalog _catalog = new();
    private readonly RequestSigner _signer = new();
    private readonly SafetyEngine _safety;
    private readonly ILogger<BrokerService> _logger;
    private readonly HashSet<string> _seenNonces = new();
    private readonly object _nonceLock = new();
    private CancellationTokenSource? _cts;

    public const string PipeName = "SystemGuardian.Broker";

    public BrokerService(ILogger<BrokerService> logger)
    {
        _logger = logger;
        _safety = new SafetyEngine(Microsoft.Extensions.Logging.Abstractions.NullLogger<SafetyEngine>.Instance);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _logger.LogInformation("Broker listening on pipe '{Pipe}'.", PipeName);
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                _ = HandleConnectionAsync(pipe, _cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Pipe accept failed."); await Task.Delay(500, CancellationToken.None); }
        }
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            var lenBuf = new byte[4];
            await pipe.ReadExactlyAsync(lenBuf, ct).ConfigureAwait(false);
            var len = BitConverter.ToInt32(lenBuf, 0);
            var body = new byte[len];
            await pipe.ReadExactlyAsync(body, ct).ConfigureAwait(false);
            var json = System.Text.Encoding.UTF8.GetString(body);
            var envelope = System.Text.Json.JsonSerializer.Deserialize<RequestEnvelope>(json);

            var response = envelope is null
                ? BrokerResponse.Fail("Malformed envelope.")
                : await ValidateAndExecuteAsync(envelope, ct).ConfigureAwait(false);

            var outJson = System.Text.Json.JsonSerializer.Serialize(response);
            var outBytes = System.Text.Encoding.UTF8.GetBytes(outJson);
            await pipe.WriteAsync(BitConverter.GetBytes(outBytes.Length), ct).ConfigureAwait(false);
            await pipe.WriteAsync(outBytes, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Connection handling failed.");
        }
        finally
        {
            try { pipe.Dispose(); } catch { }
        }
    }

    private async Task<BrokerResponse> ValidateAndExecuteAsync(RequestEnvelope env, CancellationToken ct)
    {
        // 1) Signature
        if (!_signer.Verify(env.Canonical(), env.Signature))
            return BrokerResponse.Fail("Invalid signature.");

        // 2) Timestamp skew
        if (Math.Abs((DateTimeOffset.UtcNow - env.Timestamp).TotalMinutes) > 5)
            return BrokerResponse.Fail("Request expired.");

        // 3) Replay protection
        lock (_nonceLock)
        {
            if (_seenNonces.Contains(env.Nonce)) return BrokerResponse.Fail("Replay detected.");
            _seenNonces.Add(env.Nonce);
            if (_seenNonces.Count > 1000) _seenNonces.Clear();
        }

        // 4) Allow-list
        if (!_catalog.Contains(env.Plan.OperationKey))
            return BrokerResponse.Fail($"Operation '{env.Plan.OperationKey}' is not allowed.");

        // 4b) Reversibility honesty: the catalog is the authority. A plan that
        // claims a different reversibility than the catalog declares (e.g. an
        // uninstall claimed "Automatic") is rejected before it can weaken the
        // safety gate.
        var declared = OperationCatalog.DeclaredReversibility(env.Plan.OperationKey);
        if (env.Plan.Reversibility != declared)
            return BrokerResponse.Fail(
                $"Plan declares Reversibility.{env.Plan.Reversibility} but '{env.Plan.OperationKey}' is {declared}; request rejected.");

        // 5) Safety re-validation (defense in depth)
        var verdict = _safety.Evaluate(env.Plan);
        if (verdict.IsDenied)
            return BrokerResponse.Fail("Rejected by safety engine: " + string.Join("; ", verdict.Reasons));

        // 6) Execute
        var result = await _catalog.ExecuteAsync(env.Plan, ct).ConfigureAwait(false);
        return new BrokerResponse(result.Success, result.Message ?? string.Empty, result.Metrics);
    }

    public void Stop() => _cts?.Cancel();

    public async ValueTask DisposeAsync()
    {
        Stop();
        if (_cts is not null) await _cts.CancelAsync().ConfigureAwait(false);
        _cts?.Dispose();
    }
}

public sealed record BrokerResponse(bool Success, string Message, IReadOnlyDictionary<string, string>? Metrics = null)
{
    public static BrokerResponse Fail(string message) => new(false, message);
}
