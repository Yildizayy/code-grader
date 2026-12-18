using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ProgLab.Views.Student;

/// <summary>
/// LabRat karanlık temasına uyumlu, senkronize satır numaralı, akıllı girintili (Tab / Enter)
/// ve C11 sözdizimi vurgulu saf WPF kod editörü kontrolü.
/// </summary>
public partial class CCodeEditor : UserControl
{
    private const string IndentUnit = "    ";
    private bool _isUpdatingCode;
    private ScrollViewer? _editorScrollViewer;

    public static readonly DependencyProperty CodeProperty =
        DependencyProperty.Register(
            nameof(Code),
            typeof(string),
            typeof(CCodeEditor),
            new FrameworkPropertyMetadata(
                string.Empty,
                FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnCodePropertyChanged));

    public string Code
    {
        get => (string)GetValue(CodeProperty);
        set => SetValue(CodeProperty, value);
    }

    public CCodeEditor()
    {
        InitializeComponent();

        GutterControl.AttachEditor(EditorTextBox);
        SyntaxOverlay.AttachEditor(EditorTextBox);

        EditorTextBox.AddHandler(
            ScrollViewer.ScrollChangedEvent,
            new ScrollChangedEventHandler(EditorTextBox_ScrollChanged));

        Loaded += (_, _) =>
        {
            SyncTextFromDependencyProperty();
            EnsureScrollViewerHooked();
            RefreshOverlays();
        };
    }

