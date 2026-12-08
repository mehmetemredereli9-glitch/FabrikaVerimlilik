namespace FabrikaVerimlilik.Services;

/// <summary>
/// CSV hücresi üretimi. İki sorunu birden çözer:
/// 1) Ayırıcı (;), tırnak ve satır sonu içeren metinler sütunları kaydırmasın diye hücre tırnak içine alınır.
/// 2) CSV / formül enjeksiyonu (OWASP): "=", "+", "-", "@" ile başlayan bir hücreyi Excel formül olarak
///    çalıştırır. Örneğin personel adına "=HYPERLINK(...)" yazan biri, raporu açan yöneticinin
///    Excel'inde komut çalıştırabilir. Bu karakterlerle başlayan metinlerin başına ' eklenir ve
///    Excel hücreyi düz metin olarak gösterir.
/// </summary>
public static class CsvText
{
    private static readonly char[] FormulaPrefixes = { '=', '+', '-', '@', '\t', '\r' };

    public static string Cell(string? value)
    {
        var text = value ?? string.Empty;

        // Tek başına "-" (boş değer işareti) zararsızdır, olduğu gibi bırakılır.
        if (text.Length > 1 && Array.IndexOf(FormulaPrefixes, text[0]) >= 0)
            text = "'" + text;

        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    public const string ContentType = "text/csv; charset=utf-8";

    /// <summary>
    /// CSV metnini Excel'in Türkçe karakterleri doğru göstereceği şekilde byte dizisine çevirir:
    /// UTF-8 + başta BOM (EF BB BF). Excel kodlamayı bu işaretten anlar; BOM yoksa dosyayı eski
    /// Windows kodlamasıyla açar ve "ş, ğ, ı" bozuk görünür.
    /// Dikkat: new UTF8Encoding(true).GetBytes(...) BOM EKLEMEZ, BOM yalnızca GetPreamble() ile gelir.
    /// </summary>
    public static byte[] ToExcelBytes(string csv)
    {
        var preamble = System.Text.Encoding.UTF8.GetPreamble();
        var body = System.Text.Encoding.UTF8.GetBytes(csv);
        var result = new byte[preamble.Length + body.Length];
        preamble.CopyTo(result, 0);
        body.CopyTo(result, preamble.Length);
        return result;
    }
}
