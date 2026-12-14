using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProgLab.Models;

namespace ProgLab.Evaluation;

/// <summary>
/// Dinamik büyüme eğrisi analizi için tek bir girdi boyutu - süre - bellek örneği.
/// </summary>
public sealed record ComplexitySample(double InputSize, long ElapsedMs, long PeakMemoryBytes);

/// <summary>
/// <see cref="ComplexityAnalyzer"/> tarafından üretilen hibrit (statik + dinamik) analiz raporu.
/// </summary>
public sealed record ComplexityAnalysisReport
{
    public ComplexityResult Complexity { get; init; } = new();
    public long? PeakMemoryBytes { get; init; }
    public string StaticTimeComplexity { get; init; } = ComplexityAnalyzer.Unknown;
    public string StaticSpaceComplexity { get; init; } = ComplexityAnalyzer.Unknown;
    public string DynamicTimeComplexity { get; init; } = ComplexityAnalyzer.Unknown;
    public string DynamicSpaceComplexity { get; init; } = ComplexityAnalyzer.Unknown;
}

/// <summary>
/// C kaynak kodunun statik yapısal analizini (döngü derinliği, logaritmik adımlar, özyineleme,
/// dinamik/statik bellek tahsisleri) ve test çalıştırmalarından elde edilen dinamik büyüme eğrisini
/// (süre ve tepe bellek) birleştirerek standart Big-O zaman ve bellek karmaşıklığını tahmin eder.
/// </summary>
public sealed class ComplexityAnalyzer
{
    public const string Unknown = "?";
    public const string O1 = "O(1)";
    public const string OLogN = "O(log n)";
    public const string ON = "O(n)";
    public const string ONLogN = "O(n log n)";
    public const string ON2 = "O(n^2)";
    public const string ON3 = "O(n^3)";
    public const string O2N = "O(2^n)";

    private static readonly HashSet<string> ControlKeywords = new(StringComparer.Ordinal)
    {
        "if", "else", "for", "while", "do", "switch", "case", "return", "sizeof", "typedef", "struct", "union", "enum"
    };

    private static readonly Regex FunctionHeaderRegex = new(
        @"(?<![A-Za-z0-9_])(?:[A-Za-z_][A-Za-z0-9_]*[\s\*]+)+(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*\((?<params>[^;{}]*)\)\s*\{",
        RegexOptions.Compiled);

    private static readonly Regex LogStepRegex = new(
        @"(\*=\s*2\b|/=\s*2\b|>>=\s*1\b|<<=\s*1\b|=\s*[A-Za-z_][A-Za-z0-9_]*\s*[\*/]\s*2\b|=\s*[A-Za-z_][A-Za-z0-9_]*\s*(?:>>|<<)\s*1\b)",
        RegexOptions.Compiled);

    private static readonly Regex BinarySearchPatternRegex = new(
        @"(\bmid\b\s*=\s*[^;]*(?:/\s*2|>>\s*1))|(\([^)]*\+[^)]*\)\s*/\s*2)",
        RegexOptions.Compiled);

    private static readonly Regex DynamicAllocRegex = new(
        @"\b(malloc|calloc|realloc)\s*\((?<args>[^;{}]*)\)",
        RegexOptions.Compiled);

    private static readonly Regex ArrayDeclarationRegex = new(
        @"\b(?:const\s+|static\s+|unsigned\s+|signed\s+|long\s+|short\s+)*(?:int|long|short|char|float|double|size_t|bool|_Bool)\s+[A-Za-z_][A-Za-z0-9_]*\s*(?<dims>(?:\[[^\]]+\])+)",
        RegexOptions.Compiled);

    private static readonly Regex ConstantLoopBoundRegex = new(
        @"(?:<=|<|>=|>|!=)\s*(?<num>\d+)\b",
        RegexOptions.Compiled);

