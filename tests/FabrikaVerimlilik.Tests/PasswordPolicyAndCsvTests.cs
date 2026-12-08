using System.Text;
using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

/// <summary>Şifre kuralları.</summary>
public class PasswordPolicyTests
{
    [Theory]
    [InlineData("Fab12", "selin.dogan", "en az 8 karakter")]
    [InlineData("abcdefgh", "selin.dogan", "bir harf ve bir rakam")]
    [InlineData("12345679", "selin.dogan", "bir harf ve bir rakam")]
    [InlineData("selin2026", "selin.dogan", "kullanıcı adınızı")]   // ad parçası
    [InlineData("Dogan2026x", "selin.dogan", "kullanıcı adınızı")]  // soyad parçası, büyük/küçük harf fark etmez
    [InlineData("admin123", "zeynep.koc", "çok yaygın")]
    public void WeakPasswords_AreRejectedWithReason(string password, string userName, string expectedReason)
    {
        var errors = PasswordPolicy.Validate(password, userName);

        Assert.Contains(errors, e => e.Contains(expectedReason, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("Fabrika2026", "selin.dogan")]
    [InlineData("Kalıp-Hattı-7", "zeynep.koc")]
    public void StrongPasswords_AreAccepted(string password, string userName)
    {
        Assert.Empty(PasswordPolicy.Validate(password, userName));
    }

    [Fact]
    public void NullPassword_IsRejected()
    {
        Assert.NotEmpty(PasswordPolicy.Validate(null, "selin.dogan"));
    }
}

/// <summary>CSV hücresi üretimi: sütun kayması ve formül enjeksiyonu koruması.</summary>
public class CsvTextTests
{
    [Theory]
    [InlineData("Selin Doğan", "\"Selin Doğan\"")]
    [InlineData("Montaj; Hat 1", "\"Montaj; Hat 1\"")]   // ayırıcı içeren metin tek hücrede kalır
    [InlineData("12\" boru", "\"12\"\" boru\"")]        // tırnak ikilenir
    [InlineData(null, "\"\"")]
    [InlineData("-", "\"-\"")]                          // tek başına tire (boş değer işareti) bozulmaz
    public void Cell_QuotesAndEscapes(string? input, string expected)
    {
        Assert.Equal(expected, CsvText.Cell(input));
    }

    [Theory]
    [InlineData("=HYPERLINK(\"http://kotu.site\")")]
    [InlineData("+90 532 000 00 00")]
    [InlineData("-2+3")]
    [InlineData("@SUM(A1:A9)")]
    public void Cell_NeutralizesFormulaInjection(string input)
    {
        var cell = CsvText.Cell(input);

        // Excel'in formül olarak çalıştırmaması için hücre ' ile başlamalı.
        Assert.StartsWith("\"'", cell);
    }

    [Fact]
    public void ToExcelBytes_StartsWithUtf8BomAndKeepsTurkishCharacters()
    {
        var bytes = CsvText.ToExcelBytes("Vardiya;Duruş;Şube;İzin;ğüöç");

        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        Assert.Equal("Vardiya;Duruş;Şube;İzin;ğüöç", Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3));
    }
}
