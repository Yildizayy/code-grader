using System.Globalization;
using ProgLab.Models;

namespace ProgLab.Evaluation;

/// <summary>Büyüyen girdilerle yapılan ölçümün sonucu. Ölçüm yapılamadıysa alanlar null kalır.</summary>
public sealed record GrowthReport
{
    /// <summary>Sürenin n'e göre derecesi (1 = doğrusal, 2 = karesel, 3 = kübik).</summary>
    public int? TimeDegree { get; init; }

    /// <summary>Süre n arttıkça katlanarak büyüyor (O(2^n)).</summary>
    public bool IsExponential { get; init; }

    /// <summary>Belleğin n'e göre derecesi (0 = artmıyor).</summary>
    public int? SpaceDegree { get; init; }

    public static GrowthReport None { get; } = new();
}

/// <summary>
/// Öğrenci programını giderek büyüyen, otomatik üretilmiş girdilerle çalıştırıp zaman ve bellek
/// büyümesini ölçer. Girdi biçimi sorunun test senaryolarından çıkarılır; tanınmayan biçimde ölçüm
/// yapılmaz ve yalnızca statik analiz kullanılır. Bu çalıştırmalar test sonucunu ETKİLEMEZ.
/// Süre, duvar saati yerine sürecin harcadığı işlemci çevrimiyle ölçülür (başka programlardan az etkilenir).
/// </summary>
public sealed class GrowthAnalyzer
{
    private const int RunTimeoutMs = 1200;
    private static readonly TimeSpan TotalBudget = TimeSpan.FromSeconds(4);

    private const double MinSignificantCycles = 25e6; // ~10 ms; altı süreç başlatma gürültüsü
    private const double SlowRunCycles = 1.0e9;       // ~0,3-0,4 sn; daha büyük n denemeye gerek yok
    private const long MinMemoryGrowth = 512 * 1024;

    internal enum InputShape { Unknown, SingleNumber, NumberList, SquareMatrix }

    internal sealed record InputFormat(InputShape Shape, int Trailing = 0, int Matrices = 1, bool Sorted = false);

    private sealed record Sample(double N, double Cycles, long Memory);

    private readonly ProcessRunner _runner;

    public GrowthAnalyzer(ProcessRunner runner) => _runner = runner;

    public async Task<GrowthReport> MeasureAsync(
        string executablePath, string workingDirectory, IReadOnlyList<TestCase> testCases, CancellationToken ct)
    {
        InputFormat format = InferFormat(testCases);
        if (format.Shape == InputShape.Unknown)
            return GrowthReport.None;

        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TotalBudget);

        try
        {
            async Task<Sample?> Run(long n)
            {
                var r = await _runner.RunTestCaseAsync(executablePath, workingDirectory, BuildInput(format, n), "",
                    timeoutMs: RunTimeoutMs, cancellationToken: budget.Token).ConfigureAwait(false);
                // Çöken (ör. sabit boyutlu dizisi taşan) veya süresi dolan çalıştırma ölçüme katılmaz
                return r.TimedOut || r.RuntimeError || r.CpuCycles <= 0 ? null : new Sample(n, r.CpuCycles, r.PeakCommitBytes);
            }

            // Süreç başlatmanın sabit maliyeti: en küçük girdiyle birkaç çalıştırmanın en azı
            long smallest = format.Shape == InputShape.SingleNumber ? 3 : 2;
            Sample? baseline = null;
            for (int i = 0; i < 3; i++)
            {
                if (await Run(smallest).ConfigureAwait(false) is { } s && (baseline == null || s.Cycles < baseline.Cycles))
                    baseline = s;
            }
            if (baseline == null)
                return GrowthReport.None;

            if (format.Shape == InputShape.SingleNumber && await IsExponentialAsync(Run, baseline).ConfigureAwait(false))
                return new GrowthReport { IsExponential = true };

            var samples = new List<Sample>();
            try
            {
                foreach (long n in Sizes(format.Shape))
                {
                    if (await Run(n).ConfigureAwait(false) is not { } s)
                        break;

                    samples.Add(s with { Cycles = s.Cycles - baseline.Cycles });
                    if (samples[^1].Cycles > SlowRunCycles)
                        break;
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                // Süre bütçesi doldu: eldeki örneklerle devam
            }

            return new GrowthReport { TimeDegree = FitTime(samples), SpaceDegree = FitSpace(samples, baseline) };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return GrowthReport.None;
        }
    }

    /// <summary>Katlanarak büyüyen programlarda n'i ikiye katlamak hemen zaman aşımına düşer; n küçük adımlarla artırılır.</summary>
    private static async Task<bool> IsExponentialAsync(Func<long, Task<Sample?>> run, Sample baseline)
    {
        double previous = 0;
        int steepSteps = 0;
        for (long n = 10; n <= 45; n += 5)
        {
            if (await run(n).ConfigureAwait(false) is not { } s)
                break;

            double cost = s.Cycles - baseline.Cycles;
            // n 5 arttığında O(2^n) ~32 kat, Fibonacci ~11 kat büyür; n^3 ise bu aralıkta en fazla 2-3 kat
            if (previous >= MinSignificantCycles / 10 && cost >= previous * 5)
                steepSteps++;
            else if (previous >= MinSignificantCycles)
                return false;

            if (cost > SlowRunCycles)
                break;
            previous = cost;
        }
        return steepSteps >= 2;
    }

