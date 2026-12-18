using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>Kodlama sorusu seçim listesindeki öğe.</summary>
public class CodingQuestionChoice
{
    public Question Question { get; init; } = null!;
    public int Number { get; init; }
    public string Label => $"Soru {Number}: {Shorten(Question.Text)}";

    private static string Shorten(string text)
    {
        var oneLine = (text ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        return oneLine.Length <= 70 ? oneLine : oneLine[..69] + "…";
    }
}

/// <summary>Karşılaştırma tablosunda bir öğrencinin satırı.</summary>
public class CodeComparisonRow
{
    public int StudentId { get; init; }
    public string StudentName { get; init; } = "";
    public string StudentNumber { get; init; } = "-";
    /// <summary>Aynı adlı öğrenciler seçim kutularında numarayla ayrılır.</summary>
    public string DisplayName => StudentNumber == "-" ? StudentName : $"{StudentName} ({StudentNumber})";
    public string Code { get; init; } = "";
    public bool HasCode => !string.IsNullOrWhiteSpace(Code);
    public string CompileText { get; init; } = "";
    public string CompileForeground { get; init; } = "#FF556275";
    public string TestsText { get; init; } = "";
    public double TestRatio { get; init; }
    public string MeasuredTime { get; init; } = "";
    public string TimeMatchText { get; init; } = "";
    public string TimeMatchBackground { get; init; } = "#FFDEE4EB";
    public string TimeMatchForeground { get; init; } = "#FF556275";
    public string MeasuredSpace { get; init; } = "";
    public string SpaceMatchText { get; init; } = "";
    public string SpaceMatchBackground { get; init; } = "#FFDEE4EB";
    public string SpaceMatchForeground { get; init; } = "#FF556275";
    public string MemoryText { get; init; } = "—";
    public long PeakMemory { get; init; }
    public string RunTimeText { get; init; } = "—";
    public long RunTimeMs { get; init; }
    public double Fraction { get; init; }
    public string ScoreText => $"%{Fraction * 100:0}";
    public string Summary => $"{CompileText}  ·  Test {TestsText}  ·  ⏱ {MeasuredTime}  ·  💾 {MeasuredSpace} ({MemoryText})  ·  Süre {RunTimeText}  ·  Puan {ScoreText}";

    public override string ToString() => DisplayName;
}

/// <summary>
/// Öğrenci kodlarının doğruluk ve karmaşıklık sonuçlarını karşılaştırmalı gösterir
/// (Eğitmen arayüzü maddesi 5 / Hedef 6). İki öğrencinin kodu yan yana açılabilir.
/// </summary>
public class CodeComparisonViewModel : ObservableObject, IDisposable
{
    public ObservableCollection<Exam> Exams { get; } = new();
    public ObservableCollection<CodingQuestionChoice> CodingQuestions { get; } = new();
    public ObservableCollection<CodeComparisonRow> Rows { get; } = new();

    private Dictionary<int, Question> _questionsById = new();

    private Exam? _selectedExam;
    public Exam? SelectedExam
    {
        get => _selectedExam;
        set { if (Set(ref _selectedExam, value)) LoadCodingQuestions(); }
    }

    private CodingQuestionChoice? _selectedQuestion;
    public CodingQuestionChoice? SelectedQuestion
    {
        get => _selectedQuestion;
        set
        {
            if (Set(ref _selectedQuestion, value))
            {
                OnPropertyChanged(nameof(ExpectedTime));
                OnPropertyChanged(nameof(ExpectedSpace));
                OnPropertyChanged(nameof(TestCount));
                BuildRows();
            }
        }
    }

    public string ExpectedTime => Blank(SelectedQuestion?.Question.ExpectedTimeComplexity);
    public string ExpectedSpace => Blank(SelectedQuestion?.Question.ExpectedSpaceComplexity);
    public string TestCount => SelectedQuestion == null ? "—" : SelectedQuestion.Question.TestCases.Count.ToString();

    private CodeComparisonRow? _leftRow;
    public CodeComparisonRow? LeftRow { get => _leftRow; set => Set(ref _leftRow, value); }

    private CodeComparisonRow? _rightRow;
    public CodeComparisonRow? RightRow { get => _rightRow; set => Set(ref _rightRow, value); }

    private string _summary = "";
    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public bool HasRows => Rows.Count > 0;
    public bool HasNoCodingExams => Exams.Count == 0;
    public bool ShowNoSubmissions => SelectedQuestion != null && Rows.Count == 0;

    public ICommand RefreshCommand { get; }

    public CodeComparisonViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Kod Karşılaştırma ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Bu ekrana yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(Reload);
        AppServices.SubmissionsChanged += OnSubmissionReceived;

        Reload();
    }

    private void OnSubmissionReceived(Submission _) =>
        Application.Current?.Dispatcher?.InvokeAsync(BuildRows);

    public void Dispose() => AppServices.SubmissionsChanged -= OnSubmissionReceived;

