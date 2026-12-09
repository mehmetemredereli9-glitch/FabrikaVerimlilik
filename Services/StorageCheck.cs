namespace FabrikaVerimlilik.Services;

/// <summary>
/// Açılışta, yazılması gereken klasörlerin gerçekten yazılabilir olduğunu doğrular.
/// Örnek: oturum / antiforgery anahtar klasörü yazılamazsa uygulama açılır ama form içeren HER sayfa
/// 500 döner ve sebebi ilk bakışta anlaşılmaz. Burada net bir mesajla hemen durulur.
/// </summary>
public static class StorageCheck
{
    public static void EnsureWritable(string directory, string purpose)
    {
        try
        {
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, $".yazma-testi-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            throw new InvalidOperationException(
                $"{purpose} klasörüne yazılamıyor: '{directory}'. Klasörün var olduğunu ve uygulamanın çalıştığı " +
                "kullanıcının (Docker'da APP_UID) yazma izni olduğunu kontrol edin.", ex);
        }
    }
}
