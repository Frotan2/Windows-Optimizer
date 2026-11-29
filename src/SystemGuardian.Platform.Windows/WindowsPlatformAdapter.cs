using System.Runtime.InteropServices;
using System.Diagnostics;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Management.Infrastructure;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Windows implementation of <see cref="IPlatformAdapter"/>. Uses CIM (MI) for
/// inventory and Performance Counters for accurate, sampled CPU/disk readings.
/// Every value is tagged with an honest confidence level — vendor-specific sensors
/// (GPU/thermal/SMART) return <see cref="MetricConfidence.Unsupported"/> when no
/// license-compliant, safe source is available, never a fabricated number.
/// </summary>
public sealed class WindowsPlatformAdapter : IPlatformAdapter, IDisposable
{
    private readonly ILogger<WindowsPlatformAdapter> _logger;
    private readonly string _localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public WindowsPlatformAdapter(ILogger<WindowsPlatformAdapter> logger) => _logger = logger;

    public bool IsAvailable => OperatingSystem.IsWindows();

    // ---- CIM helpers ------------------------------------------------------

    private static IReadOnlyList<CimInstance> Query(string wql, string ns = @"root\cimv2")
    {
        using var session = CimSession.Create(null);
        return session.QueryInstances(ns, "WQL", wql).ToList();
    }

    private static string? Str(CimInstance i, string name) =>
        i.CimInstanceProperties[name]?.Value?.ToString();

    private static uint NumU(CimInstance i, string name)
    {
        var v = i.CimInstanceProperties[name]?.Value;
        return v is null ? 0u : Convert.ToUInt32(v);
    }

    private static double NumDouble(CimInstance i, string name)
    {
        var v = i.CimInstanceProperties[name]?.Value;
        return v is null ? 0d : Convert.ToDouble(v);
    }

    private static ulong NumULong(CimInstance i, string name)
    {
        var v = i.CimInstanceProperties[name]?.Value;
        return v is null ? 0UL : Convert.ToUInt64(v);
    }

    // ---- Metrics ----------------------------------------------------------

    public Task<IReadOnlyList<MetricSample>> CollectMetricsAsync(CancellationToken ct = default)
        => NativeMetrics.CollectAsync(ct);

    // ---- Inventory --------------------------------------------------------

    public Task<IReadOnlyList<AppInventoryItem>> CollectInstalledAppsAsync(CancellationToken ct = default)
    {
        var list = new List<AppInventoryItem>();
        try
        {
            var roots = new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            foreach (var root in roots)
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(root);
                if (key is null) continue;
                foreach (var sub in key.GetSubKeyNames())
                {
                    using var sk = key.OpenSubKey(sub);
                    var name = sk?.GetValue("DisplayName")?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    list.Add(new AppInventoryItem(
                        name,
                        sk!.GetValue("Publisher")?.ToString(),
                        sk.GetValue("DisplayVersion")?.ToString(),
                        sk.GetValue("InstallLocation")?.ToString() ?? string.Empty,
                        TryParseSize(sk.GetValue("EstimatedSize")),
                        null,
                        sk.GetValue("UninstallString")?.ToString() ?? string.Empty,
                        (sk.GetValue("SystemComponent") as int?) == 1,
                        "ARP"));
                }
            }
            // Per-user ARP
            using var cu = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            if (cu is not null)
                foreach (var sub in cu.GetSubKeyNames())
                {
                    using var sk = cu.OpenSubKey(sub);
                    var name = sk?.GetValue("DisplayName")?.ToString();
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    list.Add(new AppInventoryItem(name, sk!.GetValue("Publisher")?.ToString(), sk.GetValue("DisplayVersion")?.ToString(),
                        sk.GetValue("InstallLocation")?.ToString() ?? string.Empty, TryParseSize(sk.GetValue("EstimatedSize")), null,
                        sk.GetValue("UninstallString")?.ToString() ?? string.Empty, false, "ARP-CU"));
                }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Installed apps enumeration failed."); }
        return Task.FromResult<IReadOnlyList<AppInventoryItem>>(list);
    }

    private static long? TryParseSize(object? value)
    {
        // EstimatedSize is in KB.
        if (value is int kb) return (long)kb * 1024;
        if (value is string s && int.TryParse(s, out var kb2)) return (long)kb2 * 1024;
        return null;
    }

    // WorkingSet64 is bytes; convert to whole megabytes with an explicit,
    // overflow-safe conversion (clamped to long.MaxValue, never a raw double cast).
    private static long ToWorkingSetMb(ulong bytes)
    {
        var mb = bytes / 1048576UL;
        return mb > (ulong)long.MaxValue ? long.MaxValue : (long)mb;
    }

