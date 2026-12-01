using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Configuration;

/// <summary>User-facing configuration persisted locally.</summary>
public sealed record GuardianSettings
{
    public PerformanceProfile ActiveProfile { get; set; } = PerformanceProfile.SmartAdaptive;
    public bool BackgroundAgentEnabled { get; set; } = false;
    public bool WeeklyAuditEnabled { get; set; } = false;
    public bool TelemetryEnabled { get; set; } = false;            // local-only by default
    public bool AllowAiAssist { get; set; } = false;               // isolated, no command execution
    public bool QuarantineInsteadOfDelete { get; set; } = true;
    public int TempRetentionDays { get; set; } = 14;
    public int IdleThresholdMinutes { get; set; } = 10;
    public int MaxBackgroundCpuPercent { get; set; } = 5;
    public bool AllowUnsignPrompt { get; set; } = false;           // owner signing required for release
    public string Theme { get; set; } = "Light";                   // "Light" | "Dark"
    public ProtectionList Protection { get; set; } = new();
}