    private static int? FitTime(List<Sample> samples)
    {
        var significant = samples.Where(s => s.Cycles >= MinSignificantCycles).ToList();
        if (significant.Count < 2)
            return null;

        var tail = significant.TakeLast(3).ToList();
        if (tail[^1].N / tail[0].N < 1.9)
            return null;

        return Slope(tail.Select(s => (s.N, s.Cycles))) switch
        {
            >= 0.75 and <= 1.4 => 1,
            >= 1.65 and <= 2.35 => 2,
            >= 2.6 and <= 3.4 => 3,
            _ => null // arada kalan değerlerde karar statik analize bırakılır
        };
    }

    private static int? FitSpace(List<Sample> samples, Sample baseline)
    {
        if (samples.Count < 3)
            return null;

        var growing = samples
            .Select(s => (s.N, Cost: (double)(s.Memory - baseline.Memory)))
            .Where(s => s.Cost >= MinMemoryGrowth)
            .TakeLast(3)
            .ToList();

        // Yüz binlik girdide bile bellek artmıyorsa sabittir
        if (growing.Count == 0)
            return samples[^1].N >= 200_000 ? 0 : null;

        if (growing.Count < 2)
            return null;

        return Slope(growing) switch
        {
            >= 0.7 and <= 1.3 => 1,
            >= 1.7 and <= 2.3 => 2,
            _ => null
        };
    }

    /// <summary>log(maliyet) - log(n) doğrusunun eğimi, yani büyümenin derecesi.</summary>
    private static double Slope(IEnumerable<(double N, double Cost)> points)
    {
        var p = points.Select(x => (X: Math.Log(x.N), Y: Math.Log(x.Cost))).ToList();
        double mx = p.Average(a => a.X), my = p.Average(a => a.Y);
        return p.Sum(a => (a.X - mx) * (a.Y - my)) / p.Sum(a => (a.X - mx) * (a.X - mx));
    }

    private static IEnumerable<long> Sizes(InputShape shape) => shape switch
    {
        // Tek sayılarda asal kullanılır: "asal mı" gibi sorularda döngü erken kesilmesin
        InputShape.SingleNumber => Enumerable.Range(5, 12).Select(i => NextPrime(1L << (2 * i - 2 > 30 ? 30 : 2 * i - 2))).Distinct(),
        InputShape.SquareMatrix => new long[] { 32, 64, 128, 256, 512 },
        _ => Enumerable.Range(8, 11).Select(i => 1L << i) // 256 ... 262144
    };

    private static long NextPrime(long n)
    {
        for (n |= 1; ; n += 2)
        {
            bool prime = true;
            for (long d = 3; d * d <= n && prime; d += 2)
                prime = n % d != 0;
            if (prime) return n;
        }
    }

    // ------------------------------------------------------------------
    // Girdi biçimi
    // ------------------------------------------------------------------

    /// <summary>Bütün test senaryolarının uyduğu tek biçimi bulur; emin olunamazsa Unknown.</summary>
    internal static InputFormat InferFormat(IReadOnlyList<TestCase> testCases)
    {
        var unknown = new InputFormat(InputShape.Unknown);
        var cases = new List<long[]>();
        foreach (var tc in testCases)
        {
            var tokens = (tc.Input ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            var values = new long[tokens.Length];
            for (int i = 0; i < tokens.Length; i++)
            {
                if (!long.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]))
                    return unknown;
            }
            if (values.Length == 0)
                return unknown;
            cases.Add(values);
        }
        if (cases.Count == 0)
            return unknown;

        if (cases.All(v => v.Length == 1))
            return new InputFormat(InputShape.SingleNumber);

        if (cases.Any(v => v[0] < 1 || v[0] > 100_000))
            return unknown;

        var matches = new List<InputFormat>();
        for (int trailing = 0; trailing <= 2; trailing++)
        {
            if (cases.All(v => v.Length - 1 == v[0] + trailing))
                matches.Add(new InputFormat(InputShape.NumberList, trailing,
                    Sorted: cases.All(v => v.Skip(1).Take((int)v[0]).Zip(v.Skip(2).Take((int)v[0] - 1)).All(p => p.First <= p.Second))));
        }
        for (int matrices = 1; matrices <= 2; matrices++)
        {
            if (cases.All(v => v.Length - 1 == v[0] * v[0] * matrices))
                matches.Add(new InputFormat(InputShape.SquareMatrix, Matrices: matrices));
        }

        return matches.Count == 1 ? matches[0] : unknown;
    }

    internal static string BuildInput(InputFormat format, long n)
    {
        if (format.Shape == InputShape.SingleNumber)
            return n.ToString(CultureInfo.InvariantCulture) + "\n";

        long count = format.Shape == InputShape.SquareMatrix ? n * n * format.Matrices : n;
        var rnd = new Random(12345); // her seferinde aynı girdi
        var sb = new System.Text.StringBuilder((int)Math.Min(count * 5 + 32, int.MaxValue / 2));
        sb.Append(n).Append('\n');
        for (long i = 0; i < count; i++)
        {
            long value = format.Shape == InputShape.SquareMatrix ? rnd.Next(1, 10)
                : format.Sorted ? i + 1
                : rnd.Next(1, 10_000);
            sb.Append(value).Append(' ');
        }
        // Dizinin ardındaki değer genelde aranan sayıdır: dizide olmayan bir değer en kötü durumu verir
        for (int i = 0; i < format.Trailing; i++)
            sb.Append('\n').Append(count + 10_000 + i);
        return sb.Append('\n').ToString();
    }
}
