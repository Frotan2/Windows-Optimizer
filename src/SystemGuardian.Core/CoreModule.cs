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
/// (App / Service / Cli) before calling BuildServiceProvider().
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
        services.AddSingleton(sp => new TransactionJournal(
            Path.Combine(dataDirectory, "transactions.jsonl"),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<TransactionJournal>>()));
        services.AddSingleton<IOperationExecutorRegistry>(sp =>
            new OperationExecutorRegistry(sp.GetServices<IOperationExecutor>()));
        services.AddSingleton(sp => new RecoveryEngine(
            sp.GetRequiredService<IPersistenceStore>(),
            sp.GetRequiredService<IPlatformAdapter>(),
            sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<RecoveryEngine>>(),
            sp.GetRequiredService<TransactionJournal>(),
            sp.GetRequiredService<IOperationExecutorRegistry>(),
            sp.GetRequiredService<SafetyEngine>()));
        services.AddSingleton<IRecoveryEngine>(sp => sp.GetRequiredService<RecoveryEngine>());
        services.AddSingleton<MonitoringHub>();
        services.AddSingleton<PerformanceBudget>(PerformanceBudget.Default);
        services.AddSingleton(sp => new AuditLogger(auditPath, sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AuditLogger>>()));
        services.AddSingleton<IPersistenceStore>(sp => new SqliteStore(dbPath, sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SqliteStore>>()));
        return services;
    }
}