    private static readonly Regex DivideCallArgRegex = new(
        @"(/\s*2\b|>>\s*1\b|\bmid\b|\bpivot\b|\bpi\b|\bp\b\s*-\s*1|\bp\b\s*\+\s*1)",
        RegexOptions.Compiled);

    /// <summary>
    /// Verilen C kodunu ve (varsa) test senaryoları ile çalışma ölçümlerini birlikte analiz eder.
    /// </summary>
    public ComplexityAnalysisReport Analyze(
        string cCode,
        IReadOnlyList<TestCase>? testCases = null,
        IReadOnlyList<TestCaseRunResult>? runResults = null)
    {
        long? maxPeakMemory = ComputeMaxPeakMemory(runResults);

        if (string.IsNullOrWhiteSpace(cCode))
        {
            return new ComplexityAnalysisReport
            {
                Complexity = new ComplexityResult { Time = Unknown, Space = Unknown },
                PeakMemoryBytes = maxPeakMemory
            };
        }

        ComplexityResult staticResult = AnalyzeStatic(cCode);

        string dynamicTime = Unknown;
        string dynamicSpace = Unknown;
        double timeFitR2 = 0;
        double spaceFitR2 = 0;

        if (testCases != null && runResults != null && testCases.Count > 0 && runResults.Count > 0)
        {
            var samples = BuildSamples(testCases, runResults);
            if (samples.Count >= 3)
            {
                (dynamicTime, timeFitR2) = FitDynamicTimeComplexity(samples);
                (dynamicSpace, spaceFitR2) = FitDynamicSpaceComplexity(samples);
            }
        }

        string finalTime = ResolveComplexity(staticResult.Time, dynamicTime, timeFitR2);
        string finalSpace = ResolveComplexity(staticResult.Space, dynamicSpace, spaceFitR2);

        return new ComplexityAnalysisReport
        {
            Complexity = new ComplexityResult
            {
                Time = string.IsNullOrWhiteSpace(finalTime) ? Unknown : finalTime,
                Space = string.IsNullOrWhiteSpace(finalSpace) ? Unknown : finalSpace
            },
            PeakMemoryBytes = maxPeakMemory,
            StaticTimeComplexity = staticResult.Time,
            StaticSpaceComplexity = staticResult.Space,
            DynamicTimeComplexity = dynamicTime,
            DynamicSpaceComplexity = dynamicSpace
        };
    }

    /// <summary>
    /// Yalnızca C kaynak kodunun statik analiziyle tahmini zaman ve bellek karmaşıklığını döndürür.
    /// </summary>
    public ComplexityResult AnalyzeStatic(string cCode)
    {
        if (string.IsNullOrWhiteSpace(cCode))
            return new ComplexityResult { Time = Unknown, Space = Unknown };

        string cleaned = StripCommentsLiteralsAndIncludes(cCode);
        if (string.IsNullOrWhiteSpace(cleaned))
            return new ComplexityResult { Time = Unknown, Space = Unknown };

        string loopTime = AnalyzeLoopTimeComplexity(cleaned);
        (string recursionTime, string recursionSpace) = AnalyzeRecursionComplexity(cleaned);
        string allocSpace = AnalyzeStaticSpaceComplexity(cleaned);

        string time = MaxComplexity(loopTime, recursionTime);

        // Standart kütüphane qsort kullanımı en az O(n log n) zaman gerektirir
        if (Regex.IsMatch(cleaned, @"\bqsort\s*\("))
            time = MaxComplexity(time, ONLogN);

        if (time == Unknown)
            time = O1;

        string space = MaxComplexity(allocSpace, recursionSpace);
        if (space == Unknown)
            space = O1;

        return new ComplexityResult { Time = time, Space = space };
    }

    /// <summary>
    /// Farklı girdi boyutlarına ait çalışma örneklerinden deneysel zaman ve bellek karmaşıklığını tahmin eder.
    /// </summary>
    public (string Time, string Space) AnalyzeDynamic(IReadOnlyList<ComplexitySample> samples)
    {
        if (samples == null || samples.Count < 3)
            return (Unknown, Unknown);

        var (time, _) = FitDynamicTimeComplexity(samples);
        var (space, _) = FitDynamicSpaceComplexity(samples);
        return (time, space);
    }

