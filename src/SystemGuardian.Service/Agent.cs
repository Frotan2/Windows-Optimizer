using SystemGuardian.Core;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Auditing;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Service;

/// <summary>
/// Resource-efficient background agent. It samples on an adaptive cadence, detects
/// the active workload, and only performs safe, reversible, already-approved
/// maintenance during idle windows. It never auto-uninstalls or disables anything,
/// and it pauses for gaming, trading, rendering, meetings, low battery and thermal
/// throttling.
/// </summary>
public sealed class Agent : BackgroundService
{
    private readonly IServiceProvider _sp;
    private readonly ILogger<Agent> _logger;
    private readonly TimeSpan _tick = TimeSpan.FromSeconds(30);

    public Agent(IServiceProvider sp, ILogger<Agent> logger) { _sp = sp; _logger = logger; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("System Guardian agent started.");
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await TickAsync(stoppingToken); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Agent tick failed; continuing.");
            }
            await Task.Delay(_tick, stoppingToken).ConfigureAwait(false);
        }
        _logger.LogInformation("System Guardian agent stopped.");
    }

    private async Task TickAsync(CancellationToken ct)
    {
        var hub = _sp.GetRequiredService<MonitoringHub>();
        var profiles = _sp.GetRequiredService<IProfileManager>();
        var decisions = _sp.GetRequiredService<IDecisionEngine>();
        var store = _sp.GetRequiredService<IPersistenceStore>();
        var audit = _sp.GetRequiredService<AuditLogger>();
        var settings = await store.GetSettingsAsync(ct).ConfigureAwait(false);

        if (!settings.BackgroundAgentEnabled)
        {
            _logger.LogDebug("Agent disabled by settings; skipping.");
            return;
        }

        var snapshot = await hub.CollectAsync(ct).ConfigureAwait(false);
        var protection = settings.Protection;
        var workload = profiles.DetectWorkload(snapshot, new WorkloadContext(WorkloadKind.Idle, 0, false, false, 100, false, false, Array.Empty<string>()));

        if (!profiles.MayRunMaintenance(workload))
        {
            _logger.LogDebug("Maintenance deferred: {Kind}.", workload.Kind);
            return;
        }

        var recs = await decisions.AnalyzeAsync(snapshot, protection, ct).ConfigureAwait(false);
        foreach (var r in recs)
            await store.SaveRecommendationAsync(r, ct).ConfigureAwait(false);

        await audit.RecordAsync("tick", new
        {
            workload = workload.Kind.ToString(),
            cpu = snapshot.Numeric(MetricKind.CpuUsagePercent),
            ram = snapshot.Numeric(MetricKind.RamUsedPercent),
            recommendations = recs.Count
        }, actor: "agent").ConfigureAwait(false);
    }
}
