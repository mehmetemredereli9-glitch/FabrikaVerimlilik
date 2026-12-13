namespace FabrikaVerimlilik.Services;

/// <summary>Kontrol kartının bir noktası. Değer ve limitler yüzde; <see cref="Rules"/> ihlal edilen Western Electric kuralları.</summary>
public sealed record SpcPoint(string Label, double Value, double Ucl, double Lcl, IReadOnlyList<string> Rules)
{
    public bool OutOfControl => Rules.Count > 0;
}

/// <summary>
/// Kontrol kartı. <see cref="Frozen"/>: merkez ve sigma aşama I döneminde sabitlendi (aşama II izleme).
/// p-kartında limitler noktaya göre değişir; kart düzeyindeki Ucl / Lcl ortalama örnek büyüklüğü içindir.
/// </summary>
public sealed record SpcChart(double Mean, double Sigma, double Ucl, double Lcl, IReadOnlyList<SpcPoint> Points, bool Frozen = false)
{
    public int OutCount => Points.Count(p => p.OutOfControl);
}

/// <summary>İstatistiksel süreç kontrolü: I kartı (OEE), p kartı (fire oranı) ve Western Electric kuralları.</summary>
public static class Spc
{
    public const string Rule1 = "K1: 3σ dışında";
    public const string Rule2 = "K2: 3 noktanın 2'si 2σ dışında";
    public const string Rule3 = "K3: 5 noktanın 4'ü 1σ dışında";
    public const string Rule4 = "K4: 8 nokta ortalamanın aynı tarafında";

    /// <summary>
    /// Western Electric kuralları. <paramref name="z"/>: her noktanın merkezden uzaklığı (sigma cinsinden), zaman
    /// sırasıyla. İhlal, deseni tamamlayan noktaya yazılır; K2 - K4 her tarafı ayrı sayar.
    /// </summary>
    public static IReadOnlyList<string>[] WesternElectric(IReadOnlyList<double> z)
    {
        var result = new IReadOnlyList<string>[z.Count];
        for (var i = 0; i < z.Count; i++)
        {
            var rules = new List<string>();
            var side = Math.Sign(z[i]);
            bool Run(int window, int needed, double limit) =>
                side * z[i] > limit && Enumerable.Range(Math.Max(0, i - window + 1), Math.Min(window, i + 1))
                    .Count(j => side * z[j] > limit) >= needed;

            if (Math.Abs(z[i]) > 3) rules.Add(Rule1);
            if (side != 0)
            {
                if (Run(3, 2, 2)) rules.Add(Rule2);
                if (Run(5, 4, 1)) rules.Add(Rule3);
                if (Run(8, 8, 0)) rules.Add(Rule4);
            }
            result[i] = rules;
        }
        return result;
    }

    /// <summary>
    /// Tekil değer (I) kartının aşama I tahmini. σ, ardışık farkların ortalamasından (MR̄ / 1,128): tüm verinin standart
    /// sapması kullanılsaydı süreçteki sıçramalar limitleri genişletip kendilerini gizlerdi. İkiden az noktada null.
    /// </summary>
    public static (double Mean, double Sigma)? Estimate(IReadOnlyList<double> values) => values.Count < 2
        ? null
        : (values.Average(), Enumerable.Range(1, values.Count - 1).Average(i => Math.Abs(values[i] - values[i - 1])) / 1.128);

    /// <summary>I kartı. <paramref name="baseline"/> verilirse limitler ondan alınır (aşama II), yoksa seriden.</summary>
    public static SpcChart? Individuals(IReadOnlyList<(string Label, double Value)> series, (double Mean, double Sigma)? baseline = null)
    {
        if (series.Count == 0 || (baseline ?? Estimate(series.Select(p => p.Value).ToList())) is not var (mean, sigma))
            return null;

        // Değerler yüzde olduğu için çizilen limitler 0'ın altına inmez. Üst sınır 100'de kırpılır; performans
        // %100'ü aşan (şüpheli) vardiyalar OEE'yi 100'ün üstüne taşıyabilir ve limit dışı görünür.
        var ucl = Math.Min(100, mean + 3 * sigma);
        var lcl = Math.Max(0, mean - 3 * sigma);
        var rules = WesternElectric(series.Select(p => Z(p.Value, mean, sigma)).ToList());
        return new SpcChart(mean, sigma, ucl, lcl,
            series.Select((p, i) => new SpcPoint(p.Label, p.Value, ucl, lcl, rules[i])).ToList(), baseline is not null);
    }

    /// <summary>
    /// p kartı: her örnekte p = np / n (fire / üretilen), limitler p̄ ± 3·√(p̄(1−p̄)/n). n büyüdükçe limitler daralır.
    /// <paramref name="baselineRate"/> verilirse p̄ o (aşama II, oran 0-1), yoksa serinin toplamlarından.
    /// </summary>
    public static SpcChart? PChart(IReadOnlyList<(string Label, int Defects, int Units)> series, double? baselineRate = null)
    {
        var samples = series.Where(s => s.Units > 0).ToList();
        if (samples.Count == 0 || (baselineRate is null && samples.Count < 2))
            return null;

        var p = baselineRate ?? samples.Sum(s => (double)s.Defects) / samples.Sum(s => (double)s.Units);
        double SigmaFor(double n) => Math.Sqrt(Math.Max(0, p * (1 - p)) / n);

        var z = samples.Select(s => Z(s.Defects / (double)s.Units, p, SigmaFor(s.Units))).ToList();
        var rules = WesternElectric(z);
        var points = samples.Select((s, i) => new SpcPoint(s.Label, Math.Round(s.Defects * 100.0 / s.Units, 2),
            Math.Min(1, p + 3 * SigmaFor(s.Units)) * 100, Math.Max(0, p - 3 * SigmaFor(s.Units)) * 100, rules[i])).ToList();

        var sigma = SigmaFor(samples.Average(s => (double)s.Units));
        return new SpcChart(p * 100, sigma * 100, Math.Min(1, p + 3 * sigma) * 100, Math.Max(0, p - 3 * sigma) * 100,
            points, baselineRate is not null);
    }

    private static double Z(double value, double mean, double sigma) =>
        sigma > 1e-12 ? (value - mean) / sigma
        : Math.Abs(value - mean) < 1e-12 ? 0 : value > mean ? double.PositiveInfinity : double.NegativeInfinity;
}