    /// <summary>
    /// Farklı biçimlerde yazılmış Big-O ifadelerini (büyük/küçük harf, boşluk, üst simge vb.)
    /// standart sözlüğe normalize eder.
    /// </summary>
    public static string NormalizeNotation(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return Unknown;

        string s = raw.Trim()
            .Replace("²", "^2", StringComparison.Ordinal)
            .Replace("³", "^3", StringComparison.Ordinal)
            .Replace("ⁿ", "^n", StringComparison.Ordinal)
            .Replace("·", " ", StringComparison.Ordinal)
            .Replace("*", " ", StringComparison.Ordinal);

        string compact = Regex.Replace(s.ToLowerInvariant(), @"\s+", "");

        if (compact is "?" or "unknown" or "belirsiz")
            return Unknown;

        if (compact.StartsWith("o(", StringComparison.Ordinal) && compact.EndsWith(")", StringComparison.Ordinal))
            compact = compact[2..^1];

        return compact switch
        {
            "1" => O1,
            "logn" or "log(n)" or "log2n" or "log2(n)" or "lgn" or "lg(n)" => OLogN,
            "n" => ON,
            "nlogn" or "nlog(n)" or "nlog2n" or "nlog2(n)" or "nlgn" or "nlg(n)" => ONLogN,
            "n^2" or "nn" => ON2,
            "n^3" or "nnn" => ON3,
            "2^n" => O2N,
            _ => raw.Trim()
        };
    }

    /// <summary>
    /// Test senaryosunun girdi metninden yaklaşık problem boyutunu (<c>n</c>) çıkarır.
    /// </summary>
    public static double EstimateInputSize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
            return 0;

