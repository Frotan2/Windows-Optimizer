using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>
/// UI-side broker client over the hardened pipe protocol (4-byte length prefix,
/// 64 KB frame cap, signed envelope with ValidateOnly, per-call nonce). When the
/// broker is not running, <c>TryLaunchElevatedBroker</c> starts it with --elevate
/// (Windows UAC prompt); the E2E loop in tests connects to an already-running
/// broker instead. Connection/timeout failures surface as honest transport errors,
/// never as successes.
/// </summary>
public sealed class BrokerClient : IPrivilegeBroker
{
    public const int ConnectTimeoutMs = 20_000; // leaves room for the UAC prompt

    private readonly string _pipeName;
    private readonly RequestSigner _signer;
    private readonly bool _autoLaunch;

    /// <param name="pipeName">Named pipe to connect to; defaults to <see cref="BrokerService.PipeName"/>.</param>
    /// <param name="signer">HMAC signer; defaults to a new <see cref="RequestSigner"/>.</param>
    /// <param name="autoLaunch">When true (default), a connection failure launches the broker with --elevate (UAC). Tests pass false.</param>
    public BrokerClient(string? pipeName = null, RequestSigner? signer = null, bool autoLaunch = true)
    {
        _pipeName = pipeName ?? BrokerService.PipeName;
        _signer = signer ?? new RequestSigner();
        _autoLaunch = autoLaunch;
    }

    public async Task<BrokerValidation> ValidateAsync(OperationPlan plan, CancellationToken ct = default)
    {
        var response = await SendAsync(plan, Guid.NewGuid().ToString("N"), validateOnly: true, ct).ConfigureAwait(false);
        return new BrokerValidation(response.Success, new[] { response.Message }, plan.Risk);
    }

    public async Task<OperationResult> ExecuteAsync(OperationPlan plan, string approvalId, CancellationToken ct = default)
    {
        var response = await SendAsync(plan, approvalId, validateOnly: false, ct).ConfigureAwait(false);
        return response.Success
            ? OperationResult.Ok(response.Message, response.Metrics)
            : OperationResult.Fail(response.Message);
    }

    private async Task<BrokerResponse> SendAsync(OperationPlan plan, string approvalId, bool validateOnly, CancellationToken ct)
    {
        var envelope = new RequestEnvelope(plan, approvalId, Guid.NewGuid().ToString("N"), DateTimeOffset.UtcNow,
            string.Empty, validateOnly);
        envelope = envelope with { Signature = _signer.Sign(envelope.Canonical()) };
        return await ConnectAndSendAsync(envelope, launchIfMissing: _autoLaunch, ct).ConfigureAwait(false);
    }

    private async Task<BrokerResponse> ConnectAndSendAsync(RequestEnvelope envelope, bool launchIfMissing, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                // First attempt is a fast probe; after launching the broker we allow
                // time for the UAC prompt to be accepted.
                await pipe.ConnectAsync(attempt == 0 ? 2_000 : ConnectTimeoutMs, ct).ConfigureAwait(false);
                await SendEnvelopeAsync(pipe, envelope, ct).ConfigureAwait(false);
                return await ReadResponseAsync(pipe, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException or OperationCanceledException)
            {
                if (!launchIfMissing || attempt > 0)
                    return BrokerResponse.Fail("Broker unavailable: " + ex.Message);
                if (!TryLaunchElevatedBroker())
                    return BrokerResponse.Fail("Broker is not running and could not be started (elevation declined).");
            }
        }
    }

    private static async Task SendEnvelopeAsync(NamedPipeClientStream pipe, RequestEnvelope envelope, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(envelope));
        await pipe.WriteAsync(BitConverter.GetBytes(body.Length), ct).ConfigureAwait(false);
        await pipe.WriteAsync(body, ct).ConfigureAwait(false);
        await pipe.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<BrokerResponse> ReadResponseAsync(NamedPipeClientStream pipe, CancellationToken ct)
    {
        var lenBuf = new byte[4];
        await pipe.ReadExactlyAsync(lenBuf, ct).ConfigureAwait(false);
        var len = BitConverter.ToInt32(lenBuf, 0);
        if (len <= 0 || len > BrokerService.MaxFrameBytes)
            return BrokerResponse.Fail("Response frame size invalid.");
        var body = new byte[len];
        await pipe.ReadExactlyAsync(body, ct).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<BrokerResponse>(Encoding.UTF8.GetString(body))
                ?? BrokerResponse.Fail("Malformed response.");
        }
        catch (JsonException)
        {
            return BrokerResponse.Fail("Malformed response.");
        }
    }

    private static bool TryLaunchElevatedBroker()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) return false;
        var exe = Path.Combine(AppContext.BaseDirectory, "SystemGuardian.PrivilegeBroker.exe");
        if (!File.Exists(exe)) return false;
        try
        {
            using var proc = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, "--elevate")
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            return proc is not null;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false; // UAC declined
        }
    }
}
