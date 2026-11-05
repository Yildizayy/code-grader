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

        double total = 0;
        foreach (var q in qs)
        {
            var a = answers.FirstOrDefault(x => x.QuestionId == q.Id);
            if (a == null) continue;

            switch (q.Type)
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
        }
        return Math.Round(total / qs.Count * 100, 1);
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
