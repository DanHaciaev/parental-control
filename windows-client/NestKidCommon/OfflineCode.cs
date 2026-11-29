using System.Security.Cryptography;

namespace NestKidCommon;

/// <summary>
/// Offline codes that open the login gate without internet — the C# twin of the parent app's
/// core/src/main/java/com/teo/core/util/OfflineCode.kt; the two must stay byte-for-byte identical.
/// code = HOTP-style truncation of HMAC-SHA1(secret, counter(8 bytes BE) ‖ minutes(2 bytes BE)),
/// counter = unix seconds / 30. Each code also says how many minutes it grants, so checking one
/// means trying every allowed duration across the last few time steps.
/// </summary>
public static class OfflineCode
{
    public const long StepSeconds = 30;
    public static readonly int[] MinuteOptions = { 10, 15, 20, 30, 45, 60, 90, 120, 150, 180, 240 };

    /// <summary>How many steps back a code is still accepted (≈2.5 min), plus one ahead for clock skew.</summary>
    private const int StepsBack = 4;
    private const int StepsAhead = 1;

    public static byte[] NewSecret() => RandomNumberGenerator.GetBytes(20);

    public static string Generate(byte[] secret, long counter, int minutes)
    {
        var message = new byte[10];
        for (var i = 7; i >= 0; i--)
        {
            message[i] = (byte)(counter & 0xFF);
            counter >>= 8;
        }
        message[8] = (byte)((minutes >> 8) & 0xFF);
        message[9] = (byte)(minutes & 0xFF);

        using var hmac = new HMACSHA1(secret);
        var hash = hmac.ComputeHash(message);
        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24) | (hash[offset + 1] << 16) | (hash[offset + 2] << 8) | hash[offset + 3];
        return (binary % 1_000_000).ToString("D6");
    }

    /// <summary>The matching (counter, minutes), or null. The caller remembers used codes so one
    /// can't be typed twice while it's still inside the window.</summary>
    public static (long Counter, int Minutes)? Verify(byte[] secret, string code, long unixSeconds)
    {
        if (code.Length != 6 || !code.All(char.IsDigit)) return null;
        var now = unixSeconds / StepSeconds;
        for (var c = now - StepsBack; c <= now + StepsAhead; c++)
        {
            foreach (var minutes in MinuteOptions)
            {
                if (CryptographicOperations.FixedTimeEquals(
                        System.Text.Encoding.ASCII.GetBytes(Generate(secret, c, minutes)),
                        System.Text.Encoding.ASCII.GetBytes(code)))
                {
                    return (c, minutes);
                }
            }
        }
        return null;
    }
}
