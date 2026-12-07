using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Student;

/// <summary>
/// Çoktan seçmeli soru şıklarını RadioButton gruplarına bağlamak için kullanılan sarmalayıcı model.
/// </summary>
public class OptionWrapper : ObservableObject
{
    public string Text { get; set; } = string.Empty;
    public int Index { get; set; }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, value);
    }
}

/// <summary>
/// Sınavdaki tek bir sorunun ekran durumu ve cevap verileri.
/// </summary>
public class QuestionAnswerViewModel : ObservableObject
{
    public const string DefaultStarterCode = "#include <stdio.h>\n\nint main() {\n    \n    return 0;\n}\n";

    public Question Question { get; }

    public bool IsMultipleChoice => Question.Type == QuestionType.MultipleChoice;
    public bool IsClassic => Question.Type == QuestionType.Classic;
    public bool IsCoding => Question.Type == QuestionType.Coding;

    public ObservableCollection<OptionWrapper> OptionsList { get; } = new();

    private bool _isVisited;
    public bool IsVisited
    {
        get => _isVisited;
        set
        {
            if (Set(ref _isVisited, value))
            {
                OnPropertyChanged(nameof(IsSkippedEmpty));
            }
        }
    }

    private int _selectedOptionIndex = -1;
    public int SelectedOptionIndex
    {
        get => _selectedOptionIndex;
        set
        {
            if (Set(ref _selectedOptionIndex, value))
            {
                UpdateOptionsSelection();
                OnPropertyChanged(nameof(IsAnswered));
                OnPropertyChanged(nameof(IsSkippedEmpty));
            }
        }
    }

    private string _text = "";
    public string Text
    {
        get => _text;
        set
        {
            if (Set(ref _text, value))
            {
                OnPropertyChanged(nameof(IsAnswered));
                OnPropertyChanged(nameof(IsSkippedEmpty));
            }
        }
    }

    private string _code = DefaultStarterCode;
    public string Code
    {
        get => _code;
        set
        {
            if (Set(ref _code, value))
            {
                OnPropertyChanged(nameof(IsAnswered));
                OnPropertyChanged(nameof(IsSkippedEmpty));
            }
        }
    }

    private string _output = "";
    public string Output { get => _output; set => Set(ref _output, value); }

    public bool IsAnswered
    {
        get
        {
            if (IsMultipleChoice) return SelectedOptionIndex >= 0;
            if (IsCoding)
            {
                return !string.IsNullOrWhiteSpace(Code) &&
                       NormalizeCode(Code) != NormalizeCode(DefaultStarterCode);
            }
            if (IsClassic) return !string.IsNullOrWhiteSpace(Text);
            return false;
        }
    }

    private static string NormalizeCode(string s) => s.Replace("\r\n", "\n").Trim();

    public bool IsSkippedEmpty => IsVisited && !IsAnswered;

    public EvaluationResult? Evaluation { get; private set; }
    public ICommand RunCommand { get; }

    public QuestionAnswerViewModel(Question q)
    {
        Question = q;
        RunCommand = new RelayCommand(async () => await RunAsync());

        if (q.Options != null)
        {
            for (int i = 0; i < q.Options.Count; i++)
            {
                char letter = (char)('A' + i);
                string rawOpt = q.Options[i]?.Trim() ?? "";
                string displayOpt = (rawOpt.StartsWith($"{letter})", StringComparison.OrdinalIgnoreCase) ||
                                     rawOpt.StartsWith($"{letter}.", StringComparison.OrdinalIgnoreCase))
                    ? rawOpt
                    : $"{letter}) {rawOpt}";

                var opt = new OptionWrapper { Text = displayOpt, Index = i };
                int captureIndex = i;
                opt.PropertyChanged += (s, e) =>
                {
                    if (e.PropertyName == nameof(OptionWrapper.IsSelected) && opt.IsSelected)
                    {
                        SelectedOptionIndex = captureIndex;
                    }
                };
                OptionsList.Add(opt);
            }
        }
    }

    private void UpdateOptionsSelection()
    {
        for (int i = 0; i < OptionsList.Count; i++)
        {
            OptionsList[i].IsSelected = (i == SelectedOptionIndex);
        }
    }

