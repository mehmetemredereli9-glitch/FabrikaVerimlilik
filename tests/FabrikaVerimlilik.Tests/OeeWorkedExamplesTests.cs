using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

/// <summary>
/// OEE formülü elle hesaplanmış örneklerle. Her örneğin hesabı yorumda adım adım yazılı; sonuç bir hesap makinesiyle
/// doğrulanabilir. Formül: OEE = Kullanılabilirlik × Performans × Kalite (standart tanım, duruş iki kez cezalandırılmaz).
/// </summary>
public class OeeWorkedExamplesTests
{
    private static void AssertOee(OeeBreakdown r, double a, double p, double q, double oee)
    {
        Assert.Equal(a, r.Availability, precision: 1);
        Assert.Equal(p, r.Performance, precision: 1);
        Assert.Equal(q, r.Quality, precision: 1);
        Assert.Equal(oee, r.Oee, precision: 1);
    }

    [Fact]
    public void TextbookShift()
    {
        // 480 dk vardiya, 47 dk duruş, ideal hız 1 adet/dk (plan 480), 400 üretim, 8 fire
        // Kullanılabilirlik = (480 − 47) / 480          = 433 / 480 = %90,2
        // Performans        = 400 / (480 × 433 / 480)  = 400 / 433 = %92,4
        // Kalite            = (400 − 8) / 400          = 392 / 400 = %98,0
        // OEE               = 0,9021 × 0,9238 × 0,98   = %81,7   (= sağlam 392 / teorik 480)
        AssertOee(OeeCalculator.Calculate(480, 47, 480, 400, 8), 90.2, 92.4, 98.0, 81.7);
    }

    [Fact]
    public void ReadmeExample_GoodUnitsOverTheoreticalUnits()
    {
        // README örneği: 480 dk, 20 dk duruş, plan 480, üretim 440, fire 6 → OEE = 434 / 480 = %90,4
        // Kullanılabilirlik 460/480 = %95,8 • Performans 440/460 = %95,7 • Kalite 434/440 = %98,6
        AssertOee(OeeCalculator.Calculate(480, 20, 480, 440, 6), 95.8, 95.7, 98.6, 90.4);
    }

    [Fact]
    public void SlowerIdealRate_OnlyChangesPerformance()
    {
        // Hat hedefi saatte 45 adet → 8 saatte 360. 30 dk duruş, 300 üretim, 0 fire.
        // Kullanılabilirlik 450/480 = %93,8 • Kapasite 360 × 450/480 = 337,5 → Performans 300/337,5 = %88,9
        // Kalite %100 • OEE 0,9375 × 0,8889 × 1 = %83,3 (= 300 / 360)
        AssertOee(OeeCalculator.Calculate(480, 30, 360, 300, 0), 93.8, 88.9, 100.0, 83.3);
    }

    [Fact]
    public void PerfectShift_Is100()
    {
        AssertOee(OeeCalculator.Calculate(480, 0, 480, 480, 0), 100, 100, 100, 100);
    }

    [Fact]
    public void LineDownAllShift_IsZero_NotAnError()
    {
        AssertOee(OeeCalculator.Calculate(480, 480, 480, 0, 0), 0, 0, 0, 0);
    }

    [Fact]
    public void ProducingAboveIdealRate_IsNotCapped_ButFlaggedSuspect()
    {
        // Hedef yanlış (düşük) girilmiş: 480 kapasiteye 520 üretim → 520/480 = %108,3, kırpılmaz, şüpheli işaretlenir.
        var r = OeeCalculator.Calculate(480, 0, 480, 520, 0);
        Assert.Equal(108.3, r.Performance);
        Assert.Equal(108.3, r.Oee);
        Assert.True(r.Suspect);
        Assert.False(OeeCalculator.Calculate(480, 0, 480, 480, 0).Suspect);
    }

    [Fact]
    public void BreakAndPlannedStop_AreRemovedFromPlannedTime()
    {
        // 480 − 30 mola − 60 planlı bakım = 390 dk. İdeal çevrim 60 sn → ideal 390 adet. 39 dk arıza, 300 üretim, 6 fire.
        // Kullanılabilirlik 351/390 = %90,0 • Performans 300/351 = %85,5 • Kalite 294/300 = %98,0 • OEE 294/390 = %75,4
        AssertOee(OeeCalculator.Calculate(390, 39, 390, 300, 6), 90.0, 85.5, 98.0, 75.4);
    }

    [Theory]
    [InlineData(-10, 0)]   // negatif duruş 0 sayılır
    [InlineData(999, 480)] // vardiyadan uzun duruş vardiya kadar sayılır
    public void Downtime_IsClampedToTheShift(int downtime, int effective)
    {
        Assert.Equal(OeeCalculator.Calculate(480, effective, 480, 400, 0), OeeCalculator.Calculate(480, downtime, 480, 400, 0));
    }

    [Fact]
    public void ScrapAboveProduction_IsClamped()
    {
        Assert.Equal(0, OeeCalculator.Calculate(480, 0, 480, 100, 150).Quality);
    }

    [Fact]
    public void PeriodTotals_AreWeightedByVolume_NotAveragedPercentages()
    {
        // A = 480 dk tam verimli vardiya (OEE %100), C = 60 dk'lık kısa vardiya: 30 dk duruş, plan 60, üretim 15 (OEE %25).
        // Yüzdelerin ortalaması (100 + 25) / 2 = %62,5 olurdu: 1 saatlik vardiyaya 8 saatlik vardiya kadar ağırlık verir.
        // Doğrusu toplamlardan: 540 dk, 30 dk duruş, plan 540, üretim 495 → sağlam 495 / teorik 540 = %91,7
        var a = OeeCalculator.Calculate(480, 0, 480, 480, 0);
        var c = OeeCalculator.Calculate(60, 30, 60, 15, 0);
        Assert.Equal(62.5, (a.Oee + c.Oee) / 2, precision: 1);
        Assert.Equal(91.7, OeeCalculator.Calculate(540, 30, 540, 495, 0).Oee, precision: 1);
    }
}
