using SystemGuardian.Core.Models;
using SystemGuardian.Core.Safety;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace SystemGuardian.Core.Tests;

public class SafetyEngineTests
{
    private static SafetyEngine Engine() => new(NullLogger<SafetyEngine>.Instance);

    private static OperationPlan Plan(string key, RiskLevel risk, PrivilegeRequirement priv, Dictionary<string, string>? p = null, Reversibility rev = Reversibility.Automatic) =>
        new() { OperationKey = key, Risk = risk, RequiredPrivilege = priv, Parameters = p ?? new(), Reversibility = rev };

    [Fact]
    public void Forbidden_operation_key_is_denied()
    {
        var v = Engine().Evaluate(Plan("DisableDefender", RiskLevel.High, PrivilegeRequirement.Elevated));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Protected_system_service_is_denied()
    {
        var v = Engine().Evaluate(Plan("StopService", RiskLevel.Medium, PrivilegeRequirement.Elevated,
            new() { ["name"] = "WinDefend" }));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Protected_registry_path_is_denied()
    {
        var v = Engine().Evaluate(Plan("SetRegistry", RiskLevel.Medium, PrivilegeRequirement.Elevated,
            new() { ["registryPath"] = @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System" }));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Protected_user_directory_is_denied()
    {
        var v = Engine().Evaluate(Plan("DeletePath", RiskLevel.Medium, PrivilegeRequirement.Elevated,
            new() { ["path"] = @"C:\Users\me\Documents\old" }));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void User_protection_list_is_honored()
    {
        var protection = new ProtectionList { AppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Notepad++" } };
        var v = Engine().Evaluate(Plan("UninstallApplication", RiskLevel.Low, PrivilegeRequirement.Elevated,
            new() { ["displayName"] = "Notepad++" }), protection);
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Low_risk_standard_user_is_allowed()
    {
        var v = Engine().Evaluate(Plan("DisableStartupItem", RiskLevel.Low, PrivilegeRequirement.StandardUser,
            new() { ["names"] = "Spotify" }));
        Assert.Equal(SafetyDecision.Allowed, v.Decision);
    }

    [Fact]
    public void Medium_risk_requires_approval()
    {
        var v = Engine().Evaluate(Plan("ThrottleProcess", RiskLevel.Medium, PrivilegeRequirement.StandardUser,
            new() { ["pids"] = "1234" }));
        Assert.Equal(SafetyDecision.RequiresApproval, v.Decision);
    }

    [Fact]
    public void High_risk_requires_elevation()
    {
        var v = Engine().Evaluate(Plan("UninstallApplication", RiskLevel.High, PrivilegeRequirement.Elevated,
            new() { ["displayName"] = "SomeApp" }));
        Assert.Equal(SafetyDecision.RequiresElevation, v.Decision);
    }

    [Fact]
    public void Critical_non_reversible_is_denied()
    {
        var v = Engine().Evaluate(Plan("DeleteFiles", RiskLevel.Critical, PrivilegeRequirement.Elevated,
            new() { ["path"] = @"C:\Temp\junk" }, Reversibility.None));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Critical_reversible_requires_elevation()
    {
        var v = Engine().Evaluate(Plan("ReconfigureBoot", RiskLevel.Critical, PrivilegeRequirement.Elevated,
            new() { ["setting"] = "safe" }, Reversibility.Automatic));
        Assert.Equal(SafetyDecision.RequiresElevation, v.Decision);
    }

    [Fact]
    public void Dry_run_preview_is_allowed_for_safe_operations()
    {
        var v = Engine().Evaluate(Plan("DisableStartupItem", RiskLevel.Low, PrivilegeRequirement.StandardUser,
            new() { ["names"] = "Spotify" }), dryRun: true);
        Assert.Equal(SafetyDecision.Allowed, v.Decision);
    }

    [Fact]
    public void Dry_run_cannot_whitewash_forbidden_operation()
    {
        var v = Engine().Evaluate(Plan("DisableFirewall", RiskLevel.Critical, PrivilegeRequirement.Elevated), dryRun: true);
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Semicolon_list_containing_protected_process_is_denied()
    {
        var v = Engine().Evaluate(Plan("DisableStartupItem", RiskLevel.Low, PrivilegeRequirement.StandardUser,
            new() { ["names"] = "Foo;MsMpEng" }));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
        Assert.Contains(v.Reasons, r => r.Contains("MsMpEng", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Comma_list_containing_protected_service_is_denied()
    {
        var v = Engine().Evaluate(Plan("DisableStartupItem", RiskLevel.Low, PrivilegeRequirement.StandardUser,
            new() { ["names"] = "Foo,WinDefend" }));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Built_in_microsoft_task_path_is_denied()
    {
        var v = Engine().Evaluate(Plan("DisableScheduledTask", RiskLevel.Low, PrivilegeRequirement.StandardUser,
            new() { ["name"] = @"\Microsoft\Windows\WindowsUpdate\Scheduled Start" }));
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void Semicolon_list_containing_user_protected_app_is_denied()
    {
        var protection = new ProtectionList { AppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SecretApp" } };
        var v = Engine().Evaluate(Plan("DisableStartupItem", RiskLevel.Low, PrivilegeRequirement.StandardUser,
            new() { ["names"] = "Safe;SecretApp" }), protection);
        Assert.Equal(SafetyDecision.Denied, v.Decision);
    }

    [Fact]
    public void RiskClassifier_flags_protected_components_as_critical()
    {
        Assert.Equal(RiskLevel.Critical, RiskClassifier.Classify("StopService", true, true, "wuauserv"));
        Assert.Equal(RiskLevel.Critical, RiskClassifier.Classify("DisableDefender", true, true, null));
    }
}
