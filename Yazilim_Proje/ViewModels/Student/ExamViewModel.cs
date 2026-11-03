using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ProgLab.Core;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Student;

/// <summary>Sınavdaki tek bir sorunun ekran durumu (şık seçimi, metin cevabı, kod).</summary>
public class QuestionAnswerViewModel : ObservableObject
{
    public Question Question { get; }
    public bool IsMultipleChoice => Question.Type == QuestionType.MultipleChoice;
    public bool IsClassic => Question.Type == QuestionType.Classic;
    public bool IsCoding => Question.Type == QuestionType.Coding;

    public int SelectedOptionIndex { get; set; } = -1;
    public string Text { get; set; } = "";

    private string _code = "#include <stdio.h>\n\nint main() {\n    \n    return 0;\n}\n";
    public string Code { get => _code; set => Set(ref _code, value); }

    private string _output = "";
    public string Output { get => _output; set => Set(ref _output, value); }

    public EvaluationResult? Evaluation { get; private set; }
    public ICommand RunCommand { get; }

    public QuestionAnswerViewModel(Question q)
    {
        Question = q;
        RunCommand = new RelayCommand(async () => await RunAsync());
    }

    private async Task RunAsync()
    {
        Output = "Derleniyor...";
        Evaluation = await AppServices.Evaluator.EvaluateAsync(Code, Question);
        var e = Evaluation;
        Output = e.Compiled
            ? $"{e.CompilerOutput}\nTest: {e.PassedTests}/{e.TotalTests} geçti\nZaman: {e.Complexity.Time}   Bellek: {e.Complexity.Space}"
            : $"DERLEME HATASI:\n{e.CompilerOutput}";
    }

    public Answer ToAnswer() => new()
    {
        QuestionId = Question.Id,
        SelectedOptionIndex = SelectedOptionIndex,
        Text = Text,
        Code = Code,
        Evaluation = Evaluation
    };
}

// KİŞİ 4: Sınav çözme ekranı. TODO(Kişi 4): kod editörü (satır no, renklendirme), sunucu süre senkronu (Kişi 2 ile).
public class ExamViewModel : ObservableObject
{
    private readonly Exam _exam;
    private readonly Action _onFinished;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private TimeSpan _remaining;
    private bool _submitted;

    public string Title => _exam.Title;
    public ObservableCollection<QuestionAnswerViewModel> Items { get; } = new();

    private string _remainingText = "";
    public string RemainingText { get => _remainingText; set => Set(ref _remainingText, value); }
    // --- Sınav Kilitleme Mantığı ---
    // --- Sınav Kilitleme Mantığı ---
    public bool IsExamCompleted
    {
        get => _submitted;
        set
        {
            if (Set(ref _submitted, value))
            {
                OnPropertyChanged(nameof(CanSubmitExam));
            }
        }
    }

    public bool CanSubmitExam => !IsExamCompleted;

    // Sınav bittiğinde buton grileşsin/pasifleşsin (IsEnabled="False")

    public ICommand SubmitCommand { get; }

    public ExamViewModel(Exam exam, Action onFinished)
    {
        _exam = exam;
        _onFinished = onFinished;
        SubmitCommand = new RelayCommand(async () => Submit(auto: false));
        // --- ZATEN ÇÖZÜLDÜ MÜ KONTROLÜ (MÜKERRER GÖNDERİMİ ENGELLEME) ---
        var currentUser = AppServices.CurrentUser;
        if (currentUser != null && AppServices.Submissions.GetAll().Any(s => s.ExamId == exam.Id && s.StudentId == currentUser.Id))
        {
            _submitted = true;
            IsExamCompleted = true; // Butonu grileştirir ve tıklanamaz yapar
        }
        foreach (var id in exam.QuestionIds)
        {
            var q = AppServices.Questions.GetById(id);
            if (q != null) Items.Add(new QuestionAnswerViewModel(q));
        }

        _remaining = TimeSpan.FromMinutes(exam.DurationMinutes);
        UpdateRemainingText();
        _timer.Tick += async (_, _) =>
        {
            _remaining -= TimeSpan.FromSeconds(1);
            UpdateRemainingText();
            if (_remaining <= TimeSpan.Zero) Submit(auto: true);
        };
        _timer.Start();
    }

    private void UpdateRemainingText() => RemainingText = $"Kalan süre: {_remaining:mm\\:ss}";

    private async void Submit(bool auto)
    {
        if (_submitted) return;
        IsExamCompleted = true; // Sınavı kilitler
        _timer.Stop();

        var user = AppServices.CurrentUser!;
        var answers = Items.Select(i => i.ToAnswer()).ToList();
        var questions = Items.Select(i => i.Question).ToList();
        var score = AppServices.Scoring.Score(_exam, questions, answers, AppServices.Weights);

        var submission = new Submission
        {
            ExamId = _exam.Id,
            StudentId = user.Id,
            StudentName = user.FullName,
            Answers = answers,
            Score = score
        };
        // TCP Soket ağ katmanına gönderim yap
        await AppServices.Client.SubmitAsync(submission);
        AppServices.Logs.Log($"Gönderim: {user.Username} -> {_exam.Title} (otomatik: {auto})");
        MessageBox.Show(
            auto ? "Süre doldu, cevaplarınız otomatik gönderildi." : "Cevaplarınız gönderildi.",
            "Sınav", MessageBoxButton.OK, MessageBoxImage.Information);
        _onFinished();
    }
}