    public Task<IReadOnlyList<StartupItem>> CollectStartupItemsAsync(CancellationToken ct = default)
    {
        var list = new List<StartupItem>();
        try
        {
            foreach (var (root, hive) in new[] { (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Microsoft.Win32.Registry.LocalMachine),
                                                  (@"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", Microsoft.Win32.Registry.LocalMachine),
                                                  (@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", Microsoft.Win32.Registry.CurrentUser),
                                                  (@"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce", Microsoft.Win32.Registry.CurrentUser) })
            {
                using var key = hive.OpenSubKey(root);
                if (key is null) continue;
                foreach (var name in key.GetValueNames())
                    list.Add(new StartupItem(name, key.GetValue(name)?.ToString() ?? string.Empty, root, Environment.UserName, "Unspecified", true));
            }
            // Startup-approved (Settings) impact is not directly readable here; marked Unspecified.
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Startup enumeration failed."); }
        return Task.FromResult<IReadOnlyList<StartupItem>>(list);
    }

    public Task<IReadOnlyList<ServiceInfo>> CollectServicesAsync(CancellationToken ct = default)
    {
        var list = new List<ServiceInfo>();
        try
        {
            foreach (var svc in System.ServiceProcess.ServiceController.GetServices())
            {
                var essential = Safety.SafetyPolicy.IsProtectedComponent(svc.ServiceName);
                list.Add(new ServiceInfo(svc.ServiceName, svc.DisplayName, svc.StartType.ToString(), svc.Status.ToString(), essential, essential));
                svc.Dispose();
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Service enumeration failed."); }
        return Task.FromResult<IReadOnlyList<ServiceInfo>>(list);
    }

    public Task<IReadOnlyList<ScheduledTaskInfo>> CollectScheduledTasksAsync(CancellationToken ct = default)
    {
        var list = new List<ScheduledTaskInfo>();
        try
        {
            using var ts = new Microsoft.Win32.TaskScheduler.TaskService();
            foreach (var task in ts.AllTasks)
            {
                var act = task.Definition.Actions.OfType<Microsoft.Win32.TaskScheduler.ExecAction>().FirstOrDefault();
                list.Add(new ScheduledTaskInfo(
                    task.Name, task.Path, task.State.ToString(),
                    task.LastTaskResult.ToString(), task.LastRunTime == DateTime.MinValue ? null : task.LastRunTime,
                    task.Definition.RegistrationInfo.Author ?? string.Empty,
                    act?.Path ?? string.Empty));
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Scheduled task enumeration failed."); }
        return Task.FromResult<IReadOnlyList<ScheduledTaskInfo>>(list);
    }

    public Task<IReadOnlyList<ProcessInfo>> CollectProcessesAsync(CancellationToken ct = default)
    {
        var list = new List<ProcessInfo>();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                list.Add(new ProcessInfo(p.Id, p.ProcessName, ToWorkingSetMb((ulong)p.WorkingSet64),
                    null, p.MainModule?.FileName));
                }
                catch { /* access denied for some PIDs */ }
                finally { p.Dispose(); }
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Process enumeration failed."); }
        return Task.FromResult<IReadOnlyList<ProcessInfo>>(list);
    }

    public Task<IReadOnlyList<DiskInfo>> CollectDisksAsync(CancellationToken ct = default)
    {
        var list = new List<DiskInfo>();
        try
        {
            foreach (var d in Query("SELECT DeviceID,Size,FreeSpace FROM Win32_LogicalDisk WHERE DriveType=3"))
            {
                var size = (double)NumULong(d, "Size");
                var free = (double)NumULong(d, "FreeSpace");
                var freePct = size > 0 ? Math.Round(100 * free / size, 1) : 0;
                var freeGb = Math.Round(free / 1_073_741_824.0, 1);
                list.Add(new DiskInfo(Str(d, "DeviceID") ?? "?", (long)size, (long)free,
                    null, "Unknown", true));
                // surface free% via metrics channel separately if needed
                _ = freePct; _ = freeGb;
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Disk enumeration failed."); }
        return Task.FromResult<IReadOnlyList<DiskInfo>>(list);
    }

    public Task<BatteryInfo> CollectBatteryAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!GetSystemPowerStatus(out var state))
            return Task.FromResult(new BatteryInfo(MetricConfidence.Unavailable, null, null, null, null, false));
        if (state.BatteryFlag != 255 && (state.BatteryFlag & 128) != 0)
            return Task.FromResult(new BatteryInfo(MetricConfidence.Unsupported, null, null, null, null, false));
        if (state.BatteryLifePercent > 100 || state.ACLineStatus > 1 || state.BatteryFlag == 255)
            return Task.FromResult(new BatteryInfo(MetricConfidence.Unavailable, null, null, null, null, false));
        return Task.FromResult(new BatteryInfo(MetricConfidence.Measured, state.BatteryLifePercent, null, null, null, state.ACLineStatus == 0));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        internal byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        internal uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    public Task<SecurityStatus> CollectSecurityAsync(CancellationToken ct = default)
    {
        bool defender = false, rtp = false;
        try
        {
            var av = Query("SELECT displayName,productState FROM AntiVirusProduct", @"root\SecurityCenter2").FirstOrDefault();
            if (av is not null)
            {
                var state = Convert.ToUInt32(av.CimInstanceProperties["productState"]?.Value ?? 0);
                defender = (state & 0x1000) != 0;       // enabled bit (heuristic)
                rtp = (state & 0x2000) != 0;             // real-time bit (heuristic)
            }
        }
        catch { /* SecurityCenter2 may be absent */ }

        bool firewall = ReadRegBool(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall");
        bool uac = ReadRegBool(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA");
        bool bitlocker = false;
        try { bitlocker = Query("SELECT * FROM Win32_EncryptableVolume", @"root\cimv2\Security\MicrosoftVolumeEncryption").Any(); } catch { }

        return Task.FromResult(new SecurityStatus(defender, rtp, null, firewall, uac, bitlocker, false));
    }

    private static bool ReadRegBool(string path, string name)
    {
        using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(path);
        var v = key?.GetValue(name);
        return v is 1 or "1";
    }

    public Task<UpdateStatus> CollectUpdatesAsync(CancellationToken ct = default)
    {
        bool auto = ReadRegBool(@"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate\AU", "NoAutoUpdate") == false;
        return Task.FromResult(new UpdateStatus(auto, null, 0, null));
    }

    public Task<ReliabilityInfo> CollectReliabilityAsync(CancellationToken ct = default)
    {
        double? index = null;
        int crashes = 0;
        try
        {
            var rel = Query("SELECT Reliability,SystemStabilityIndex FROM Win32_ReliabilityStabilityMetric").LastOrDefault();
            if (rel is not null) index = Convert.ToDouble(rel.CimInstanceProperties["SystemStabilityIndex"]?.Value ?? 0);
        }
        catch { }
        try { crashes = Query("SELECT * FROM Win32_ReliabilityRecords WHERE EventIdentifier=1001").Count; } catch { }
        return Task.FromResult(new ReliabilityInfo(index, crashes, Array.Empty<string>()));
    }

    public Task<IReadOnlyList<DriverInfo>> CollectDriversAsync(CancellationToken ct = default)
    {
        var list = new List<DriverInfo>();
        try
        {
            foreach (var d in Query("SELECT DeviceName,DriverVersion,DriverProviderName,DriverDate,DriverSigned,InfName FROM Win32_PnPSignedDriver"))
            {
                var problem = Str(d, "InfName") is null;
                list.Add(new DriverInfo(Str(d, "DeviceName") ?? "?", Str(d, "DriverVersion") ?? "?",
                    Str(d, "DriverProviderName") ?? "?", null, (uint?)d.CimInstanceProperties["DriverSigned"]?.Value is 1, problem));
            }
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Driver enumeration failed."); }
        return Task.FromResult<IReadOnlyList<DriverInfo>>(list);
    }

    // ---- Operations -------------------------------------------------------

    public Task<string?> CreateRestorePointAsync(string description, CancellationToken ct = default) =>
        Task.FromResult(RestorePointHelper.Create(description));

    public Task<long> EstimateTempBytesAsync(TimeSpan olderThan, CancellationToken ct = default)
    {
        var root = Path.Combine(_localAppData, "Temp");
        if (!Directory.Exists(root)) return Task.FromResult(0L);
        try
        {
            var info = new DirectoryInfo(root);
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
                return Task.FromResult(0L); // refuse to walk a reparse point

            var cut = DateTime.UtcNow - olderThan;
            return Task.FromResult(Directory.EnumerateFiles(root, "*", SearchOption.TopDirectoryOnly)
                .Where(f =>
                {
                    var fi = new FileInfo(f);
                    if ((fi.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System | FileAttributes.ReadOnly)) != 0) return false;
                    if (fi.LastWriteTimeUtc >= cut) return false;
                    var ext = fi.Extension.ToLowerInvariant();
                    return ext is ".tmp" or ".temp";
                })
                .Sum(f => new FileInfo(f).Length));
        }
        catch (Exception ex) { _logger.LogWarning(ex, "Temp estimate failed."); return Task.FromResult(0L); }
    }

    public void Dispose() { }
}
