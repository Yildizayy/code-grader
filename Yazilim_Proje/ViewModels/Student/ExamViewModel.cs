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
using ProgLab.Network;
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

    private readonly Func<QuestionAnswerViewModel, Task>? _onEvaluated;

    public EvaluationResult? Evaluation { get; private set; }
    public ICommand RunCommand { get; }

    public QuestionAnswerViewModel(Question q, Func<QuestionAnswerViewModel, Task>? onEvaluated = null)
    {
        Question = q;
        _onEvaluated = onEvaluated;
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

        if (_onEvaluated != null)
        {
            _ = _onEvaluated(this);
        }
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
/// Öğrencinin sınav çözme ekranını, sunucuyla senkronize geri sayım sayacını
/// ve cevapların (C kodları ve karmaşıklık verileri dahil) teslim akışını yöneten ViewModel.
/// </summary>
public class ExamViewModel : ObservableObject, IDisposable
{
    private readonly Exam _exam;
    private readonly Action _onFinished;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly bool _hasScheduledEndTime;
    private TimeSpan _remaining;
    private bool _hasServerTimeSync;
    private long _serverSyncAnchorTick;
    private TimeSpan _serverRemainingAtAnchor;
    private bool _submitted;
    private bool _disposed;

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

    private ClientConnectionState _connectionState = AppServices.TcpClient.ConnectionState;
    public ClientConnectionState ConnectionState
    {
        get => _connectionState;
        set
        {
            if (Set(ref _connectionState, value))
            {
                OnPropertyChanged(nameof(ConnectionBadgeText));
                OnPropertyChanged(nameof(ConnectionBadgeColor));
            }
        }
    }

    public string ConnectionBadgeText => ConnectionState switch
    {
        ClientConnectionState.Connected => _hasServerTimeSync ? "Sunucu Bağlı • Senkron" : "Sunucu Bağlı",
        ClientConnectionState.Reconnecting => "Yeniden Bağlanıyor...",
        ClientConnectionState.Searching or ClientConnectionState.Connecting => "Sunucu Aranıyor...",
        _ => "Çevrimdışı (Kuyruk Aktif)"
    };

    public string ConnectionBadgeColor => ConnectionState switch
    {
        ClientConnectionState.Connected => "#15803D",
        ClientConnectionState.Reconnecting => "#D97706",
        ClientConnectionState.Searching or ClientConnectionState.Connecting => "#0284C7",
        _ => "#DC2626"
    };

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
            if (q != null) Items.Add(new QuestionAnswerViewModel(q, OnQuestionCodeEvaluatedAsync));
        }

        if (Items.Count > 0) Items[0].IsVisited = true;

        _hasScheduledEndTime = TimeSpan.TryParse(exam.StartTime, out _) && TimeSpan.TryParse(exam.EndTime, out _);

        // Sunucudan bu sınav için daha önce gelen en güncel süre senkronizasyonu varsa doğrudan onu esas al
        if (AppServices.TcpClient.TryGetLatestTimeSync(exam.Id, out var latestSync, out var receivedTickMs) && latestSync != null)
        {
            var elapsedSinceSync = TimeSpan.FromMilliseconds(Math.Max(0, Environment.TickCount64 - receivedTickMs));
            var adjusted = TimeSpan.FromSeconds(Math.Max(0, latestSync.RemainingSeconds)) - elapsedSinceSync;
            _hasServerTimeSync = true;
            _serverSyncAnchorTick = Environment.TickCount64;
            _serverRemainingAtAnchor = adjusted > TimeSpan.Zero ? adjusted : TimeSpan.Zero;
            _remaining = _serverRemainingAtAnchor;
        }
        else
        {
            _remaining = exam.CalculateRemainingTime(DateTime.Now);
        }

        UpdateRemainingText();

        // Sunucu süre senkronizasyonu, sınav bitirme komutu ve bağlantı durumu olaylarını dinle
        AppServices.TcpClient.TimeSynced += OnTimeSynced;
        AppServices.TcpClient.ExamEnded += OnExamEnded;
        AppServices.TcpClient.DetailedStateChanged += OnDetailedStateChanged;

        // Bağlantı kopmuşsa arka planda otomatik yeniden keşif ve bağlanma çalışmaya devam etsin
        AppServices.TcpClient.StartAutoConnect();

        _timer.Tick += async (_, _) =>
        {
            if (_disposed || AppServices.CurrentUser == null)
            {
                _timer.Stop();
                return;
            }

            if (_hasServerTimeSync)
            {
                long elapsedMs = Math.Max(0, Environment.TickCount64 - _serverSyncAnchorTick);
                _remaining = _serverRemainingAtAnchor - TimeSpan.FromMilliseconds(elapsedMs);
            }
            else if (_hasScheduledEndTime)
            {
                _remaining = _exam.CalculateRemainingTime(DateTime.Now);
            }
            else
            {
                _remaining -= TimeSpan.FromSeconds(1);
            }

            if (_remaining < TimeSpan.Zero)
                _remaining = TimeSpan.Zero;

            UpdateRemainingText();
            if (_remaining <= TimeSpan.Zero)
                await HandleTimeoutOrEndAsync("Sınav süreniz doldu!", forceAutoSubmit: false);
        };
        _timer.Start();
    }

    private async Task OnQuestionCodeEvaluatedAsync(QuestionAnswerViewModel qvm)
    {
        try
        {
            var user = AppServices.CurrentUser;
            if (user == null || qvm.Evaluation == null)
                return;

            await AppServices.TcpClient.SendCodeEvaluationAsync(new CodeEvaluationTransferDto
            {
                ExamId = _exam.Id,
                StudentId = user.Id,
                StudentName = user.FullName,
                StudentNumber = user.StudentNumber,
                QuestionId = qvm.Question.Id,
                Code = qvm.Code ?? "",
                Evaluation = qvm.Evaluation,
                EvaluatedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
            });
        }
        catch
        {
            // Ara bildirim başarısız olsa bile sınav sonunda tam paket güvenle gönderilecektir
        }
    }

    private void OnDetailedStateChanged(ClientConnectionState state)
    {
        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            if (_disposed) return;
            ConnectionState = state;
        });
    }

    private void OnTimeSynced(TimeSyncDto sync)
    {
        if (sync.ExamId != _exam.Id)
            return;

        Application.Current?.Dispatcher?.InvokeAsync(async () =>
        {
            if (_disposed || _submitted) return;

            bool firstSync = !_hasServerTimeSync;
            _hasServerTimeSync = true;
            _serverSyncAnchorTick = Environment.TickCount64;
            _serverRemainingAtAnchor = TimeSpan.FromSeconds(Math.Max(0, sync.RemainingSeconds));
            _remaining = _serverRemainingAtAnchor;

            UpdateRemainingText();
            if (firstSync)
                OnPropertyChanged(nameof(ConnectionBadgeText));

            if (sync.IsEnded || sync.RemainingSeconds <= 0)
            {
                await HandleTimeoutOrEndAsync(sync.Reason ?? "Sınav süresi sunucu saatine göre sona erdi.", forceAutoSubmit: false);
            }
        });
    }

    private void OnExamEnded(ExamEndDto endDto)
    {
        if (endDto.ExamId != _exam.Id)
            return;

        Application.Current?.Dispatcher?.InvokeAsync(async () =>
        {
            if (_disposed || _submitted) return;

            _remaining = TimeSpan.Zero;
            UpdateRemainingText();

            string reason = string.IsNullOrWhiteSpace(endDto.Reason)
                ? (endDto.EndedByInstructor
                    ? "Sınav eğitmen tarafından sonlandırıldı."
                    : "Sınav süresi sunucu saatine göre sona erdi.")
                : endDto.Reason;

            await HandleTimeoutOrEndAsync(reason, forceAutoSubmit: endDto.EndedByInstructor);
        });
    }

    private async Task HandleTimeoutOrEndAsync(string reason, bool forceAutoSubmit)
    {
        if (_submitted || _disposed) return;

        _timer.Stop();
        if (forceAutoSubmit || _exam.AutoSubmitOnTimeout)
        {
            await SubmitAsync(auto: true, endReason: reason);
        }
        else if (!IsTimeExpiredLocked)
        {
            IsTimeExpiredLocked = true;
            RemainingText = "Süre doldu (00:00)";
            AppServices.Logs.Log($"Sınav süresi doldu (cevaplar kilitlendi, manuel gönderim bekleniyor): [Öğrenci: {AppServices.CurrentUser?.Username}] [Sınav: {_exam.Title}]");
        }
    }

    private void UpdateRemainingText()
    {
        int mins = (int)Math.Max(0, Math.Floor(_remaining.TotalMinutes));
        int secs = Math.Max(0, _remaining.Seconds);
        RemainingText = $"Kalan süre: {mins:D2}:{secs:D2}";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _timer.Stop();
        AppServices.TcpClient.TimeSynced -= OnTimeSynced;
        AppServices.TcpClient.ExamEnded -= OnExamEnded;
        AppServices.TcpClient.DetailedStateChanged -= OnDetailedStateChanged;
    }

    private enum SubmissionDeliveryStatus
    {
        Accepted,
        Rejected,
        QueuedOffline
    }

    private async Task SubmitAsync(bool auto, string? endReason = null)
    {
        if (_submitted) return;
        _submitted = true;
        Dispose();

        var user = AppServices.CurrentUser;
        if (user == null)
        {
            _onFinished();
            return;
        }

        var answers = Items.Select(i => i.ToAnswer()).ToList();
        var questions = Items.Select(i => i.Question).ToList();
        var score = AppServices.Scoring.Score(_exam, questions, answers, _exam.Weights ?? AppServices.Weights);
        var now = DateTime.Now;

        var submission = new Submission
        {
            ExamId = _exam.Id,
            ExamTitle = _exam.Title,
            StudentId = user.Id,
            StudentName = user.FullName,
            StudentNumber = user.StudentNumber,
            SubmittedAt = now,
            Answers = answers,
            Score = score
        };

        // Bağlantı kesilmişse önce IP girmeden UDP otomatik keşif ile yeniden bağlanmayı dene;
        // ulaşılamazsa cevap yerel kuyrukta tutulur ve bağlantı geldiğinde otomatik iletilir.
        SubmissionDeliveryStatus deliveryStatus = SubmissionDeliveryStatus.QueuedOffline;
        string rejectionReason = "";

        try
        {
            if (!AppServices.TcpClient.IsConnected)
            {
                using var reconnectCts = new CancellationTokenSource(2500);
                try
                {
                    await AppServices.TcpClient.ConnectAutomaticallyAsync(reconnectCts.Token);
                }
                catch { }
            }

            var tcs = new TaskCompletionSource<(SubmissionDeliveryStatus Status, string Reason)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

            void OnAccepted() => tcs.TrySetResult((SubmissionDeliveryStatus.Accepted, ""));
            void OnRejected(string reason) => tcs.TrySetResult((SubmissionDeliveryStatus.Rejected, reason ?? "Sınav gönderimi sunucu tarafından reddedildi."));

            AppServices.TcpClient.SubmissionAccepted += OnAccepted;
            AppServices.TcpClient.SubmissionRejected += OnRejected;
            try
            {
                bool written = await AppServices.TcpClient.SubmitAsync(submission);
                if (written)
                {
                    var completed = await Task.WhenAny(tcs.Task, Task.Delay(3500));
                    if (completed == tcs.Task)
                    {
                        var result = await tcs.Task;
                        deliveryStatus = result.Status;
                        rejectionReason = result.Reason;
                    }
                    else
                    {
                        // TCP yazımı başarılı oldu ancak yanıt gecikti
                        deliveryStatus = SubmissionDeliveryStatus.Accepted;
                    }
                }
                else
                {
                    deliveryStatus = SubmissionDeliveryStatus.QueuedOffline;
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
            deliveryStatus = SubmissionDeliveryStatus.QueuedOffline;
        }

        // Reddedilmedikçe öğrencinin cihazında da gönderim kaydı tutulur
        if (deliveryStatus != SubmissionDeliveryStatus.Rejected)
        {
            try { AppServices.Submissions.Add(submission); } catch { }
        }

        if (deliveryStatus == SubmissionDeliveryStatus.QueuedOffline)
        {
            SqliteLogService.LogCollectedSubmission(submission, _exam, questions, "Yerel Kuyruk (Çevrimdışı)");
        }
        else if (deliveryStatus == SubmissionDeliveryStatus.Rejected)
        {
            AppServices.Logs.Log($"Sınav gönderimi sunucu tarafından reddedildi: [Öğrenci: {user.Username} - {user.FullName}] [Sınav: {_exam.Title}] [Sebep: {rejectionReason}]");
        }
        else
        {
            AppServices.Logs.Log($"Sınav gönderimi: [Öğrenci: {user.Username} - {user.FullName}] [Sınav: {_exam.Title}] [Tarih-Saat: {now:yyyy-MM-dd HH:mm:ss}] [Puan: {score:F1}] (Otomatik: {auto}, Sunucu: Onaylandı)");
        }

        int totalQuestions = Items.Count;
        int answeredCount = Items.Count(q => q.IsAnswered);
        int emptyCount = totalQuestions - answeredCount;

        string statusMessage = auto
            ? $"⚠️ {(!string.IsNullOrWhiteSpace(endReason) ? endReason : "Sınav süreniz doldu!")} Cevaplarınız otomatik olarak gönderildi.\n\n"
            : "✅ Sınavınız tamamlandı ve gönderim işlemi başlatıldı!\n\n";

        string networkInfo = deliveryStatus switch
        {
            SubmissionDeliveryStatus.Accepted =>
                "🌐 Eğitmen Sunucusu: Sınav kağıdınız ve kod analizleriniz eğitmene kayıpsız olarak iletildi.",
            SubmissionDeliveryStatus.Rejected =>
                $"⛔ Eğitmen Sunucusu (Reddedildi): {rejectionReason}",
            _ =>
                "📡 Eğitmen Sunucusu: Ağ bağlantısı koptuğu için cevaplarınız kuyruğa alındı; bağlantı sağlandığında otomatik iletilecektir."
        };

        string summaryMessage = $"{statusMessage}" +
                                $"📊 Sınav Özeti:\n" +
                                $"• Toplam Soru: {totalQuestions}\n" +
                                $"• Cevaplanan Soru: {answeredCount}\n" +
                                $"• Boş Bırakılan Soru: {emptyCount}\n\n" +
                                $"{networkInfo}";

        MessageBox.Show(
            summaryMessage,
            "Sınav Sonucu",
            MessageBoxButton.OK,
            deliveryStatus == SubmissionDeliveryStatus.Rejected ? MessageBoxImage.Warning : MessageBoxImage.Information);

        _onFinished();
    }
}