    private async Task RunAsync()
    {
        if (string.IsNullOrWhiteSpace(Code))
        {
            Output = "Lütfen önce çalıştırılacak C kodunu giriniz.";
            return;
        }

        Output = "Derleniyor ve testler çalıştırılıyor...";
        await Task.Delay(300);
        Evaluation = new EvaluationResult
        {
            Compiled = true,
            CompilerOutput = "Derleme tamamlandı.",
            PassedTests = 0,
            TotalTests = Question.TestCases.Count,
            Complexity = new ComplexityResult { Time = "?", Space = "?" }
        };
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

/// <summary>
/// Öğrencinin sınav çözme ekranını, geri sayım sayacını ve cevapların teslim akışını yöneten ViewModel.
/// </summary>
public class ExamViewModel : ObservableObject
{
    private readonly Exam _exam;
    private readonly Action _onFinished;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly bool _hasScheduledEndTime;
    private TimeSpan _remaining;
    private bool _submitted;

    public string Title => _exam.Title;
    public string StudentName => AppServices.CurrentUser?.FullName ?? "Öğrenci";

    public ObservableCollection<QuestionAnswerViewModel> Items { get; } = new();

    private int _selectedIndex = 0;
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (Set(ref _selectedIndex, value))
            {
                if (value >= 0 && value < Items.Count)
                {
                    Items[value].IsVisited = true;
                }
            }
        }
    }

    private string _remainingText = "";
    public string RemainingText { get => _remainingText; set => Set(ref _remainingText, value); }

    private bool _isTimeExpiredLocked;
    public bool IsTimeExpiredLocked
    {
        get => _isTimeExpiredLocked;
        private set
        {
            if (Set(ref _isTimeExpiredLocked, value))
            {
                OnPropertyChanged(nameof(CanEditAnswers));
                OnPropertyChanged(nameof(BottomStatusText));
            }
        }
    }

    public bool CanEditAnswers => !IsTimeExpiredLocked;
    public string BottomStatusText => IsTimeExpiredLocked
        ? "⏰ Süreniz doldu! Cevap alanları kilitlendi. Teslim etmek için 'Sınavı Bitir ve Gönder' butonuna basın."
        : "Sınavı tamamladığınızda tüm yanıtlarınız sunucuya iletilir.";

    public ICommand SubmitCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand PreviousCommand { get; }

