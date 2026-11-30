using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;
using SystemGuardian.Core.Safety;
using Microsoft.Win32;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Verified inverse for "DisableStartupItem": deletes the named values from the
/// four standard locations (HKCU/HKLM × Run/RunOnce), readback-verifies they are
/// gone, and on invert recreates each captured value with its exact kind and raw
/// data. State keys are "{hive}:{sub}:{name}" (hive HKCU/HKLM, sub Run/RunOnce),
/// values are "{kind}|{data}". Validation (protected names, unsupported kinds)
/// happens BEFORE any delete so a refused plan never mutates the registry.
/// </summary>
public sealed class StartupItemExecutor : IOperationExecutor
{
    private static readonly (string Short, RegistryHive Hive, string Full)[] Locations =
    {
        ("HKCU", RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        ("HKCU", RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
        ("HKLM", RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"),
        ("HKLM", RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce")
    };

    private readonly IStartupRunStore _store;

    public StartupItemExecutor() : this(new RegistryStartupRunStore()) { }

    internal StartupItemExecutor(IStartupRunStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    public string OperationKey => "DisableStartupItem";

    public Task<IReadOnlyDictionary<string, string?>> CaptureStateAsync(OperationPlan plan, CancellationToken cancellationToken = default)
    {
        var state = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var name in NamesOf(plan))
        {
            foreach (var (shortName, hive, full) in Locations)
            {
                var sub = full.EndsWith("RunOnce", StringComparison.OrdinalIgnoreCase) ? "RunOnce" : "Run";
                var value = _store.Read(hive, full, name);
                if (value is not null)
                    state[$"{shortName}:{sub}:{name}"] = Encode(value);
            }
        }
        return Task.FromResult<IReadOnlyDictionary<string, string?>>(state);
    }

    public Task ApplyAsync(OperationPlan plan, CancellationToken cancellationToken = default)
    {
        var names = NamesOf(plan).ToArray();

        // Phase 1: read and validate everything BEFORE any delete.
        var present = new List<(RegistryHive Hive, string Full, string Name)>();
        foreach (var name in names)
        {
            if (SafetyPolicy.IsProtectedComponent(name))
                throw new InvalidOperationException($"'{name}' is a protected system component; no startup value was changed.");
            foreach (var (_, hive, full) in Locations)
            {
                var value = _store.Read(hive, full, name);
                if (value is null) continue;
                if (value.Kind is not (RegistryValueKind.String or RegistryValueKind.ExpandString))
                    throw new InvalidOperationException(
                        $"Startup value '{name}' has unsupported kind {value.Kind}; it cannot be restored faithfully, so nothing was changed.");
                present.Add((hive, full, name));
            }
        }

        // Phase 2: delete, then readback-verify every target location is empty.
        foreach (var (hive, full, name) in present)
            _store.Delete(hive, full, name);

        foreach (var name in names)
        foreach (var (_, hive, full) in Locations)
        {
            if (_store.Read(hive, full, name) is not null)
                throw new InvalidOperationException($"Readback failed: startup value '{name}' is still present under {full}; the change could not be verified.");
        }
        return Task.CompletedTask;
    }

    public Task InvertAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> beforeState, CancellationToken cancellationToken = default)
    {
        foreach (var (key, value) in beforeState)
        {
            if (value is null) continue;
            var parts = key.Split(':', 3);
            if (parts.Length != 3) throw new InvalidOperationException($"Malformed state key '{key}'; nothing was restored.");
            var hive = parts[0] switch
            {
                "HKCU" => RegistryHive.CurrentUser,
                "HKLM" => RegistryHive.LocalMachine,
                _ => throw new InvalidOperationException($"Unknown hive '{parts[0]}' in state key '{key}'; nothing was restored.")
            };
            var full = parts[1] switch
            {
                "Run" => @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run",
                "RunOnce" => @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce",
                _ => throw new InvalidOperationException($"Unknown subkey '{parts[1]}' in state key '{key}'; nothing was restored.")
            };
            var (kind, data) = Decode(value, key);
            var existing = _store.Read(hive, full, parts[2]);
            if (existing is not null && string.Equals(Encode(existing), value, StringComparison.Ordinal))
                continue; // already the original value — nothing to do.
            _store.Write(hive, full, parts[2], kind, data);
            var readback = _store.Read(hive, full, parts[2])
                ?? throw new InvalidOperationException($"Readback failed: '{parts[2]}' is missing after restore under {full}.");
            if (!string.Equals(Encode(readback), value, StringComparison.Ordinal))
                throw new InvalidOperationException($"Readback mismatch: '{parts[2]}' under {full} does not match the captured original value.");
        }
        return Task.CompletedTask;
    }

    public Task<bool> IsAppliedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        // Goal state: every named value absent from all four locations.
        foreach (var name in NamesOf(plan))
        foreach (var key in current.Keys)
        {
            var parts = key.Split(':', 3);
            if (parts.Length == 3 && string.Equals(parts[2], name, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    public Task<bool> IsRevertedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        // Exact per-name match: every captured value is back with identical kind+data,
        // and no location gained a value the original snapshot did not have.
        foreach (var name in NamesOf(plan))
        {
            var expected = before.Where(kv => KeyName(kv.Key) == name).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            var actual = current.Where(kv => KeyName(kv.Key) == name).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
            if (expected.Count != actual.Count) return Task.FromResult(false);
            for (var i = 0; i < expected.Count; i++)
            {
                if (!string.Equals(expected[i].Key, actual[i].Key, StringComparison.Ordinal)
                    || !string.Equals(expected[i].Value, actual[i].Value, StringComparison.Ordinal))
                    return Task.FromResult(false);
            }
        }
        return Task.FromResult(true);
    }

    private static IEnumerable<string> NamesOf(OperationPlan plan) =>
        plan.Parameters.GetValueOrDefault("names", string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static string KeyName(string key)
    {
        var parts = key.Split(':', 3);
        return parts.Length == 3 ? parts[2] : key;
    }

    private static string Encode(StartupRunValue value) => $"{value.Kind}|{value.Data}";

    private static (RegistryValueKind Kind, string Data) Decode(string value, string key)
    {
        var idx = value.IndexOf('|');
        if (idx < 0 || !Enum.TryParse(value[..idx], ignoreCase: true, out RegistryValueKind kind))
            throw new InvalidOperationException($"Malformed state value for '{key}'; nothing was restored.");
        return (kind, value[(idx + 1)..]);
    }
}
