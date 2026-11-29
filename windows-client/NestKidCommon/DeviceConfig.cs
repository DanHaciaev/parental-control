using System.Text.Json;

namespace NestKidCommon;

/// <summary>
/// Written once by NestKidSetup after a successful pairing, read every time NestKidService
/// starts. Deliberately flat/plain JSON (no encryption) — the refresh token only grants access
/// to this one family's `devices/{deviceId}` doc per firestore.rules, and the folder itself is
/// ACL-restricted to Administrators+SYSTEM by setup (best-effort; does nothing if the child
/// already has admin rights on the machine).
/// </summary>
public class DeviceConfig
{
    public string FamilyId { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string RefreshToken { get; set; } = "";

    public static readonly string ConfigDir = @"C:\ProgramData\NestKid";
    private static readonly string ConfigPath = Path.Combine(ConfigDir, "config.json");

    public static DeviceConfig? Load()
    {
        if (!File.Exists(ConfigPath)) return null;
        var json = File.ReadAllText(ConfigPath);
        return JsonSerializer.Deserialize<DeviceConfig>(json);
    }

    public void Save()
    {
        Directory.CreateDirectory(ConfigDir);
        File.WriteAllText(ConfigPath, JsonSerializer.Serialize(this));
    }
}

/// <summary>
/// The shared secret behind offline codes (OfflineCode). Lives next to config.json in the
/// Administrators+SYSTEM-only folder; a copy goes to Firestore under
/// devices/{id}/secrets/offline, readable only by the parents.
/// </summary>
public static class OfflineSecret
{
    private static readonly string KeyPath = Path.Combine(DeviceConfig.ConfigDir, "offline.key");

    public static byte[]? Load()
    {
        if (!File.Exists(KeyPath)) return null;
        try { return Convert.FromBase64String(File.ReadAllText(KeyPath).Trim()); }
        catch { return null; }
    }

    public static void Save(byte[] secret)
    {
        Directory.CreateDirectory(DeviceConfig.ConfigDir);
        File.WriteAllText(KeyPath, Convert.ToBase64String(secret));
    }
}

/// <summary>
/// Cached last-known state so enforcement keeps working (fail-closed on quota) through a brief
/// Firestore outage — disabling Wi-Fi shouldn't be a bypass. Not a source of truth: overwritten
/// from the server on every successful sync.
/// </summary>
public class DeviceState
{
    public int? DailyLimitMinutes { get; set; }
    public string TodayDateKey { get; set; } = "";
    public int TodayMinutesUsed { get; set; }

    // Login gate — cached so the gate stays shut (fail-closed) through a reboot or with no network.
    public bool LoginGate { get; set; } = true;
    /// <summary>The grant being spent: from a parent's "Разрешить" (its grant id) or an offline code ("code:…").</summary>
    public string? ActiveGrantId { get; set; }
    public int ActiveGrantMinutes { get; set; }
    public int ActiveGrantUsedSeconds { get; set; }
    /// <summary>Last parent grant already applied — a grant is applied once, never re-opened by a restart.</summary>
    public string? LastAppliedGrantId { get; set; }
    /// <summary>Offline codes already used ("counter:minutes"), so one can't be typed twice.</summary>
    public List<string> UsedOfflineCodes { get; set; } = new();

    private static readonly string StatePath = Path.Combine(DeviceConfig.ConfigDir, "state.json");

    public static DeviceState? Load()
    {
        if (!File.Exists(StatePath)) return null;
        var json = File.ReadAllText(StatePath);
        return JsonSerializer.Deserialize<DeviceState>(json);
    }

    public void Save()
    {
        Directory.CreateDirectory(DeviceConfig.ConfigDir);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(this));
    }
}
