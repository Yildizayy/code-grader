using System.Globalization;
using System.Text.RegularExpressions;
using ProgLab.Models;

namespace ProgLab.Services;

/// <summary>
/// Çoktan seçmeli, klasik ve kodlama sorularını türüne göre değerlendirip 100 üzerinden toplam sınav puanını hesaplar.
/// Klasik sorularda Türkçe stop-word temizliği, alt dize/kök uyumu, Levenshtein yazım mesafesi ve Jaccard benzerliği birlikte kullanılır.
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

        var weights = ResolveWeights(w ?? exam?.Weights);

        double totalWeight = 0;
        double earned = 0;
        foreach (var q in qs)
        {
            double qPoints = ResolveQuestionMaxPoints(exam, q.Id, qs.Count);
            totalWeight += qPoints;

            var a = answers.FirstOrDefault(x => x.QuestionId == q.Id);
            if (a == null) continue;

            double ratio = CalculateQuestionRatio(q, a, weights);
            earned += ratio * qPoints;
        }

        return totalWeight <= 0 ? 0 : Math.Round(earned / totalWeight * 100, 1);
    }

    /// <summary>
    /// Tek bir soru için kazanılan ve maksimum ağırlıklı puanı (EarnedPoints, MaxPoints) hesaplar.
    /// </summary>
    public (double EarnedPoints, double MaxPoints) CalculateQuestionScore(
        Exam? exam,
        Question question,
        Answer? answer,
        int totalQuestionCount,
        ScoreWeights? weights = null)
    {
        var resolvedWeights = ResolveWeights(weights ?? exam?.Weights);
        double rawMax = ResolveQuestionMaxPoints(exam, question.Id, totalQuestionCount);
        double ratio = CalculateQuestionRatio(question, answer, resolvedWeights);
        return (Math.Round(ratio * rawMax, 1), Math.Round(rawMax, 1));
    }

    public static double ResolveQuestionMaxPoints(Exam? exam, int questionId, int totalQuestionCount)
    {
        if (exam?.QuestionPoints != null &&
            exam.QuestionPoints.TryGetValue(questionId, out var customPts) &&
            customPts > 0)
        {
            return customPts;
        }

        return totalQuestionCount > 0 ? 100.0 / totalQuestionCount : 0.0;
    }

    public static double CalculateQuestionRatio(Question question, Answer? answer, ScoreWeights? weights = null)
    {
        if (answer == null)
            return 0.0;

        return question.Type switch
        {
            QuestionType.MultipleChoice => answer.SelectedOptionIndex == question.CorrectOptionIndex ? 1.0 : 0.0,
            QuestionType.Classic => CalculateClassicScoreStatic(answer.Text, question.AnswerKey),
            QuestionType.Coding => CalculateCodingScore(question, answer.Evaluation, ResolveWeights(weights)),
            _ => 0.0
        };
    }

    private static ScoreWeights ResolveWeights(ScoreWeights? weights)
    {
        var w = weights ?? new ScoreWeights();
        double wSum = w.TestCases + w.TimeComplexity + w.SpaceComplexity;
        return wSum > 0 ? w : new ScoreWeights();
    }

    /// <summary>
    /// Kodlama sorusunda derleme, test başarısı ve zaman/bellek karmaşıklığı bileşenlerinden
    /// 0.0 - 1.0 aralığında puan oranı hesaplar. Test senaryosu yoksa (totalTests &lt;= 0) test oranı 0.0 döner.
    /// </summary>
    public static double CalculateCodingScore(Question question, EvaluationResult? evaluation, ScoreWeights? weights = null)
    {
        if (evaluation is not { Compiled: true })
            return 0.0;

        var w = weights ?? new ScoreWeights();
        double wSum = w.TestCases + w.TimeComplexity + w.SpaceComplexity;
        if (wSum <= 0)
        {
            w = new ScoreWeights();
            wSum = 1.0;
        }

        int totalTests = evaluation.TotalTests;
        double tests = totalTests <= 0
            ? 0.0
            : Math.Clamp((double)evaluation.PassedTests / totalTests, 0.0, 1.0);

        double time = AreComplexitiesEqual(evaluation.Complexity?.Time, question.ExpectedTimeComplexity) ? 1.0 : 0.0;
        double space = AreComplexitiesEqual(evaluation.Complexity?.Space, question.ExpectedSpaceComplexity) ? 1.0 : 0.0;

        return Math.Clamp((w.TestCases * tests + w.TimeComplexity * time + w.SpaceComplexity * space) / wSum, 0.0, 1.0);
    }

    /// <summary>
    /// Klasik soruda öğrencinin yazdığı cevabı cevap anahtarıyla karşılaştırarak 0.0 - 1.0 aralığında benzerlik puanı döndürür.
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

        if (normStudent == normKey)
            return 1.0;

        var keyTokens = ExtractTokens(normKey);
        var studentTokens = ExtractTokens(normStudent);

        if (keyTokens.Count == 0)
            return studentTokens.Count > 0 ? 1.0 : 0.0;

        if (studentTokens.Count == 0)
            return 0.0;

        // Cümle yalnızca bağlaç/edatlardan oluşuyorsa tamamen boş kalmaması için ham token listesine düş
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

            // Birebir geçmeyen terimler için ek/kök uyumu ve küçük yazım hatalarını tolere et
            double bestTokenMatch = 0.0;
            foreach (var stToken in studentTokenSet)
            {
                // Sayısal ifadelerde kısmi benzerlik yanlış puan vereceği için sadece birebir eşleşme kabul edilir
                if (char.IsDigit(keyToken[0]) || char.IsDigit(stToken[0]))
                {
                    if (keyToken == stToken) bestTokenMatch = 1.0;
                    continue;
                }

                // Türkçe sondan eklemeli kelimelerde gövde/ek farkını yakalamak için alt dize kontrolü (örn. dizi / dizisi)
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

                // Ufak harf hataları için en fazla 2 düzenleme mesafesine izin ver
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

        var unionSet = new HashSet<string>(meaningfulKeyTokens, StringComparer.Create(TurkishCulture, true));
        unionSet.UnionWith(meaningfulStudentTokens);
        var intersectSet = new HashSet<string>(meaningfulKeyTokens, StringComparer.Create(TurkishCulture, true));
        intersectSet.IntersectWith(meaningfulStudentTokens);

        double jaccard = unionSet.Count == 0 ? 0.0 : (double)intersectSet.Count / unionSet.Count;

        // Cevap anahtarındaki anahtar kavramların yakalanması (%75) genel kelime örtüşmesinden (%25) daha belirleyicidir
        double finalScore = (0.75 * coverage) + (0.25 * jaccard);

        return Math.Round(Math.Clamp(finalScore, 0.0, 1.0), 2);
    }

    /// <summary>
    /// İki Big-O karmaşıklık ifadesini büyük/küçük harf, boşluk, üst simge (<c>²</c>/<c>³</c>) ve
    /// yazım varyasyonlarından bağımsız olarak karşılaştırır.
    /// </summary>
    public static bool AreComplexitiesEqual(string? actual, string? expected)
    {
        string normExpected = NormalizeComplexity(expected);
        string normActual = NormalizeComplexity(actual);

        if (string.IsNullOrEmpty(normExpected) || normExpected == "?")
            return false;

        if (string.IsNullOrEmpty(normActual) || normActual == "?")
            return false;

        return string.Equals(normActual, normExpected, StringComparison.Ordinal);
    }

    public static string NormalizeComplexity(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        string s = raw.Trim()
            .Replace("²", "^2", StringComparison.Ordinal)
            .Replace("³", "^3", StringComparison.Ordinal)
            .Replace("ⁿ", "^n", StringComparison.Ordinal)
            .Replace("·", " ", StringComparison.Ordinal)
            .Replace("*", " ", StringComparison.Ordinal);

        string compact = Regex.Replace(s.ToLowerInvariant(), @"\s+", "");
        if (compact is "?" or "unknown" or "belirsiz")
            return "?";

        if (compact.StartsWith("o(", StringComparison.Ordinal) && compact.EndsWith(")", StringComparison.Ordinal))
            compact = compact[2..^1];

        return compact switch
        {
            "1" => "O(1)",
            "logn" or "log(n)" or "log2n" or "log2(n)" or "lgn" or "lg(n)" => "O(log n)",
            "n" => "O(n)",
            "nlogn" or "nlog(n)" or "nlog2n" or "nlog2(n)" or "nlgn" or "nlg(n)" => "O(n log n)",
            "n^2" or "nn" => "O(n^2)",
            "n^3" or "nnn" => "O(n^3)",
            "2^n" => "O(2^n)",
            _ => compact
        };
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
