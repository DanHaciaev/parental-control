using System.Text.Json;

namespace NestKidCommon;

/// <summary>
/// The gate screen (NestKidGate, running as the child) talks to the service (LocalSystem) over a
/// named pipe: one line in, one JSON line out per connection. The gate never decides anything —
/// it only asks and displays; the service holds the grant, the secret and the clock.
/// </summary>
public static class GateProtocol
{
    public const string PipeName = "NestKidGate";

    public const string Status = "STATUS";
    public const string Request = "REQUEST";
    public const string CodePrefix = "CODE ";
    public const string Logoff = "LOGOFF";
}

/// <summary>What the gate shows. [Open] = the gate should close itself.</summary>
public class GateStatus
{
    public bool Open { get; set; }
    /// <summary>none | pending | denied</summary>
    public string Request { get; set; } = "none";
    public string? Message { get; set; }
    public int? MinutesLeft { get; set; }

    public string ToJson() => JsonSerializer.Serialize(this);
    public static GateStatus? FromJson(string json) =>
        string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<GateStatus>(json);
}
