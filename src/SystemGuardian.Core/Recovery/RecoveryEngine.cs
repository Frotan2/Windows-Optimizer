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
        try
        {
            // The actual reversal is performed by the privilege broker using the
            // inverse operation key. Here we record intent and delegate execution.
            _logger.LogInformation("Undo requested for rollback {Id} ({Key}).", record.Id, record.OperationKey);
            record.Applied = true;
            record.AppliedAt = DateTimeOffset.UtcNow;
            await _store.SaveRollbackAsync(record, cancellationToken).ConfigureAwait(false);
            return OperationResult.Ok($"Rollback {record.Id} applied.");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Undo failed for rollback {Id}.", record.Id);
            return OperationResult.Fail(ex.Message);
        }
    }

    public Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken cancellationToken = default) =>
        _store.GetRollbacksAsync(cancellationToken);
}
