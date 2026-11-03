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

// KİŞİ 4: Sınav çözme ekranı.
// Kalan süre sınavın başlangıç ve bitiş saatine göre hesaplanır (örn. 30 dk sınavda 10 dk geç kalanın 20 dk'sı olur).
public class ExamViewModel : ObservableObject
{
    private readonly Exam _exam;
    private readonly Action _onFinished;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly bool _hasScheduledEndTime;
    private TimeSpan _remaining;
    private bool _submitted;

    public string Title => _exam.Title;
    public ObservableCollection<QuestionAnswerViewModel> Items { get; } = new();

    private string _remainingText = "";
    public string RemainingText { get => _remainingText; set => Set(ref _remainingText, value); }

    public ICommand SubmitCommand { get; }

    public ExamViewModel(Exam exam, Action onFinished)
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Student)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sınav çözme ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Sınav çözme ekranına yalnızca öğrenciler erişebilir.");
        }

        _exam = exam;
        _onFinished = onFinished;
        SubmitCommand = new RelayCommand(() => Submit(auto: false));

        foreach (var id in exam.QuestionIds)
        {
            var q = AppServices.Questions.GetById(id);
            if (q != null) Items.Add(new QuestionAnswerViewModel(q));
        }

        _hasScheduledEndTime = TimeSpan.TryParse(exam.StartTime, out _) && TimeSpan.TryParse(exam.EndTime, out _);
        _remaining = exam.CalculateRemainingTime(DateTime.Now);
        UpdateRemainingText();

        _timer.Tick += (_, _) =>
        {
            if (AppServices.CurrentUser == null)
            {
                _timer.Stop();
                return;
            }

            if (_hasScheduledEndTime)
            {
                _remaining = _exam.CalculateRemainingTime(DateTime.Now);
            }
            else
            {
                _remaining -= TimeSpan.FromSeconds(1);
            }

            UpdateRemainingText();
            if (_remaining <= TimeSpan.Zero) Submit(auto: true);
        };
        _timer.Start();
    }

    private void UpdateRemainingText()
    {
        int mins = (int)Math.Max(0, Math.Floor(_remaining.TotalMinutes));
        int secs = Math.Max(0, _remaining.Seconds);
        RemainingText = $"Kalan süre: {mins:D2}:{secs:D2}";
    }

    private void Submit(bool auto)
    {
        if (_submitted) return;
        _submitted = true;
        _timer.Stop();

        var user = AppServices.CurrentUser!;
        var answers = Items.Select(i => i.ToAnswer()).ToList();
        var questions = Items.Select(i => i.Question).ToList();
        var score = AppServices.Scoring.Score(_exam, questions, answers, AppServices.Weights);
        var now = DateTime.Now;

        var submission = new Submission
        {
            ExamId = _exam.Id,
            StudentId = user.Id,
            StudentName = user.FullName,
            SubmittedAt = now,
            Answers = answers,
            Score = score
        };
        _ = AppServices.Client.SubmitAsync(submission);
        AppServices.Logs.Log($"Sınav gönderimi: [Öğrenci: {user.Username} - {user.FullName}] [Sınav: {_exam.Title}] [Tarih-Saat: {now:yyyy-MM-dd HH:mm:ss}] [Puan: {score:F1}] (Otomatik: {auto})");

        MessageBox.Show(
            auto ? "Süre doldu, cevaplarınız otomatik gönderildi." : "Cevaplarınız gönderildi.",
            "Sınav", MessageBoxButton.OK, MessageBoxImage.Information);
        _onFinished();
    }
}
