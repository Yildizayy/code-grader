using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>Bir öğrencinin tek bir sorudaki sonucu (Sonuçlar, Raporlar ve Kod Karşılaştırma ekranları ortak kullanır).</summary>
public class QuestionOutcome
{
    public Question Question { get; init; } = null!;
    public Answer? Answer { get; init; }

    /// <summary>Sorudan alınan puan oranı (0.0 - 1.0). ScoringService ile aynı formül.</summary>
    public double Fraction { get; init; }
    public bool IsEmpty { get; init; }
    /// <summary>Raporlarda "doğru" sayılır mı? Çoktan seçmeli: doğru şık; klasik: benzerlik ≥ %50; kodlama: tüm testler geçti.</summary>
    public bool IsCorrect { get; init; }

    // Kodlama sorusu ayrıntıları (değerlendirme motorunun ürettiği sonuçlar)
    public bool HasEvaluation { get; init; }
    public bool Compiled { get; init; }
    public string CompilerOutput { get; init; } = "";
    public int PassedTests { get; init; }
    public int TotalTests { get; init; }
    public double TestRatio => TotalTests == 0 ? 0 : (double)PassedTests / TotalTests;
    public string MeasuredTime { get; init; } = ComplexityClasses.NotMeasured;
    public string MeasuredSpace { get; init; } = ComplexityClasses.NotMeasured;
    public bool? TimeMatch { get; init; }
    public bool? SpaceMatch { get; init; }
    /// <summary>Ölçülen en yüksek bellek kullanımı (bayt); ölçülmediyse null.</summary>
    public long? PeakMemory { get; init; }
    /// <summary>En uzun süren testin çalışma süresi (ms); ölçülmediyse null.</summary>
    public long? RunTimeMs { get; init; }
}

/// <summary>Sınav gönderimlerini soru bazında çözümleyen yardımcılar.</summary>
public static class ExamAnalysis
{
    public const double ClassicCorrectThreshold = 0.5;

    public static QuestionOutcome Evaluate(Question q, Answer? a, ScoreWeights? weights)
    {
        var w = weights ?? AppServices.Weights;

        switch (q.Type)
        {
            case QuestionType.MultipleChoice:
            {
                bool empty = a == null || a.SelectedOptionIndex < 0;
                bool correct = !empty && a!.SelectedOptionIndex == q.CorrectOptionIndex;
                return new QuestionOutcome { Question = q, Answer = a, IsEmpty = empty, IsCorrect = correct, Fraction = correct ? 1 : 0 };
            }

            case QuestionType.Classic:
            {
                bool empty = a == null || string.IsNullOrWhiteSpace(a.Text);
                string effectiveKey = !string.IsNullOrWhiteSpace(q.AnswerKey) ? q.AnswerKey : (a?.AnswerKey ?? "");
                double sim = empty ? 0 : ScoringService.CalculateClassicScoreStatic(a!.Text, effectiveKey);
                return new QuestionOutcome { Question = q, Answer = a, IsEmpty = empty, Fraction = sim, IsCorrect = sim >= ClassicCorrectThreshold };
            }

            default: // Coding
            {
                bool empty = a == null || ScoringService.IsBlankCodingAnswer(q, a.Code);
                if (empty)
                    return new QuestionOutcome { Question = q, Answer = a, IsEmpty = true, TotalTests = q.TestCases.Count };

                var ev = a?.Evaluation;
                if (ev == null)
                    return new QuestionOutcome { Question = q, Answer = a, IsEmpty = false, TotalTests = q.TestCases.Count };

                string mt = string.IsNullOrWhiteSpace(ev.Complexity?.Time) ? ComplexityClasses.NotMeasured : ev.Complexity!.Time;
                string ms = string.IsNullOrWhiteSpace(ev.Complexity?.Space) ? ComplexityClasses.NotMeasured : ev.Complexity!.Space;
                bool? tm = ComplexityClasses.Matches(mt, q.ExpectedTimeComplexity);
                bool? sm = ComplexityClasses.Matches(ms, q.ExpectedSpaceComplexity);

                return new QuestionOutcome
                {
                    Question = q,
                    Answer = a,
                    IsEmpty = false,
                    HasEvaluation = true,
                    Compiled = ev.Compiled,
                    CompilerOutput = ev.CompilerOutput ?? "",
                    PassedTests = ev.PassedTests,
                    TotalTests = ev.TotalTests,
                    MeasuredTime = mt,
                    MeasuredSpace = ms,
                    TimeMatch = tm,
                    SpaceMatch = sm,
                    PeakMemory = ev.PeakMemory,
                    RunTimeMs = ev.RunTimeMs,
                    Fraction = ScoringService.CalculateCodingScore(q, ev, w, a?.Code),
                    IsCorrect = ev.Compiled && ev.TotalTests > 0 && ev.PassedTests == ev.TotalTests
                };
            }
        }
    }

    /// <summary>Sınavın sorularını sırasıyla getirir (silinmiş sorular atlanır).</summary>
    public static List<Question> QuestionsOf(Exam exam, IReadOnlyDictionary<int, Question> questionsById)
        => exam.QuestionIds.Where(questionsById.ContainsKey).Select(id => questionsById[id]).ToList();

    public static string TypeLabel(QuestionType t) => t switch
    {
        QuestionType.MultipleChoice => "Çoktan Seçmeli",
        QuestionType.Classic => "Klasik",
        _ => "Kodlama"
    };

    public static string MatchText(bool? match) => match switch
    {
        true => "✓ Uyumlu",
        false => "✗ Uyumsuz",
        null => "— Ölçülmedi"
    };

    // Rozet renkleri (temadaki tint/ana renklerle aynı)
    public static string MatchBackground(bool? match) => match switch { true => "#FFD3EEDD", false => "#FFF3D9D9", null => "#FFDEE4EB" };
    public static string MatchForeground(bool? match) => match switch { true => "#FF1E8A4F", false => "#FFC73B3B", null => "#FF556275" };

    public static string DisplayMemory(long? bytes) => bytes switch
    {
        null or <= 0 => "—",
        < 1024 * 1024 => $"{bytes.Value / 1024.0:0.#} KB",
        _ => $"{bytes.Value / (1024.0 * 1024.0):0.##} MB"
    };

    public static string DisplayRunTime(double? ms) => ms == null ? "—" : $"{ms.Value:0} ms";

    public static string DisplayComplexity(string? value)
        => ComplexityClasses.IsMeasured(value) ? value!.Trim() : "Ölçülmedi";
}
