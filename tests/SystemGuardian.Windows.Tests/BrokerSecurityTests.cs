using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using SystemGuardian.Core.Models;
using SystemGuardian.PrivilegeBroker;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Win32;
using Xunit;

namespace SystemGuardian.Windows.Tests;

/// <summary>
/// Security-boundary tests for the privilege broker (docs/THREAT_MODEL.md):
/// signature/tamper, replay, timestamp skew, allow-list, reversibility honesty,
/// parameter bounds, risk floor, caller identity, frame caps and a full pipe E2E.
/// Identity never rests on the shared secret alone: the pipe DACL plus the
/// connecting-process checks are the authority.
/// </summary>
public sealed class BrokerSecurityTests
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string TestValue = "SGBrokerTest";

    private static OperationPlan StartupPlan(RiskLevel risk = RiskLevel.Medium, Reversibility reversibility = Reversibility.Automatic) => new()
    {
        OperationKey = "DisableStartupItem",
        DisplayName = "Broker test",
        Risk = risk,
        RequiredPrivilege = PrivilegeRequirement.Elevated,
        Reversibility = reversibility,
        Parameters = new Dictionary<string, string> { ["names"] = TestValue }
    };

    private static BrokerService NewService(RequestSigner signer, ICallerIdentityValidator? identity = null, string? pipeName = null) =>
        new(NullLogger<BrokerService>.Instance,
            pipeName: pipeName ?? "sg-test-" + Guid.NewGuid().ToString("N"),
            signer: signer,
            identityValidator: identity ?? new AcceptAllIdentity());

    private static RequestEnvelope Signed(RequestSigner signer, OperationPlan plan, string? nonce = null,
        DateTimeOffset? timestamp = null, bool validateOnly = true, string? signatureOverride = null)
    {
        var env = new RequestEnvelope(plan, Guid.NewGuid().ToString("N"), nonce ?? Guid.NewGuid().ToString("N"),
            timestamp ?? DateTimeOffset.UtcNow, signatureOverride ?? string.Empty, validateOnly);
        return env with { Signature = signatureOverride ?? signer.Sign(env.Canonical()) };
    }

    // ---------- in-process validation pipeline ----------

    [Fact]
    public async Task Valid_request_passes_validation_and_validate_only_never_executes()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        SetRunValue("still-here.exe");
        try
        {
            var response = await service.ValidateAndExecuteAsync(Signed(signer, StartupPlan()), CancellationToken.None);
            Assert.True(response.Success, response.Message);
            Assert.NotNull(response.Metrics);
            // Medium risk + elevated plan: the safety matrix says RequiresApproval
            // (not Denied) — the broker proceeds only because nothing is denied.
            Assert.NotEqual("Denied", response.Metrics!["decision"]);
            Assert.False(string.IsNullOrEmpty(response.Metrics!["decision"]));
            Assert.Equal("still-here.exe", GetRunValue()); // no execution on the validate path
        }
        finally { ClearRunValue(); }
    }

    [Fact]
    public async Task Tampered_plan_after_signing_is_rejected()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var signed = Signed(signer, StartupPlan());
        var tampered = signed with
        {
            Plan = StartupPlan() with
            {
                Parameters = new Dictionary<string, string> { ["names"] = "SomethingElse" }
            }
        };
        var response = await service.ValidateAndExecuteAsync(tampered, CancellationToken.None);
        Assert.False(response.Success);
        Assert.Equal("Invalid signature.", response.Message);
    }

    [Fact]
    public async Task Flipped_validate_only_bit_invalidates_the_signature()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var signed = Signed(signer, StartupPlan(), validateOnly: true);
        var flipped = signed with { ValidateOnly = false }; // signature no longer covers the payload
        var response = await service.ValidateAndExecuteAsync(flipped, CancellationToken.None);
        Assert.False(response.Success);
        Assert.Equal("Invalid signature.", response.Message);
    }

    [Fact]
    public async Task Signature_from_a_different_key_is_rejected()
    {
        var serviceSigner = new RequestSigner();
        var attacker = new RequestSigner(ephemeral: true); // never the persisted machine key
        await using var service = NewService(serviceSigner);
        var forged = Signed(attacker, StartupPlan()); // signed by the wrong key
        var response = await service.ValidateAndExecuteAsync(forged, CancellationToken.None);
        Assert.False(response.Success);
        Assert.Equal("Invalid signature.", response.Message);
    }

    [Fact]
    public async Task Expired_timestamp_is_rejected()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var stale = Signed(signer, StartupPlan(), timestamp: DateTimeOffset.UtcNow - TimeSpan.FromMinutes(10));
        var response = await service.ValidateAndExecuteAsync(stale, CancellationToken.None);
        Assert.False(response.Success);
        Assert.Equal("Request expired.", response.Message);
    }

    [Fact]
    public async Task Replayed_request_is_rejected_after_first_use()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var envelope = Signed(signer, StartupPlan());
        var first = await service.ValidateAndExecuteAsync(envelope, CancellationToken.None);
        Assert.True(first.Success, first.Message);
        var second = await service.ValidateAndExecuteAsync(envelope, CancellationToken.None);
        Assert.False(second.Success);
        Assert.Equal("Replay detected.", second.Message);
    }

    [Fact]
    public async Task Operation_outside_the_allow_list_is_rejected()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var plan = StartupPlan() with { OperationKey = "FormatDisk" };
        var response = await service.ValidateAndExecuteAsync(Signed(signer, plan), CancellationToken.None);
        Assert.False(response.Success);
        Assert.Contains("not allowed", response.Message);
    }

    [Fact]
    public async Task Dishonest_reversibility_declaration_is_rejected()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var plan = StartupPlan(reversibility: Reversibility.None); // catalog says Automatic
        var response = await service.ValidateAndExecuteAsync(Signed(signer, plan), CancellationToken.None);
        Assert.False(response.Success);
        Assert.Contains("rejected", response.Message);
    }

    [Fact]
    public async Task Under_declared_risk_is_rejected_by_the_risk_floor()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var plan = StartupPlan(risk: RiskLevel.None); // floor for DisableStartupItem is Low
        var response = await service.ValidateAndExecuteAsync(Signed(signer, plan), CancellationToken.None);
        Assert.False(response.Success);
        Assert.Contains("requires at least Risk.Low", response.Message);
    }

    [Fact]
    public async Task Missing_required_parameter_is_rejected_before_execution()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var plan = StartupPlan() with { Parameters = new Dictionary<string, string>() };
        var response = await service.ValidateAndExecuteAsync(Signed(signer, plan), CancellationToken.None);
        Assert.False(response.Success);
        Assert.Contains("'names' is required", response.Message);
    }

    [Fact]
    public async Task Control_characters_in_parameters_are_rejected()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var plan = StartupPlan() with
        {
            Parameters = new Dictionary<string, string> { ["names"] = "bad\u0001value" }
        };
        var response = await service.ValidateAndExecuteAsync(Signed(signer, plan), CancellationToken.None);
        Assert.False(response.Success);
        Assert.Contains("control characters", response.Message);
    }

    [Fact]
    public async Task Malformed_nonce_is_rejected_before_crypto()
    {
        var signer = new RequestSigner();
        await using var service = NewService(signer);
        var env = new RequestEnvelope(StartupPlan(), Guid.NewGuid().ToString("N"), "short",
            DateTimeOffset.UtcNow, "x-not-empty", ValidateOnly: true);
        var response = await service.ValidateAndExecuteAsync(env, CancellationToken.None);
        Assert.False(response.Success);
        Assert.Equal("Invalid nonce.", response.Message);
    }

    // ---------- caller identity (never the shared secret alone) ----------

    [Fact]
    public void Real_identity_validator_rejects_the_test_process_itself()
    {
        var validator = new WindowsCallerIdentityValidator();
        var self = validator.Validate(Environment.ProcessId);
        Assert.False(self.Allowed); // the test binary is not the broker's product directory
        Assert.False(string.IsNullOrWhiteSpace(self.Detail));
    }

    [Fact]
    public void Identity_validator_rejects_a_foreign_installation_root()
    {
        // Validate a real *other* process (a short-lived child), so the
        // "broker itself" guard does not preempt the path check being tested.
        var validator = new WindowsCallerIdentityValidator(approvedRoot: @"C:\definitely-not-installed-here");
        using var probe = StartProbeProcess();
        try
        {
            var result = validator.Validate(probe.Id);
            Assert.False(result.Allowed);
            Assert.Contains("outside the installation directory", result.Detail);
        }
        finally { TryKill(probe); }
    }

    [Fact]
    public void Identity_validator_rejects_a_foreign_session()
    {
        var validator = new WindowsCallerIdentityValidator(expectedSessionId: int.MaxValue - 1);
        using var probe = StartProbeProcess();
        try
        {
            var result = validator.Validate(probe.Id);
            Assert.False(result.Allowed);
            Assert.Contains("session", result.Detail);
        }
        finally { TryKill(probe); }
    }

    private static void TryKill(System.Diagnostics.Process p)
    {
        try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* best effort */ }
    }

    /// <summary>Child process in this session used as an identity-check target.</summary>
    private static System.Diagnostics.Process StartProbeProcess()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c timeout /t 60 >nul")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        };
        var p = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("Could not start probe process.");
        return p;
    }

    // ---------- pipe end-to-end ----------

    [Fact]
    public async Task E2E_signed_request_executes_an_allow_listed_hkcu_change()
    {
        var pipeName = "sg-e2e-" + Guid.NewGuid().ToString("N");
        var signer = new RequestSigner(); // one signer instance shared by both sides
        await using var service = NewService(signer, pipeName: pipeName);
        using var cts = new CancellationTokenSource();
        var server = service.RunAsync(cts.Token);
        try
        {
            await WaitForPipeAsync(pipeName);
            SetRunValue("original.exe");
            var client = new BrokerClient(pipeName, signer, autoLaunch: false);

            // Validate-only: passes, changes nothing.
            var validation = await client.ValidateAsync(StartupPlan());
            Assert.True(validation.Allowed, string.Join("; ", validation.Reasons));
            Assert.Equal("original.exe", GetRunValue());

            // Execute: removes our own test value and says so honestly.
            var execution = await client.ExecuteAsync(StartupPlan(), Guid.NewGuid().ToString("N"));
            Assert.True(execution.Success, execution.Message);
            Assert.Null(GetRunValue());

            // Frame cap: an oversized length prefix is refused before any allocation.
            using (var raw = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
            {
                await raw.ConnectAsync(5_000);
                await raw.WriteAsync(BitConverter.GetBytes(BrokerService.MaxFrameBytes + 1));
                await raw.FlushAsync();
                var response = await ReadResponseAsync(raw);
                Assert.False(response.Success);
                Assert.Equal("Frame size invalid.", response.Message);
            }
        }
        finally
        {
            ClearRunValue();
            cts.Cancel();
            try { await server; } catch (OperationCanceledException) { /* expected */ }
        }
    }

    [Fact]
    public async Task E2E_broker_rejects_connections_without_authorized_identity()
    {
        var pipeName = "sg-e2e-id-" + Guid.NewGuid().ToString("N");
        var signer = new RequestSigner();
        // Real identity validator: the test process is not under the broker's
        // installation root, so the shared secret alone must not get it through.
        await using var service = NewService(signer, new WindowsCallerIdentityValidator(), pipeName);
        using var cts = new CancellationTokenSource();
        var server = service.RunAsync(cts.Token);
        try
        {
            await WaitForPipeAsync(pipeName);
            var client = new BrokerClient(pipeName, signer, autoLaunch: false);
            var result = await client.ExecuteAsync(StartupPlan(), Guid.NewGuid().ToString("N"));
            Assert.False(result.Success);
            Assert.Equal("Caller not authorized.", result.Message);
        }
        finally
        {
            cts.Cancel();
            try { await server; } catch (OperationCanceledException) { /* expected */ }
        }
    }

    // ---------- helpers ----------

    private static void SetRunValue(string value)
    {
        // CreateSubKey: the key may not exist yet in a fresh runner profile.
        using var key = Registry.CurrentUser.CreateSubKey(RunKey)
            ?? throw new InvalidOperationException("HKCU Run key unavailable.");
        key.SetValue(TestValue, value);
    }

    private static string? GetRunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(TestValue)?.ToString();
    }

    private static void ClearRunValue()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(TestValue, throwOnMissingValue: false);
    }


    private static async Task WaitForPipeAsync(string pipeName)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                using var probe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut);
                await probe.ConnectAsync(200);
                return; // server accepted; it will see a clean disconnect and keep listening
            }
            catch (TimeoutException) { await Task.Delay(50); }
            catch (IOException) { await Task.Delay(50); }
        }
        throw new TimeoutException("Broker pipe never came up.");
    }

    private static async Task<BrokerResponse> ReadResponseAsync(NamedPipeClientStream pipe)
    {
        var lenBuf = new byte[4];
        await pipe.ReadExactlyAsync(lenBuf);
        var len = BitConverter.ToInt32(lenBuf, 0);
        Assert.InRange(len, 1, BrokerService.MaxFrameBytes);
        var body = new byte[len];
        await pipe.ReadExactlyAsync(body);
        return JsonSerializer.Deserialize<BrokerResponse>(Encoding.UTF8.GetString(body))
            ?? throw new InvalidOperationException("Malformed response.");
    }

    private sealed class AcceptAllIdentity : ICallerIdentityValidator
    {
        public CallerIdentity Validate(int clientProcessId) => new(true, null);
    }
}
