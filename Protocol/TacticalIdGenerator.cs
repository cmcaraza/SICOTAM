using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SICOTAM.Protocol;

public static class TacticalIdGenerator
{
    private static long _sequence;

    public static byte[] GenerateManualId(string? localIdentity)
    {
        string cleanIdentity = string.IsNullOrWhiteSpace(localIdentity)
            ? "SICOTAM"
            : new string(localIdentity.Trim().ToUpperInvariant().Where(c => !char.IsWhiteSpace(c)).ToArray());

        long seq = Interlocked.Increment(ref _sequence);
        string timestampMicros = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.ffffff", CultureInfo.InvariantCulture);

        string seed = $"{cleanIdentity}{seq}|{timestampMicros}";
        return SHA256.HashData(Encoding.UTF8.GetBytes(seed));
    }
}