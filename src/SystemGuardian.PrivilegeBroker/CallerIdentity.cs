using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace SystemGuardian.PrivilegeBroker;

/// <summary>Outcome of inspecting the process that connected to the broker pipe.</summary>
public sealed record CallerIdentity(bool Allowed, string? Detail);

/// <summary>
/// Verifies *who* is talking to the elevated broker. The HMAC key proves message
/// integrity, never caller identity — identity comes from the connecting process
/// itself (threat model: docs/THREAT_MODEL.md).
/// </summary>
public interface ICallerIdentityValidator
{
    /// <summary>Accept or reject the client process; <c>Detail</c> is logged, never echoed verbatim to the client.</summary>
    CallerIdentity Validate(int clientProcessId);
}

/// <summary>
/// Threat-model-driven identity checks for a personal-use Windows broker.
/// A client is accepted only when it is (1) a live process, (2) not the broker
/// itself, (3) in the broker's own logon session, (4) running as the same user as
/// the broker, and (5) an executable located under an approved installation root
/// (by default: the directory the broker itself was launched from — its sibling
/// product binaries). All checks fail closed.
/// Known limitation (documented in docs/THREAT_MODEL.md): same-user malware that
/// can write into the installation directory can impersonate the product UI; the
/// broker's allow-list, parameter validation, risk-floor and SafetyEngine
/// re-check remain the hard boundary for what elevated code will do.
/// </summary>
public sealed class WindowsCallerIdentityValidator : ICallerIdentityValidator
{
    private const int ProcessQueryLimitedInformation = 0x1000;
    private const int TokenQuery = 0x0008;
    private const int TokenUser = 1;

    private readonly string _approvedRoot;
    private readonly int _expectedSessionId;
    private readonly SecurityIdentifier _expectedUser;

    public WindowsCallerIdentityValidator(string? approvedRoot = null, int? expectedSessionId = null, SecurityIdentifier? expectedUser = null)
    {
        var brokerPath = Environment.ProcessPath
            ?? throw new InvalidOperationException("Broker process image path is unavailable.");
        var root = approvedRoot ?? Path.GetDirectoryName(brokerPath)
            ?? throw new InvalidOperationException("Broker installation directory is unavailable.");
        _approvedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        _expectedSessionId = expectedSessionId ?? Process.GetCurrentProcess().SessionId;
        _expectedUser = expectedUser ?? WindowsIdentity.GetCurrent().User
            ?? throw new InvalidOperationException("Broker user identity is unavailable.");
    }

    public CallerIdentity Validate(int clientProcessId)
    {
        if (clientProcessId <= 0) return new CallerIdentity(false, "Invalid client process id.");
        if (clientProcessId == Environment.ProcessId) return new CallerIdentity(false, "Client is the broker itself.");

        try
        {
            using var client = Process.GetProcessById(clientProcessId);

            if (client.SessionId != _expectedSessionId)
                return new CallerIdentity(false, $"Client session {client.SessionId} differs from broker session {_expectedSessionId}.");

            if (!TryGetImagePath(clientProcessId, out var imagePath, out var pathError))
                return new CallerIdentity(false, "Client image path unavailable: " + pathError);
            if (!IsUnderApprovedRoot(imagePath))
                return new CallerIdentity(false, $"Client image '{imagePath}' is outside the installation directory '{_approvedRoot}'.");

            if (!TryGetUserSid(clientProcessId, out var sid, out var error))
                return new CallerIdentity(false, "Client user identity unavailable: " + error);
            if (!sid.Equals(_expectedUser))
                return new CallerIdentity(false, $"Client user {sid} differs from broker user {_expectedUser}.");

            return new CallerIdentity(true, null);
        }
        catch (Exception ex)
        {
            return new CallerIdentity(false, "Client inspection failed: " + ex.Message);
        }
    }

    private bool IsUnderApprovedRoot(string imagePath)
    {
        var full = Path.GetFullPath(imagePath);
        return full.StartsWith(_approvedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || string.Equals(full, _approvedRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetImagePath(int processId, out string path, out string error)
    {
        path = string.Empty;
        error = string.Empty;
        // QueryFullProcessImageName works with PROCESS_QUERY_LIMITED_INFORMATION,
        // so the (elevated) broker can read same-session client paths.
        var handle = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, false, processId);
        if (handle == IntPtr.Zero) { error = $"OpenProcess failed (Win32 {Marshal.GetLastWin32Error()})."; return false; }
        try
        {
            var buffer = new System.Text.StringBuilder(1024);
            var size = buffer.Capacity;
            if (!NativeMethods.QueryFullProcessImageName(handle, 0, buffer, ref size))
            {
                error = $"QueryFullProcessImageName failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }
            path = buffer.ToString(0, size);
            return path.Length > 0;
        }
        finally { NativeMethods.CloseHandle(handle); }
    }

    private static bool TryGetUserSid(int processId, out SecurityIdentifier sid, out string error)
    {
        sid = null!;
        error = string.Empty;
        var process = IntPtr.Zero;
        var token = IntPtr.Zero;
        try
        {
            process = NativeMethods.OpenProcess(ProcessQueryLimitedInformation, false, processId);
            if (process == IntPtr.Zero) { error = $"OpenProcess failed (Win32 {Marshal.GetLastWin32Error()})."; return false; }

            if (!NativeMethods.OpenProcessToken(process, TokenQuery, out token))
            {
                error = $"OpenProcessToken failed (Win32 {Marshal.GetLastWin32Error()}).";
                return false;
            }

            NativeMethods.GetTokenInformation(token, TokenUser, IntPtr.Zero, 0, out var length);
            var buffer = Marshal.AllocHGlobal(length);
            try
            {
                if (!NativeMethods.GetTokenInformation(token, TokenUser, buffer, length, out _))
                {
                    error = $"GetTokenInformation failed (Win32 {Marshal.GetLastWin32Error()}).";
                    return false;
                }
                // TOKEN_USER { SID_AND_ATTRIBUTES User; } — Sid is the first pointer.
                var sidPointer = Marshal.ReadIntPtr(buffer);
                if (sidPointer == IntPtr.Zero) { error = "Token user SID is null."; return false; }
                sid = new SecurityIdentifier(sidPointer);
                return true;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        finally
        {
            if (token != IntPtr.Zero) NativeMethods.CloseHandle(token);
            if (process != IntPtr.Zero) NativeMethods.CloseHandle(process);
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr OpenProcess(int dwDesiredAccess, bool bInheritHandle, int dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern bool CloseHandle(IntPtr hObject);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern bool OpenProcessToken(IntPtr hProcess, int dwDesiredAccess, out IntPtr hToken);

        [DllImport("advapi32.dll", SetLastError = true)]
        internal static extern bool GetTokenInformation(IntPtr hToken, int tokenInformationClass, IntPtr tokenInformation, int tokenInformationLength, out int returnLength);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        internal static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, System.Text.StringBuilder lpExeName, ref int lpdwSize);
    }
}
