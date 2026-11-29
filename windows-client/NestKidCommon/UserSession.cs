using System.Runtime.InteropServices;
using System.Security.Principal;

namespace NestKidCommon;

/// <summary>
/// The interactive (console) Windows session, seen from the LocalSystem service in session 0:
/// who is signed in, starting a process on their desktop (the gate screen, the lock command), and
/// signing them out. Needs SeTcbPrivilege, which LocalSystem has.
/// </summary>
public static class UserSession
{
    /// <summary>Console session with a signed-in user, or null (nobody signed in / at the sign-in screen).</summary>
    public static uint? ActiveUserSessionId()
    {
        var sessionId = WTSGetActiveConsoleSessionId();
        if (sessionId == 0xFFFFFFFF) return null;
        if (!WTSQueryUserToken(sessionId, out var token)) return null;
        CloseHandle(token);
        return sessionId;
    }

    /// <summary>SID of the user signed into [sessionId] (for their HKEY_USERS policy key).</summary>
    public static string? UserSid(uint sessionId)
    {
        if (!WTSQueryUserToken(sessionId, out var token)) return null;
        try
        {
            using var identity = new WindowsIdentity(token);
            return identity.User?.Value;
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// <summary>Starts [commandLine] as the signed-in user on their desktop; returns its process id.</summary>
    public static int? Launch(uint sessionId, string commandLine)
    {
        try
        {
            TryEnableSeTcbPrivilege();
            if (!WTSQueryUserToken(sessionId, out var userToken)) return null;
            try
            {
                if (!DuplicateTokenEx(userToken, 0x02000000 /* MAXIMUM_ALLOWED */, IntPtr.Zero,
                        SECURITY_IMPERSONATION_LEVEL.SecurityIdentification, TOKEN_TYPE.TokenPrimary, out var primaryToken))
                {
                    return null;
                }
                try
                {
                    var envCreated = CreateEnvironmentBlock(out var envBlock, primaryToken, false);
                    try
                    {
                        var startupInfo = new STARTUPINFO
                        {
                            cb = Marshal.SizeOf<STARTUPINFO>(),
                            lpDesktop = "winsta0\\default"
                        };
                        const int CREATE_UNICODE_ENVIRONMENT = 0x00000400;
                        const int CREATE_NO_WINDOW = 0x08000000;
                        var ok = CreateProcessAsUser(
                            primaryToken, null, commandLine, IntPtr.Zero, IntPtr.Zero, false,
                            CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW,
                            envCreated ? envBlock : IntPtr.Zero, null, ref startupInfo, out var processInfo);
                        if (!ok) return null;
                        CloseHandle(processInfo.hProcess);
                        CloseHandle(processInfo.hThread);
                        return processInfo.dwProcessId;
                    }
                    finally
                    {
                        if (envCreated) DestroyEnvironmentBlock(envBlock);
                    }
                }
                finally
                {
                    CloseHandle(primaryToken);
                }
            }
            finally
            {
                CloseHandle(userToken);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Signs the user out of [sessionId] (unsaved work in their apps is lost).</summary>
    public static bool Logoff(uint sessionId) => WTSLogoffSession(IntPtr.Zero, sessionId, false);

    private static void TryEnableSeTcbPrivilege()
    {
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var hToken)) return;
            try
            {
                if (!LookupPrivilegeValue(null, "SeTcbPrivilege", out var luid)) return;
                var tp = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
                AdjustTokenPrivileges(hToken, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
            }
            finally
            {
                CloseHandle(hToken);
            }
        }
        catch
        {
            // Best-effort — LocalSystem already holds this privilege.
        }
    }

    private enum SECURITY_IMPERSONATION_LEVEL { SecurityAnonymous, SecurityIdentification, SecurityImpersonation, SecurityDelegation }
    private enum TOKEN_TYPE { TokenPrimary = 1, TokenImpersonation }

    private const uint TOKEN_ADJUST_PRIVILEGES = 0x0020;
    private const uint TOKEN_QUERY = 0x0008;
    private const uint SE_PRIVILEGE_ENABLED = 0x00000002;

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID { public uint LowPart; public int HighPart; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public LUID Luid; public uint Attributes; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved;
        public string? lpDesktop;
        public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }

    [DllImport("kernel32.dll")]
    private static extern uint WTSGetActiveConsoleSessionId();

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSLogoffSession(IntPtr hServer, uint sessionId, bool bWait);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateTokenEx(IntPtr hExistingToken, uint dwDesiredAccess, IntPtr lpTokenAttributes,
        SECURITY_IMPERSONATION_LEVEL impersonationLevel, TOKEN_TYPE tokenType, out IntPtr phNewToken);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool CreateEnvironmentBlock(out IntPtr lpEnvironment, IntPtr hToken, bool bInherit);

    [DllImport("userenv.dll", SetLastError = true)]
    private static extern bool DestroyEnvironmentBlock(IntPtr lpEnvironment);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUser(IntPtr hToken, string? lpApplicationName, string lpCommandLine,
        IntPtr lpProcessAttributes, IntPtr lpThreadAttributes, bool bInheritHandles, int dwCreationFlags,
        IntPtr lpEnvironment, string? lpCurrentDirectory, ref STARTUPINFO lpStartupInfo, out PROCESS_INFORMATION lpProcessInformation);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool LookupPrivilegeValue(string? lpSystemName, string lpName, out LUID lpLuid);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr tokenHandle, bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState, int bufferLength, IntPtr previousState, IntPtr returnLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);
}
