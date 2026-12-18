using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProgLab.Models;

namespace ProgLab.Services;

/// <summary>
/// Çoktan seçmeli, klasik ve kodlama sorularını türüne göre değerlendirip 100 üzerinden toplam sınav puanını hesaplar.
/// Klasik sorularda Türkçe aksan/karakter katlama, stop-word temizliği, teknik eş anlamlılar, kök/alt dize uyumu,
/// Levenshtein yazım mesafesi ve Jaccard benzerliği birlikte kullanılır.
/// </summary>
public class ScoringService : IScoringService
{
    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "ve", "veya", "ile", "icin", "bir", "bu", "su", "o", "da", "de", "ta", "te",
        "ise", "gibi", "en", "daha", "kadar", "olan", "olarak", "mi", "mu",
        "nedir", "nelerdir", "hangisi", "hangileri", "nasil", "neden"
    };

    // Temel bilgisayar mühendisliği terimleri için çift yönlü eş anlamlı grupları (katlanmış biçimde)
    private static readonly string[][] SynonymGroups =
    {
        new[] { "yigin", "stack" },
        new[] { "kuyruk", "queue" },
        new[] { "dizi", "array" },
        new[] { "isaretci", "pointer" },
        new[] { "dongu", "loop" },
        new[] { "fonksiyon", "metot", "method", "function" },
        new[] { "bellek", "ram", "memory" },
        new[] { "karmasiklik", "complexity" }
    };

    private static readonly Dictionary<string, int> SynonymGroupMap = BuildSynonymGroupMap();

    private static Dictionary<string, int> BuildSynonymGroupMap()
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < SynonymGroups.Length; i++)
        {
            foreach (var term in SynonymGroups[i])
                map[term] = i;
        }
        return map;
    }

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

            if (a.ManualScore.HasValue)
            {
                earned += Math.Clamp(a.ManualScore.Value, 0.0, qPoints);
            }
            else
            {
                double ratio = CalculateQuestionRatio(q, a, weights);
                earned += ratio * qPoints;
            }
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
            QuestionType.MultipleChoice => answer.SelectedOptionIndex >= 0 && answer.SelectedOptionIndex == question.CorrectOptionIndex ? 1.0 : 0.0,
            QuestionType.Classic => CalculateClassicScoreStatic(
                answer.Text,
                !string.IsNullOrWhiteSpace(question.AnswerKey) ? question.AnswerKey : (answer.AnswerKey ?? "")),
            QuestionType.Coding => IsBlankCodingAnswer(question, answer.Code)
                ? 0.0
                : CalculateCodingScore(question, answer.Evaluation, ResolveWeights(weights), answer.Code),
            _ => 0.0
        };
    }

    /// <summary>
    /// Kod metnini satır sonları ve gereksiz boşluklardan arındırarak şablon karşılaştırmasına hazırlar.
    /// </summary>
    public static string NormalizeCodeForBlankCheck(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return string.Empty;

        var lines = code.Replace("\r\n", "\n", StringComparison.Ordinal)
                        .Replace('\r', '\n')
                        .Split('\n');
        var nonEmpty = lines.Select(l => l.Trim()).Where(l => l.Length > 0);
        return string.Join("\n", nonEmpty);
    }

    /// <summary>
    /// Öğrenci kodu tamamen boşsa veya sorunun başlangıç şablonuyla (<see cref="Question.StarterCode"/> /
    /// <see cref="Question.DefaultStarterCode"/>) boşluk/satır sonu normalize edildiğinde birebir aynıysa
    /// <c>true</c> (boş bırakıldı) döndürür.
    /// </summary>
    public static bool IsBlankCodingAnswer(Question? question, string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return true;

        string normalized = NormalizeCodeForBlankCheck(code);
        if (normalized.Length == 0)
            return true;

        if (!string.IsNullOrWhiteSpace(question?.StarterCode) &&
            string.Equals(normalized, NormalizeCodeForBlankCheck(question.StarterCode), StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(normalized, NormalizeCodeForBlankCheck(Question.DefaultStarterCode), StringComparison.Ordinal);
    }

    private static ScoreWeights ResolveWeights(ScoreWeights? weights)
    {
        var w = weights ?? new ScoreWeights();
        double wSum = w.TestCases + w.TimeComplexity + w.SpaceComplexity;
        return wSum > 0 ? w : new ScoreWeights();
    }

    /// <summary>
    /// Kodlama sorusunda derleme, test başarısı ve zaman/bellek karmaşıklığı ağırlıklarından
    /// 0.0 - 1.0 aralığında puan oranı hesaplar:
    /// <c>testRatio * (testWeight / wSum) + timeMatch * (timeWeight / wSum) + spaceMatch * (spaceWeight / wSum)</c>.
    /// Boş bırakılan veya derlenemeyen kodlar kesinlikle 0.0 alır; dolu ve derlenmiş kodlarda ise
    /// testlerin tamamı geçmese bile eşleşen zaman/bellek ağırlık puanları doğrudan eklenir.
    /// </summary>
    public static double CalculateCodingScore(
        Question question,
        EvaluationResult? evaluation,
        ScoreWeights? weights = null,
        string? code = null)
    {
        if (code != null && IsBlankCodingAnswer(question, code))
            return 0.0;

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
        double testRatio = totalTests <= 0
            ? 0.0
            : Math.Clamp((double)evaluation.PassedTests / totalTests, 0.0, 1.0);

        double timeMatch = AreComplexitiesEqual(evaluation.Complexity?.Time, question.ExpectedTimeComplexity) ? 1.0 : 0.0;
        double spaceMatch = AreComplexitiesEqual(evaluation.Complexity?.Space, question.ExpectedSpaceComplexity) ? 1.0 : 0.0;

        double testWeight = w.TestCases / wSum;
        double timeWeight = w.TimeComplexity / wSum;
        double spaceWeight = w.SpaceComplexity / wSum;

        return Math.Clamp(testRatio * testWeight + timeMatch * timeWeight + spaceMatch * spaceWeight, 0.0, 1.0);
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

        var studentTokenSet = new HashSet<string>(meaningfulStudentTokens, StringComparer.Ordinal);

        double matchedScore = 0.0;
        int matchedForJaccard = 0;
        foreach (var keyToken in meaningfulKeyTokens)
        {
            if (studentTokenSet.Contains(keyToken))
            {
                matchedScore += 1.0;
                matchedForJaccard++;
                continue;
            }

            // Birebir geçmeyen terimler için eş anlamlılar, ortak kök/ek uyumu ve yazım hatalarını tolere et
            double bestTokenMatch = 0.0;
            bool isSynonymHit = false;
            foreach (var stToken in studentTokenSet)
            {
                if (AreSynonyms(keyToken, stToken))
                {
                    bestTokenMatch = 1.0;
                    isSynonymHit = true;
                    break;
                }

                // Sayısal ifadelerde kısmi benzerlik yanlış puan vereceği için sadece birebir eşleşme kabul edilir
                if (char.IsDigit(keyToken[0]) || char.IsDigit(stToken[0]))
                {
                    if (keyToken == stToken) bestTokenMatch = 1.0;
                    continue;
                }

                // Türkçe sondan eklemeli kelimelerde gövde/ek farkını (ağaç/ağaca, kitap/kitabı, dizi/dizisi) yakala
                if (keyToken.Length >= 4 && stToken.Length >= 4)
                {
                    int prefixLen = CommonPrefixLength(keyToken, stToken);
                    if (prefixLen >= 4 ||
                        keyToken.StartsWith(stToken, StringComparison.Ordinal) ||
                        stToken.StartsWith(keyToken, StringComparison.Ordinal) ||
                        keyToken.Contains(stToken, StringComparison.Ordinal) ||
                        stToken.Contains(keyToken, StringComparison.Ordinal))
                    {
                        double ratio = (double)Math.Min(keyToken.Length, stToken.Length) / Math.Max(keyToken.Length, stToken.Length);
                        bestTokenMatch = Math.Max(bestTokenMatch, Math.Max(0.75, ratio));
                        continue;
                    }
                }

                // Kısa teknik kelimeler (en az 3 harf) ve küçük yazım hataları için Levenshtein toleransı
                int dist = ComputeLevenshteinDistance(keyToken, stToken);
                int maxLen = Math.Max(keyToken.Length, stToken.Length);
                if (maxLen >= 3 && dist <= 2)
                {
                    double sim = 1.0 - ((double)dist / maxLen);
                    if (sim >= 0.65)
                    {
                        bestTokenMatch = Math.Max(bestTokenMatch, sim);
                    }
                }
            }

            if (isSynonymHit)
                matchedForJaccard++;

            matchedScore += bestTokenMatch;
        }

        double coverage = Math.Clamp(matchedScore / meaningfulKeyTokens.Count, 0.0, 1.0);

        int unionCount = meaningfulKeyTokens.Count + meaningfulStudentTokens.Count - matchedForJaccard;
        double jaccard = unionCount <= 0 ? 0.0 : Math.Clamp((double)matchedForJaccard / unionCount, 0.0, 1.0);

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
        return FoldTurkish((input ?? "").Trim());
    }

    /// <summary>
    /// Türkçe karakter ve aksanları (ı/İ/I→i, ğ→g, ü→u, ş→s, ö→o, ç→c) küçük ASCII karşılıklarına katlar.
    /// Hem LIFO↔lifo hem de yığın↔yigin / çalışır↔calisir yazımlarının birebir eşleşmesini sağlar.
    /// </summary>
    private static string FoldTurkish(string input)
    {
        if (string.IsNullOrEmpty(input))
            return string.Empty;

        var sb = new StringBuilder(input.Length);
        foreach (char ch in input)
        {
            sb.Append(ch switch
            {
                'İ' or 'I' or 'ı' => 'i',
                'Ğ' or 'ğ' => 'g',
                'Ü' or 'ü' => 'u',
                'Ş' or 'ş' => 's',
                'Ö' or 'ö' => 'o',
                'Ç' or 'ç' => 'c',
                _ => char.ToLowerInvariant(ch)
            });
        }
        return sb.ToString();
    }

    private static bool AreSynonyms(string tokenA, string tokenB)
    {
        if (TryGetSynonymGroup(tokenA, out int groupA) &&
            TryGetSynonymGroup(tokenB, out int groupB))
        {
            return groupA == groupB;
        }
        return false;
    }

    private static bool TryGetSynonymGroup(string token, out int groupIndex)
    {
        if (SynonymGroupMap.TryGetValue(token, out groupIndex))
            return true;

        // Ek almış eş anlamlı formları da yakala (örn. "yiginda" -> "yigin", "pointerlar" -> "pointer")
        if (token.Length >= 4)
        {
            foreach (var kv in SynonymGroupMap)
            {
                if (kv.Key.Length >= 4 && token.StartsWith(kv.Key, StringComparison.Ordinal))
                {
                    groupIndex = kv.Value;
                    return true;
                }
            }
        }

        groupIndex = -1;
        return false;
    }

    private static int CommonPrefixLength(string a, string b)
    {
        int len = Math.Min(a.Length, b.Length);
        int i = 0;
        while (i < len && a[i] == b[i])
            i++;
        return i;
    }

    private static List<string> ExtractTokens(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new List<string>();

        return text
            .Split(Delimiters, StringSplitOptions.RemoveEmptyEntries)
            .Select(t => FoldTurkish(t.Trim()))
            .Where(t => t.Length > 0)
            .Distinct(StringComparer.Ordinal)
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
