using System.Globalization;
using ProgLab.Models;

namespace ProgLab.Services;

/// <summary>
/// KİŞİ 3: Otomatik Puanlama Servisi ve Doğrulama Birim Testleri.
/// - Çoktan seçmeli soruları cevap anahtarıyla puanlar
/// - Klasik soruları cevap anahtarındaki anahtar kelime eşleşmesiyle puanlar
/// - Kodlama sorularını test senaryosu, zaman ve bellek karmaşıklığı ağırlıklarıyla puanlar
/// - Soru başına eşit puan veya sınavda tanımlanan soru başına özel puan ağırlığını destekler
/// </summary>
public class ScoringService : IScoringService
{
    private static readonly CultureInfo TrCulture = new("tr-TR");

    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "ve", "ile", "veya", "bir", "bu", "şu", "o", "da", "de", "ki", "için", "gibi", "ise", "ama", "fakat", "ancak", "olarak"
    };

    private static readonly char[] TokenSeparators =
    {
        ' ', '\t', '\r', '\n', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']', '{', '}', '"', '\'', '-', '/', '\\'
    };

    public double Score(Exam exam, IEnumerable<Question> questions, IEnumerable<Answer> answers, ScoreWeights w)
    {
        var qs = questions.ToList();
        if (qs.Count == 0) return 0;

        var answerList = answers?.ToList() ?? new List<Answer>();

        // Soru başına puan ağırlıklarını belirle (tanımlı değilse eşit puan)
        double defaultWeight = 100.0 / qs.Count;
        double totalDefinedWeight = 0;
        var questionWeights = new Dictionary<int, double>();

        foreach (var q in qs)
        {
            double qw = defaultWeight;
            if (exam?.QuestionPoints != null && exam.QuestionPoints.TryGetValue(q.Id, out var customPts) && customPts > 0)
            {
                qw = customPts;
            }
            questionWeights[q.Id] = qw;
            totalDefinedWeight += qw;
        }

        if (totalDefinedWeight <= 0)
            totalDefinedWeight = 100.0;

        double earnedWeight = 0;
        foreach (var q in qs)
        {
            var a = answerList.FirstOrDefault(x => x.QuestionId == q.Id);
            double ratio = ScoreQuestionRatio(q, a, w);
            earnedWeight += ratio * questionWeights[q.Id];
        }

        // Toplam puanı 100 üzerinden normalize et
        double finalScore = (earnedWeight / totalDefinedWeight) * 100.0;
        return Math.Round(Math.Clamp(finalScore, 0, 100), 1);
    }

    /// <summary>
    /// Tek bir sorunun doğruluk oranını (0.0 ile 1.0 arası) hesaplar.
    /// </summary>
    public static double ScoreQuestionRatio(Question q, Answer? a, ScoreWeights? weights = null)
    {
        if (a == null) return 0;
        var w = weights ?? new ScoreWeights();

        switch (q.Type)
        {
            case QuestionType.MultipleChoice:
                if (a.SelectedOptionIndex < 0) return 0;
                return a.SelectedOptionIndex == q.CorrectOptionIndex ? 1.0 : 0.0;

            case QuestionType.Classic:
                return ScoreClassicAnswer(a.Text, q.AnswerKey);

            case QuestionType.Coding:
                if (a.Evaluation is not { Compiled: true } ev) return 0;
                double tests = ev.TotalTests <= 0 ? 0 : (double)ev.PassedTests / ev.TotalTests;
                double time = !string.IsNullOrWhiteSpace(q.ExpectedTimeComplexity) &&
                              string.Equals(ev.Complexity.Time?.Trim(), q.ExpectedTimeComplexity.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? 1.0 : 0.0;
                double space = !string.IsNullOrWhiteSpace(q.ExpectedSpaceComplexity) &&
                               string.Equals(ev.Complexity.Space?.Trim(), q.ExpectedSpaceComplexity.Trim(), StringComparison.OrdinalIgnoreCase)
                    ? 1.0 : 0.0;
                return Math.Clamp(w.TestCases * tests + w.TimeComplexity * time + w.SpaceComplexity * space, 0.0, 1.0);

            default:
                return 0;
        }
    }

    /// <summary>
    /// Klasik soruyu cevap anahtarındaki anahtar kelimelerle karşılaştırarak 0.0 - 1.0 arası puanlar.
    /// </summary>
    public static double ScoreClassicAnswer(string? studentAnswer, string? answerKey)
    {
        if (string.IsNullOrWhiteSpace(studentAnswer))
            return 0.0;

        if (string.IsNullOrWhiteSpace(answerKey))
            return 1.0;

        string normStudent = NormalizeText(studentAnswer);
        string normKey = NormalizeText(answerKey);

        if (normStudent == normKey || normStudent.Contains(normKey, StringComparison.Ordinal))
            return 1.0;

        var rawKeyTokens = ExtractTokens(normKey);
        if (rawKeyTokens.Count == 0)
            return 0.0;

        var keywords = rawKeyTokens.Where(t => t.Length >= 2 && !StopWords.Contains(t)).Distinct().ToList();
        if (keywords.Count == 0)
            keywords = rawKeyTokens.Distinct().ToList();

        var studentTokens = ExtractTokens(normStudent);
        if (studentTokens.Count == 0)
            return 0.0;

        int matched = 0;
        foreach (var kw in keywords)
        {
            if (IsKeywordMatched(kw, normStudent, studentTokens))
                matched++;
        }

        return (double)matched / keywords.Count;
    }

    private static bool IsKeywordMatched(string keyword, string normalizedStudentText, List<string> studentTokens)
    {
        if (studentTokens.Contains(keyword) || normalizedStudentText.Contains(keyword, StringComparison.Ordinal))
            return true;

        // Türkçe ekler için kök eşleşmesi (en az 4 harfli kelimelerde ilk kök kısmı)
        if (keyword.Length >= 5)
        {
            int stemLen = Math.Max(4, keyword.Length - 2);
            string stem = keyword[..stemLen];
            if (studentTokens.Any(st => st.Length >= stemLen && st.StartsWith(stem, StringComparison.Ordinal)))
                return true;
        }

        return false;
    }

    private static string NormalizeText(string text)
        => text.Trim().ToLower(TrCulture);

    private static List<string> ExtractTokens(string normalizedText)
        => normalizedText
            .Split(TokenSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim())
            .Where(t => !string.IsNullOrEmpty(t))
            .ToList();

    /// <summary>
    /// Puanlama Birim Testleri (Doğru, Yanlış, Boş, Klasik Anahtar Kelime, Soru Başına Özel Puan).
    /// </summary>
    public static (int Passed, int Total, List<string> Results) RunUnitTests()
    {
        var service = new ScoringService();
        var weights = new ScoreWeights();
        var results = new List<string>();
        int passed = 0;
        int total = 0;

        void AssertScore(string testName, double expected, double actual)
        {
            total++;
            bool ok = Math.Abs(expected - actual) < 0.15;
            if (ok) passed++;
            results.Add($"{testName}  ➔  Beklenen: {expected:F0}p, Hesaplanan: {actual:F0}p");
        }

        var mcQuestion = new Question
        {
            Id = 1,
            Type = QuestionType.MultipleChoice,
            Text = "C dilinde int kaç bayttır?",
            Options = new() { "1", "2", "4", "8" },
            CorrectOptionIndex = 2
        };

        var classicQuestion = new Question
        {
            Id = 2,
            Type = QuestionType.Classic,
            Text = "Yığın ve kuyruk farkı nedir?",
            AnswerKey = "Yığın LIFO, kuyruk FIFO çalışır."
        };

        var exam = new Exam { Id = 1, Title = "Test Sınavı", QuestionIds = new() { 1, 2 } };

        // Test 1: Çoktan seçmeli DOĞRU cevap
        AssertScore(
            "Çoktan Seçmeli: Doğru Şık Seçimi",
            100.0,
            service.Score(exam, new[] { mcQuestion }, new[] { new Answer { QuestionId = 1, SelectedOptionIndex = 2 } }, weights));

        // Test 2: Çoktan seçmeli YANLIŞ cevap
        AssertScore(
            "Çoktan Seçmeli: Yanlış Şık Seçimi",
            0.0,
            service.Score(exam, new[] { mcQuestion }, new[] { new Answer { QuestionId = 1, SelectedOptionIndex = 0 } }, weights));

        // Test 3: Çoktan seçmeli BOŞ cevap
        AssertScore(
            "Çoktan Seçmeli: Boş Bırakılan Soru",
            0.0,
            service.Score(exam, new[] { mcQuestion }, new[] { new Answer { QuestionId = 1, SelectedOptionIndex = -1 } }, weights));

        // Test 4: Klasik soru TAM anahtar kelime eşleşmesi
        AssertScore(
            "Klasik Soru: Tam Anahtar Kelime Eşleşmesi (LIFO + FIFO)",
            100.0,
            service.Score(exam, new[] { classicQuestion }, new[] { new Answer { QuestionId = 2, Text = "Yığın LIFO mantığıyla, kuyruk ise FIFO mantığıyla çalışır." } }, weights));

        // Test 5: Klasik soru KISMİ anahtar kelime eşleşmesi
        AssertScore(
            "Klasik Soru: Kısmi Anahtar Kelime Eşleşmesi (%40)",
            40.0,
            service.Score(exam, new[] { classicQuestion }, new[] { new Answer { QuestionId = 2, Text = "Yığın LIFO yapısındadır." } }, weights));

        // Test 6: Klasik soru BOŞ cevap
        AssertScore(
            "Klasik Soru: Boş Bırakılan Soru",
            0.0,
            service.Score(exam, new[] { classicQuestion }, new[] { new Answer { QuestionId = 2, Text = "   " } }, weights));

        // Test 7: Soru başına ÖZEL PUAN hesabı
        var weightedExam = new Exam
        {
            Id = 2,
            Title = "Özel Puanlı Sınav",
            QuestionIds = new() { 1, 2 },
            QuestionPoints = new Dictionary<int, double> { [1] = 30, [2] = 70 }
        };
        AssertScore(
            "Soru Başına Özel Puan Dağılımı (30p Soru 1 + 70p Soru 2)",
            30.0,
            service.Score(
                weightedExam,
                new[] { mcQuestion, classicQuestion },
                new[]
                {
                    new Answer { QuestionId = 1, SelectedOptionIndex = 2 },
                    new Answer { QuestionId = 2, Text = "" }
                },
                weights));

        return (passed, total, results);
    }
}
