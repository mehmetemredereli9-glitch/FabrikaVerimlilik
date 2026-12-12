namespace FabrikaVerimlilik.Services;

/// <summary>
/// ERP entegrasyonu ayarları (appsettings "Erp" bölümü). Anahtarlar depoya yazılmaz: ortam değişkeni
/// (Erp__InboundApiKey, Erp__OutboundApiKey) ya da user-secrets ile verilir. Geliştirme ortamındaki demo
/// anahtarları yalnızca appsettings.Development.json'dadır.
/// </summary>
public sealed class ErpOptions
{
    public const string Section = "Erp";

    /// <summary>
    /// Giden bildirimler (üretim teyidi): açıksa vardiya kapanışları kuyruğa yazılır ve ERP'ye gönderilir.
    /// Gelen iş emri API'si bundan bağımsızdır: InboundApiKey tanımlıysa çalışır.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>ERP'nin adresi (ör. https://erp.firma.local). Geliştirmede tools/ErpSimulator: http://localhost:5300.</summary>
    public string BaseUrl { get; set; } = "http://localhost:5300";

    /// <summary>Üretim teyitlerinin gönderildiği yol.</summary>
    public string ConfirmationPath { get; set; } = "/api/production-confirmations";

    /// <summary>MES → ERP isteklerinde "Authorization: Bearer" olarak gönderilen anahtar.</summary>
    public string OutboundApiKey { get; set; } = string.Empty;

    /// <summary>ERP → MES isteklerinde (iş emri) "X-Api-Key" başlığında beklenen anahtar. Boşsa gelen API kapalıdır.</summary>
    public string InboundApiKey { get; set; } = string.Empty;

    /// <summary>Gönderici kaç saniyede bir kuyruğa bakar (1-300).</summary>
    public int PollSeconds { get; set; } = 5;

    /// <summary>Bir turda en fazla kaç mesaj gönderilir.</summary>
    public int BatchSize { get; set; } = 20;

    /// <summary>Tek bir isteğin zaman aşımı (saniye).</summary>
    public int TimeoutSeconds { get; set; } = 10;

    /// <summary>Fabrikanın ERP'deki kodu (üretim teyidinde gönderilir).</summary>
    public string PlantCode { get; set; } = "FV-IST-01";
}

/// <summary>Kuyruktaki mesaj türleri.</summary>
public static class ErpMessageTypes
{
    /// <summary>Vardiya kapanışı: üretilen iyi adet, fire, duruş (sıra 2+ ise düzeltme: ERP önceki teyidin yerine koyar).</summary>
    public const string ProductionConfirmation = "ProductionConfirmation";

    /// <summary>Kapanış silindi: ERP bu vardiyanın teyidini geri alır.</summary>
    public const string ProductionConfirmationCancelled = "ProductionConfirmationCancelled";
}

/// <summary>ERP'ye giden üretim teyidinin gövdesi (sözleşme; README → ERP entegrasyonu).</summary>
public sealed record ErpProductionConfirmation(
    Guid MessageId,
    string Type,
    int Sequence,
    bool IsCorrection,
    DateTime OccurredAt,
    string PlantCode,
    string? WorkOrderNo,
    string LineCode,
    string ShiftCode,
    DateOnly ShiftDate,
    int ShiftNo,
    int GoodQuantity,
    int ScrapQuantity,
    int PlannedQuantity,
    int DowntimeMinutes,
    double Oee,
    string ConfirmedBy);

/// <summary>
/// Geçici hatalarda yeniden deneme takvimi: 10 sn, 20 sn, 40 sn ... en çok 1 saat arayla; 12 denemede
/// (yaklaşık 5,5 saat) başarısız sayılır ve elle "yeniden dene" bekler (dead letter).
/// </summary>
public static class ErpRetryPolicy
{
    public const int MaxAttempts = 12;
    private static readonly TimeSpan MaxDelay = TimeSpan.FromHours(1);

    public static TimeSpan DelayAfter(int attempt) =>
        attempt < 1 ? TimeSpan.Zero : TimeSpan.FromSeconds(Math.Min(MaxDelay.TotalSeconds, 10 * Math.Pow(2, attempt - 1)));
}