    private void Reload()
    {
        int? prevExam = SelectedExam?.Id;
        int? prevQuestion = SelectedQuestion?.Question.Id;

        _questionsById = AppServices.Questions.GetAll().ToDictionary(q => q.Id);
        Exams.Clear();
        foreach (var e in AppServices.Exams.GetAll())
        {
            // Sadece kodlama sorusu içeren sınavlar karşılaştırılabilir
            if (e.QuestionIds.Any(id => _questionsById.TryGetValue(id, out var q) && q.Type == QuestionType.Coding))
                Exams.Add(e);
        }
        OnPropertyChanged(nameof(HasNoCodingExams));

        var exam = (prevExam.HasValue ? Exams.FirstOrDefault(e => e.Id == prevExam.Value) : null) ?? Exams.LastOrDefault();
        if (ReferenceEquals(exam, SelectedExam)) LoadCodingQuestions();
        else SelectedExam = exam;

        if (prevQuestion.HasValue)
        {
            var q = CodingQuestions.FirstOrDefault(c => c.Question.Id == prevQuestion.Value);
            if (q != null) SelectedQuestion = q;
        }
    }

    private void LoadCodingQuestions()
    {
        CodingQuestions.Clear();
        if (SelectedExam != null)
        {
            var questions = ExamAnalysis.QuestionsOf(SelectedExam, _questionsById);
            for (int i = 0; i < questions.Count; i++)
                if (questions[i].Type == QuestionType.Coding)
                    CodingQuestions.Add(new CodingQuestionChoice { Question = questions[i], Number = i + 1 });
        }

        var first = CodingQuestions.FirstOrDefault();
        if (ReferenceEquals(first, SelectedQuestion)) BuildRows();
        else SelectedQuestion = first;
    }

    private void BuildRows()
    {
        int? leftId = LeftRow?.StudentId, rightId = RightRow?.StudentId;
        Rows.Clear();

        var exam = SelectedExam;
        var q = SelectedQuestion?.Question;
        if (exam != null && q != null)
        {
            var built = AppServices.Submissions.GetByExam(exam.Id).Select(s =>
            {
                var a = s.Answers.FirstOrDefault(x => x.QuestionId == q.Id);
                var o = ExamAnalysis.Evaluate(q, a, exam.Weights);
                return new CodeComparisonRow
                {
                    StudentId = s.StudentId,
                    StudentName = s.StudentName,
                    StudentNumber = s.DisplayStudentNumber,
                    Code = o.IsEmpty ? "Boş Bırakıldı" : (a?.Code?.Trim() ?? ""),
                    CompileText = o.IsEmpty ? "Boş Bırakıldı" : !o.HasEvaluation ? "Çalıştırılmadı" : (o.Compiled ? "✓ Derlendi" : "✗ Hata"),
                    CompileForeground = (o.IsEmpty || !o.HasEvaluation) ? "#FF64748B" : (o.Compiled ? "#FF1E8A4F" : "#FFC73B3B"),
                    TestsText = $"{o.PassedTests} / {o.TotalTests}",
                    TestRatio = o.TestRatio,
                    MeasuredTime = ExamAnalysis.DisplayComplexity(o.MeasuredTime),
                    TimeMatchText = ExamAnalysis.MatchText(o.TimeMatch),
                    TimeMatchBackground = ExamAnalysis.MatchBackground(o.TimeMatch),
                    TimeMatchForeground = ExamAnalysis.MatchForeground(o.TimeMatch),
                    MeasuredSpace = ExamAnalysis.DisplayComplexity(o.MeasuredSpace),
                    SpaceMatchText = ExamAnalysis.MatchText(o.SpaceMatch),
                    SpaceMatchBackground = ExamAnalysis.MatchBackground(o.SpaceMatch),
                    SpaceMatchForeground = ExamAnalysis.MatchForeground(o.SpaceMatch),
                    MemoryText = ExamAnalysis.DisplayMemory(o.PeakMemory),
                    PeakMemory = o.PeakMemory ?? 0,
                    RunTimeText = ExamAnalysis.DisplayRunTime(o.RunTimeMs),
                    RunTimeMs = o.RunTimeMs ?? -1,
                    Fraction = o.Fraction
                };
            })
            // En başarılıdan en düşüğe; eşitlikte isim sırası
            .OrderByDescending(r => r.Fraction).ThenBy(r => r.StudentName, StringComparer.CurrentCulture);

            foreach (var r in built) Rows.Add(r);
        }

        LeftRow = Rows.FirstOrDefault(r => r.StudentId == leftId) ?? Rows.ElementAtOrDefault(0);
        RightRow = Rows.FirstOrDefault(r => r.StudentId == rightId) ?? Rows.ElementAtOrDefault(1) ?? Rows.ElementAtOrDefault(0);
        if (ReferenceEquals(LeftRow, RightRow)) RightRow = Rows.FirstOrDefault(r => !ReferenceEquals(r, LeftRow)) ?? LeftRow;

        int compiled = Rows.Count(r => r.CompileText.StartsWith("✓"));
        int allPassed = Rows.Count(r => r.TestRatio >= 1 && r.CompileText.StartsWith("✓"));
        Summary = Rows.Count == 0 ? "" : $"{Rows.Count} öğrenci  ·  {compiled} derlendi  ·  {allPassed} tüm testleri geçti";

        OnPropertyChanged(nameof(HasRows));
        OnPropertyChanged(nameof(ShowNoSubmissions));
    }

    private static string Blank(string? s) => string.IsNullOrWhiteSpace(s) ? "Belirtilmedi" : s.Trim();
}
