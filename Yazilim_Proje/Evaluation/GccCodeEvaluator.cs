using System.Text;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Evaluation;

/// <summary>
/// <see cref="ICodeEvaluator"/> arayüzünün gerçek GCC tabanlı implementasyonu.
/// Akış: Boş kod kontrolü → <see cref="GccCompilerService"/> ile izole derleme →
/// <see cref="ProcessRunner"/> ile timeout'lu test senaryosu yürütme →
/// <see cref="ComplexityAnalyzer"/> ile zaman/bellek karmaşıklığı ve tepe bellek analizi →
/// <c>finally</c> bloğunda geçici klasör temizliği.
/// </summary>
public sealed class GccCodeEvaluator : ICodeEvaluator
{
    private const int MaxSummaryBytes = 16 * 1024;
    private const int OutputPreviewMaxLength = 80;

    private readonly GccCompilerService _compiler;
    private readonly ProcessRunner _runner;
    private readonly ComplexityAnalyzer _complexityAnalyzer;
    private readonly GrowthAnalyzer _growthAnalyzer;
    private readonly int _testTimeoutMs;
    private readonly bool _requireSandbox;

    public GccCodeEvaluator(
        GccCompilerService? compiler = null,
        ProcessRunner? runner = null,
        ComplexityAnalyzer? complexityAnalyzer = null,
        int testTimeoutMs = ProcessRunner.DefaultTimeoutMs,
        bool requireSandbox = false)
    {
        _requireSandbox = requireSandbox;
        _compiler = compiler ?? new GccCompilerService();
        _runner = runner ?? new ProcessRunner();
        _complexityAnalyzer = complexityAnalyzer ?? new ComplexityAnalyzer();
        _growthAnalyzer = new GrowthAnalyzer(_runner);
        _testTimeoutMs = testTimeoutMs > 0 ? testTimeoutMs : ProcessRunner.DefaultTimeoutMs;
    }

    /// <summary>
    /// Öğrenci C kodunu derler, sorunun tüm test senaryolarında çalıştırır,
    /// zaman/bellek karmaşıklığı ile tepe bellek kullanımını hesaplar.
    /// </summary>
    public Task<EvaluationResult> EvaluateAsync(string cCode, Question question)
        => EvaluateAsync(cCode, question, CancellationToken.None);

    /// <summary>
    /// İptal belirteci (<see cref="CancellationToken"/>) destekli değerlendirme akışı.
    /// </summary>
    public async Task<EvaluationResult> EvaluateAsync(
        string cCode,
        Question question,
        CancellationToken cancellationToken)
    {
        var testCases = question?.TestCases ?? new List<TestCase>();

        if (string.IsNullOrWhiteSpace(cCode))
        {
            return new EvaluationResult
            {
                Compiled = false,
                CompilerOutput = "Hata: Derlenecek C kodu boş olamaz.",
                PassedTests = 0,
                TotalTests = testCases.Count,
                Complexity = new ComplexityResult
                {
                    Time = ComplexityAnalyzer.Unknown,
                    Space = ComplexityAnalyzer.Unknown
                },
                PeakMemory = null
            };
        }

        CompilationResult compileResult = await _compiler.CompileAsync(cCode, cancellationToken).ConfigureAwait(false);
        try
        {
            if (!compileResult.Success)
            {
                return new EvaluationResult
                {
                    Compiled = false,
                    CompilerOutput = string.IsNullOrWhiteSpace(compileResult.CompilerOutput)
                        ? "Derleme başarısız oldu."
                        : compileResult.CompilerOutput,
                    PassedTests = 0,
                    TotalTests = testCases.Count,
                    Complexity = new ComplexityResult
                    {
                        Time = ComplexityAnalyzer.Unknown,
                        Space = ComplexityAnalyzer.Unknown
                    },
                    PeakMemory = null
                };
            }

            if (_requireSandbox && !compileResult.IsSandboxed)
                throw new InvalidOperationException("Kısıtlı çalıştırma ortamı kurulamadığı için öğrenci kodu çalıştırılmadı.");

            var runResults = new List<TestCaseRunResult>(testCases.Count);
            for (int i = 0; i < testCases.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var tc = testCases[i];

                TestCaseRunResult runResult = await _runner.RunTestCaseAsync(
                    compileResult.ExecutablePath,
                    compileResult.WorkingDirectory,
                    tc.Input ?? string.Empty,
                    tc.ExpectedOutput ?? string.Empty,
                    testIndex: i + 1,
                    timeoutMs: _testTimeoutMs,
                    cancellationToken: cancellationToken).ConfigureAwait(false);

                runResults.Add(runResult);
            }

            int passedTests = runResults.Count(r => r.Passed);

            // Hiçbir testi geçemeyen kodda (sonsuz döngü vb.) büyüme ölçmenin anlamı yok
            GrowthReport growth = GrowthReport.None;
            if (passedTests > 0 &&
                await _compiler.CompileForMeasurementAsync(compileResult.WorkingDirectory, cancellationToken).ConfigureAwait(false) is { } measuredExe)
            {
                growth = await _growthAnalyzer.MeasureAsync(measuredExe, compileResult.WorkingDirectory, testCases, cancellationToken).ConfigureAwait(false);
            }

            ComplexityAnalysisReport analysis = _complexityAnalyzer.Analyze(cCode, runResults, growth);
            string summaryOutput = BuildSummaryOutput(compileResult, runResults, analysis);

            return new EvaluationResult
            {
                Compiled = true,
                CompilerOutput = summaryOutput,
                PassedTests = passedTests,
                TotalTests = testCases.Count,
                Complexity = new ComplexityResult
                {
                    Time = analysis.Complexity.Time ?? ComplexityAnalyzer.Unknown,
                    Space = analysis.Complexity.Space ?? ComplexityAnalyzer.Unknown
                },
                PeakMemory = analysis.PeakMemoryBytes,
                RunTimeMs = runResults.Count == 0 ? null : runResults.Max(r => r.ElapsedMs)
            };
        }
        finally
        {
            _compiler.Cleanup(compileResult.WorkingDirectory);
        }
    }

