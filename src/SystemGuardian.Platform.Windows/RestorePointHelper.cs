using System.Runtime.InteropServices;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Thin P/Invoke wrapper over <c>srclient.dll</c> to create a System Restore
/// point. Best-effort and fully defensive: returns null when restore points are
/// unavailable (e.g. Server Core, disabled, or non-admin).
/// </summary>
internal static class RestorePointHelper
{
    private const int BeginSystemChange = 100;
    private const int ModifySettings = 12;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct RestorePointInfo
    {
        public int EventType;
        public int RestorePointType;
        public long SequenceNumber;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string Description;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StateMgrStatus
    {
        public int Status;
        public long SequenceNumber;
    }

    [DllImport("srclient.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SRSetRestorePointW(ref RestorePointInfo restorePoint, out StateMgrStatus status);

    public static string? Create(string description)
    {
        try
        {
            var info = new RestorePointInfo
            {
                EventType = BeginSystemChange,
                RestorePointType = ModifySettings,
                Description = description.Length > 255 ? description[..255] : description
            };
            return SRSetRestorePointW(ref info, out var status) && status.Status == 0
                ? status.SequenceNumber.ToString()
                : null;
        }
        catch
        {
            return null;
        }
    }
}
