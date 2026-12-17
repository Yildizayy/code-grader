using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ProgLab.Models;

namespace ProgLab.Evaluation;

/// <summary>
/// <see cref="ComplexityAnalyzer"/> tarafından üretilen hibrit (statik + dinamik) analiz raporu.
/// </summary>
public sealed record ComplexityAnalysisReport
{
    public ComplexityResult Complexity { get; init; } = new();
    public long? PeakMemoryBytes { get; init; }
    public string StaticTimeComplexity { get; init; } = ComplexityAnalyzer.Unknown;
    public string StaticSpaceComplexity { get; init; } = ComplexityAnalyzer.Unknown;
}

/// <summary>
/// C kaynak kodunun statik yapısal analizini (döngü derinliği, logaritmik adımlar, özyineleme,
/// fonksiyon çağrıları, bellek tahsisleri) ve <see cref="GrowthAnalyzer"/> ölçümünü birleştirerek standart Big-O zaman ve bellek karmaşıklığını tahmin eder.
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
        @"([\*/]=\s*(?:[2-9]|\d{2,})\b|(?:>>|<<)=\s*[1-9]|\b(?<v>[A-Za-z_]\w*)\s*=\s*\k<v>\s*(?:[\*/]\s*(?:[2-9]|\d{2,})\b|(?:>>|<<)\s*[1-9])|\b(?<w>[A-Za-z_]\w*)\s*=\s*2\s*\*\s*\k<w>\b)",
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
    /// Statik analizi büyüyen girdi ölçümüyle (varsa) birleştirir. Ölçüm büyümenin derecesini (n, n², n³, 2^n)
    /// kesin verir ama log n çarpanını ayırt edemez; o ayrım statik analizden gelir.
    /// </summary>
    public ComplexityAnalysisReport Analyze(
        string cCode,
        IReadOnlyList<TestCaseRunResult>? runResults = null,
        GrowthReport? growth = null)
    {
        growth ??= GrowthReport.None;
        ComplexityResult s = AnalyzeStatic(cCode);
        bool hasLogStep = !string.IsNullOrWhiteSpace(cCode) && HasHalvingStep(StripCommentsLiteralsAndIncludes(cCode));

        return new ComplexityAnalysisReport
        {
            Complexity = new ComplexityResult
            {
                Time = CombineTime(s.Time, growth, hasLogStep),
                Space = CombineSpace(s.Space, growth)
            },
            PeakMemoryBytes = ComputeMaxPeakMemory(runResults),
            StaticTimeComplexity = s.Time,
            StaticSpaceComplexity = s.Space
        };
    }

    private static string CombineTime(string staticTime, GrowthReport growth, bool hasLogStep)
    {
        if (growth.IsExponential)
            return O2N;

        return growth.TimeDegree switch
        {
            1 when staticTime is ON or ONLogN => staticTime,
            1 => hasLogStep && Rank(staticTime) > Rank(ONLogN) ? ONLogN : ON,
            2 => ON2,
            3 => ON3,
            _ => staticTime
        };
    }

    private static string CombineSpace(string staticSpace, GrowthReport growth) => growth.SpaceDegree switch
    {
        // 1-baytlık dizilerde (char/bool malloc(n)) n = 262_144 için artış 512 KB eşiğinin altında kalabilir;
        // statik analiz zaten dinamik bellek/VLA büyümesi tespit ettiyse dinamik 0 bunu O(1)'e ezmez.
        0 when staticSpace == Unknown => O1,
        0 => staticSpace,
        1 => ON,
        2 => ON2,
        _ => staticSpace
    };

    private static bool HasHalvingStep(string cleaned)
        => LogStepRegex.IsMatch(cleaned) || BinarySearchPatternRegex.IsMatch(cleaned) ||
           Regex.IsMatch(cleaned, @"\bqsort\s*\(");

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

        (_, string recursionSpace) = AnalyzeRecursionComplexity(cleaned);
        string allocSpace = AnalyzeStaticSpaceComplexity(cleaned);
        string time = AnalyzeTime(cleaned);

        if (time == Unknown)
            time = O1;

        string space = MaxComplexity(allocSpace, recursionSpace);
        if (space == Unknown)
            space = O1;

        return new ComplexityResult { Time = time, Space = space };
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

    /// <summary>
    /// main'den başlayarak çağrılan fonksiyonların maliyetini çağrıldıkları döngülerle çarpar:
    /// döngü içinde çağrılan O(n) bir fonksiyon toplamda O(n^2) eder.
    /// </summary>
    private static string AnalyzeTime(string code)
    {
        var bodies = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match match in FunctionHeaderRegex.Matches(code))
        {
            string name = match.Groups["name"].Value;
            int open = match.Index + match.Length - 1;
            int close = FindMatchingDelimiter(code, open, '{', '}');
            if (!ControlKeywords.Contains(name) && close > open)
                bodies.TryAdd(name, code[(open + 1)..close]);
        }

        // Standart kütüphane qsort kullanımı en az O(n log n) zaman gerektirir
        var costs = new Dictionary<string, string>(StringComparer.Ordinal) { ["qsort"] = ONLogN };

        string CostOf(string name)
        {
            if (costs.TryGetValue(name, out string? known))
                return known;
            if (!bodies.TryGetValue(name, out string? body))
                return O1;

            costs[name] = O1; // karşılıklı özyinelemede sonsuz döngüye girmemek için
            string recursion = AnalyzeRecursionComplexity(code, name).Time;
            string own = AnalyzeLoopTimeComplexity(body, CostOf);
            // Özyinelemeli fonksiyonda döngünün etkisi özyineleme kuralına zaten dahildir
            return costs[name] = recursion == O1 ? own : recursion;
        }

        if (bodies.ContainsKey("main"))
            return CostOf("main");

        return bodies.Count == 0
            ? AnalyzeLoopTimeComplexity(code, _ => O1)
            : bodies.Keys.Select(CostOf).Aggregate(O1, MaxComplexity);
    }

    private static string AnalyzeLoopTimeComplexity(string code, Func<string, string> calleeCost)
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
                else
                {
                    int paren = SkipWhitespace(code, i);
                    if (paren < len && code[paren] == '(')
                        best = MaxComplexity(best, EvaluateLoopStack(activeLoops, calleeCost(word)));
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

        // Öklid algoritması (b = a % b): kalan her iki adımda en az yarıya iner
        if (keyword == "while" && Regex.Match(header, @"^\s*(?<v>[A-Za-z_]\w*)\s*(?:!=\s*0|>\s*0)?\s*$") is { Success: true } cond &&
            Regex.IsMatch(body, $@"\b{cond.Groups["v"].Value}\s*=\s*[A-Za-z_]\w*\s*%"))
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

    private static string EvaluateLoopStack(
        IEnumerable<(LoopKind Kind, int CloseBraceDepth, bool IsSingleStatement)> stack, string innerCost = O1)
    {
        if (innerCost == O2N)
            return O2N;

        // Döngü gövdesinde çağrılan fonksiyonun maliyeti
        (int linearCount, int logCount) = innerCost switch
        {
            OLogN => (0, 1),
            ON => (1, 0),
            ONLogN => (1, 1),
            ON2 => (2, 0),
            ON3 => (3, 0),
            _ => (0, 0)
        };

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

    private static (string Time, string Space) AnalyzeRecursionComplexity(string code, string? onlyFunction = null)
    {
        string bestTime = O1;
        string bestSpace = O1;

        foreach (Match match in FunctionHeaderRegex.Matches(code))
        {
            string funcName = match.Groups["name"].Value;
            if (ControlKeywords.Contains(funcName) || funcName == "main")
                continue;
            if (onlyFunction != null && funcName != onlyFunction)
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