        string[] tokens = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0)
            return 0;

        if (tokens.Length == 1)
        {
            if (double.TryParse(tokens[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double singleVal) && singleVal >= 1)
                return singleVal;

            return tokens[0].Length;
        }

        // İlk token pozitif bir n değeri ve devamındaki token sayısı n ile uyumluysa (örn. "5\n1 2 3 4 5") n olarak kabul et
        if (long.TryParse(tokens[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out long firstN) && firstN >= 1)
        {
            int remaining = tokens.Length - 1;
            if ((remaining >= firstN * 0.5 && remaining <= firstN * 4) ||
                (firstN >= 2 && remaining == firstN * firstN) ||
                remaining <= 2)
            {
                return firstN;
            }
        }

        return tokens.Length;
    }

    // =========================================================================
    // Statik Analiz Yardımcıları
    // =========================================================================

    private static string StripCommentsLiteralsAndIncludes(string code)
    {
        var sb = new StringBuilder(code.Length);
        int i = 0;
        int len = code.Length;

        while (i < len)
        {
            char c = code[i];
            char next = i + 1 < len ? code[i + 1] : '\0';

            // Tek satır yorum: // ...
            if (c == '/' && next == '/')
            {
                i += 2;
                while (i < len && code[i] != '\n') i++;
                continue;
            }

            // Çok satırlı yorum: /* ... */
            if (c == '/' && next == '*')
            {
                i += 2;
                while (i + 1 < len && !(code[i] == '*' && code[i + 1] == '/'))
                {
                    if (code[i] == '\n') sb.Append('\n');
                    i++;
                }
                i = Math.Min(len, i + 2);
                sb.Append(' ');
                continue;
            }

            // String literali: "..."
            if (c == '"')
            {
                i++;
                while (i < len)
                {
                    if (code[i] == '\\') { i += 2; continue; }
                    if (code[i] == '"') { i++; break; }
                    i++;
                }
                sb.Append("\"\"");
                continue;
            }

            // Karakter literali: '...'
            if (c == '\'')
            {
                i++;
                while (i < len)
                {
                    if (code[i] == '\\') { i += 2; continue; }
                    if (code[i] == '\'') { i++; break; }
                    i++;
                }
                sb.Append("''");
                continue;
            }

            // #include satırlarını ayıkla
            if (c == '#' && (i == 0 || code[i - 1] == '\n' || code[i - 1] == '\r'))
            {
                int lineEnd = code.IndexOf('\n', i);
                if (lineEnd < 0) lineEnd = len;
                string directive = code[i..lineEnd].TrimStart();
                if (directive.StartsWith("#include", StringComparison.Ordinal))
                {
                    i = lineEnd;
                    continue;
                }
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    private enum LoopKind { Constant, Logarithmic, Linear }

    private static string AnalyzeLoopTimeComplexity(string code)
    {
        string best = O1;
        var activeLoops = new Stack<(LoopKind Kind, int CloseBraceDepth, bool IsSingleStatement)>();
        int braceDepth = 0;

        int i = 0;
        int len = code.Length;

        while (i < len)
        {
            char c = code[i];

            if (c == '{')
            {
                braceDepth++;
                i++;
                continue;
            }

            if (c == '}')
            {
                braceDepth = Math.Max(0, braceDepth - 1);
                while (activeLoops.Count > 0 && !activeLoops.Peek().IsSingleStatement && activeLoops.Peek().CloseBraceDepth >= braceDepth)
                {
                    activeLoops.Pop();
                }

                // Bir blok kapandığında, o bloğu tek deyim olarak saran üst tek-deyim döngüleri de kapanır
                while (activeLoops.Count > 0 && activeLoops.Peek().IsSingleStatement && activeLoops.Peek().CloseBraceDepth == braceDepth)
                {
                    activeLoops.Pop();
                }

                i++;
                continue;
            }

            if (c == ';')
            {
                while (activeLoops.Count > 0 && activeLoops.Peek().IsSingleStatement && activeLoops.Peek().CloseBraceDepth == braceDepth)
                {
                    activeLoops.Pop();
                }

                i++;
                continue;
            }

            if (IsIdentifierStart(c))
            {
                int start = i;
                while (i < len && IsIdentifierPart(code[i])) i++;
                string word = code[start..i];

                if (word is "for" or "while")
                {
                    // do { ... } while (...); kapanışındaki while'ı yeni döngü olarak sayma
                    int ws = SkipWhitespace(code, i);
                    if (ws < len && code[ws] == '(')
                    {
                        int closeParen = FindMatchingDelimiter(code, ws, '(', ')');
                        if (closeParen > ws)
                        {
                            string header = code[(ws + 1)..closeParen];
                            int afterParen = SkipWhitespace(code, closeParen + 1);

                            // do-while'ın sonundaki while(...); ise atla
                            if (word == "while" && afterParen < len && code[afterParen] == ';')
                            {
                                i = afterParen + 1;
                                continue;
                            }

                            string bodyPreview = ExtractStatementOrBlock(code, afterParen);
                            LoopKind kind = ClassifyLoop(word, header, bodyPreview);

                            bool isBlock = afterParen < len && code[afterParen] == '{';
                            activeLoops.Push((kind, braceDepth, !isBlock));

                            string currentComplexity = EvaluateLoopStack(activeLoops);
                            best = MaxComplexity(best, currentComplexity);

                            i = afterParen;
                            continue;
                        }
                    }
                }
                else if (word == "do")
                {
                    int afterDo = SkipWhitespace(code, i);
                    bool isBlock = afterDo < len && code[afterDo] == '{';
                    if (isBlock)
                    {
                        string bodyPreview = ExtractStatementOrBlock(code, afterDo);
                        LoopKind kind = LogStepRegex.IsMatch(bodyPreview) ? LoopKind.Logarithmic : LoopKind.Linear;
                        activeLoops.Push((kind, braceDepth, false));
                        best = MaxComplexity(best, EvaluateLoopStack(activeLoops));
                        i = afterDo;
                        continue;
                    }
                }

                continue;
            }

            i++;
        }

        return best;
    }

    private static LoopKind ClassifyLoop(string keyword, string header, string body)
    {
        // Header veya gövdede üstel/yarılanmalı adım (*=2, /=2, >>=1, mid = (l+r)/2) varsa logaritmik
        if (LogStepRegex.IsMatch(header) || BinarySearchPatternRegex.IsMatch(body))
            return LoopKind.Logarithmic;

        // Gövdede doğrudan yarılanma/ikiye katlama adımı varsa ve for başlığında standart lineer artış yoksa logaritmik
        if (keyword == "while" && LogStepRegex.IsMatch(body))
            return LoopKind.Logarithmic;

        if (keyword == "for")
        {
            string[] parts = header.Split(';');
            if (parts.Length >= 2)
            {
                string condition = parts[1].Trim();
                string step = parts.Length >= 3 ? parts[2].Trim() : string.Empty;

                if (LogStepRegex.IsMatch(step))
                    return LoopKind.Logarithmic;

                // Sabit küçük sayısal sınırlı döngü (örn. for (int i = 0; i < 10; i++)) -> O(1)
                if (IsSmallConstantCondition(condition))
                    return LoopKind.Constant;
            }
        }

        return LoopKind.Linear;
    }

    private static bool IsSmallConstantCondition(string condition)
    {
        if (string.IsNullOrWhiteSpace(condition))
            return false;

        // Koşul içinde döngü değişkeni dışında ikinci bir değişken varsa (örn. i < n) sabit değildir
        var match = ConstantLoopBoundRegex.Match(condition);
        if (!match.Success)
            return false;

        if (!int.TryParse(match.Groups["num"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int bound))
            return false;

        if (bound > 64)
            return false;

        // Sol tarafta tek bir tanımlayıcı (i) ve sağda sabit sayı olmalı
        string stripped = ConstantLoopBoundRegex.Replace(condition, string.Empty);
        var identifiers = Regex.Matches(stripped, @"\b[A-Za-z_][A-Za-z0-9_]*\b");
        return identifiers.Count <= 1;
    }

    private static string EvaluateLoopStack(IEnumerable<(LoopKind Kind, int CloseBraceDepth, bool IsSingleStatement)> stack)
    {
        int linearCount = 0;
        int logCount = 0;

        foreach (var item in stack)
        {
            switch (item.Kind)
            {
                case LoopKind.Linear: linearCount++; break;
                case LoopKind.Logarithmic: logCount++; break;
            }
        }

        return (linearCount, logCount) switch
        {
            (0, 0) => O1,
            (0, >= 1) => OLogN,
            (1, 0) => ON,
            (1, >= 1) => ONLogN,
            (2, _) => ON2,
            (>= 3, _) => ON3,
            _ => O1
        };
    }

    private static (string Time, string Space) AnalyzeRecursionComplexity(string code)
    {
        string bestTime = O1;
        string bestSpace = O1;

        foreach (Match match in FunctionHeaderRegex.Matches(code))
        {
            string funcName = match.Groups["name"].Value;
            if (ControlKeywords.Contains(funcName) || funcName == "main")
                continue;

            int openBrace = match.Index + match.Length - 1;
            int closeBrace = FindMatchingDelimiter(code, openBrace, '{', '}');
            if (closeBrace <= openBrace)
                continue;

            string body = code[(openBrace + 1)..closeBrace];
            var selfCalls = Regex.Matches(body, $@"\b{Regex.Escape(funcName)}\s*\((?<args>[^;{{}}]*)\)");
            if (selfCalls.Count == 0)
                continue;

            bool dividesInput = selfCalls.Cast<Match>().Any(m => DivideCallArgRegex.IsMatch(m.Groups["args"].Value))
                                || BinarySearchPatternRegex.IsMatch(body);
            bool hasLoopInside = Regex.IsMatch(body, @"\b(for|while)\s*\(");

            string funcTime;
            string funcSpace;

            if (selfCalls.Count == 1)
            {
                if (dividesInput)
                {
                    funcTime = hasLoopInside ? ON : OLogN;
                    funcSpace = OLogN;
                }
                else
                {
                    funcTime = hasLoopInside ? ON2 : ON;
                    funcSpace = ON;
                }
            }
            else
            {
                if (dividesInput)
                {
                    // Böl-yönet (örn. mergeSort, quickSort)
                    funcTime = ONLogN;
                    bool allocatesHelper = DynamicAllocRegex.IsMatch(body) || HasVariableOrLargeArray(body);
                    funcSpace = allocatesHelper ? ON : OLogN;
                }
                else
                {
                    // Dallanan saf özyineleme (örn. fib(n-1) + fib(n-2))
                    funcTime = O2N;
                    funcSpace = ON;
                }
            }

            bestTime = MaxComplexity(bestTime, funcTime);
            bestSpace = MaxComplexity(bestSpace, funcSpace);
        }

        return (bestTime, bestSpace);
    }

    private static string AnalyzeStaticSpaceComplexity(string code)
    {
        string bestSpace = O1;

        // 1) Dinamik bellek tahsisleri (malloc / calloc / realloc)
        foreach (Match m in DynamicAllocRegex.Matches(code))
        {
            string args = m.Groups["args"].Value;
            bool isQuadraticAlloc = Regex.IsMatch(args, @"\b[A-Za-z_]\w*\s*\*\s*[A-Za-z_]\w*\b")
                                    && !Regex.IsMatch(args, @"\b[A-Za-z_]\w*\s*\*\s*sizeof\b");
            bool insideLoop = IsPositionInsideLoop(code, m.Index);

            if (isQuadraticAlloc || insideLoop)
                bestSpace = MaxComplexity(bestSpace, ON2);
            else
                bestSpace = MaxComplexity(bestSpace, ON);
        }

        // 2) VLA (değişken boyutlu dizi) ve büyük diziler
        foreach (Match m in ArrayDeclarationRegex.Matches(code))
        {
            string dimsText = m.Groups["dims"].Value;
            var dimMatches = Regex.Matches(dimsText, @"\[(?<expr>[^\]]+)\]");
            if (dimMatches.Count == 0)
                continue;

            int significantDims = 0;
            foreach (Match dim in dimMatches)
            {
                string expr = dim.Groups["expr"].Value.Trim();
                if (int.TryParse(expr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fixedSize))
                {
                    if (fixedSize >= 100)
                        significantDims++;
                }
                else if (!string.IsNullOrWhiteSpace(expr))
                {
                    // Değişken / ifade içeren boyut (VLA veya makro sabiti: a[n], a[MAX])
                    significantDims++;
                }
            }

            string arrSpace = significantDims switch
            {
                1 => ON,
                2 => ON2,
                >= 3 => ON3,
                _ => O1
            };
            bestSpace = MaxComplexity(bestSpace, arrSpace);
        }

        return bestSpace;
    }

    private static bool HasVariableOrLargeArray(string body)
    {
        foreach (Match m in ArrayDeclarationRegex.Matches(body))
        {
            var dimMatches = Regex.Matches(m.Groups["dims"].Value, @"\[(?<expr>[^\]]+)\]");
            foreach (Match dim in dimMatches)
            {
                string expr = dim.Groups["expr"].Value.Trim();
                if (!int.TryParse(expr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int fixedSize) || fixedSize >= 100)
                    return true;
            }
        }
        return false;
    }

    private static bool IsPositionInsideLoop(string code, int position)
    {
        int searchStart = Math.Max(0, position - 400);
        string prefix = code[searchStart..position];
        return Regex.IsMatch(prefix, @"\b(for|while)\s*\([^)]*\)\s*\{[^}]*$");
    }

    // =========================================================================
    // Dinamik Büyüme Eğrisi Analizi
    // =========================================================================

    private static List<ComplexitySample> BuildSamples(
        IReadOnlyList<TestCase> testCases,
        IReadOnlyList<TestCaseRunResult> runResults)
    {
        var raw = new List<ComplexitySample>();
        int count = Math.Min(testCases.Count, runResults.Count);

        for (int i = 0; i < count; i++)
        {
            var run = runResults[i];
            if (run.TimedOut || run.RuntimeError)
                continue;

            double n = EstimateInputSize(testCases[i].Input);
            if (n < 2)
                continue;

            raw.Add(new ComplexitySample(n, Math.Max(0, run.ElapsedMs), Math.Max(0, run.PeakMemoryBytes)));
        }

        // Aynı n değerine sahip örnekleri birleştir (ortalama al) ve n'ye göre sırala
        return raw
            .GroupBy(s => Math.Round(s.InputSize))
            .OrderBy(g => g.Key)
            .Select(g => new ComplexitySample(
                g.Key,
                (long)Math.Round(g.Average(x => x.ElapsedMs)),
                (long)Math.Round(g.Average(x => x.PeakMemoryBytes))))
            .ToList();
    }

    private static (string Complexity, double R2) FitDynamicTimeComplexity(IReadOnlyList<ComplexitySample> samples)
    {
        if (samples.Count < 3)
            return (Unknown, 0);

        double minN = samples[0].InputSize;
        double maxN = samples[^1].InputSize;
        if (minN <= 0 || maxN / minN < 2.0)
            return (Unknown, 0);

        double minT = samples.Min(s => (double)s.ElapsedMs);
        double maxT = samples.Max(s => (double)s.ElapsedMs);

        // Windows süreç başlatma yükü (~15-30 ms) küçük girdilerde gürültü oluşturur;
        // anlamlı zaman artışı yoksa dinamik zaman tahmini belirsiz bırakılır ve statik analiz kullanılır.
        if (maxT < 20 || (maxT - minT) < 10)
            return (Unknown, 0);

        return FitBestGrowthModel(
            samples.Select(s => s.InputSize).ToArray(),
            samples.Select(s => (double)s.ElapsedMs).ToArray(),
            includeConstant: false);
    }

    private static (string Complexity, double R2) FitDynamicSpaceComplexity(IReadOnlyList<ComplexitySample> samples)
    {
        if (samples.Count < 3)
            return (Unknown, 0);

        double minN = samples[0].InputSize;
        double maxN = samples[^1].InputSize;
        if (minN <= 0 || maxN / minN < 2.0)
            return (Unknown, 0);

        double minM = samples.Min(s => (double)s.PeakMemoryBytes);
        double maxM = samples.Max(s => (double)s.PeakMemoryBytes);

        // Bellek artışı 512 KB altındaysa sayfa tahsis gürültüsü baskındır; büyük n'de artış yoksa O(1)
        if (maxM - minM < 512 * 1024)
            return maxN >= 50_000 ? (O1, 0.90) : (Unknown, 0);

        return FitBestGrowthModel(
            samples.Select(s => s.InputSize).ToArray(),
            samples.Select(s => (double)s.PeakMemoryBytes).ToArray(),
            includeConstant: false);
    }

    private static (string Complexity, double R2) FitBestGrowthModel(double[] xs, double[] ys, bool includeConstant)
    {
        var candidates = new List<(string Label, Func<double, double> Basis)>
        {
            (OLogN, n => Math.Log2(Math.Max(2.0, n))),
            (ON, n => n),
            (ONLogN, n => n * Math.Log2(Math.Max(2.0, n))),
            (ON2, n => n * n),
            (ON3, n => n * n * n)
        };

        if (includeConstant)
            candidates.Insert(0, (O1, _ => 1.0));

        string bestLabel = Unknown;
        double bestR2 = -1.0;

        foreach (var (label, basis) in candidates)
        {
            double[] fx = xs.Select(basis).ToArray();
            double r2 = ComputeLinearRegressionR2(fx, ys);
            if (r2 > bestR2)
            {
                bestR2 = r2;
                bestLabel = label;
            }
        }

        return bestR2 >= 0.85 ? (bestLabel, bestR2) : (Unknown, bestR2);
    }

    /// <summary>
    /// <c>y = a * f(x) + b</c> (<c>a >= 0</c>) doğrusal regresyonu ile belirtme katsayısını (<c>R^2</c>) hesaplar.
    /// Sabit terim <c>b</c>, Windows süreç başlatma süresi ve temel bellek tabanını absorbe eder.
    /// </summary>
    private static double ComputeLinearRegressionR2(double[] fx, double[] ys)
    {
        int n = fx.Length;
        if (n < 2) return -1;

        double meanX = fx.Average();
        double meanY = ys.Average();

        double sxx = 0;
        double sxy = 0;
        double syy = 0;

        for (int i = 0; i < n; i++)
        {
            double dx = fx[i] - meanX;
            double dy = ys[i] - meanY;
            sxx += dx * dx;
            sxy += dx * dy;
            syy += dy * dy;
        }

        if (sxx <= 1e-12 || syy <= 1e-12)
            return -1;

        double slope = sxy / sxx;
        if (slope <= 0)
            return -1;

        double intercept = meanY - slope * meanX;
        double ssRes = 0;
        for (int i = 0; i < n; i++)
        {
            double predicted = slope * fx[i] + intercept;
            double diff = ys[i] - predicted;
            ssRes += diff * diff;
        }

        return 1.0 - (ssRes / syy);
    }

    private static string ResolveComplexity(string staticEstimate, string dynamicEstimate, double dynamicR2)
    {
        if (dynamicEstimate == Unknown)
            return staticEstimate;

        if (staticEstimate == Unknown)
            return dynamicEstimate;

        if (staticEstimate == dynamicEstimate)
            return staticEstimate;

        // Dinamik uyum çok yüksekse (R^2 >= 0.94) deneysel ölçümü önceliklendir, aksi halde statik analizi koru
        return dynamicR2 >= 0.94 ? dynamicEstimate : staticEstimate;
    }

    private static long? ComputeMaxPeakMemory(IReadOnlyList<TestCaseRunResult>? runResults)
    {
        if (runResults == null || runResults.Count == 0)
            return null;

        long max = 0;
        foreach (var r in runResults)
        {
            if (r.PeakMemoryBytes > max)
                max = r.PeakMemoryBytes;
        }

        return max > 0 ? max : null;
    }

    // =========================================================================
    // Genel Metin & Sıralama Yardımcıları
    // =========================================================================

    private static string MaxComplexity(string a, string b)
        => Rank(a) >= Rank(b) ? a : b;

    private static int Rank(string complexity) => complexity switch
    {
        Unknown => 0,
        O1 => 1,
        OLogN => 2,
        ON => 3,
        ONLogN => 4,
        ON2 => 5,
        ON3 => 6,
        O2N => 7,
        _ => 0
    };

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';
    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int SkipWhitespace(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
        return index;
    }

    private static int FindMatchingDelimiter(string text, int openIndex, char openChar, char closeChar)
    {
        int depth = 0;
        for (int i = openIndex; i < text.Length; i++)
        {
            if (text[i] == openChar) depth++;
            else if (text[i] == closeChar)
            {
                depth--;
                if (depth == 0) return i;
            }
        }
        return -1;
    }

    private static string ExtractStatementOrBlock(string code, int startIndex)
    {
        if (startIndex >= code.Length)
            return string.Empty;

        if (code[startIndex] == '{')
        {
            int end = FindMatchingDelimiter(code, startIndex, '{', '}');
            return end > startIndex ? code[startIndex..(end + 1)] : code[startIndex..];
        }

        int semi = code.IndexOf(';', startIndex);
        return semi > startIndex ? code[startIndex..(semi + 1)] : code[startIndex..];
    }
}
