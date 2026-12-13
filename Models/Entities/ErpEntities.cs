namespace FabrikaVerimlilik.Models.Entities;

/// <summary>
/// ERP'den gelen üretim iş emri: hangi hatta, hangi üründen, ne kadar, ne zamana kadar üretilecek.
/// Kaynağı ERP'dir (ana veri orada); MES yalnızca ilerlemeyi (iyi adet / fire) kendi kapanışlarından hesaplar.
/// Durumun "Üretimde" / "Tamamlandı" kısmı saklanmaz, kilitli kapanışlardan hesaplanır (bkz. WorkOrderService);
/// böylece kilit açma, revizyon ya da silme sonrası ilerleme hiçbir zaman eskimez.
/// </summary>
public class WorkOrder
{
    public int Id { get; set; }

    /// <summary>ERP'deki iş emri numarası (ör. WO-2026-1001). Benzersiz; ERP ile MES arasındaki ortak anahtar.</summary>
    public string OrderNo { get; set; } = string.Empty;

    public string ProductCode { get; set; } = string.Empty;
    public string ProductName { get; set; } = string.Empty;
    public string LineCode { get; set; } = string.Empty;

    /// <summary>Üretilecek iyi adet.</summary>
    public int Quantity { get; set; }

    /// <summary>
    /// Ürünün ideal çevrim süresi (saniye / adet), ERP'nin ürün rotasından. Doluysa vardiyanın ideal adedi buradan
    /// hesaplanır (planlanan üretim süresi / çevrim süresi); boşsa hattın saatlik hedefi kullanılır.
    /// </summary>
    public double? IdealCycleSeconds { get; set; }

    /// <summary>Teslim (bitiş) günü. Aynı hattaki iş emirleri bu sırayla üretilir.</summary>
    public DateOnly DueDate { get; set; }

    /// <summary>ERP tarafındaki durum: "Serbest" (üretilebilir) ya da "İptal".</summary>
    public string Status { get; set; } = WorkOrderStatus.Released;

    /// <summary>ERP'nin gönderdiği sürüm numarası: eski sürümün yenisinin üzerine yazılması engellenir.</summary>
    public int Revision { get; set; }

    /// <summary>İlk alındığı an (UTC).</summary>
    public DateTime ReceivedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Son güncelleme (UTC).</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>İş emri durumları. Saklananlar: Serbest, İptal. Hesaplananlar: Üretimde, Tamamlandı.</summary>
public static class WorkOrderStatus
{
    public const string Released = "Serbest";
    public const string Cancelled = "İptal";
    public const string InProgress = "Üretimde";
    public const string Completed = "Tamamlandı";
}

/// <summary>
/// ERP'ye gidecek mesaj kuyruğu (transactional outbox). Mesaj, sebep olan değişiklikle (ör. vardiya kapanışı)
/// AYNI veritabanı işleminde yazılır: kapanış kaydedildiyse bildirim kaybolamaz, kaydedilmediyse bildirim de yoktur.
/// Arka plan servisi kuyruktan sırayla gönderir; ERP kapalıysa artan aralıklarla yeniden dener.
/// </summary>
public class ErpOutboxMessage
{
    public int Id { get; set; }

    /// <summary>Mesajın kimliği (ERP'nin loglarında izlemek için).</summary>
    public Guid MessageId { get; set; } = Guid.NewGuid();

    /// <summary>
    /// Tekrar gönderim anahtarı (Idempotency-Key): aynı mesaj ağ hatası yüzünden iki kez giderse ERP ikincisini
    /// tanır ve tekrar işlemez. Biçim: HAT/VARDİYA-KODU:sıra (ör. HAT-02/VRD-20261209-2:1). Benzersiz.
    /// </summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>Hangi kayda ait (ör. HAT-02/VRD-20261209-2). Aynı kayda ait mesajlar sırayla gönderilir.</summary>
    public string AggregateKey { get; set; } = string.Empty;

    /// <summary>Aynı kayda ait kaçıncı mesaj (1: ilk teyit, 2+: düzeltme / iptal).</summary>
    public int Sequence { get; set; }

    /// <summary>Mesaj türü (ProductionConfirmation, ProductionConfirmationCancelled).</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Gönderilecek JSON gövdesi.</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>Bekliyor / Gönderildi / Başarısız.</summary>
    public string Status { get; set; } = ErpOutboxStatus.Pending;

    public int Attempts { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime NextAttemptAt { get; set; } = DateTime.UtcNow;
    public DateTime? LastAttemptAt { get; set; }
    public DateTime? SentAt { get; set; }

    /// <summary>Son denemenin hatası (ERP yanıtı ya da ağ hatası, kısaltılmış).</summary>
    public string? LastError { get; set; }
}

/// <summary>Kuyruk durumları.</summary>
public static class ErpOutboxStatus
{
    public const string Pending = "Bekliyor";
    public const string Sent = "Gönderildi";

    /// <summary>Kalıcı hata (ERP reddetti ya da deneme sınırı doldu): elle "yeniden dene" ya da "vazgeç" gerekir.</summary>
    public const string Failed = "Başarısız";

    /// <summary>
    /// Yönetici gerekçeyle vazgeçti (ör. ERP'de elle girildi ya da sonraki düzeltme yerini tutuyor):
    /// gönderilmez ve aynı vardiyanın sonraki mesajlarını artık bekletmez.
    /// </summary>
    public const string Discarded = "Vazgeçildi";

    /// <summary>Henüz gönderilmemiş ve vazgeçilmemiş: aynı vardiyanın sonraki mesajları bunu bekler.</summary>
    public static bool IsOpen(string status) => status is Pending or Failed;
}
