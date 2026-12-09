using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32;
using NestKidCommon;

namespace NestKidService;

/// <summary>
/// The enforcement loop, ticking every second: date rollover and daily-limit accrual (the original
/// feature), plus the login gate — while the gate is on and no grant is running, the signed-in
/// user's desktop stays covered by NestKidGate until a parent grants time from the phone or the
/// child types an offline code. Firestore is synced every minute, every few seconds while the gate
/// is up (so a parent's "Разрешить" lands quickly).
///
/// Everything fails closed: no network, no config read, a crash and restart — the gate stays up;
/// only a grant (from Firestore, which only a parent can write, or a valid offline code) opens it.
/// </summary>
public class Worker : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
    /// <summary>How often the parent's settings are read — always, so a new grant or "Закрыть
    /// сейчас" lands within seconds even while the laptop is open.</summary>
    private static readonly TimeSpan SyncInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GateSyncInterval = TimeSpan.FromSeconds(5);
    /// <summary>Usage is written back only when the gate/grant state changed, or this often —
    /// keeps writes well inside Firestore's free daily quota.</summary>
    private static readonly TimeSpan ReportInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan LockRetryInterval = TimeSpan.FromSeconds(3);

    /// <summary>The gate being closed this many times within [TamperWindow] signs the user out.</summary>
    private const int TamperLimit = 3;
    private static readonly TimeSpan TamperWindow = TimeSpan.FromSeconds(60);
    /// <summary>A parent grant older than this when first seen is ignored (stale, e.g. after a reinstall).</summary>
    private static readonly TimeSpan GrantMaxAge = TimeSpan.FromMinutes(30);
    /// <summary>Banners before the grant ends: at 5 minutes and at 1 minute left.</summary>
    private static readonly int[] WarnAtSeconds = { 5 * 60, 60 };
    private const double MaxTickSeconds = 5;
    /// <summary>A pending request is re-sent automatically only after this long without an answer.</summary>
    private static readonly TimeSpan RequestResendAfter = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan DeniedHold = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AutoRequestRetry = TimeSpan.FromSeconds(30);
    private const int MaxWrongCodes = 5;
    private static readonly TimeSpan WrongCodeLockout = TimeSpan.FromMinutes(2);

    private readonly ILogger<Worker> _logger;
    private readonly FirebaseAuthClient _authClient;
    private readonly FirestoreRestClient _firestore;
    private readonly SessionLockWatcher _sessionWatcher;
    private readonly object _lock = new();

    private DeviceConfig? _config;
    private DeviceState _state = new();
    private byte[] _secret = Array.Empty<byte>();
    private bool _secretUploaded;
    private string _idToken = "";
    private DateTime _idTokenExpiresAt = DateTime.MinValue;

    private double _secondsAccumulator;
    private DateTime _lastSyncAt = DateTime.MinValue;
    private DateTime _lastReportAt = DateTime.MinValue;
    private string? _lastReportedState;
    private DateTime _lastLockAttemptAt = DateTime.MinValue;

    // Gate runtime (not persisted).
    private int? _gatePid;
    private uint? _gateSessionId;
    private string? _taskMgrDisabledForSid;
    private readonly Queue<DateTime> _gateKills = new();
    private bool _gateEngaged;
    private string? _warnedKey;
    private DateTime _lastAutoRequestAt = DateTime.MinValue;
    private DateTime _deniedAt = DateTime.MinValue;
    private string? _pendingRequestId;
    private DateTime _pendingRequestAt = DateTime.MinValue;
    private string _requestState = "none";
    private int _wrongCodes;
    private DateTime _codesLockedUntil = DateTime.MinValue;

    public Worker(
        ILogger<Worker> logger,
        FirebaseAuthClient authClient,
        FirestoreRestClient firestore,
        SessionLockWatcher sessionWatcher)
    {
        _logger = logger;
        _authClient = authClient;
        _firestore = firestore;
        _sessionWatcher = sessionWatcher;
    }

    private string DevicePath => $"families/{_config!.FamilyId}/devices/{_config.DeviceId}";

    private static string GateExePath => Path.Combine(AppContext.BaseDirectory, "NestKidGate.exe");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _config = DeviceConfig.Load();
        if (_config == null)
        {
            _logger.LogError("No config found under {Dir} — run NestKidSetup first.", DeviceConfig.ConfigDir);
            return;
        }

        _sessionWatcher.Start();

        // Seed from the cache immediately so the gate and the daily limit work before the first
        // Firestore round-trip (no network yet at boot) — see DeviceState's kdoc.
        _state = DeviceState.Load() ?? new DeviceState();
        RolloverIfNeeded();

        var secret = OfflineSecret.Load();
        if (secret == null)
        {
            secret = OfflineCode.NewSecret();
            OfflineSecret.Save(secret);
        }
        _secret = secret;

        await RefreshAuthAsync();
        await SyncAsync();

        _ = Task.Run(() => PipeLoop(stoppingToken), stoppingToken);

        var clock = Stopwatch.StartNew();
        while (!stoppingToken.IsCancellationRequested)
        {
            var overBudget = false;
            try
            {
                // Real elapsed time (monotonic), not tick counts or the wall clock — a slow tick
                // or a changed system time doesn't stretch or shrink anyone's minutes.
                var elapsed = clock.Elapsed.TotalSeconds;
                clock.Restart();
                // A long gap between ticks is sleep/hibernation (the lid was closed) — that time is
                // nobody's screen time. Matters now that waking up no longer asks for a PIN.
                if (elapsed > MaxTickSeconds) elapsed = TickInterval.TotalSeconds;

                var sessionId = UserSession.ActiveUserSessionId();
                var unlocked = sessionId != null && _sessionWatcher.IsUnlocked;
                bool engaged;
                lock (_lock)
                {
                    RolloverIfNeeded();
                    if (unlocked)
                    {
                        _secondsAccumulator += elapsed;
                        while (_secondsAccumulator >= 60)
                        {
                            _secondsAccumulator -= 60;
                            _state.TodayMinutesUsed++;
                        }
                        if (GrantActive()) _state.ActiveGrantUsedSeconds += (int)Math.Round(elapsed);
                    }
                    engaged = _state.LoginGate && !GrantActive() && unlocked;
                    _gateEngaged = engaged;
                    if (!engaged && GrantActive()) _requestState = "none";
                    // "Нет" from mom holds while the gate stays up; opening the laptop again after a
                    // while asks anew by itself.
                    if (!engaged && _requestState == "denied" && DateTime.UtcNow - _deniedAt > DeniedHold) _requestState = "none";
                }

                // The gate being up asks mom right away — no button for the child to find first.
                // Retried every half minute if it couldn't be sent (no network yet after boot).
                if (engaged && _requestState == "none" && DateTime.UtcNow - _lastAutoRequestAt > AutoRequestRetry)
                {
                    _lastAutoRequestAt = DateTime.UtcNow;
                    _ = StartRequestAsync(automatic: true);
                }

                EnforceGate(engaged, sessionId);
                MaybeWarn(sessionId, unlocked);

                overBudget = _state.DailyLimitMinutes is int limit && _state.TodayMinutesUsed >= limit;
                if (overBudget && unlocked && !engaged && DateTime.UtcNow - _lastLockAttemptAt > LockRetryInterval)
                {
                    _lastLockAttemptAt = DateTime.UtcNow;
                    WorkstationLocker.TryLock();
                }

                var syncEvery = engaged || _requestState == "pending" ? GateSyncInterval : SyncInterval;
                if (DateTime.UtcNow - _lastSyncAt >= syncEvery)
                {
                    await SyncAsync();
                }

                lock (_lock) _state.Save();
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Tick failed");
            }

            await Task.Delay(TickInterval, stoppingToken);
        }
    }

    private bool GrantActive() =>
        _state.ActiveGrantId != null && _state.ActiveGrantUsedSeconds < _state.ActiveGrantMinutes * 60;

    private int? GrantSecondsLeft() =>
        GrantActive() ? _state.ActiveGrantMinutes * 60 - _state.ActiveGrantUsedSeconds : null;

    // ---- Gate screen -------------------------------------------------------------------------

    private void EnforceGate(bool engaged, uint? sessionId)
    {
        if (!engaged || sessionId == null)
        {
            if (_gatePid != null)
            {
                TryKill(_gatePid.Value);
                _gatePid = null;
            }
            RestoreTaskManager();
            return;
        }

        DisableTaskManager(sessionId.Value);

        if (_gatePid != null && _gateSessionId == sessionId && IsRunning(_gatePid.Value)) return;

        if (_gatePid != null && _gateSessionId == sessionId)
        {
            // The gate died while it should be up — closed or killed by the user.
            var now = DateTime.UtcNow;
            _gateKills.Enqueue(now);
            while (_gateKills.Count > 0 && now - _gateKills.Peek() > TamperWindow) _gateKills.Dequeue();
            if (_gateKills.Count >= TamperLimit)
            {
                _gateKills.Clear();
                _gatePid = null;
                _logger.LogWarning("Gate closed {Count} times — signing the user out.", TamperLimit);
                UserSession.Logoff(sessionId.Value);
                _ = LogEventAsync("LAPTOP_GATE_TAMPERED", "На ноутбуке пытались закрыть экран ожидания — выполнен выход из Windows");
                return;
            }
        }

        _gateSessionId = sessionId;
        _gatePid = UserSession.Launch(sessionId.Value, $"\"{GateExePath}\" --gate");
        if (_gatePid == null) _logger.LogWarning("Could not start the gate screen — retrying next tick.");
    }

    /// <summary>A small banner at 5 minutes and again at 1 minute before the grant runs out (only
    /// the latest stage that applies — a 3-minute grant gets just the 1-minute one).</summary>
    private void MaybeWarn(uint? sessionId, bool unlocked)
    {
        if (sessionId == null || !unlocked) return;
        var left = GrantSecondsLeft();
        if (left == null) return;
        var stage = WarnAtSeconds.LastOrDefault(s => left.Value <= s);
        if (stage == 0) return;
        // A grant shorter than the first stage starts below it — skip straight to the stage it's in,
        // but don't nag at the very start of a short grant.
        if (_state.ActiveGrantUsedSeconds < 30) { _warnedKey = $"{_state.ActiveGrantId}|{stage}"; return; }
        var key = $"{_state.ActiveGrantId}|{stage}";
        if (_warnedKey == key) return;
        _warnedKey = key;
        UserSession.Launch(sessionId.Value, $"\"{GateExePath}\" --warn-sec {left.Value}");
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;
        }
    }

    private static void TryKill(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            p.Kill();
        }
        catch
        {
            // Already gone.
        }
    }

    /// <summary>While the gate is up, Task Manager is off for that user — one less way to close it.
    /// Ctrl+Alt+Del still offers sign-out/switch user, which is fine.</summary>
    private void DisableTaskManager(uint sessionId)
    {
        var sid = UserSession.UserSid(sessionId);
        if (sid == null || sid == _taskMgrDisabledForSid) return;
        try
        {
            using var key = Registry.Users.CreateSubKey($@"{sid}\Software\Microsoft\Windows\CurrentVersion\Policies\System");
            key.SetValue("DisableTaskMgr", 1, RegistryValueKind.DWord);
            _taskMgrDisabledForSid = sid;
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not disable Task Manager");
        }
    }

    private void RestoreTaskManager()
    {
        if (_taskMgrDisabledForSid == null) return;
        try
        {
            using var key = Registry.Users.OpenSubKey($@"{_taskMgrDisabledForSid}\Software\Microsoft\Windows\CurrentVersion\Policies\System", writable: true);
            key?.DeleteValue("DisableTaskMgr", throwOnMissingValue: false);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not restore Task Manager");
        }
        _taskMgrDisabledForSid = null;
    }

    // ---- Pipe: the gate screen's requests -----------------------------------------------------

    private async Task PipeLoop(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // The gate runs as the signed-in (non-admin) user: let authenticated users connect,
                // but only to ask — everything it can send is handled below.
                var security = new PipeSecurity();
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    PipeAccessRights.ReadWrite, AccessControlType.Allow));
                security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    PipeAccessRights.FullControl, AccessControlType.Allow));

                using var pipe = NamedPipeServerStreamAcl.Create(GateProtocol.PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
                await pipe.WaitForConnectionAsync(stoppingToken);

                using var reader = new StreamReader(pipe);
                using var writer = new StreamWriter(pipe) { AutoFlush = true };
                var line = (await reader.ReadLineAsync())?.Trim() ?? "";
                var reply = await HandleGateCommand(line);
                await writer.WriteLineAsync(reply.ToJson());
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                _logger.LogWarning(e, "Gate pipe error");
                await Task.Delay(500, stoppingToken);
            }
        }
    }

    private async Task<GateStatus> HandleGateCommand(string line)
    {
        if (line == GateProtocol.Request)
        {
            await StartRequestAsync();
        }
        else if (line.StartsWith(GateProtocol.CodePrefix))
        {
            return TryOfflineCode(line[GateProtocol.CodePrefix.Length..].Trim());
        }
        else if (line == GateProtocol.Logoff)
        {
            var sessionId = UserSession.ActiveUserSessionId();
            if (sessionId != null) UserSession.Logoff(sessionId.Value);
        }
        return CurrentStatus();
    }

    private GateStatus CurrentStatus()
    {
        lock (_lock)
        {
            var left = GrantSecondsLeft();
            return new GateStatus
            {
                Open = !_gateEngaged,
                Request = _requestState,
                MinutesLeft = left == null ? null : (left.Value + 59) / 60,
                Message = _requestState switch
                {
                    "pending" => "Запрос отправлен. Ждём ответа мамы…",
                    "denied" => "Мама не разрешила вход сейчас.",
                    _ => null
                }
            };
        }
    }

    private GateStatus TryOfflineCode(string code)
    {
        int grantedMinutes;
        lock (_lock)
        {
            if (DateTime.UtcNow < _codesLockedUntil)
            {
                var status = CurrentStatus();
                status.Message = "Слишком много неверных кодов. Подожди пару минут.";
                return status;
            }
            var match = OfflineCode.Verify(_secret, code, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var key = match == null ? null : $"{match.Value.Counter}:{match.Value.Minutes}";
            if (match == null || _state.UsedOfflineCodes.Contains(key!))
            {
                _wrongCodes++;
                if (_wrongCodes >= MaxWrongCodes)
                {
                    _wrongCodes = 0;
                    _codesLockedUntil = DateTime.UtcNow + WrongCodeLockout;
                }
                var status = CurrentStatus();
                status.Message = "Неверный код.";
                return status;
            }

            _wrongCodes = 0;
            _state.UsedOfflineCodes.Add(key!);
            if (_state.UsedOfflineCodes.Count > 50) _state.UsedOfflineCodes.RemoveRange(0, _state.UsedOfflineCodes.Count - 50);
            grantedMinutes = match.Value.Minutes;
            StartGrant($"code:{key}", grantedMinutes);
            _gateEngaged = false;
            _state.Save();
        }
        _ = LogEventAsync("LAPTOP_LOGIN_REQUEST", $"Ноутбук открыт кодом без интернета на {grantedMinutes} мин");
        return CurrentStatus();
    }

    private void StartGrant(string grantId, int minutes)
    {
        _state.ActiveGrantId = grantId;
        _state.ActiveGrantMinutes = minutes;
        _state.ActiveGrantUsedSeconds = 0;
        _requestState = "none";
        _pendingRequestId = null;
    }

    /// <param name="automatic">Sent by the gate going up rather than by the child's tap: never
    /// overrides mom's recent "Нет", and doesn't re-send a request she simply hasn't answered yet.</param>
    private async Task StartRequestAsync(bool automatic = false)
    {
        lock (_lock)
        {
            if (automatic && _requestState == "denied") return;
            // One request at a time; tapping again re-sends after a couple of minutes.
            var resendAfter = automatic ? RequestResendAfter : TimeSpan.FromMinutes(2);
            if (_requestState == "pending" && DateTime.UtcNow - _pendingRequestAt < resendAfter) return;
            _pendingRequestId = Guid.NewGuid().ToString();
            _pendingRequestAt = DateTime.UtcNow;
            _requestState = "pending";
        }
        try
        {
            if (DateTime.UtcNow >= _idTokenExpiresAt) await RefreshAuthAsync();
            await _firestore.PatchDocumentAsync(_idToken, DevicePath, new Dictionary<string, object?>
            {
                ["loginRequest"] = new Dictionary<string, object?>
                {
                    ["requestId"] = _pendingRequestId,
                    ["status"] = "PENDING",
                    ["requestedAt"] = DateTime.UtcNow
                }
            });
            await LogEventAsync("LAPTOP_LOGIN_REQUEST", "Сын просит открыть ноутбук");
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not send the login request");
            lock (_lock) _requestState = "none";
        }
    }

    private async Task LogEventAsync(string type, string message)
    {
        try
        {
            if (_config == null) return;
            await _firestore.CreateDocumentAsync(_idToken, $"families/{_config.FamilyId}/events", Guid.NewGuid().ToString("N"),
                new Dictionary<string, object?>
                {
                    ["type"] = type,
                    ["message"] = message,
                    ["createdAt"] = DateTime.UtcNow,
                    ["read"] = false
                });
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not log event {Type}", type);
        }
    }

    // ---- Firestore sync -----------------------------------------------------------------------

    private void RolloverIfNeeded()
    {
        var today = DateTime.Now.ToString("yyyy-MM-dd");
        if (_state.TodayDateKey != today)
        {
            _state.TodayDateKey = today;
            _state.TodayMinutesUsed = 0;
            _secondsAccumulator = 0;
        }
    }

    private async Task RefreshAuthAsync()
    {
        if (_config == null) return;
        try
        {
            var result = await _authClient.RefreshTokenAsync(_config.RefreshToken);
            _idToken = result.IdToken;
            // Firebase ID tokens last 1h; refresh well before that.
            _idTokenExpiresAt = DateTime.UtcNow.AddMinutes(50);
            if (result.RefreshToken != _config.RefreshToken)
            {
                _config.RefreshToken = result.RefreshToken;
                _config.Save();
            }
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Token refresh failed — will retry next sync");
        }
    }

    /// <summary>Reads the parent's settings and grant, answers commands, reports usage.</summary>
    private async Task SyncAsync()
    {
        if (_config == null) return;
        _lastSyncAt = DateTime.UtcNow;

        if (DateTime.UtcNow >= _idTokenExpiresAt) await RefreshAuthAsync();
        if (string.IsNullOrEmpty(_idToken)) return;

        try
        {
            if (!_secretUploaded) await UploadSecretAsync();

            var doc = await _firestore.GetDocumentAsync(_idToken, DevicePath);
            if (doc == null)
            {
                // Unpaired by the parent: stop enforcing rather than locking forever on stale data.
                _logger.LogWarning("Device doc not found (unpaired?) — pausing enforcement.");
                lock (_lock)
                {
                    _state.DailyLimitMinutes = null;
                    _state.LoginGate = false;
                }
                return;
            }

            lock (_lock)
            {
                _state.DailyLimitMinutes = doc.TryGetValue("dailyLimitMinutes", out var limitVal) && limitVal is long l ? (int)l : null;
                _state.LoginGate = !doc.TryGetValue("loginGate", out var gateVal) || gateVal is not false;
                ApplyGrant(doc);
                ApplyRequestAnswer(doc);
            }

            if (doc.TryGetValue("pendingCommand", out var cmdVal) && cmdVal is Dictionary<string, object?> cmd)
            {
                var type = cmd.TryGetValue("type", out var t) ? t as string : null;
                var status = cmd.TryGetValue("status", out var s) ? s as string : null;
                if (type == "LOCK_NOW" && status == "PENDING")
                {
                    WorkstationLocker.TryLock();
                    await _firestore.PatchDocumentAsync(_idToken, DevicePath, new Dictionary<string, object?>
                    {
                        ["pendingCommand"] = new Dictionary<string, object?> { ["type"] = "LOCK_NOW", ["status"] = "DONE" }
                    });
                }
            }

            Dictionary<string, object?> report;
            string reportedState;
            lock (_lock)
            {
                // What the gate WILL be after this sync (a grant just applied above opens it on the
                // next tick) — reporting the stale _gateEngaged left the parent's card on "Закрыт"
                // for a whole report interval after the laptop had already opened.
                var gateShowing = _state.LoginGate && !GrantActive();
                var usedMinutes = _state.ActiveGrantUsedSeconds / 60;
                reportedState = $"{_state.ActiveGrantId}|{usedMinutes}|{gateShowing}";
                report = new Dictionary<string, object?>
                {
                    ["todayDateKey"] = _state.TodayDateKey,
                    ["todayMinutesUsed"] = _state.TodayMinutesUsed,
                    ["lastSeenAt"] = DateTime.UtcNow,
                    ["activeGrantId"] = _state.ActiveGrantId,
                    ["activeGrantUsedMinutes"] = usedMinutes,
                    ["gateShowing"] = gateShowing
                };
            }
            if (reportedState != _lastReportedState || DateTime.UtcNow - _lastReportAt >= ReportInterval)
            {
                await _firestore.PatchDocumentAsync(_idToken, DevicePath, report);
                _lastReportedState = reportedState;
                _lastReportAt = DateTime.UtcNow;
            }
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Sync failed — continuing with cached state until next sync");
        }
    }

    /// <summary>A parent's grant is applied once (by id) — re-reading it, or a restart, never
    /// tops the time back up. A grant already older than [GrantMaxAge] when first seen is skipped.</summary>
    private void ApplyGrant(Dictionary<string, object?> doc)
    {
        if (!doc.TryGetValue("loginGrant", out var grantVal) || grantVal is not Dictionary<string, object?> grant) return;
        var grantId = grant.TryGetValue("grantId", out var g) ? g as string : null;
        if (string.IsNullOrEmpty(grantId) || grantId == _state.LastAppliedGrantId) return;
        _state.LastAppliedGrantId = grantId;

        var minutes = grant.TryGetValue("minutes", out var m) && m is long mm ? (int)mm : 0;
        var grantedAt = grant.TryGetValue("grantedAt", out var at) && at is DateTime dt ? dt : (DateTime?)null;
        if (grantedAt != null && DateTime.UtcNow - grantedAt.Value > GrantMaxAge) return;

        // A zero-minute grant is the parent's "Закрыть ноутбук сейчас".
        StartGrant(grantId, minutes);
        _warnedKey = null;
    }

    private void ApplyRequestAnswer(Dictionary<string, object?> doc)
    {
        if (_pendingRequestId == null) return;
        if (!doc.TryGetValue("loginRequest", out var reqVal) || reqVal is not Dictionary<string, object?> req) return;
        var requestId = req.TryGetValue("requestId", out var r) ? r as string : null;
        var status = req.TryGetValue("status", out var s) ? s as string : null;
        if (requestId != _pendingRequestId) return;
        if (status == "DENIED")
        {
            _requestState = "denied";
            _deniedAt = DateTime.UtcNow;
            _pendingRequestId = null;
        }
    }

    private async Task UploadSecretAsync()
    {
        // Create-only in the rules: succeeds the first time, "already exists" afterwards — both
        // mean the parents can read it now.
        await _firestore.CreateDocumentAsync(_idToken, $"{DevicePath}/secrets", "offline", new Dictionary<string, object?>
        {
            ["secret"] = Convert.ToBase64String(_secret)
        });
        _secretUploaded = true;
    }
}
