using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace FabrikaVerimlilik.Services.Backup;

/// <summary>Yedek dosyaları üzerindeki veritabanından bağımsız işler: özet, şifreleme, tutma politikası, RPO.</summary>
public static partial class BackupFiles
{
    public const string HashSuffix = ".sha256";
    public const string RowsSuffix = ".rows.json";
    public const string EncryptedSuffix = ".enc";

    // ---- Ad ve listeleme ---------------------------------------------------------------

    /// <summary>Dosya adındaki zaman her zaman UTC'dir ("Z").</summary>
    public static string Name(DateTime utc, bool automatic, string extension) =>
        $"FabrikaVerimlilik_{(automatic ? "oto_" : "")}{utc.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}Z{extension}";

    [GeneratedRegex(@"^FabrikaVerimlilik_(oto_)?(\d{8}_\d{6})Z\.(db|dump)(\.enc)?$")]
    private static partial Regex NamePattern();

    public sealed record BackupFile(string Path, DateTime CreatedUtc, bool Automatic);

    /// <summary>Özeti yazılmış (yani tamamlanmış) yedekler, en yeni başta.</summary>
    public static List<BackupFile> List(string directory)
    {
        if (!Directory.Exists(directory))
            return [];

        var files = new List<BackupFile>();
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var match = NamePattern().Match(System.IO.Path.GetFileName(path));
            if (!match.Success || !File.Exists(path + HashSuffix))
                continue;
            var created = DateTime.ParseExact(match.Groups[2].Value, "yyyyMMdd_HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            files.Add(new BackupFile(path, created, match.Groups[1].Success));
        }
        return [.. files.OrderByDescending(f => f.CreatedUtc)];
    }

    // ---- Tutma politikası --------------------------------------------------------------

    /// <summary>
    /// Silinecek otomatik yedekler. Saklananlar: yedek bulunan son <paramref name="hourly"/> saatin ve son
    /// <paramref name="daily"/> fabrika gününün her birinin en yeni yedeği; en yeni yedek hiçbir zaman silinmez.
    /// Takvime değil eldeki yedeklere göre sayılır: uygulama uzun süre kapalı kalsa da eskiler topluca silinmez.
    /// Elle alınan yedeklere dokunulmaz.
    /// </summary>
    public static List<BackupFile> Expired(IEnumerable<BackupFile> files, int hourly, int daily)
    {
        var automatic = files.Where(f => f.Automatic).OrderByDescending(f => f.CreatedUtc).ToList();
        var keep = new HashSet<BackupFile>(automatic.Take(1));
        keep.UnionWith(automatic
            .GroupBy(f => f.CreatedUtc.Ticks / TimeSpan.TicksPerHour)
            .Take(hourly).Select(g => g.First()));
        keep.UnionWith(automatic
            .GroupBy(f => f.CreatedUtc.ToFactoryLocal().Date)
            .Take(daily).Select(g => g.First()));
        return automatic.Where(f => !keep.Contains(f)).ToList();
    }

    public static void Prune(string directory, int hourly, int daily)
    {
        foreach (var file in Expired(List(directory), hourly, daily))
        {
            File.Delete(file.Path);
            File.Delete(file.Path + HashSuffix);
            File.Delete(file.Path + RowsSuffix);
        }
    }

    // ---- RPO ---------------------------------------------------------------------------

    public static bool RpoBreached(DateTime? lastBackupUtc, DateTime nowUtc) =>
        lastBackupUtc is not { } last || nowUtc - last > TimeSpan.FromMinutes(BackupOptions.RpoMinutes);

    // ---- SHA-256 -----------------------------------------------------------------------

    public static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>"sha256sum -c" ile de doğrulanabilen biçim.</summary>
    public static void WriteHash(string path) =>
        File.WriteAllText(path + HashSuffix, $"{Hash(path)}  {System.IO.Path.GetFileName(path)}\n");