    private static void OnCodePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is CCodeEditor editor && !editor._isUpdatingCode)
        {
            editor.SyncTextFromDependencyProperty();
        }
    }

    private void SyncTextFromDependencyProperty()
    {
        string incoming = Code ?? string.Empty;
        if (string.Equals(EditorTextBox.Text, incoming, StringComparison.Ordinal))
            return;

        _isUpdatingCode = true;
        try
        {
            EditorTextBox.Text = incoming;
            EditorTextBox.CaretIndex = Math.Min(EditorTextBox.CaretIndex, incoming.Length);
            EditorTextBox.ScrollToHome();
        }
        finally
        {
            _isUpdatingCode = false;
        }

        UpdateCaretStatus();
        RefreshOverlays();
        Dispatcher.BeginInvoke(RefreshOverlays, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void EnsureScrollViewerHooked()
    {
        if (_editorScrollViewer != null)
            return;

        _editorScrollViewer = FindVisualChild<ScrollViewer>(EditorTextBox);
    }

    private void EditorTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUpdatingCode)
        {
            _isUpdatingCode = true;
            try
            {
                SetCurrentValue(CodeProperty, EditorTextBox.Text);
            }
            finally
            {
                _isUpdatingCode = false;
            }
        }

        UpdateCaretStatus();
        RefreshOverlays();
        Dispatcher.BeginInvoke(RefreshOverlays, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void EditorTextBox_SelectionChanged(object sender, RoutedEventArgs e)
    {
        UpdateCaretStatus();
        RefreshOverlays();
        Dispatcher.BeginInvoke(RefreshOverlays, System.Windows.Threading.DispatcherPriority.Render);
    }

    private void EditorTextBox_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        RefreshOverlays();
    }

    private void EditorTextBox_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        RefreshOverlays();
    }

    private void EditorTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            HandleTabKey(shiftPressed: (Keyboard.Modifiers & ModifierKeys.Shift) == ModifierKeys.Shift);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            HandleEnterAutoIndent();
            e.Handled = true;
        }
    }

    private void HandleTabKey(bool shiftPressed)
    {
        string text = EditorTextBox.Text;
        int selStart = EditorTextBox.SelectionStart;
        int selLength = EditorTextBox.SelectionLength;

        if (!shiftPressed && selLength == 0)
        {
            // Tek imleçte 4 boşluk ekle
            EditorTextBox.SelectedText = IndentUnit;
            EditorTextBox.CaretIndex = selStart + IndentUnit.Length;
            EditorTextBox.SelectionLength = 0;
            return;
        }

        // Çok satırlı seçimde veya Shift+Tab durumunda ilgili satırları toplu girintile / geri al
        int lineCount = EditorTextBox.LineCount;
        if (lineCount <= 0)
            return;

        int safeSelStart = Math.Clamp(selStart, 0, text.Length);
        int endAnchor = selLength > 0 ? Math.Clamp(selStart + selLength - 1, safeSelStart, text.Length) : safeSelStart;
        int startLine = EditorTextBox.GetLineIndexFromCharacterIndex(safeSelStart);
        int endLine = EditorTextBox.GetLineIndexFromCharacterIndex(endAnchor);
        if (startLine < 0 || endLine < 0 || startLine >= lineCount || endLine >= lineCount)
            return;

        int blockStart = EditorTextBox.GetCharacterIndexFromLineIndex(startLine);
        int lastLineStart = EditorTextBox.GetCharacterIndexFromLineIndex(endLine);
        int lastLineLen = EditorTextBox.GetLineLength(endLine);
        if (blockStart < 0 || lastLineStart < 0 || lastLineLen < 0)
            return;
        int blockEnd = Math.Min(text.Length, lastLineStart + lastLineLen);

        string block = text[blockStart..blockEnd];
        string[] lines = block.Split('\n');
        var sb = new StringBuilder(block.Length + lines.Length * 4);

        int firstLineDelta = 0;
        int totalDelta = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (shiftPressed)
            {
                int removeCount = CountLeadingIndentToRemove(line);
                if (i == 0) firstLineDelta = -removeCount;
                totalDelta -= removeCount;
                sb.Append(line[removeCount..]);
            }
            else
            {
                if (i == 0) firstLineDelta = IndentUnit.Length;
                totalDelta += IndentUnit.Length;
                sb.Append(IndentUnit).Append(line);
            }

            if (i < lines.Length - 1)
                sb.Append('\n');
        }

        EditorTextBox.Select(blockStart, blockEnd - blockStart);
        EditorTextBox.SelectedText = sb.ToString();

        if (selLength == 0)
        {
            int newCaret = Math.Max(blockStart, selStart + firstLineDelta);
            EditorTextBox.Select(newCaret, 0);
        }
        else
        {
            int newStart = Math.Max(blockStart, selStart + firstLineDelta);
            int newLen = Math.Max(0, selLength + totalDelta - firstLineDelta);
            EditorTextBox.Select(newStart, newLen);
        }
    }

    private void HandleEnterAutoIndent()
    {
        string text = EditorTextBox.Text;
        int caret = Math.Clamp(EditorTextBox.SelectionStart, 0, text.Length);

        int lineStart = 0;
        int lineCount = EditorTextBox.LineCount;
        if (lineCount > 0)
        {
            int lineIndex = EditorTextBox.GetLineIndexFromCharacterIndex(caret);
            if (lineIndex >= 0 && lineIndex < lineCount)
            {
                int idx = EditorTextBox.GetCharacterIndexFromLineIndex(lineIndex);
                if (idx >= 0)
                    lineStart = idx;
            }
            else if (caret > 0)
            {
                int prevNewline = text.LastIndexOf('\n', caret - 1);
                lineStart = prevNewline >= 0 ? prevNewline + 1 : 0;
            }
        }
        else if (caret > 0)
        {
            int prevNewline = text.LastIndexOf('\n', caret - 1);
            lineStart = prevNewline >= 0 ? prevNewline + 1 : 0;
        }

        int prefixLen = Math.Max(0, caret - lineStart);
        string lineBeforeCaret = text.Substring(lineStart, prefixLen);

        string baseIndent = ExtractLeadingWhitespace(lineBeforeCaret);
        string trimmedBefore = lineBeforeCaret.TrimEnd();
        bool opensBlock = trimmedBefore.EndsWith('{');

        int afterSelection = Math.Min(text.Length, caret + EditorTextBox.SelectionLength);
        char nextNonSpace = PeekNextNonSpaceCharOnLine(text, afterSelection);

        if (opensBlock && nextNonSpace == '}')
        {
            // "{" ile "}" arasında Enter'a basıldığında orta satıra girintili imleç yerleştir
            string innerIndent = baseIndent + IndentUnit;
            string insertion = $"\n{innerIndent}\n{baseIndent}";
            EditorTextBox.SelectedText = insertion;
            EditorTextBox.CaretIndex = caret + 1 + innerIndent.Length;
            EditorTextBox.SelectionLength = 0;
            return;
        }

        string nextIndent = opensBlock ? baseIndent + IndentUnit : baseIndent;
        string newlineInsert = "\n" + nextIndent;
        EditorTextBox.SelectedText = newlineInsert;
        EditorTextBox.CaretIndex = caret + newlineInsert.Length;
        EditorTextBox.SelectionLength = 0;
    }

    private static int CountLeadingIndentToRemove(string line)
    {
        if (line.Length == 0) return 0;
        if (line[0] == '\t') return 1;

        int spaces = 0;
        while (spaces < IndentUnit.Length && spaces < line.Length && line[spaces] == ' ')
            spaces++;
        return spaces;
    }

    private static string ExtractLeadingWhitespace(string line)
    {
        int i = 0;
        while (i < line.Length && (line[i] == ' ' || line[i] == '\t'))
            i++;
        return i > 0 ? line[..i] : string.Empty;
    }

    private static char PeekNextNonSpaceCharOnLine(string text, int startIndex)
    {
        for (int i = startIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r' || c == '\n') return '\0';
            if (c != ' ' && c != '\t') return c;
        }
        return '\0';
    }

    private void UpdateCaretStatus()
    {
        if (EditorTextBox == null || CaretStatusText == null)
            return;

        int lineCount = EditorTextBox.LineCount;
        int caret = Math.Clamp(EditorTextBox.CaretIndex, 0, EditorTextBox.Text.Length);
        if (lineCount <= 0)
        {
            CaretStatusText.Text = "Satır 1, Sütun 1";
            return;
        }

        try
        {
            int line = EditorTextBox.GetLineIndexFromCharacterIndex(caret);
            if (line < 0 || line >= lineCount)
                line = Math.Clamp(line, 0, lineCount - 1);

            int lineStart = EditorTextBox.GetCharacterIndexFromLineIndex(line);
            if (lineStart < 0)
                lineStart = 0;

            int col = Math.Max(0, caret - lineStart) + 1;
            CaretStatusText.Text = $"Satır {line + 1}, Sütun {col}";
        }
        catch (ArgumentOutOfRangeException)
        {
            CaretStatusText.Text = "Satır 1, Sütun 1";
        }
    }

    private void RefreshOverlays()
    {
        GutterControl.InvalidateVisual();
        SyntaxOverlay.InvalidateVisual();
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            var nested = FindVisualChild<T>(child);
            if (nested != null) return nested;
        }
        return null;
    }
}

