using System.Globalization;
using System.Text.RegularExpressions;
using ProgLab.Models;

namespace ProgLab.Services;

/// <summary>
/// KİŞİ 3: Otomatik puanlama servisi.
/// - Çoktan seçmeli: Doğru şık eşleşmesi (%100 veya %0).
/// - Kodlama: Derleme, test senaryoları ve karmaşıklık ağırlıkları.
/// - Klasik: Cevap anahtarı ile öğrenci cevabı arasındaki anahtar kelime, terim ve anlamsal benzerlik eşleşmesi.
/// </summary>
public class ScoringService : IScoringService
{
    private static readonly CultureInfo TurkishCulture = new("tr-TR");

    private static readonly HashSet<string> StopWords = new(StringComparer.Create(TurkishCulture, true))
    {
        "ve", "veya", "ile", "için", "bir", "bu", "şu", "o", "da", "de", "ta", "te",
        "ise", "gibi", "en", "daha", "kadar", "olan", "olarak", "ise", "mi", "mı",
        "mu", "mü", "nedir", "nelerdir", "hangisi", "hangileri", "nasıl", "neden"
    };

    private static readonly char[] Delimiters = new[]
    {
        ' ', '\t', '\r', '\n', ',', '.', ';', ':', '!', '?', '(', ')', '[', ']',
        '{', '}', '"', '\'', '`', '/', '\\', '+', '-', '*', '=', '<', '>', '%',
        '&', '|', '^', '~'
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
                case QuestionType.MultipleChoice:
                    if (a.SelectedOptionIndex == q.CorrectOptionIndex) total += 1.0;
                    break;

                case QuestionType.Classic:
                    total += CalculateClassicScore(a.Text, q.AnswerKey);
                    break;

                case QuestionType.Coding when a.Evaluation is { Compiled: true } ev:
                    double tests = ev.TotalTests == 0 ? 0 : (double)ev.PassedTests / ev.TotalTests;
                    double time = ev.Complexity.Time == q.ExpectedTimeComplexity ? 1 : 0;
                    double space = ev.Complexity.Space == q.ExpectedSpaceComplexity ? 1 : 0;
                    total += w.TestCases * tests + w.TimeComplexity * time + w.SpaceComplexity * space;
                    break;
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

    /// <summary>
    /// Klasik sorularda öğrencinin metin cevabı ile cevap anahtarı arasındaki anahtar kelime ve metin benzerliğini 0.0 - 1.0 arasında puanlar.
    /// </summary>
    public double CalculateClassicScore(string studentAnswer, string answerKey)
    {
        return CalculateClassicScoreStatic(studentAnswer, answerKey);
    }

    public static double CalculateClassicScoreStatic(string studentAnswer, string answerKey)
    {
        if (string.IsNullOrWhiteSpace(studentAnswer) || string.IsNullOrWhiteSpace(answerKey))
            return 0.0;

        string normStudent = NormalizeForComparison(studentAnswer);
        string normKey = NormalizeForComparison(answerKey);

        // Birebir aynıysa tam puan
        if (normStudent == normKey)
            return 1.0;

        var keyTokens = ExtractTokens(normKey);
        var studentTokens = ExtractTokens(normStudent);

        if (keyTokens.Count == 0)
            return studentTokens.Count > 0 ? 1.0 : 0.0;

        if (studentTokens.Count == 0)
            return 0.0;

        // Anlamsız bağlaçları/edatları filtrele (eğer geriye kelime kalıyorsa)
        var meaningfulKeyTokens = keyTokens.Where(t => !StopWords.Contains(t)).ToList();
        if (meaningfulKeyTokens.Count == 0)
            meaningfulKeyTokens = keyTokens;

        var meaningfulStudentTokens = studentTokens.Where(t => !StopWords.Contains(t)).ToList();
        if (meaningfulStudentTokens.Count == 0)
            meaningfulStudentTokens = studentTokens;

        var studentTokenSet = new HashSet<string>(meaningfulStudentTokens, StringComparer.Create(TurkishCulture, true));

        double matchedScore = 0.0;
        foreach (var keyToken in meaningfulKeyTokens)
        {
            if (studentTokenSet.Contains(keyToken))
            {
                matchedScore += 1.0;
                continue;
            }

            // Benzer kelime veya yazım farkı kontrolü (Levenshtein veya kök/alt dize)
            double bestTokenMatch = 0.0;
            foreach (var stToken in studentTokenSet)
            {
                // Sayısal değerler tam uyuşmalı (örn: 0, 9, 10)
                if (char.IsDigit(keyToken[0]) || char.IsDigit(stToken[0]))
                {
                    if (keyToken == stToken) bestTokenMatch = 1.0;
                    continue;
                }

                // Alt dize / ek eşleşmesi (örn: dizi vs dizisi, indeks vs indeksler)
                if (keyToken.Length >= 4 && stToken.Length >= 4)
                {
                    if (keyToken.StartsWith(stToken) || stToken.StartsWith(keyToken) ||
                        keyToken.Contains(stToken) || stToken.Contains(keyToken))
                    {
                        double ratio = (double)Math.Min(keyToken.Length, stToken.Length) / Math.Max(keyToken.Length, stToken.Length);
                        bestTokenMatch = Math.Max(bestTokenMatch, Math.Max(0.75, ratio));
                        continue;
                    }
                }

                // Levenshtein benzerliği
                int dist = ComputeLevenshteinDistance(keyToken, stToken);
                int maxLen = Math.Max(keyToken.Length, stToken.Length);
                if (maxLen > 3 && dist <= 2)
                {
                    double sim = 1.0 - ((double)dist / maxLen);
                    if (sim >= 0.70)
                    {
                        bestTokenMatch = Math.Max(bestTokenMatch, sim);
                    }
                }
            }

            matchedScore += bestTokenMatch;
        }

        double coverage = Math.Clamp(matchedScore / meaningfulKeyTokens.Count, 0.0, 1.0);

        // Jaccard küme benzerliği
        var unionSet = new HashSet<string>(meaningfulKeyTokens, StringComparer.Create(TurkishCulture, true));
        unionSet.UnionWith(meaningfulStudentTokens);
        var intersectSet = new HashSet<string>(meaningfulKeyTokens, StringComparer.Create(TurkishCulture, true));
        intersectSet.IntersectWith(meaningfulStudentTokens);

        double jaccard = unionSet.Count == 0 ? 0.0 : (double)intersectSet.Count / unionSet.Count;

        // Anahtar kelime kapsamı (%75 ağırlık) + genel kelime örtüşmesi (%25 ağırlık)
        double finalScore = (0.75 * coverage) + (0.25 * jaccard);

        // Öğrenci cevap anahtarındaki önemli kısımların çoğunu yazmışsa puanı adil şekilde yansıt
        return Math.Round(Math.Clamp(finalScore, 0.0, 1.0), 2);
    }

    private static string NormalizeForComparison(string input)
    {
        return (input ?? "").Trim().ToLower(TurkishCulture);
    }

    private static List<string> ExtractTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        return text
            .Split(Delimiters, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim().ToLower(TurkishCulture))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Create(TurkishCulture, true))
            .ToList();
    }

    private static int ComputeLevenshteinDistance(string s, string t)
    {
        int n = s.Length;
        int m = t.Length;
        var d = new int[n + 1, m + 1];

        if (n == 0) return m;
        if (m == 0) return n;

        for (int i = 0; i <= n; d[i, 0] = i++) { }
        for (int j = 0; j <= m; d[0, j] = j++) { }

        for (int i = 1; i <= n; i++)
        {
            for (int j = 1; j <= m; j++)
            {
                int cost = (t[j - 1] == s[i - 1]) ? 0 : 1;
                d[i, j] = Math.Min(
                    Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1),
                    d[i - 1, j - 1] + cost);
            }
        }
        return d[n, m];
    }
}
