namespace FabrikaVerimlilik.Services;

/// <summary>OEE bileşenleri (yüzde, 0-100).</summary>
public sealed record OeeBreakdown(double Availability, double Performance, double Quality, double Oee);

/// <summary>
/// Uygulamanın TEK OEE formülü. Vardiya kapanışı, dashboard, hat tablosu ve trend grafiği hep
/// bunu kullanır; böylece aynı veri her ekranda aynı sonucu verir.
///
///   OEE = Kullanılabilirlik × Performans × Kalite
///   • Kullanılabilirlik = çalışma süresi / planlanan süre       (çalışma süresi = planlanan − duruş)
///   • Performans        = üretilen / (ideal hız × çalışma süresi)  (ideal hız = planlanan adet / planlanan süre)
///   • Kalite            = (üretilen − fire) / üretilen
///
/// Performans, duruşta geçen süre için üretim BEKLEMEZ (standart OEE tanımı). Böylece duruş iki kez
/// cezalandırılmaz ve OEE = sağlam adet / planlanan süredeki teorik adet olur.
/// Örnek: 480 dk, 20 dk duruş, plan 480, üretim 440, fire 6 → 434 / 480 = %90,4.
///
/// Birden fazla vardiyanın OEE'si, yüzdelerin ortalaması alınarak DEĞİL, süre ve adetler
/// toplanıp formüle tek seferde verilerek hesaplanır. (Yüzdelerin ortalaması kısa ya da
/// düşük hacimli vardiyalara gereğinden fazla ağırlık verir.)
/// </summary>
public static class OeeCalculator
{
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
        var performance = capacity > 0 ? Math.Clamp(produced / capacity * 100.0, 0.0, 100.0) : 0.0;
        var quality = produced > 0 ? (produced - scrap) / (double)produced * 100.0 : 0.0;
        var oee = availability / 100.0 * (performance / 100.0) * (quality / 100.0) * 100.0;

        return new OeeBreakdown(
            Math.Round(availability, 1),
            Math.Round(performance, 1),
            Math.Round(quality, 1),
            Math.Round(oee, 1));
    }
}
