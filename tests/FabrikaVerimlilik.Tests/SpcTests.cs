using FabrikaVerimlilik.Services;

namespace FabrikaVerimlilik.Tests;

/// <summary>Western Electric kuralları (z değerleriyle: merkez 0, sigma 1), p kartı ve kayıp sınıfları.</summary>
public class SpcTests
{
    /// <summary>İhlal eden noktaların sıra numaraları.</summary>
    private static int[] Hits(string rule, params double[] z) =>
        Spc.WesternElectric(z).Select((r, i) => (r, i)).Where(x => x.r.Contains(rule)).Select(x => x.i).ToArray();

    [Fact]
    public void Rule1_OnePointBeyondThreeSigma()
    {
        Assert.Equal([1, 2], Hits(Spc.Rule1, 0, 3.1, -3.2, 3.0));
    }

    [Fact]
    public void Rule2_TwoOfThreeBeyondTwoSigma_SameSideOnly()
    {
        Assert.Equal([2], Hits(Spc.Rule2, 2.5, 0, 2.1));
        Assert.Empty(Hits(Spc.Rule2, 2.5, 0, -2.5));   // karşı taraf sayılmaz
        Assert.Empty(Hits(Spc.Rule2, 2.5, 0, 0, 2.5)); // üçlü pencerenin dışında
    }

    [Fact]
    public void Rule3_FourOfFiveBeyondOneSigma()
    {
        Assert.Equal([4], Hits(Spc.Rule3, -1.2, -1.5, 0, -1.1, -1.3));
        Assert.Empty(Hits(Spc.Rule3, -1.2, 1.5, 0, -1.1, -1.3));
    }

    [Fact]
    public void Rule4_EightOnSameSide()
    {
        Assert.Equal([7, 8], Hits(Spc.Rule4, 0.1, 0.2, 0.3, 0.1, 0.2, 0.3, 0.1, 0.2, 0.3));
        Assert.Empty(Hits(Spc.Rule4, 0.1, 0.2, 0.3, 0, 0.2, 0.3, 0.1, 0.2, 0.3)); // ortalama üstündeki nokta seriyi keser
    }

    [Fact]
    public void PChart_HasVariableLimits()
    {
        // p̄ = (10 + 40) / (100 + 400) = 0,10. n=100: σ = √(0,09/100) = 0,03 → %1 - %19. n=400: σ = 0,015 → %5,5 - %14,5.
        var chart = Spc.PChart([("a", 10, 100), ("b", 40, 400), ("üretim yok", 0, 0)])!;

        Assert.Equal(2, chart.Points.Count);
        Assert.Equal(10, chart.Mean, 6);
        Assert.Equal(19, chart.Points[0].Ucl, 6);
        Assert.Equal(1, chart.Points[0].Lcl, 6);
        Assert.Equal(14.5, chart.Points[1].Ucl, 6);
        Assert.Equal(5.5, chart.Points[1].Lcl, 6);
    }

    [Fact]
    public void FrozenBaseline_JudgesNewPointsAgainstPhaseOneLimits()
    {
        // Aşama I: p̄ = 0,10; yeni nokta 25/100 → z = (0,25 − 0,10) / 0,03 = 5 → K1. Kendi verisinden hesaplansa görünmezdi.
        var p = Spc.PChart([("yeni", 25, 100)], baselineRate: 0.10)!;
        Assert.True(p.Frozen);
        Assert.Contains(Spc.Rule1, p.Points[0].Rules);

        var i = Spc.Individuals([("yeni", 60)], baseline: (80, 5))!;
        Assert.Contains(Spc.Rule1, i.Points[0].Rules);
        Assert.Equal(95, i.Ucl);
    }

    [Theory]
    [InlineData("Rulman arızası", LossClasses.Failure)]
    [InlineData("Sensör hatası", LossClasses.Failure)]
    [InlineData("Neden bildirilmedi (makine)", LossClasses.Failure)]
    [InlineData("Planlı bakım taşması", LossClasses.Planned)]
    [InlineData("Kalıp değişimi uzaması", LossClasses.Planned)]
    [InlineData("Malzeme bekleme (makine)", LossClasses.Organizational)]
    [InlineData("OPERATÖR eksikliği", LossClasses.Organizational)]
    public void Downtime_IsClassifiedFromItsReason(string reason, string expected)
    {
        Assert.Equal(expected, LossClasses.Classify(reason));
    }

    [Fact]
    public void Losses_GroupByLineAndClass()
    {
        var rows = Analytics.Losses([("HAT-01", LossClasses.Failure, 20, false), ("hat-01", LossClasses.Failure, 10, true),
            ("HAT-01", LossClasses.Planned, 45, false)]);

        Assert.Equal(new LossRow("HAT-01", LossClasses.Planned, 1, 45), rows[0]);
        Assert.Equal(new LossRow("HAT-01", LossClasses.Failure, 1, 30), rows[1]);
    }
}
