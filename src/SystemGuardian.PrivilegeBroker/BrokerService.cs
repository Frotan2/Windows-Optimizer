using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Safety;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>
/// Elevated broker server. Listens on a named pipe with an explicit DACL (installing
/// user + Administrators + LocalSystem only), verifies caller *identity* from the
/// connecting process (not from the shared secret alone), then validates each signed
/// request: structure → signature → timestamp → replay → allow-list → reversibility
/// honesty → parameter bounds → risk floor → SafetyEngine — and only then executes,
/// serialized behind a gate so concurrent requests cannot interleave mutations.
/// Runs as its own elevated process so the UI never holds admin privileges.
/// </summary>
public sealed class BrokerService : IAsyncDisposable
{
    /// <summary>Default pipe name (explicit DACL; no Everyone/Network access).</summary>
    public const string PipeName = "SystemGuardian.Broker";

    /// <summary>Hard cap on any request/response frame; enforced before allocating.</summary>
    public const int MaxFrameBytes = 64 * 1024;

    private static readonly TimeSpan TimestampSkew = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Nonce retention ≥ 2× skew so purging can never forget a nonce whose
    /// timestamp is still inside the acceptance window (the old clear-at-1000
    /// behavior could replay older nonces; this purges by age instead).
    /// </summary>
    private static readonly TimeSpan NonceRetention = TimestampSkew + TimestampSkew;

    private readonly OperationCatalog _catalog = new();
    private readonly RequestSigner _signer;
    private readonly ICallerIdentityValidator _identity;
    private readonly SafetyEngine _safety;
    private readonly ILogger<BrokerService> _logger;
    private readonly Dictionary<string, DateTimeOffset> _seenNonces = new(StringComparer.Ordinal);
    private readonly object _nonceLock = new();
    private readonly SemaphoreSlim _executionGate = new(1, 1);
    private readonly string _pipeName;
    private readonly int _connectionTimeoutMs;
    private CancellationTokenSource? _cts;

    public BrokerService(
        ILogger<BrokerService> logger,
        string? pipeName = null,
        RequestSigner? signer = null,
        ICallerIdentityValidator? identityValidator = null,
        int connectionTimeoutMs = 15_000)
    {
        _logger = logger;
        _pipeName = pipeName ?? PipeName;
        _signer = signer ?? new RequestSigner();
        _identity = identityValidator ?? new WindowsCallerIdentityValidator();
        _safety = new SafetyEngine(Microsoft.Extensions.Logging.Abstractions.NullLogger<SafetyEngine>.Instance);
        _connectionTimeoutMs = connectionTimeoutMs;
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _logger.LogInformation("Broker listening on pipe '{Pipe}'.", _pipeName);
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                pipe = CreatePipe();
                await pipe.WaitForConnectionAsync(_cts.Token).ConfigureAwait(false);
                // One connection at a time: request handling is serialized end to end,
                // and the next server instance is only created after this one finishes
                // (no use-after-dispose race on the handed-off pipe).
                await HandleConnectionAsync(pipe, _cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { _logger.LogError(ex, "Pipe accept failed."); await Task.Delay(500, CancellationToken.None).ConfigureAwait(false); }
            finally { try { pipe?.Dispose(); } catch { /* already disposed */ } }
        }
    }

