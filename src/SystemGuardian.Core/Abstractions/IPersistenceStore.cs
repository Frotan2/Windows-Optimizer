using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Abstractions;

/// <summary>Local persistence for history, configuration, recommendations and rollbacks.</summary>
public interface IPersistenceStore : IAsyncDisposable
{
    Task InitializeAsync(CancellationToken cancellationToken = default);

    Task SaveSnapshotAsync(SystemSnapshot snapshot, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SystemSnapshot>> GetRecentSnapshotsAsync(int limit = 100, CancellationToken cancellationToken = default);

    Task SaveRecommendationAsync(Recommendation recommendation, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Recommendation>> GetActiveRecommendationsAsync(CancellationToken cancellationToken = default);

    Task SaveRollbackAsync(RollbackRecord record, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken cancellationToken = default);

    Task<ProtectionList> GetProtectionListAsync(CancellationToken cancellationToken = default);
    Task SaveProtectionListAsync(ProtectionList list, CancellationToken cancellationToken = default);

    Task<GuardianSettings> GetSettingsAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(GuardianSettings settings, CancellationToken cancellationToken = default);
}