    /// <summary>Özet dosyası yoksa ya da tutmuyorsa yedek kullanılmaz.</summary>
    public static void VerifyHash(string path)
    {
        var expected = File.Exists(path + HashSuffix)
            ? File.ReadAllText(path + HashSuffix).Split(' ', 2)[0].Trim()
            : throw new InvalidDataException($"SHA-256 dosyası yok: {System.IO.Path.GetFileName(path)}");
        if (!expected.Equals(Hash(path), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 tutmuyor, yedek bozuk: {System.IO.Path.GetFileName(path)}");
    }

    // ---- Şifreleme (AES-256-GCM, parça parça) ------------------------------------------
    // Biçim: "FVB1" | 16 bayt tuz | { 1 bayt son-parça | 4 bayt uzunluk | 16 bayt etiket | şifreli veri }*
    // Anahtar her dosyada farklı tuzla türetildiği için parça numarası nonce olarak güvenle kullanılır.

    private static ReadOnlySpan<byte> Magic => "FVB1"u8;
    private const int ChunkSize = 1 << 20;

    private static AesGcm Cipher(string key, byte[] salt) =>
        new(Rfc2898DeriveBytes.Pbkdf2(key, salt, 200_000, HashAlgorithmName.SHA256, 32), 16);

    private static byte[] Nonce(long index)
    {
        var nonce = new byte[12];
        BinaryPrimitives.WriteInt64BigEndian(nonce.AsSpan(4), index);
        return nonce;
    }

    public static void Encrypt(string source, string target, string key)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        using var cipher = Cipher(key, salt);
        using var input = File.OpenRead(source);
        using var output = new FileStream(target, FileMode.CreateNew);
        output.Write(Magic);
        output.Write(salt);

        var plain = new byte[ChunkSize];
        var encrypted = new byte[ChunkSize];
        var tag = new byte[16];
        var header = new byte[5];
        for (long index = 0; ; index++)
        {
            var read = input.ReadAtLeast(plain, ChunkSize, throwOnEndOfStream: false);
            header[0] = (byte)(input.Position == input.Length ? 1 : 0);
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), read);
            // Başlık da doğrulanır (AAD): sondan parça kesilirse ya da uzunluk değiştirilirse çözme başarısız olur.
            cipher.Encrypt(Nonce(index), plain.AsSpan(0, read), encrypted.AsSpan(0, read), tag, header);
            output.Write(header);
            output.Write(tag);
            output.Write(encrypted, 0, read);
            if (header[0] == 1)
                return;
        }
    }

    public static void Decrypt(string source, string target, string key)
    {
        using var input = File.OpenRead(source);
        var start = new byte[20];
        input.ReadExactly(start);
        if (!start.AsSpan(0, 4).SequenceEqual(Magic))
            throw new InvalidDataException("Bu dosya şifreli bir FabrikaVerimlilik yedeği değil.");

        using var cipher = Cipher(key, start[4..]);
        using var output = new FileStream(target, FileMode.CreateNew);
        var encrypted = new byte[ChunkSize];
        var plain = new byte[ChunkSize];
        var tag = new byte[16];
        var header = new byte[5];
        for (long index = 0; ; index++)
        {
            input.ReadExactly(header);
            var length = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
            if (length is < 0 or > ChunkSize)
                throw new InvalidDataException("Yedek dosyası bozuk (parça uzunluğu).");
            input.ReadExactly(tag);
            input.ReadExactly(encrypted.AsSpan(0, length));
            cipher.Decrypt(Nonce(index), encrypted.AsSpan(0, length), tag, plain.AsSpan(0, length), header);
            output.Write(plain, 0, length);
            if (header[0] == 1)
                return;
        }
    }

    /// <summary>
    /// Geri yükleme için yedeği açar: önce SHA-256 doğrulanır, şifreliyse çözülür, sonuç <paramref name="target"/>
    /// dosyasına yazılır. Var olan bir dosyanın üstüne yazmaz.
    /// </summary>
    public static void Open(string backup, string target, string? key)
    {
        VerifyHash(backup);
        if (!backup.EndsWith(EncryptedSuffix, StringComparison.Ordinal))
        {
            File.Copy(backup, target, overwrite: false);
            return;
        }
        if (string.IsNullOrEmpty(key))
            throw new InvalidOperationException("Yedek şifreli: Backup:EncryptionKey (ortam değişkeni Backup__EncryptionKey) gerekli.");
        Decrypt(backup, target, key);
    }
}
