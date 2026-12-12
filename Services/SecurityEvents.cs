namespace FabrikaVerimlilik.Services;

/// <summary>Güvenlik olaylarının denetim izindeki adları; güvenlik ekranı bunlara göre filtreler.</summary>
public static class SecurityEvents
{
    public const string Module = "Kimlik Doğrulama";
    public const string LoginFailed = "Hatalı Giriş Denemesi";
    public const string Locked = "Kilitli Hesaba Giriş Denemesi / Hesap Kilitlendi";
    public const string SignedIn = "Oturum Açıldı";
    public const string AccessDenied = "Yetki Reddi";
    public const string MfaFailed = "MFA Kodu Reddedildi";
    public const string MfaEnabled = "MFA Açıldı";
    public const string MfaDisabled = "MFA Kapatıldı";
    public const string MfaReset = "MFA Sıfırlandı";
    public const string MfaRecoveryUsed = "MFA Kurtarma Kodu Kullanıldı";

    /// <summary>Ekrandaki filtre: görünen ad → kapsadığı işlemler.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Types = new Dictionary<string, string[]>
    {
        ["Başarısız giriş"] = [LoginFailed, MfaFailed],
        ["Kilitlenme"] = [Locked],
        ["Yetki reddi"] = [AccessDenied],
        ["MFA değişikliği"] = [MfaEnabled, MfaDisabled, MfaReset, MfaRecoveryUsed],
        ["Oturum açma"] = [SignedIn]
    };
}
