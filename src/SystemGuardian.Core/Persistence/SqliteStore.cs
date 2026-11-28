using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace SystemGuardian.Core.Persistence;

/// <summary>
/// SQLite-backed persistence for snapshots, recommendations, rollbacks, protection
/// lists and settings. Uses parameterized queries only (no string concatenation)
/// to avoid SQL injection. Cross-platform via Microsoft.Data.Sqlite.
/// </summary>
public sealed class SqliteStore : IPersistenceStore
{
    private readonly string _connectionString;
    private readonly ILogger<SqliteStore> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqliteStore(string dbPath, ILogger<SqliteStore> logger)
    {
        if (string.IsNullOrWhiteSpace(dbPath)) throw new ArgumentNullException(nameof(dbPath));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            var ddl = @"
                CREATE TABLE IF NOT EXISTS Snapshots(Id INTEGER PRIMARY KEY AUTOINCREMENT, Ts TEXT NOT NULL, Json TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Recommendations(Id TEXT PRIMARY KEY, Ts TEXT NOT NULL, Status TEXT NOT NULL, Json TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Rollbacks(Id TEXT PRIMARY KEY, RecId TEXT NOT NULL, Key TEXT NOT NULL, Json TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS Settings(Key TEXT PRIMARY KEY, Json TEXT NOT NULL);";
            await using var cmd = new SqliteCommand(ddl, conn);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _logger.LogInformation("SQLite store initialized at {Path}.", _connectionString);
        }
        finally { _gate.Release(); }
    }

    public async Task SaveSnapshotAsync(SystemSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand(
                "INSERT INTO Snapshots(Ts, Json) VALUES(@ts, @json);", conn);
            cmd.Parameters.Add(new SqliteParameter("@ts", snapshot.Timestamp.ToString("o")));
            cmd.Parameters.Add(new SqliteParameter("@json", System.Text.Json.JsonSerializer.Serialize(snapshot)));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<SystemSnapshot>> GetRecentSnapshotsAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var list = new List<SystemSnapshot>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand(
                "SELECT Json FROM Snapshots ORDER BY Id DESC LIMIT @lim;", conn);
            cmd.Parameters.Add(new SqliteParameter("@lim", limit));
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                list.Add(System.Text.Json.JsonSerializer.Deserialize<SystemSnapshot>(reader.GetString(0))!);
            list.Reverse();
        }
        finally { _gate.Release(); }
        return list;
    }

    public async Task SaveRecommendationAsync(Recommendation recommendation, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand(@"
                INSERT INTO Recommendations(Id, Ts, Status, Json) VALUES(@id, @ts, @st, @json)
                ON CONFLICT(Id) DO UPDATE SET Status=@st, Json=@json;", conn);
            cmd.Parameters.Add(new SqliteParameter("@id", recommendation.Id));
            cmd.Parameters.Add(new SqliteParameter("@ts", recommendation.CreatedAt.ToString("o")));
            cmd.Parameters.Add(new SqliteParameter("@st", recommendation.Status.ToString()));
            cmd.Parameters.Add(new SqliteParameter("@json", System.Text.Json.JsonSerializer.Serialize(recommendation)));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<Recommendation>> GetActiveRecommendationsAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<Recommendation>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand(
                "SELECT Json FROM Recommendations WHERE Status IN ('Proposed','Approved','Deferred');", conn);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                list.Add(System.Text.Json.JsonSerializer.Deserialize<Recommendation>(reader.GetString(0))!);
        }
        finally { _gate.Release(); }
        return list;
    }

    public async Task SaveRollbackAsync(RollbackRecord record, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand(@"
                INSERT INTO Rollbacks(Id, RecId, Key, Json) VALUES(@id, @rec, @key, @json)
                ON CONFLICT(Id) DO UPDATE SET Json=@json;", conn);
            cmd.Parameters.Add(new SqliteParameter("@id", record.Id));
            cmd.Parameters.Add(new SqliteParameter("@rec", record.RecommendationId));
            cmd.Parameters.Add(new SqliteParameter("@key", record.OperationKey));
            cmd.Parameters.Add(new SqliteParameter("@json", System.Text.Json.JsonSerializer.Serialize(record)));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<RollbackRecord>> GetRollbacksAsync(CancellationToken cancellationToken = default)
    {
        var list = new List<RollbackRecord>();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand("SELECT Json FROM Rollbacks;", conn);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                list.Add(System.Text.Json.JsonSerializer.Deserialize<RollbackRecord>(reader.GetString(0))!);
        }
        finally { _gate.Release(); }
        return list;
    }

    public async Task<ProtectionList> GetProtectionListAsync(CancellationToken cancellationToken = default) =>
        (await GetSettingsAsync(cancellationToken).ConfigureAwait(false)).Protection;

    public async Task SaveProtectionListAsync(ProtectionList list, CancellationToken cancellationToken = default)
    {
        var settings = await GetSettingsAsync(cancellationToken).ConfigureAwait(false);
        settings = settings with { Protection = list };
        await SaveSettingsAsync(settings, cancellationToken).ConfigureAwait(false);
    }

    public async Task<GuardianSettings> GetSettingsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand("SELECT Json FROM Settings WHERE Key='main';", conn);
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return System.Text.Json.JsonSerializer.Deserialize<GuardianSettings>(reader.GetString(0)) ?? new GuardianSettings();
        }
        finally { _gate.Release(); }
        return new GuardianSettings();
    }

    public async Task SaveSettingsAsync(GuardianSettings settings, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = new SqliteCommand(@"
                INSERT INTO Settings(Key, Json) VALUES('main', @json)
                ON CONFLICT(Key) DO UPDATE SET Json=@json;", conn);
            cmd.Parameters.Add(new SqliteParameter("@json", System.Text.Json.JsonSerializer.Serialize(settings)));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _gate.Dispose();
        await Task.CompletedTask;
    }
}
