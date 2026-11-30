using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Recovery;

/// <summary>
/// Creates rollback records and (where supported) system restore points before a
/// change is applied, and undoes changes afterward.
/// </summary>
public sealed class RecoveryEngine : IRecoveryEngine
{
    private readonly IPersistenceStore _store;
    private readonly IPlatformAdapter _platform;
    private readonly ILogger<RecoveryEngine> _logger;

    public RecoveryEngine(IPersistenceStore store, IPlatformAdapter platform, ILogger<RecoveryEngine> logger)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _platform = platform ?? throw new ArgumentNullException(nameof(platform));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<RollbackRecord> RegisterRollbackAsync(string recommendationId, OperationPlan plan, CancellationToken cancellationToken = default)
    {
        if (plan is null) throw new ArgumentNullException(nameof(plan));

        // For reversible operations we also create an OS restore point (best effort).
        string? rpId = null;
        bool rpCreated = false;
        try
        {
            rpId = await _platform.CreateRestorePointAsync($"System Guardian: {plan.DisplayName}", cancellationToken).ConfigureAwait(false);
            rpCreated = rpId is not null;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Restore point creation failed; continuing with local rollback only.");
        }

        var record = new RollbackRecord
        {
            RecommendationId = recommendationId,
            OperationKey = plan.OperationKey,
            RestoreParameters = plan.Parameters,
            SystemRestorePointCreated = rpCreated,
            SystemRestorePointId = rpId
        };

        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
        _logger.LogInformation("Rollback registered {Id} for {Key} (restorePoint={Rp}).", record.Id, plan.OperationKey, rpId);
        return record;
    }

    public Task<string?> CreateRestorePointAsync(string description, CancellationToken cancellationToken = default) =>
        _platform.CreateRestorePointAsync(description, cancellationToken);

    public async Task<OperationResult> UndoAsync(RollbackRecord record, CancellationToken cancellationToken = default)
    {
        if (record is null) throw new ArgumentNullException(nameof(record));
        // Honesty over false completion: this build does not implement verified inverse
        // operations (see README/IMPLEMENTATION_STATUS — general rollback and verified
        // inverse operations remain incomplete). We therefore do NOT reverse system state
        // and we do NOT mark the record as reversibly Applied. We record that an undo was
        // requested (for audit) and point the operator to the durable OS restore point
        // captured at registration (if any) plus manual recovery.
        record.UndoRequestedAt = DateTimeOffset.UtcNow;
        await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);

        var restorePoint = record.SystemRestorePointCreated && record.SystemRestorePointId is not null
            ? $" The OS restore point '{record.SystemRestorePointId}' captured at registration remains available for recovery."
            : " No OS restore point was created at registration; manual recovery steps may be required.";

        _logger.LogWarning(
            "Undo requested for rollback {Id} ({Key}); automatic reversal is not implemented in this build.{RestorePoint}",
            record.Id, record.OperationKey, restorePoint);

        return OperationResult.Ok(
            $"Recovery request recorded. Automatic reversal is not available in this build.{restorePoint}");
    }

    public Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken cancellationToken = default) =>
        _store.GetRollbacksAsync(cancellationToken);
}