    private NamedPipeServerStream CreatePipe()
    {
        // Explicit DACL replaces the Win32 default (which grants Everyone read):
        // only the installing user, Administrators and LocalSystem can open it.
        var security = new PipeSecurity();
        security.AddAccessRule(new PipeAccessRule(
            WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Broker user unavailable."),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            _pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
            inBufferSize: 0, outBufferSize: 0, pipeSecurity: security);
    }

    private async Task HandleConnectionAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(_connectionTimeoutMs);
        var token = timeout.Token;
        try
        {
            var lenBuf = new byte[4];
            await pipe.ReadExactlyAsync(lenBuf, token).ConfigureAwait(false);
            var len = BitConverter.ToInt32(lenBuf, 0);
            if (len <= 0 || len > MaxFrameBytes)
            {
                await WriteResponseAsync(pipe, BrokerResponse.Fail("Frame size invalid."), token).ConfigureAwait(false);
                return;
            }
            var body = new byte[len];
            await pipe.ReadExactlyAsync(body, token).ConfigureAwait(false);

            RequestEnvelope? envelope;
            try { envelope = System.Text.Json.JsonSerializer.Deserialize<RequestEnvelope>(System.Text.Encoding.UTF8.GetString(body)); }
            catch (System.Text.Json.JsonException) { envelope = null; }
            if (envelope is null)
            {
                await WriteResponseAsync(pipe, BrokerResponse.Fail("Malformed envelope."), token).ConfigureAwait(false);
                return;
            }

            // Caller identity first: the HMAC proves the message came from a holder
            // of the key, not *who* is asking. Reject before any request processing.
            if (!TryGetClientProcessId(pipe, out var clientId, out var pidError))
            {
                _logger.LogWarning("Could not determine broker client process id: {Error}", pidError);
                await WriteResponseAsync(pipe, BrokerResponse.Fail("Caller not authorized."), token).ConfigureAwait(false);
                return;
            }
            var identity = _identity.Validate(clientId);
            if (!identity.Allowed)
            {
                _logger.LogWarning("Rejected broker connection from pid {Pid}: {Detail}", clientId, identity.Detail);
                await WriteResponseAsync(pipe, BrokerResponse.Fail("Caller not authorized."), token).ConfigureAwait(false);
                return;
            }

            var response = await ValidateAndExecuteAsync(envelope, token).ConfigureAwait(false);
            await WriteResponseAsync(pipe, response, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { _logger.LogWarning("Broker connection timed out or was canceled."); }
        catch (EndOfStreamException) { _logger.LogWarning("Broker client disconnected before sending a complete frame."); }
        catch (IOException ex) { _logger.LogWarning(ex, "Broker connection I/O failed."); }
        catch (Exception ex) { _logger.LogWarning(ex, "Connection handling failed."); }
    }

    private static bool TryGetClientProcessId(NamedPipeServerStream pipe, out int processId, out string error)
    {
        processId = 0;
        error = string.Empty;
        try
        {
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var pid))
            {
                error = $"GetNamedPipeClientProcessId failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }
            processId = unchecked((int)pid);
            return processId > 0;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipeHandle, out uint clientProcessId);

    private static async Task WriteResponseAsync(NamedPipeServerStream pipe, BrokerResponse response, CancellationToken token)
    {
        var outBytes = System.Text.Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(response));
        await pipe.WriteAsync(BitConverter.GetBytes(outBytes.Length), token).ConfigureAwait(false);
        await pipe.WriteAsync(outBytes, token).ConfigureAwait(false);
        await pipe.FlushAsync(token).ConfigureAwait(false);
    }

    /// <summary>
    /// Full validation pipeline (structure → signature → timestamp → replay →
    /// allow-list → reversibility honesty → parameter bounds → risk floor →
    /// safety), then optional execution. Internal for direct security tests.
    /// </summary>
    internal async Task<BrokerResponse> ValidateAndExecuteAsync(RequestEnvelope env, CancellationToken cancellationToken)
    {
        // 0) Structure (before any crypto on malformed input).
        if (env.Plan is null) return BrokerResponse.Fail("Malformed envelope.");
        if (string.IsNullOrWhiteSpace(env.Signature)) return BrokerResponse.Fail("Invalid signature.");
        if (string.IsNullOrEmpty(env.Nonce) || env.Nonce.Length is < 16 or > 128) return BrokerResponse.Fail("Invalid nonce.");
        if (string.IsNullOrWhiteSpace(env.ApprovalId) || env.ApprovalId.Length > 128) return BrokerResponse.Fail("Invalid approval id.");
        if (string.IsNullOrEmpty(env.Plan.OperationKey) || env.Plan.OperationKey.Length > 64) return BrokerResponse.Fail("Invalid operation key.");
        // JSON can smuggle undefined enum values; never hand those to the safety switch.
        if (!Enum.IsDefined(env.Plan.Risk) || !Enum.IsDefined(env.Plan.Reversibility) || !Enum.IsDefined(env.Plan.RequiredPrivilege))
            return BrokerResponse.Fail("Invalid plan classification.");

        // 1) Signature (covers Plan, ApprovalId, Nonce, Timestamp, ValidateOnly).
        if (!_signer.Verify(env.Canonical(), env.Signature)) return BrokerResponse.Fail("Invalid signature.");

        // 2) Timestamp skew (past and future).
        if (Math.Abs((DateTimeOffset.UtcNow - env.Timestamp).TotalMinutes) > 5) return BrokerResponse.Fail("Request expired.");

        // 3) Replay protection with age-based expiry (never a blind clear).
        lock (_nonceLock)
        {
            var cutoff = DateTimeOffset.UtcNow - NonceRetention;
            foreach (var stale in _seenNonces.Where(kv => kv.Value < cutoff).Select(kv => kv.Key).ToList())
                _seenNonces.Remove(stale);
            if (_seenNonces.ContainsKey(env.Nonce)) return BrokerResponse.Fail("Replay detected.");
            _seenNonces[env.Nonce] = DateTimeOffset.UtcNow;
        }

        // 4) Allow-list.
        if (!_catalog.Contains(env.Plan.OperationKey))
            return BrokerResponse.Fail($"Operation '{env.Plan.OperationKey}' is not allowed.");

        // 4b) Reversibility honesty: the catalog is the authority.
        var declared = OperationCatalog.DeclaredReversibility(env.Plan.OperationKey);
        if (env.Plan.Reversibility != declared)
            return BrokerResponse.Fail(
                $"Plan declares Reversibility.{env.Plan.Reversibility} but '{env.Plan.OperationKey}' is {declared}; request rejected.");

        // 4c) Parameter bounds (before touching the system).
        var paramError = OperationCatalog.ValidateParameters(env.Plan);
        if (paramError is not null) return BrokerResponse.Fail(paramError);

        // 4d) Risk floor: callers may declare HIGHER risk than policy, never lower —
        // a same-user client must not be able to talk the safety gate down.
        var floor = OperationCatalog.MinimumRisk(env.Plan.OperationKey);
        if (env.Plan.Risk < floor)
            return BrokerResponse.Fail($"Plan declares Risk.{env.Plan.Risk} but '{env.Plan.OperationKey}' requires at least Risk.{floor}; request rejected.");

        // 5) Safety re-validation (defense in depth).
        var verdict = _safety.Evaluate(env.Plan);
        if (verdict.IsDenied)
            return BrokerResponse.Fail("Rejected by safety engine: " + string.Join("; ", verdict.Reasons));

        if (env.ValidateOnly)
            return new BrokerResponse(true,
                $"Validation passed: '{env.Plan.OperationKey}' is allowed ({verdict.Decision}).",
                new Dictionary<string, string> { ["decision"] = verdict.Decision.ToString(), ["risk"] = env.Plan.Risk.ToString() });

        // 6) Execute, serialized so concurrent requests cannot interleave mutations.
        await _executionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await _catalog.ExecuteAsync(env.Plan, cancellationToken).ConfigureAwait(false);
            return new BrokerResponse(result.Success, result.Message ?? string.Empty, result.Metrics);
        }
        finally { _executionGate.Release(); }
    }

    public void Stop() => _cts?.Cancel();

    public async ValueTask DisposeAsync()
    {
        Stop();
        if (_cts is not null) await _cts.CancelAsync().ConfigureAwait(false);
        _cts?.Dispose();
        _executionGate.Dispose();
    }
}

public sealed record BrokerResponse(bool Success, string Message, IReadOnlyDictionary<string, string>? Metrics = null)
{
    public static BrokerResponse Fail(string message) => new(false, message);
}
