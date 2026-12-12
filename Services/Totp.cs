using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace FabrikaVerimlilik.Services;

/// <summary>TOTP (RFC 6238): HMAC-SHA1, 30 sn, 6 hane — Google / Microsoft Authenticator varsayılanları.</summary>
public static class Totp
{
    public const int StepSeconds = 30;
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(20));

    public static long Step(DateTimeOffset now) => now.ToUnixTimeSeconds() / StepSeconds;

    public static string Code(byte[] key, long step, int digits = 6)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(key, counter);
        var offset = hash[^1] & 0x0F;
        var value = BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset)) & 0x7FFFFFFF;
        return (value % (int)Math.Pow(10, digits)).ToString().PadLeft(digits, '0');
    }

    /// <summary>
    /// Kod geçerliyse eşleştiği zaman adımını döner. Saat kayması için ±1 adım kabul edilir;
    /// <paramref name="lastStep"/> ve öncesi reddedilir (aynı kod ikinci kez kullanılamaz).
    /// </summary>
    public static long? Match(string secret, string? code, DateTimeOffset now, long lastStep)
    {
        var typed = (code ?? string.Empty).Replace(" ", "");
        if (typed.Length != 6)
            return null;

        var key = FromBase32(secret);
        var current = Step(now);
        for (var step = current - 1; step <= current + 1; step++)
        {
            if (step > lastStep && CryptographicOperations.FixedTimeEquals(
                    Encoding.ASCII.GetBytes(Code(key, step)), Encoding.UTF8.GetBytes(typed)))
                return step;
        }
        return null;
    }

    public static string Uri(string userName, string secret) =>
        $"otpauth://totp/FabrikaMES:{System.Uri.EscapeDataString(userName)}?secret={secret}&issuer=FabrikaMES";

    public static string Base32(ReadOnlySpan<byte> data)
    {
        var sb = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0)
            sb.Append(Base32Alphabet[(buffer << (5 - bits)) & 31]);
        return sb.ToString();
    }

    public static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text)
        {
            buffer = (buffer << 5) | Base32Alphabet.IndexOf(char.ToUpperInvariant(c));
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }
        }
        return bytes.ToArray();
    }
}