    private static string BuildSummaryOutput(
        CompilationResult compileResult,
        IReadOnlyList<TestCaseRunResult> runResults,
        ComplexityAnalysisReport analysis)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Derleme başarılı ({compileResult.DurationMs} ms).");

        if (!string.IsNullOrWhiteSpace(compileResult.CompilerOutput))
        {
            sb.AppendLine("Derleyici uyarıları:");
            sb.AppendLine(compileResult.CompilerOutput.Trim());
        }

        if (runResults.Count == 0)
        {
            sb.AppendLine("Bu soru için tanımlı test senaryosu bulunmuyor.");
        }
        else
        {
            foreach (var r in runResults)
            {
                string memText = r.PeakMemoryBytes > 0 ? $", {FormatMemory(r.PeakMemoryBytes)}" : string.Empty;

                if (r.Passed)
                {
                    sb.AppendLine($"Test #{r.TestIndex}: GEÇTİ ({r.ElapsedMs} ms{memText})");
                }
                else if (r.TimedOut)
                {
                    sb.AppendLine($"Test #{r.TestIndex}: ZAMAN AŞIMI ({r.ElapsedMs} ms{memText}) — {r.ErrorDetail}");
                }
                else if (r.RuntimeError)
                {
                    sb.AppendLine($"Test #{r.TestIndex}: ÇALIŞMA ZAMANI HATASI ({r.ElapsedMs} ms{memText}) — {r.ErrorDetail}");
                }
                else
                {
                    string expectedPreview = FormatPreview(r.ExpectedOutput);
                    string actualPreview = FormatPreview(r.ActualOutput);
                    sb.AppendLine($"Test #{r.TestIndex}: BAŞARISIZ ({r.ElapsedMs} ms{memText}) | Beklenen: \"{expectedPreview}\" | Alınan: \"{actualPreview}\"");
                }
            }
        }

        string peakText = analysis.PeakMemoryBytes.HasValue
            ? $" | Tepe Bellek: {FormatMemory(analysis.PeakMemoryBytes.Value)}"
            : string.Empty;
        sb.Append($"Karmaşıklık: Zaman={analysis.Complexity.Time}, Bellek={analysis.Complexity.Space}{peakText}");

        return TruncateToMaxBytes(sb.ToString(), MaxSummaryBytes);
    }

    private static string FormatPreview(string text)
    {
        if (string.IsNullOrEmpty(text))
            return "(boş)";

        string singleLine = text.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal)
            .Trim();

        if (singleLine.Length <= OutputPreviewMaxLength)
            return singleLine;

        return singleLine[..OutputPreviewMaxLength] + "...";
    }

    private static string FormatMemory(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    private static string TruncateToMaxBytes(string text, int maxBytes)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= maxBytes)
            return text;

        const string notice = "\n... [Özet çıktısı 16 KB sınırını aştığı için kısaltıldı]";
        byte[] noticeBytes = Encoding.UTF8.GetBytes(notice);
        int cutLength = Math.Max(0, maxBytes - noticeBytes.Length);
        while (cutLength > 0 && (bytes[cutLength] & 0b1100_0000) == 0b1000_0000)
        {
            cutLength--;
        }

        return Encoding.UTF8.GetString(bytes, 0, cutLength).TrimEnd() + notice;
    }
}
