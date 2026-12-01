using Microsoft.Win32;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Read-only "last used" evidence from the per-user Windows UserAssist store.
/// Only exact FILETIME values inside a plausible range are accepted; anything
/// else is reported as unknown — never estimated. This is raw evidence for the
/// user to judge; it is never used to declare an application unnecessary.
/// </summary>
public static class UserAssist
{
    private const string RootPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";

    /// <summary>ROT13-decoded value names (exe paths) mapped to their latest run time.</summary>
    public static IReadOnlyDictionary<string, DateTimeOffset> ReadLastUsed()
    {
        var result = new Dictionary<string, DateTimeOffset>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var root = Registry.CurrentUser.OpenSubKey(RootPath);
            if (root is null) return result;
            foreach (var sub in root.GetSubKeyNames())
            {
                using var count = root.OpenSubKey(sub);
                if (count is null) continue;
                foreach (var name in count.GetValueNames())
                {
                    try
                    {
                        if (count.GetValue(name) is not byte[] data) continue;
                        var when = ParseLastRun(data);
                        if (when is null) continue;
                        var path = Rot13(name).Trim();
                        // Only executable-path entries are usable evidence.
                        if (path.Length < 5 || !(path.Contains(':') || path.Contains('\\'))) continue;
                        if (!result.TryGetValue(path, out var prior) || when > prior)
                            result[path] = when.Value;
                    }
                    catch { /* per-entry isolation */ }
                }
            }
        }
        catch { /* store unavailable — honest empty */ }
        return result;
    }

    /// <summary>
    /// UserAssist value layout: 16 bytes, FILETIME of the last run at offset 4.
    /// Out-of-range or truncated data returns null (unknown).
    /// </summary>
    internal static DateTimeOffset? ParseLastRun(byte[] data)
    {
        if (data is null || data.Length < 12) return null;
        long ft;
        try { ft = BitConverter.ToInt64(data, 4); }
        catch { return null; }
        if (ft <= 0) return null;
        DateTimeOffset when;
        try { when = DateTimeOffset.FromFileTime(ft); }
        catch { return null; } // not a valid FILETIME
        var now = DateTimeOffset.UtcNow;
        if (when < now.AddYears(-25) || when > now.AddDays(1)) return null; // range guard
        return when;
    }

    /// <summary>ROT13 transform used by UserAssist value names.</summary>
    internal static string Rot13(string value)
    {
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (c is >= 'a' and <= 'z')
                chars[i] = (char)('a' + (c - 'a' + 13) % 26);
            else if (c is >= 'A' and <= 'Z')
                chars[i] = (char)('A' + (c - 'A' + 13) % 26);
        }
        return new string(chars);
    }
}
