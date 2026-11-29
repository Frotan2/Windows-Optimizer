using Microsoft.Win32;
using System.Text.Json;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record StartupEntry(string Name, string Command, bool Eligible, bool Saved, string State)
{
    public string Display => $"{Name}  •  {State}\n{Command}";
}

internal sealed record StartupValue(string Command, RegistryValueKind Kind);
internal interface IStartupValues
{
    IReadOnlyList<string> Names();
    StartupValue? Read(string name);
    void Delete(string name);
    void Set(string name, StartupValue value);
}

// Only HKCU Run is writable; no machine keys, RunOnce, services or tasks.
// A known optional app must match both the value name and exact command.
public sealed class StartupManager
{
    private readonly IStartupValues _values;
    private readonly string _directory;
    private readonly Dictionary<string, string[]> _allowed;
    public StartupManager() : this(new UserRunValues(), Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian", "startup-recovery"), KnownCommands()) { }

    internal StartupManager(IStartupValues values, string directory, Dictionary<string, string[]> allowed)
    { _values = values; _directory = directory; _allowed = allowed; }

    private static Dictionary<string, string[]> KnownCommands()
    {
        var spotify = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Spotify", "Spotify.exe");
        var steam = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam", "steam.exe");
        return new(StringComparer.OrdinalIgnoreCase)
        {
            ["Spotify"] = new[] { $"\"{spotify}\" --autostart", $"\"{spotify}\"", spotify + " --autostart" },
            ["Steam"] = new[] { $"\"{steam}\" -silent", steam + " -silent" }
        };
    }

    private bool Eligible(string name, StartupValue? value) =>
        value is { Kind: RegistryValueKind.String } && _allowed.TryGetValue(name, out var commands)
        && commands.Contains(value.Command, StringComparer.OrdinalIgnoreCase);

    private FileStream Lock()
    {
        Directory.CreateDirectory(_directory);
        return new FileStream(Path.Combine(_directory, "startup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private string Journal(string name)
    {
        var key = _allowed.Keys.SingleOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidOperationException("Only explicitly supported optional entries may be changed.");
        return Path.Combine(_directory, key + ".json");
    }

    private StartupValue? ReadBackup(string name)
    {
        var path = Journal(name);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 8192) throw new InvalidDataException("Startup recovery record exceeds size limit.");
        var value = JsonSerializer.Deserialize<StartupValue>(File.ReadAllText(path));
        if (!Eligible(name, value)) throw new InvalidDataException("Invalid startup recovery record. No change made.");
        return value;
    }

    public IReadOnlyList<StartupEntry> List()
    {
        using var gate = Lock();
        var names = _values.Names().Concat(_allowed.Keys.Where(k => File.Exists(Journal(k))))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n).Take(500);
        var result = new List<StartupEntry>();
        foreach (var name in names)
        {
            var current = _values.Read(name);
            var saved = _allowed.ContainsKey(name) ? ReadBackup(name) : null;
            var eligible = Eligible(name, current);
            var state = saved is not null ? current is null ? "Saved; Run value absent" :
                current == saved ? "Original value present; recovery record retained" : "Conflict; external value present"
                : eligible ? "Supported; Run value present (actual startup state unknown)" : "Review only; unsupported";
            result.Add(new(name, current?.Command ?? saved?.Command ?? "(non-string or unavailable)", eligible, saved is not null, state));
        }
        return result;
    }

    public string Disable(StartupEntry reviewed, bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("Individual confirmation required.");
        using var gate = Lock();
        var current = _values.Read(reviewed.Name);
        if (current is null || !Eligible(reviewed.Name, current) || !reviewed.Eligible || current.Command != reviewed.Command)
            throw new InvalidOperationException("Entry is unsupported or changed. Refresh before continuing.");
        if (ReadBackup(reviewed.Name) is not null) throw new InvalidOperationException("Resolve the existing recovery record first.");
        using (var file = new FileStream(Journal(reviewed.Name), FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, current);
            file.Flush(flushToDisk: true);
        }
        if (_values.Read(reviewed.Name) != current) throw new InvalidOperationException("Entry changed externally. Backup retained; no deletion attempted.");
        _values.Delete(reviewed.Name);
        if (_values.Names().Contains(reviewed.Name, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("Removal was not verified. Backup retained.");
        return "Verified Run value removed. The application is not uninstalled or stopped. Original value retained for restore.";
    }

    public string Restore(string name, bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("Individual confirmation required.");
        using var gate = Lock();
        var saved = ReadBackup(name) ?? throw new InvalidOperationException("No saved startup entry.");
        var current = _values.Read(name);
        if (current != saved)
        {
            if (_values.Names().Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException("An external value exists; Guardian will not overwrite it.");
            _values.Set(name, saved);
            if (_values.Read(name) != saved) throw new InvalidOperationException("Restore not verified. Backup retained.");
        }
        File.Delete(Journal(name));
        return "Original Run value verified. Windows Startup settings may still control whether it actually starts.";
    }
}

internal sealed class UserRunValues : IStartupValues
{
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public IReadOnlyList<string> Names()
    {
        using var key = Registry.CurrentUser.OpenSubKey(Run);
        return key?.GetValueNames() ?? Array.Empty<string>();
    }

    public StartupValue? Read(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Run);
        if (key is null || key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value) return null;
        return new(value, key.GetValueKind(name));
    }

    public void Delete(string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Run, writable: true) ?? throw new InvalidOperationException("Startup key unavailable.");
        key.DeleteValue(name, throwOnMissingValue: true);
        key.Flush();
    }

    public void Set(string name, StartupValue value)
    {
        using var key = Registry.CurrentUser.OpenSubKey(Run, writable: true) ?? throw new InvalidOperationException("Startup key unavailable.");
        if (key.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidOperationException("Startup value already exists.");
        key.SetValue(name, value.Command, value.Kind);
        key.Flush();
    }
}