/// <summary>
/// <see cref="CCodeEditor"/> sol kenarında dikey kaydırmayla birebir senkronize satır numaralarını çizer.
/// </summary>
internal sealed class LineNumberGutter : FrameworkElement
{
    private static readonly Typeface NormalTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface ActiveTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    private static readonly Brush NormalBrush = CreateFrozenBrush("#64748B");
    private static readonly Brush ActiveBrush = CreateFrozenBrush("#2DD4BF");
    private static readonly Brush ActiveRowBgBrush = CreateFrozenBrush("#16223A");

    private TextBox? _editor;

    public void AttachEditor(TextBox editor) => _editor = editor;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (_editor == null || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double fontSize = _editor.FontSize;
        int lineCount = _editor.LineCount;
        if (lineCount <= 0)
        {
            DrawLineNumber(dc, 1, _editor.Padding.Top, fontSize * 1.3, isActive: true, fontSize, dpi);
            return;
        }

        int safeCaret = Math.Clamp(_editor.CaretIndex, 0, _editor.Text.Length);
        int activeLine = _editor.GetLineIndexFromCharacterIndex(safeCaret);

        int firstVisible = _editor.GetFirstVisibleLineIndex();
        int lastVisible = _editor.GetLastVisibleLineIndex();

        if (firstVisible < 0 || firstVisible >= lineCount || lastVisible < firstVisible)
        {
            DrawLineNumber(dc, 1, _editor.Padding.Top, fontSize * 1.3, isActive: true, fontSize, dpi);
            return;
        }

        lastVisible = Math.Min(lastVisible + 1, lineCount - 1);

        for (int line = firstVisible; line <= lastVisible; line++)
        {
            if (line >= _editor.LineCount)
                break;

            int charIndex;
            Rect rect;
            try
            {
                charIndex = _editor.GetCharacterIndexFromLineIndex(line);
                if (charIndex < 0) continue;
                rect = _editor.GetRectFromCharacterIndex(charIndex);
            }
            catch (ArgumentOutOfRangeException)
            {
                break;
            }

            if (rect.IsEmpty) continue;

            if (rect.Bottom < 0 || rect.Top > ActualHeight)
                continue;

            DrawLineNumber(dc, line + 1, rect.Top, rect.Height, line == activeLine, fontSize, dpi);
        }
    }

