using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Auditing;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Decisions;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Persistence;
using SystemGuardian.Core.Profiles;
using SystemGuardian.Core.Recovery;
using SystemGuardian.Core.Safety;
using Microsoft.Extensions.DependencyInjection;

namespace SystemGuardian.Core;

/// <summary>
/// Composition root for the platform-independent core. Windows-specific adapters
/// (IPlatformAdapter) and the privilege broker must be registered by the host
/// (App / Service / Cli) before calling <see cref="BuildServiceProvider"/>.
/// </summary>
public static class CoreModule
{
    public static IServiceCollection AddSystemGuardianCore(this IServiceCollection services, string dataDirectory, string? auditFilePath = null)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory)) throw new ArgumentNullException(nameof(dataDirectory));
        Directory.CreateDirectory(dataDirectory);
        var dbPath = Path.Combine(dataDirectory, "guardian.db");
        var auditPath = auditFilePath ?? Path.Combine(dataDirectory, "audit.jsonl");

        services.AddSingleton<SafetyEngine>();
        services.AddSingleton<IDecisionEngine>(sp => new DecisionEngine(
            DecisionEngine.DefaultRules(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DecisionEngine>>()));
        services.AddSingleton<ProfileManager>();
        services.AddSingleton<IProfileManager>(sp => sp.GetRequiredService<ProfileManager>());
        services.AddSingleton<RecoveryEngine>();
        services.AddSingleton<IRecoveryEngine>(sp => sp.GetRequiredService<RecoveryEngine>());
        services.AddSingleton<MonitoringHub>();
        services.AddSingleton<PerformanceBudget>(PerformanceBudget.Default);
        services.AddSingleton(sp => new AuditLogger(auditPath, sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AuditLogger>>()));
        services.AddSingleton<IPersistenceStore>(sp => new SqliteStore(dbPath, sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqliteStore>>()));
        return services;
    }
}
