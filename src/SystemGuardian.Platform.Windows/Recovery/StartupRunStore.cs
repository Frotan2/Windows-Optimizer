using Microsoft.Win32;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>Raw (no environment expansion) startup Run value as read from the registry.</summary>
internal sealed record StartupRunValue(RegistryValueKind Kind, string Data);

/// <summary>
/// Minimal registry access behind the startup-item executor so tests can run
/// against an in-memory fake. Implementations must read raw (unexpanded) data
/// and delete/write without touching any other value.
/// </summary>
internal interface IStartupRunStore
{
    /// <summary>Read one value; null when the value (or key) is absent.</summary>
    StartupRunValue? Read(RegistryHive hive, string subKey, string name);

    /// <summary>Delete one value if present (missing is a no-op).</summary>
    void Delete(RegistryHive hive, string subKey, string name);

    /// <summary>Create/write one value with the exact kind.</summary>
    void Write(RegistryHive hive, string subKey, string name, RegistryValueKind kind, string data);
}

/// <summary>Real registry-backed <see cref="IStartupRunStore"/> (HKCU/HKLM Run and RunOnce).</summary>
internal sealed class RegistryStartupRunStore : IStartupRunStore
{
    public StartupRunValue? Read(RegistryHive hive, string subKey, string name)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.OpenSubKey(subKey);
        if (key is null) return null;
        var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (raw is null) return null;
        var kind = key.GetValueKind(name);
        return new StartupRunValue(kind, CoerceToString(kind, raw));
    }

    public void Delete(RegistryHive hive, string subKey, string name)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.OpenSubKey(subKey, writable: true);
        if (key is null) return;
        key.DeleteValue(name, throwOnMissingValue: false);
    }

    public void Write(RegistryHive hive, string subKey, string name, RegistryValueKind kind, string data)
    {
        using var baseKey = RegistryKey.OpenBaseKey(hive, RegistryView.Default);
        using var key = baseKey.CreateSubKey(subKey, writable: true)
            ?? throw new InvalidOperationException($"Registry key '{subKey}' could not be opened for writing.");
        key.SetValue(name, CoerceFromstring(kind, data), kind);
    }

    private static string CoerceToString(RegistryValueKind kind, object raw) => raw switch
    {
        string s => s,
        byte[] b => Convert.ToBase64String(b),
        string[] arr => string.Join("\n", arr),
        IFormattable f => f.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
        _ => raw.ToString() ?? string.Empty
    };

    private static object CoerceFromstring(RegistryValueKind kind, string data) => kind switch
    {
        RegistryValueKind.DWord => int.Parse(data, System.Globalization.CultureInfo.InvariantCulture),
        RegistryValueKind.QWord => long.Parse(data, System.Globalization.CultureInfo.InvariantCulture),
        RegistryValueKind.Binary => Convert.FromBase64String(data),
        RegistryValueKind.MultiString => data.Split('\n'),
        _ => data
    };
}