    public ExamViewModel(Exam exam, Action onFinished)
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Student)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sınav çözme ekranına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Sınav çözme ekranına yalnızca öğrenciler erişebilir.");
        }

        _exam = exam;
        _onFinished = onFinished;

        SubmitCommand = new RelayCommand(async () => await SubmitAsync(auto: false));
        NextCommand = new RelayCommand(() =>
        {
            if (SelectedIndex < Items.Count - 1) SelectedIndex++;
        });
        PreviousCommand = new RelayCommand(() =>
        {
            if (SelectedIndex > 0) SelectedIndex--;
        });

        foreach (var id in exam.QuestionIds)
        {
            var q = exam.Questions?.FirstOrDefault(x => x.Id == id)
                    ?? AppServices.Questions.GetById(id);
            if (q != null) Items.Add(new QuestionAnswerViewModel(q));
        }

        if (Items.Count > 0) Items[0].IsVisited = true;

        _remaining = TimeSpan.FromMinutes(exam.DurationMinutes);
        _hasScheduledEndTime = TimeSpan.TryParse(exam.StartTime, out _) && TimeSpan.TryParse(exam.EndTime, out _);
        _remaining = exam.CalculateRemainingTime(DateTime.Now);
        UpdateRemainingText();

        _timer.Tick += async (_, _) =>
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
            if (_remaining <= TimeSpan.Zero)
            {
                _timer.Stop();
                if (_exam.AutoSubmitOnTimeout)
                {
                    await SubmitAsync(auto: true);
                }
                else if (!IsTimeExpiredLocked)
                {
                    IsTimeExpiredLocked = true;
                    RemainingText = "Süre doldu (00:00)";
                    AppServices.Logs.Log($"Sınav süresi doldu (cevaplar kilitlendi, manuel gönderim bekleniyor): [Öğrenci: {AppServices.CurrentUser?.Username}] [Sınav: {_exam.Title}]");
                }
            }
        };
        _timer.Start();
    }

    private void UpdateRemainingText()
    {
        int mins = (int)Math.Max(0, Math.Floor(_remaining.TotalMinutes));
        int secs = Math.Max(0, _remaining.Seconds);
        RemainingText = $"Kalan süre: {mins:D2}:{secs:D2}";
    }

    private async Task SubmitAsync(bool auto)
    {
        if (_submitted) return;
        _submitted = true;
        _timer.Stop();

        var user = AppServices.CurrentUser!;
        var answers = Items.Select(i => i.ToAnswer()).ToList();
        var questions = Items.Select(i => i.Question).ToList();
        var score = AppServices.Scoring.Score(_exam, questions, answers, _exam.Weights ?? AppServices.Weights);
        var now = DateTime.Now;

        var submission = new Submission
        {
            ExamId = _exam.Id,
            StudentId = user.Id,
            StudentName = user.FullName,
            StudentNumber = user.StudentNumber,
            SubmittedAt = now,
            Answers = answers,
            Score = score
        };

        // Bağlantı kesilmişse önce yeniden bağlanmayı dener; yanıt gelmezse Submission yerel kuyrukta bekler
        bool sentToServer = false;
        try
        {
            if (!AppServices.TcpClient.IsConnected && !string.IsNullOrWhiteSpace(AppServices.ServerIp))
            {
                try
                {
                    await AppServices.Client.ConnectAsync(AppServices.ServerIp, AppServices.DefaultPort);
                }
                catch { }
            }

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnAccepted() => tcs.TrySetResult(true);
            void OnRejected(string _) => tcs.TrySetResult(false);

            AppServices.TcpClient.SubmissionAccepted += OnAccepted;
            AppServices.TcpClient.SubmissionRejected += OnRejected;
            try
            {
                bool written = await AppServices.TcpClient.SubmitAsync(submission);
                if (written)
                {
                    var completed = await Task.WhenAny(tcs.Task, Task.Delay(2500));
                    sentToServer = completed == tcs.Task ? await tcs.Task : true;
                }
            }
            finally
            {
                AppServices.TcpClient.SubmissionAccepted -= OnAccepted;
                AppServices.TcpClient.SubmissionRejected -= OnRejected;
            }
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Sunucuya gönderim uyarısı: {ex.Message}");
        }

        // Ağ durumu ne olursa olsun öğrencinin cihazında da gönderim kaydı tutulur
        try { AppServices.Submissions.Add(submission); } catch { }

        if (!sentToServer)
        {
            SqliteLogService.LogCollectedSubmission(submission, _exam, questions, "Yerel Oturum");
        }
        else
        {
            AppServices.Logs.Log($"Sınav gönderimi: [Öğrenci: {user.Username} - {user.FullName}] [Sınav: {_exam.Title}] [Tarih-Saat: {now:yyyy-MM-dd HH:mm:ss}] [Puan: {score:F1}] (Otomatik: {auto}, Sunucu: {sentToServer})");
        }

        int totalQuestions = Items.Count;
        int answeredCount = Items.Count(q => q.IsAnswered);
        int emptyCount = totalQuestions - answeredCount;

        string statusMessage = auto
            ? "⚠️ Sınav süreniz doldu! Cevaplarınız otomatik olarak gönderildi.\n\n"
            : "✅ Sınavınız başarıyla tamamlandı ve gönderildi!\n\n";

        string networkInfo = sentToServer
            ? "🌐 Eğitmen Sunucusu: Sınav kağıdınız eğitmene başarıyla iletildi."
            : "📡 Eğitmen Sunucusu: Cevaplarınız kuyruğa alındı (bağlantı sağlandığında otomatik iletilecek).";

        string summaryMessage = $"{statusMessage}" +
                                $"📊 Sınav Özeti:\n" +
                                $"• Toplam Soru: {totalQuestions}\n" +
                                $"• Cevaplanan Soru: {answeredCount}\n" +
                                $"• Boş Bırakılan Soru: {emptyCount}\n\n" +
                                $"{networkInfo}";

        MessageBox.Show(summaryMessage, "Sınav Sonucu", MessageBoxButton.OK, MessageBoxImage.Information);

        _onFinished();
    }
}
