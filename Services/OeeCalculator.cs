namespace FabrikaVerimlilik.Services;

/// <summary>
/// OEE bileşenleri (yüzde). <paramref name="Suspect"/>: performans %100'ü aştı; ideal hız (çevrim süresi / hat hedefi)
/// ya da adet yanlış girilmiş olabilir. Değer kırpılmaz, ekranda uyarı gösterilir.
/// </summary>
public sealed record OeeBreakdown(double Availability, double Performance, double Quality, double Oee, bool Suspect = false);

/// <summary>
/// Uygulamanın TEK OEE formülü. Vardiya kapanışı, dashboard, hat tablosu ve trend grafiği hep
/// bunu kullanır; böylece aynı veri her ekranda aynı sonucu verir.
///
///   Planlanan üretim süresi = vardiya süresi − mola − planlı duruş (bakım, kurulum)
///   OEE = Kullanılabilirlik × Performans × Kalite
///   • Kullanılabilirlik = çalışma süresi / planlanan üretim süresi   (çalışma süresi = planlanan − plansız duruş)
///   • Performans        = üretilen / (ideal hız × çalışma süresi)    (ideal hız = ideal adet / planlanan üretim süresi)
///   • Kalite            = (üretilen − fire) / üretilen
///
/// İdeal adet, iş emrindeki ürünün ideal çevrim süresinden (planlanan üretim süresi / çevrim süresi), o yoksa hattın
/// saatlik hedefinden gelir. Performans duruşta geçen süre için üretim BEKLEMEZ (standart tanım): duruş iki kez
/// cezalandırılmaz ve OEE = sağlam adet / ideal adet olur.
/// Örnek: 480 dk, 30 dk mola → 450 dk; 20 dk duruş, ideal 450, üretim 410, fire 5 → 405 / 450 = %90,0.
///
/// Performans %100'ü aşarsa KIRPILMAZ: ideal hız yanlış ya da adet hatalıdır; sonuç Suspect olarak işaretlenir.
///
/// Birden fazla vardiyanın OEE'si, yüzdelerin ortalaması alınarak DEĞİL, süre ve adetler
/// toplanıp formüle tek seferde verilerek hesaplanır. (Yüzdelerin ortalaması kısa ya da
/// düşük hacimli vardiyalara gereğinden fazla ağırlık verir.)
/// </summary>
public static class OeeCalculator
{
    /// <param name="plannedMinutes">Planlanan üretim süresi (mola ve planlı duruş düşülmüş).</param>
    /// <param name="downtimeMinutes">Plansız duruş.</param>
    /// <param name="plannedUnits">Planlanan süredeki ideal adet.</param>
    /// <param name="producedUnits">Üretilen adet.</param>
    /// <param name="scrapUnits">Fire adedi.</param>
    /// <remarks>Parametreler long: dönem toplamları (yüzlerce vardiya × binlerce adet) int sınırını aşabilir.</remarks>
    public static OeeBreakdown Calculate(long plannedMinutes, long downtimeMinutes, long plannedUnits, long producedUnits, long scrapUnits)
    {
        if (plannedMinutes <= 0)
            return new OeeBreakdown(0, 0, 0, 0);

        var downtime = Math.Clamp(downtimeMinutes, 0, plannedMinutes);
        var produced = Math.Max(0, producedUnits);
        var scrap = Math.Clamp(scrapUnits, 0, produced);

        var runMinutes = plannedMinutes - downtime;
        var availability = runMinutes / (double)plannedMinutes * 100.0;

        // Çalışma süresinde ideal hızla üretilebilecek adet.
        // double ile çarpılır: dönem toplamlarında (ör. 116.160 adet × 115.868 dk) int çarpımı taşar.
        var capacity = (double)Math.Max(0, plannedUnits) * runMinutes / plannedMinutes;
        var performance = capacity > 0 ? produced / capacity * 100.0 : 0.0;
        var quality = produced > 0 ? (produced - scrap) / (double)produced * 100.0 : 0.0;
        var oee = availability / 100.0 * (performance / 100.0) * (quality / 100.0) * 100.0;

        return new OeeBreakdown(
            Math.Round(availability, 1),
            Math.Round(performance, 1),
            Math.Round(quality, 1),
            Math.Round(oee, 1),
            Suspect: performance > 100.05); // yuvarlama payı: %100,0 şüpheli değil
    }
}
