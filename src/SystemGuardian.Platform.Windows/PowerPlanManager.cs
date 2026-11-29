using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace SystemGuardian.Core.Platform.Windows;

public sealed record PowerPlanStatus(Guid Active, string Name, Guid? Previous, Guid? Applied);
internal sealed record PowerChange(Guid Previous, Guid Applied, DateTimeOffset Created);
internal interface IPowerPlans
{
    Guid Current();
    string Name(Guid plan);
    void Set(Guid plan);
}

/// <summary>Explicitly approved changes to existing Windows plans, with durable one-change recovery.</summary>
public sealed class PowerPlanManager
{
    public static readonly Guid Balanced = new("381b4222-f694-41f0-9685-ff5bb260df2e");
    public static readonly Guid HighPerformance = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private readonly IPowerPlans _backend;
    private readonly string _dir;
    private string Journal => Path.Combine(_dir, "pending-power-change.json");

    public PowerPlanManager() : this(new NativePowerPlans(), Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian", "power-recovery")) { }

    internal PowerPlanManager(IPowerPlans backend, string directory) { _backend = backend; _dir = directory; }

    private FileStream Lock()
    {
        Directory.CreateDirectory(_dir);
        return new FileStream(Path.Combine(_dir, "power.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    private PowerChange? Read()
    {
        if (!File.Exists(Journal)) return null;
        var record = JsonSerializer.Deserialize<PowerChange>(File.ReadAllText(Journal)) ?? throw new InvalidOperationException("Recovery record is unreadable.");
        if (record.Previous == Guid.Empty || record.Previous == record.Applied ||
            (record.Applied != Balanced && record.Applied != HighPerformance))
            throw new InvalidOperationException("Recovery record is invalid. No changes were made.");
        return record;
    }

    public PowerPlanStatus Status()
    {
        using var gate = Lock();
        var active = _backend.Current();
        var pending = Read();
        return new(active, _backend.Name(active), pending?.Previous, pending?.Applied);
    }

    public string Apply(Guid target, Guid expectedCurrent, bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("Explicit confirmation is required.");
        if (target != Balanced && target != HighPerformance) throw new InvalidOperationException("Only existing standard plans are supported.");
        using var gate = Lock();
        if (Read() is not null) throw new InvalidOperationException("Resolve the previous power change before applying another.");
        var current = _backend.Current();
        if (current != expectedCurrent) throw new InvalidOperationException("Active plan changed since review. Refresh and confirm again.");
        if (current == target) return "Requested plan is already active; no changes made.";
        _ = _backend.Name(current); _ = _backend.Name(target); // fail before writing if either plan is unavailable
        using (var file = new FileStream(Journal, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, new PowerChange(current, target, DateTimeOffset.UtcNow));
            file.Flush(flushToDisk: true);
        }
        if (_backend.Current() != current) throw new InvalidOperationException("Active plan changed externally. Recovery record retained; no switch attempted.");
        _backend.Set(target);
        if (_backend.Current() != target) throw new InvalidOperationException("Windows did not verify the requested plan. Recovery record retained.");
        return "Verified active plan: " + _backend.Name(target) + ". Previous plan saved for recovery.";
    }

    public string Restore(bool confirmed)
    {
        if (!confirmed) throw new InvalidOperationException("Explicit confirmation is required.");
        using var gate = Lock();
        var record = Read();
        if (record is null) return "No pending power-plan change.";
        var active = _backend.Current();
        if (active == record.Previous)
        {
            File.Delete(Journal);
            return "Previous plan is already active; recovery record cleared.";
        }
        if (active != record.Applied)
            throw new InvalidOperationException("Windows power plan changed externally. Guardian will not overwrite that change. Use Windows Power Options to select the saved previous plan, then restore again.");
        _ = _backend.Name(record.Previous);
        if (_backend.Current() != record.Applied) throw new InvalidOperationException("Power plan changed externally; nothing was restored.");
        _backend.Set(record.Previous);
        if (_backend.Current() != record.Previous) throw new InvalidOperationException("Restore could not be verified. Recovery record retained.");
        File.Delete(Journal);
        return "Verified restored plan: " + _backend.Name(record.Previous);
    }
}

internal sealed class NativePowerPlans : IPowerPlans
{
    public Guid Current()
    {
        var error = PowerGetActiveScheme(IntPtr.Zero, out var pointer);
        if (error != 0) throw new Win32Exception((int)error);
        try { return Marshal.PtrToStructure<Guid>(pointer); }
        finally { LocalFree(pointer); }
    }

    public string Name(Guid plan)
    {
        uint size = 0;
        var error = PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, null, ref size);
        if (error != 0 || size < 2 || size > 65536) throw new Win32Exception((int)error, "Power plan is unavailable.");
        var buffer = new byte[size];
        error = PowerReadFriendlyName(IntPtr.Zero, ref plan, IntPtr.Zero, IntPtr.Zero, buffer, ref size);
        if (error != 0) throw new Win32Exception((int)error);
        return System.Text.Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
    }

    public void Set(Guid plan)
    {
        var error = PowerSetActiveScheme(IntPtr.Zero, ref plan);
        if (error != 0) throw new Win32Exception((int)error, "Windows refused the power-plan change.");
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr guid);
    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr root, ref Guid guid);
    [DllImport("powrprof.dll")]
    private static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr subgroup, IntPtr setting, [Out] byte[]? buffer, ref uint size);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr pointer);
}
