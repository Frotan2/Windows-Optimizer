namespace SystemGuardian.Core.Safety;

/// <summary>
/// Central, hard-coded safety policy. These lists are intentionally NOT
/// user-configurable: they encode the product's non-negotiable invariants
/// (never disable Defender, Firewall, Windows Update, UAC, BitLocker, recovery,
/// essential services). Unit tests assert these are never empty and never
/// weakened.
/// </summary>
public static class SafetyPolicy
{
    /// <summary>Operation catalog keys that are categorically forbidden.</summary>
    public static IReadOnlySet<string> ForbiddenOperationKeys { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "DisableDefender",
        "DisableRealTimeProtection",
        "DisableFirewall",
        "DisableWindowsUpdate",
        "LowerUac",
        "DisableBitLocker",
        "DisableSecureBoot",
        "DisableSystemRestore",
        "DeletePersonalFiles",
        "MassDisableServices",
        "RunArbitraryCommand",
        "EditSystemRegistryBulk",
        "FlushRam",
        "DebloatAggressive"
    };

    /// <summary>Service names that must never be stopped, disabled, or removed.</summary>
    public static IReadOnlySet<string> ProtectedServices { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "WinDefend", "MsMpSvc", "SecurityHealthService", "wscsvc", "Sense",                 // Defender / security
        "mpssvc", "MpsSvc", "BFE",                                                         // Firewall
        "wuauserv", "UsoSvc", "WaaSMedicSvc", "DoSvc",                                     // Windows Update
        "VSS", "WinRE", "WindowsRecoveryEnvironment", "SDRSVC", "WerSvc", "StateRepository", // Recovery / reliability
        "BDESVC",                                                                           // BitLocker
        "lmhosts", "Dnscache", "NlaSvc", "RpcSs", "RpcEptMapper", "DcomLaunch", "LSM",      // Core networking / RPC
        "Power", "PlugPlay", "UserManager", "SamSs", "EventLog", "Schedule", "Theme",       // Core subsystems
        "CryptSvc", "Winmgmt", "TrustedInstaller", "MMCSS"                                 // Trusted installer / WMI
    };

    /// <summary>Process image names that must never be terminated or altered.</summary>
    public static IReadOnlySet<string> ProtectedProcesses { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "MsMpEng.exe", "MpCmdRun.exe", "SecurityHealthSystray.exe", "smss.exe", "csrss.exe",
        "wininit.exe", "services.exe", "lsass.exe", "system", "System", "Registry", "dwm.exe",
        "explorer.exe", "audiodg.exe", "fontdrvhost.exe", "WmiPrvSE.exe"
    };

    /// <summary>Registry paths that are off-limits to bulk or security edits.</summary>
    public static IReadOnlySet<string> ProtectedRegistryPaths { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System",      // UAC
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Policies\Microsoft\Windows Defender",                   // Defender policy
        @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy", // Firewall
        @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate"          // WU policy
    };

    /// <summary>Well-known personal / protected directories that cleanup must never touch.</summary>
    public static IReadOnlySet<string> ProtectedDirectoryNames { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "Documents", "My Documents", "Pictures", "Music", "Videos", "Downloads", "Desktop",
        "Contacts", "Favorites", "Links", "Saved Games", "3D Objects", "AppData",
        ".git", ".ssh", ".gnupg", "Passwords", "Wallets", "BrowserProfiles"
    };

    /// <summary>True if the name matches a protected service or process, or a built-in Windows task path.</summary>
    public static bool IsProtectedComponent(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        var n = name.Trim();
        // Built-in scheduled tasks live under \Microsoft\ and are never touched.
        if (n.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) return true;
        return ProtectedServices.Contains(n)
            || ProtectedProcesses.Contains(n)
            || ProtectedProcesses.Contains(n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n : n + ".exe");
    }

    /// <summary>True if a registry path falls under a protected root.</summary>
    public static bool IsProtectedRegistryPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        return ProtectedRegistryPaths.Any(p => path.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>True if the path references a protected personal/important folder in any segment.</summary>
    public static bool IsProtectedDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        foreach (var segment in path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (ProtectedDirectoryNames.Contains(segment.Trim())) return true;
        }
        return false;
    }
}