    private void DrawLineNumber(DrawingContext dc, int number, double top, double rowHeight, bool isActive, double fontSize, double dpi)
    {
        if (isActive && rowHeight > 0)
        {
            dc.DrawRectangle(ActiveRowBgBrush, null, new Rect(0, top, ActualWidth, rowHeight));
        }

        var ft = new FormattedText(
            number.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            isActive ? ActiveTypeface : NormalTypeface,
            fontSize,
            isActive ? ActiveBrush : NormalBrush,
            null,
            TextFormattingMode.Display,
            dpi);

        double x = Math.Max(4, ActualWidth - ft.Width - 10);
        double y = top + Math.Max(0, (rowHeight - ft.Height) / 2.0);
        dc.DrawText(ft, new Point(x, y));
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

/// <summary>
/// <see cref="TextBox"/> içindeki görünür satırları birebir aynı koordinatlarda C11 sözdizimi
/// renkleriyle çizen hafif görsel katman (yalnızca görünür satırları renklendirir).
/// </summary>
internal sealed class CodeSyntaxOverlay : FrameworkElement
{
    private static readonly Typeface CodeTypeface = new(new FontFamily("Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    private static readonly Brush DefaultBrush = CreateFrozenBrush("#E2E8F0");
    private static readonly Brush KeywordBrush = CreateFrozenBrush("#38BDF8");
    private static readonly Brush TypeBrush = CreateFrozenBrush("#2DD4BF");
    private static readonly Brush PreprocessorBrush = CreateFrozenBrush("#C084FC");
    private static readonly Brush StringBrush = CreateFrozenBrush("#4ADE80");
    private static readonly Brush NumberBrush = CreateFrozenBrush("#FB923C");
    private static readonly Brush CommentBrush = CreateFrozenBrush("#64748B");
    private static readonly Brush StdFuncBrush = CreateFrozenBrush("#FDE047");
    private static readonly Brush ActiveLineBrush = CreateFrozenBrush("#16223A");

    private static readonly HashSet<string> Keywords = new(StringComparer.Ordinal)
    {
        "if", "else", "for", "while", "do", "switch", "case", "default",
        "break", "continue", "return", "goto", "sizeof", "typedef",
        "struct", "union", "enum", "const", "static", "extern",
        "volatile", "register", "inline", "restrict", "auto"
    };

    private static readonly HashSet<string> PrimitiveTypes = new(StringComparer.Ordinal)
    {
        "void", "int", "long", "short", "char", "float", "double",
        "signed", "unsigned", "bool", "_Bool", "size_t", "ssize_t",
        "int8_t", "int16_t", "int32_t", "int64_t",
        "uint8_t", "uint16_t", "uint32_t", "uint64_t",
        "FILE", "NULL", "true", "false", "EOF"
    };

    private static readonly HashSet<string> StdFunctions = new(StringComparer.Ordinal)
    {
        "main", "printf", "scanf", "fprintf", "fscanf", "sprintf", "sscanf",
        "fgets", "fputs", "puts", "getchar", "putchar",
        "malloc", "calloc", "realloc", "free",
        "strlen", "strcpy", "strncpy", "strcat", "strcmp", "strncmp", "memset", "memcpy",
        "qsort", "bsearch", "abs", "labs", "sqrt", "pow", "fabs", "floor", "ceil", "exit"
    };

    private TextBox? _editor;

    public void AttachEditor(TextBox editor) => _editor = editor;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        if (_editor == null || ActualWidth <= 0 || ActualHeight <= 0)
            return;

        string fullText = _editor.Text;
        int lineCount = _editor.LineCount;
        if (lineCount <= 0)
            return;

        int safeCaret = Math.Clamp(_editor.CaretIndex, 0, fullText.Length);
        int activeLine = _editor.GetLineIndexFromCharacterIndex(safeCaret);

        // Aktif satır arka plan vurgusu
        if (activeLine >= 0 && activeLine < lineCount)
        {
            try
            {
                int activeCharIdx = _editor.GetCharacterIndexFromLineIndex(activeLine);
                if (activeCharIdx >= 0)
                {
                    Rect activeRect = _editor.GetRectFromCharacterIndex(activeCharIdx);
                    if (!activeRect.IsEmpty && activeRect.Height > 0)
                    {
                        dc.DrawRectangle(ActiveLineBrush, null, new Rect(0, activeRect.Top, ActualWidth, activeRect.Height));
                    }
                }
            }
            catch (ArgumentOutOfRangeException)
            {
                // Yüksek DPI / yerleşim yenilenirken geçici indeks uyuşmazlığı yok sayılır
            }
        }

        if (string.IsNullOrEmpty(fullText))
            return;

        int firstVisible = _editor.GetFirstVisibleLineIndex();
        int lastVisible = _editor.GetLastVisibleLineIndex();
        if (firstVisible < 0 || firstVisible >= lineCount || lastVisible < firstVisible)
            return;

        lastVisible = Math.Min(lastVisible + 1, lineCount - 1);
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double fontSize = _editor.FontSize;

        // Görünür alandan önceki çok satırlı yorum /* ... */ durumunu hesapla
        bool inBlockComment = ComputeBlockCommentStateBeforeLine(_editor, firstVisible);

        dc.PushClip(new RectangleGeometry(new Rect(0, 0, ActualWidth, ActualHeight)));
        try
        {
            for (int line = firstVisible; line <= lastVisible; line++)
            {
                if (line >= _editor.LineCount)
                    break;

                int lineStart;
                string rawLine;
                Rect charRect;
                try
                {
                    lineStart = _editor.GetCharacterIndexFromLineIndex(line);
                    if (lineStart < 0) continue;

                    rawLine = _editor.GetLineText(line);
                    charRect = _editor.GetRectFromCharacterIndex(lineStart);
                }
                catch (ArgumentOutOfRangeException)
                {
                    // Yüksek DPI / kaydırma / yeniden boyutlandırma sırasında WPF satır düzeni henüz güncellenmemiş olabilir
                    break;
                }

                string lineText = rawLine.TrimEnd('\r', '\n');
                if (charRect.IsEmpty)
                {
                    inBlockComment = AdvanceBlockCommentState(lineText, inBlockComment);
                    continue;
                }

                if (lineText.Length == 0)
                    continue;

                var ft = new FormattedText(
                    lineText,
                    CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,
                    CodeTypeface,
                    fontSize,
                    DefaultBrush,
                    null,
                    TextFormattingMode.Display,
                    dpi);

                inBlockComment = ApplyCSyntaxHighlighting(ft, lineText, inBlockComment);
                dc.DrawText(ft, new Point(charRect.Left, charRect.Top));
            }
        }
        finally
        {
            dc.Pop();
        }
    }

    private static bool ComputeBlockCommentStateBeforeLine(TextBox editor, int targetLine)
    {
        bool inComment = false;
        int safeTarget = Math.Min(targetLine, Math.Max(0, editor.LineCount));
        for (int line = 0; line < safeTarget; line++)
        {
            if (line >= editor.LineCount)
                break;

            try
            {
                string lineText = editor.GetLineText(line);
                inComment = AdvanceBlockCommentState(lineText, inComment);
            }
            catch (ArgumentOutOfRangeException)
            {
                break;
            }
        }
        return inComment;
    }

    private static bool AdvanceBlockCommentState(string line, bool inBlockComment)
    {
        int i = 0;
        int len = line.Length;
        while (i < len)
        {
            if (inBlockComment)
            {
                int end = line.IndexOf("*/", i, StringComparison.Ordinal);
                if (end < 0) return true;
                inBlockComment = false;
                i = end + 2;
                continue;
            }

            char c = line[i];
            char next = i + 1 < len ? line[i + 1] : '\0';

            if (c == '/' && next == '/')
                return false;

            if (c == '/' && next == '*')
            {
                inBlockComment = true;
                i += 2;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                i = SkipQuotedLiteral(line, i, c);
                continue;
            }

            i++;
        }
        return inBlockComment;
    }

    private static bool ApplyCSyntaxHighlighting(FormattedText ft, string line, bool inBlockComment)
    {
        int i = 0;
        int len = line.Length;

        // Satır başı ön işlemci direktifi (#include, #define, #ifdef ...)
        if (!inBlockComment)
        {
            int ws = 0;
            while (ws < len && (line[ws] == ' ' || line[ws] == '\t')) ws++;
            if (ws < len && line[ws] == '#')
            {
                int commentStart = FindLineCommentOutsideQuotes(line, ws);
                int directiveLen = (commentStart >= 0 ? commentStart : len) - ws;
                if (directiveLen > 0)
                    ft.SetForegroundBrush(PreprocessorBrush, ws, directiveLen);

                // #include <stdio.h> veya "..." içi yeşil vurgulanabilir
                int quoteStart = line.IndexOf('"', ws);
                if (quoteStart >= 0 && (commentStart < 0 || quoteStart < commentStart))
                {
                    int quoteEnd = SkipQuotedLiteral(line, quoteStart, '"');
                    ft.SetForegroundBrush(StringBrush, quoteStart, quoteEnd - quoteStart);
                }
                else
                {
                    int angleStart = line.IndexOf('<', ws);
                    int angleEnd = angleStart >= 0 ? line.IndexOf('>', angleStart + 1) : -1;
                    if (angleStart >= 0 && angleEnd > angleStart && (commentStart < 0 || angleEnd < commentStart))
                        ft.SetForegroundBrush(StringBrush, angleStart, angleEnd - angleStart + 1);
                }

                if (commentStart >= 0)
                {
                    ft.SetForegroundBrush(CommentBrush, commentStart, len - commentStart);
                    ft.SetFontStyle(FontStyles.Italic, commentStart, len - commentStart);
                }
                return false;
            }
        }

        while (i < len)
        {
            if (inBlockComment)
            {
                int end = line.IndexOf("*/", i, StringComparison.Ordinal);
                int segLen = (end < 0 ? len : end + 2) - i;
                ft.SetForegroundBrush(CommentBrush, i, segLen);
                ft.SetFontStyle(FontStyles.Italic, i, segLen);
                if (end < 0) return true;
                inBlockComment = false;
                i = end + 2;
                continue;
            }

            char c = line[i];
            char next = i + 1 < len ? line[i + 1] : '\0';

            if (c == '/' && next == '/')
            {
                ft.SetForegroundBrush(CommentBrush, i, len - i);
                ft.SetFontStyle(FontStyles.Italic, i, len - i);
                return false;
            }

            if (c == '/' && next == '*')
            {
                inBlockComment = true;
                int end = line.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int segLen = (end < 0 ? len : end + 2) - i;
                ft.SetForegroundBrush(CommentBrush, i, segLen);
                ft.SetFontStyle(FontStyles.Italic, i, segLen);
                if (end < 0) return true;
                inBlockComment = false;
                i = end + 2;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                int end = SkipQuotedLiteral(line, i, c);
                ft.SetForegroundBrush(StringBrush, i, end - i);
                i = end;
                continue;
            }

            if (char.IsDigit(c))
            {
                int start = i;
                while (i < len && (char.IsLetterOrDigit(line[i]) || line[i] == '.' || line[i] == '_'))
                    i++;
                ft.SetForegroundBrush(NumberBrush, start, i - start);
                continue;
            }

            if (char.IsLetter(c) || c == '_')
            {
                int start = i;
                while (i < len && (char.IsLetterOrDigit(line[i]) || line[i] == '_'))
                    i++;

                string token = line[start..i];
                if (Keywords.Contains(token))
                    ft.SetForegroundBrush(KeywordBrush, start, i - start);
                else if (PrimitiveTypes.Contains(token))
                    ft.SetForegroundBrush(TypeBrush, start, i - start);
                else if (StdFunctions.Contains(token))
                    ft.SetForegroundBrush(StdFuncBrush, start, i - start);

                continue;
            }

            i++;
        }

        return inBlockComment;
    }

    private static int SkipQuotedLiteral(string line, int start, char quote)
    {
        int i = start + 1;
        while (i < line.Length)
        {
            if (line[i] == '\\')
            {
                i += 2;
                continue;
            }
            if (line[i] == quote)
            {
                i++;
                break;
            }
            i++;
        }
        return Math.Min(line.Length, i);
    }

    private static int FindLineCommentOutsideQuotes(string line, int start)
    {
        int i = start;
        while (i < line.Length)
        {
            if (line[i] == '"' || line[i] == '\'')
            {
                i = SkipQuotedLiteral(line, i, line[i]);
                continue;
            }
            if (line[i] == '/' && i + 1 < line.Length && line[i + 1] == '/')
                return i;
            i++;
        }
        return -1;
    }

    private static SolidColorBrush CreateFrozenBrush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
