namespace NestKidCommon;

/// <summary>
/// Locks the real interactive console session from the Session-0 LocalSystem service by starting
/// LockWorkStation as the signed-in user (see UserSession.Launch).
///
/// Limitation, not a bug: LockWorkStation only returns to the Windows lock screen; the user can
/// sign straight back in. That's why the login gate (NestKidGate, driven by LoginGate in the
/// service) is what actually keeps the laptop closed — this lock is just the extra "screen off"
/// step for "Заблокировать сейчас" and the daily limit.
/// </summary>
public static class WorkstationLocker
{
    public static bool TryLock()
    {
        var sessionId = UserSession.ActiveUserSessionId();
        if (sessionId == null) return false;
        var command = Environment.ExpandEnvironmentVariables(@"%SystemRoot%\System32\rundll32.exe user32.dll,LockWorkStation");
        return UserSession.Launch(sessionId.Value, command) != null;
    }
}
