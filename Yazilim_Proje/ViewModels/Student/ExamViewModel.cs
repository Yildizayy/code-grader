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

    /// <summary>Sınav içi 1-tabanlı sıralı soru numarası (1, 2, 3...).</summary>
    public int QuestionNumber { get; }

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
    private bool _isEvaluationDirty;
    public string Code
    {
        get => _code;
        set
        {
            if (Set(ref _code, value))
            {
                _isEvaluationDirty = true;
                OnPropertyChanged(nameof(IsAnswered));
                OnPropertyChanged(nameof(IsSkippedEmpty));
            }
        }
    }

    private string _output = "Kodunuzu yazıp 'Kodu Çalıştır' butonuna bastığınızda derleme, test ve karmaşıklık raporu burada görünecektir.";
    public string Output { get => _output; set => Set(ref _output, value); }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (Set(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(RunButtonText));
                NotifyEvaluationPropertiesChanged();
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string RunButtonText => IsRunning ? "Derleniyor..." : "Kodu Çalıştır ⚡";

    public bool IsAnswered
    {
        get
        {
            if (IsMultipleChoice) return SelectedOptionIndex >= 0;
            if (IsCoding)
            {
                if (string.IsNullOrWhiteSpace(Code))
                    return false;

                return !Question.ProvideStarterCode ||
                       NormalizeCode(Code) != NormalizeCode(DefaultStarterCode);
            }
            if (IsClassic) return !string.IsNullOrWhiteSpace(Text);
            return false;
        }
    }

    private static string NormalizeCode(string s) => s.Replace("\r\n", "\n").Trim();

    public bool IsSkippedEmpty => IsVisited && !IsAnswered;

    private readonly Func<QuestionAnswerViewModel, Task>? _onEvaluated;
    private Task? _activeEvaluationTask;

    public EvaluationResult? Evaluation { get; private set; }
    public ICommand RunCommand { get; }

    // Kapsamlı değerlendirme raporu özet özellikleri
    public string CompileStatusText => IsRunning
        ? "⏳ Derleniyor..."
        : Evaluation == null
            ? "Henüz Çalıştırılmadı"
            : Evaluation.Compiled
                ? "✓ Derleme Başarılı"
                : "✗ Derleme Hatası";

    public string CompileStatusBackground => IsRunning
        ? "#1E3A5F"
        : Evaluation == null
            ? "#1E293B"
            : Evaluation.Compiled
                ? "#14532D"
                : "#7F1D1D";

    public string CompileStatusForeground => IsRunning
        ? "#38BDF8"
        : Evaluation == null
            ? "#94A3B8"
            : Evaluation.Compiled
                ? "#4ADE80"
                : "#FCA5A5";

    public string TestScoreText
    {
        get
        {
            if (IsRunning) return "...";
            if (Evaluation == null) return "-";
            if (!Evaluation.Compiled) return $"0 / {Question.TestCases.Count}";
            if (Evaluation.TotalTests == 0) return "Test Yok";
            return $"{Evaluation.PassedTests} / {Evaluation.TotalTests}";
        }
    }

    public string TestScoreColor
    {
        get
        {
            if (IsRunning || Evaluation == null) return "#94A3B8";
            if (!Evaluation.Compiled) return "#F87171";
            if (Evaluation.TotalTests == 0) return "#94A3B8";
            if (Evaluation.PassedTests == Evaluation.TotalTests) return "#4ADE80";
            return Evaluation.PassedTests > 0 ? "#FBBF24" : "#F87171";
        }
    }

    public string TimeComplexityText => IsRunning
        ? "..."
        : (!string.IsNullOrWhiteSpace(Evaluation?.Complexity?.Time) ? Evaluation!.Complexity.Time : "-");

    public string SpaceComplexityText => IsRunning
        ? "..."
        : (!string.IsNullOrWhiteSpace(Evaluation?.Complexity?.Space) ? Evaluation!.Complexity.Space : "-");

    public string PeakMemoryText => IsRunning
        ? "..."
        : (Evaluation?.PeakMemory is { } bytes and > 0 ? FormatMemory(bytes) : "-");

    public string ConsoleForeground => IsRunning
        ? "#38BDF8"
        : Evaluation is { Compiled: false }
            ? "#FCA5A5"
            : "#4ADE80";

    public QuestionAnswerViewModel(Question q, int questionNumber = 1, Func<QuestionAnswerViewModel, Task>? onEvaluated = null)
    {
        Question = q;
        QuestionNumber = Math.Max(1, questionNumber);
        _code = q.ProvideStarterCode ? DefaultStarterCode : string.Empty;
        _onEvaluated = onEvaluated;
        RunCommand = new RelayCommand(async _ => await RunAsync(), _ => !IsRunning);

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

    private Task RunAsync()
    {
        if (IsRunning)
            return _activeEvaluationTask ?? Task.CompletedTask;

        _activeEvaluationTask = EvaluateCoreAsync(notifyServer: true);
        return _activeEvaluationTask;
    }

    public bool NeedsAutoEvaluation => IsCoding && IsAnswered && (Evaluation == null || _isEvaluationDirty);
    public bool HasInProgressEvaluation => _activeEvaluationTask != null && !_activeEvaluationTask.IsCompleted;

    /// <summary>
    /// Boş bırakılan veya dokunulmamış şablon içeren kodlama sorusunda önceden kalmış değerlendirmeyi temizler.
    /// </summary>
    public void ClearStaleEvaluationIfUnanswered()
    {
        if (IsCoding && !IsAnswered && _isEvaluationDirty)
        {
            Evaluation = null;
            _isEvaluationDirty = false;
            NotifyEvaluationPropertiesChanged();
        }
    }

    /// <summary>
    /// Sınav teslim edilmeden önce çağrılır: öğrenci varsayılan şablon dışında kod yazdıysa
    /// ve henüz değerlendirilmediyse (veya son çalıştırmadan sonra değiştirildiyse) otomatik değerlendirir.
    /// </summary>
    public async Task EnsureEvaluatedBeforeSubmitAsync()
    {
        if (!IsCoding)
            return;

        if (_activeEvaluationTask != null && !_activeEvaluationTask.IsCompleted)
        {
            try { await _activeEvaluationTask; } catch { }
        }

        if (!IsAnswered)
        {
            ClearStaleEvaluationIfUnanswered();
            return;
        }

        if (Evaluation == null || _isEvaluationDirty)
        {
            _activeEvaluationTask = EvaluateCoreAsync(notifyServer: false);
            await _activeEvaluationTask;
        }
    }

    private async Task EvaluateCoreAsync(bool notifyServer)
    {
        if (string.IsNullOrWhiteSpace(Code))
        {
            Evaluation = null;
            _isEvaluationDirty = false;
            Output = "Lütfen önce çalıştırılacak C kodunu giriniz.";
            NotifyEvaluationPropertiesChanged();
            return;
        }

        IsRunning = true;
        Output = "Derleniyor ve testler çalıştırılıyor...";
        string codeSnapshot = Code;

        try
        {
            EvaluationResult result = await Task.Run(
                () => AppServices.Evaluator.EvaluateAsync(codeSnapshot, Question));
            Evaluation = result;
            _isEvaluationDirty = !string.Equals(Code, codeSnapshot, StringComparison.Ordinal);

            Output = result.Compiled
                ? (string.IsNullOrWhiteSpace(result.CompilerOutput)
                    ? "Derleme ve test çalıştırması tamamlandı."
                    : result.CompilerOutput)
                : $"DERLEME HATASI:\n{result.CompilerOutput}";

            NotifyEvaluationPropertiesChanged();

            if (notifyServer && _onEvaluated != null)
            {
                _ = _onEvaluated(this);
            }
        }
        catch (Exception ex)
        {
            Output = $"Değerlendirme sırasında beklenmeyen hata oluştu:\n{ex.Message}";
            NotifyEvaluationPropertiesChanged();
        }
        finally
        {
            IsRunning = false;
        }
    }

    private void NotifyEvaluationPropertiesChanged()
    {
        OnPropertyChanged(nameof(CompileStatusText));
        OnPropertyChanged(nameof(CompileStatusBackground));
        OnPropertyChanged(nameof(CompileStatusForeground));
        OnPropertyChanged(nameof(TestScoreText));
        OnPropertyChanged(nameof(TestScoreColor));
        OnPropertyChanged(nameof(TimeComplexityText));
        OnPropertyChanged(nameof(SpaceComplexityText));
        OnPropertyChanged(nameof(PeakMemoryText));
        OnPropertyChanged(nameof(ConsoleForeground));
    }

    private static string FormatMemory(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    public Answer ToAnswer() => new()
    {
        QuestionId = Question.Id,
        QuestionType = Question.Type,
        Category = Question.Category ?? "",
        QuestionText = Question.Text ?? "",
        AnswerKey = Question.AnswerKey ?? "",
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
    private DispatcherTimer? _extraTimeNoticeTimer;
    private readonly bool _hasScheduledEndTime;
    private TimeSpan _remaining;
    private bool _hasServerTimeSync;
    private long _serverSyncAnchorTick;
    private TimeSpan _serverRemainingAtAnchor;
    private bool _submitted;
    private bool _disposed;

    /// <summary>Cevaplar henüz teslim edilmedi: ekrandan ayrılmak onları kaybettirir.</summary>
    public bool IsInProgress => !_submitted || IsSubmitting;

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

    private string _extraTimeNotice = "";
    public string ExtraTimeNotice
    {
        get => _extraTimeNotice;
        private set
        {
            if (Set(ref _extraTimeNotice, value))
                OnPropertyChanged(nameof(HasExtraTimeNotice));
        }
    }

    public bool HasExtraTimeNotice => !string.IsNullOrWhiteSpace(ExtraTimeNotice);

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

    private bool _isAutoEvaluating;
    public bool IsAutoEvaluating
    {
        get => _isAutoEvaluating;
        private set
        {
            if (Set(ref _isAutoEvaluating, value))
            {
                OnPropertyChanged(nameof(SubmitButtonText));
                OnPropertyChanged(nameof(BottomStatusText));
                OnPropertyChanged(nameof(SubmitStatusText));
            }
        }
    }

    private string _submittingStatusMessage = "";
    private string SubmittingStatusMessage
    {
        get => _submittingStatusMessage;
        set
        {
            if (Set(ref _submittingStatusMessage, value))
            {
                OnPropertyChanged(nameof(BottomStatusText));
                OnPropertyChanged(nameof(SubmitStatusText));
            }
        }
    }

    public bool CanEditAnswers => !IsTimeExpiredLocked && !IsSubmitting;
    public string BottomStatusText => IsSubmitting
        ? (!string.IsNullOrWhiteSpace(SubmittingStatusMessage)
            ? SubmittingStatusMessage
            : "Sınavınız gönderiliyor, lütfen bekleyin...")
        : IsTimeExpiredLocked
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

    private bool _isSubmitting;
    public bool IsSubmitting
    {
        get => _isSubmitting;
        private set
        {
            if (Set(ref _isSubmitting, value))
            {
                OnPropertyChanged(nameof(CanEditAnswers));
                OnPropertyChanged(nameof(SubmitButtonText));
                OnPropertyChanged(nameof(SubmitStatusText));
                OnPropertyChanged(nameof(BottomStatusText));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string SubmitButtonText => IsSubmitting
        ? (IsAutoEvaluating ? "Kodlar Değerlendiriliyor..." : "Gönderiliyor...")
        : "Sınavı Bitir ve Gönder";

    public string SubmitStatusText => BottomStatusText;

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

        SubmitCommand = new RelayCommand(async _ => await SubmitAsync(auto: false), _ => !IsSubmitting);
        NextCommand = new RelayCommand(() =>
        {
            if (SelectedIndex < Items.Count - 1) SelectedIndex++;
        });
        PreviousCommand = new RelayCommand(() =>
        {
            if (SelectedIndex > 0) SelectedIndex--;
        });

        int questionNo = 1;
        foreach (var id in exam.QuestionIds)
        {
            var q = exam.Questions?.FirstOrDefault(x => x.Id == id)
                    ?? AppServices.Questions.GetById(id);
            if (q != null) Items.Add(new QuestionAnswerViewModel(q, questionNo++, OnQuestionCodeEvaluatedAsync));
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

        // Sunucu süre senkronizasyonu, sınav bitirme, ek süre ve bağlantı durumu olaylarını dinle
        AppServices.TcpClient.TimeSynced += OnTimeSynced;
        AppServices.TcpClient.ExamEnded += OnExamEnded;
        AppServices.TcpClient.ExtraTimeAdded += OnExtraTimeAdded;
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

            if (!sync.IsEnded && sync.RemainingSeconds > 0 && IsTimeExpiredLocked)
            {
                IsTimeExpiredLocked = false;
                if (!_timer.IsEnabled)
                    _timer.Start();
            }

            if (sync.IsEnded || sync.RemainingSeconds <= 0)
            {
                await HandleTimeoutOrEndAsync(sync.Reason ?? "Sınav süresi sunucu saatine göre sona erdi.", forceAutoSubmit: false);
            }
        });
    }

    private void OnExtraTimeAdded(ExtraTimeDto dto)
    {
        if (dto.ExamId != _exam.Id)
            return;

        Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            if (_disposed || _submitted) return;

            if (!string.IsNullOrWhiteSpace(dto.NewExamDate))
                _exam.ExamDate = dto.NewExamDate;
            if (!string.IsNullOrWhiteSpace(dto.NewEndTime))
                _exam.EndTime = dto.NewEndTime;
            if (dto.NewDurationMinutes > 0)
                _exam.DurationMinutes = dto.NewDurationMinutes;

            bool firstSync = !_hasServerTimeSync;
            _hasServerTimeSync = true;
            _serverSyncAnchorTick = Environment.TickCount64;
            _serverRemainingAtAnchor = TimeSpan.FromSeconds(Math.Max(0, dto.NewRemainingSeconds));
            _remaining = _serverRemainingAtAnchor;

            if (IsTimeExpiredLocked && _remaining > TimeSpan.Zero)
            {
                IsTimeExpiredLocked = false;
            }

            if (!_timer.IsEnabled && _remaining > TimeSpan.Zero)
            {
                _timer.Start();
            }

            UpdateRemainingText();
            if (firstSync)
                OnPropertyChanged(nameof(ConnectionBadgeText));

            string endInfo = string.IsNullOrWhiteSpace(dto.NewEndTime) ? "" : $" (Yeni bitiş: {dto.NewEndTime})";
            ExtraTimeNotice = $"⏱️ Eğitmen sınava +{dto.AddedMinutes} dakika ek süre ekledi!{endInfo}";

            _extraTimeNoticeTimer?.Stop();
            _extraTimeNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
            _extraTimeNoticeTimer.Tick += (_, _) =>
            {
                _extraTimeNoticeTimer?.Stop();
                if (!_disposed)
                    ExtraTimeNotice = "";
            };
            _extraTimeNoticeTimer.Start();

            AppServices.Logs.Log($"Sınava ek süre uygulandı: [Sınav: {_exam.Title}] (+{dto.AddedMinutes} dk, güncel kalan: {RemainingText})");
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
        _extraTimeNoticeTimer?.Stop();
        AppServices.TcpClient.TimeSynced -= OnTimeSynced;
        AppServices.TcpClient.ExamEnded -= OnExamEnded;
        AppServices.TcpClient.ExtraTimeAdded -= OnExtraTimeAdded;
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
        IsSubmitting = true;
        Dispose();

        try
        {
            var user = AppServices.CurrentUser;
            if (user == null)
            {
                _onFinished();
                return;
            }

            // Sınav ayarında açıksa teslim öncesi çalıştırılmamış veya son düzenlemeden sonra tekrar
            // çalıştırılmamış, boş/dokunulmamış şablon dışındaki tüm kodlama sorularını sırayla değerlendir
            if (_exam.AutoEvaluateOnSubmit)
            {
                var pendingCodingItems = Items
                    .Where(i => i.IsCoding && (i.NeedsAutoEvaluation || i.HasInProgressEvaluation))
                    .ToList();

                if (pendingCodingItems.Count > 0)
                {
                    IsAutoEvaluating = true;
                    SubmittingStatusMessage = "Kod soruları otomatik değerlendiriliyor...";
                    async Task EvaluateAllAsync()
                    {
                        foreach (var codingItem in pendingCodingItems)
                            await codingItem.EnsureEvaluatedBeforeSubmitAsync();
                    }

                    // Süre bitince sunucu yalnızca 10 sn daha kabul eder: değerlendirme uzarsa beklenmez,
                    // kodlar eğitmen bilgisayarında zaten yeniden test edilir
                    var evaluation = EvaluateAllAsync();
                    await (auto ? Task.WhenAny(evaluation, Task.Delay(5000)) : evaluation);
                    IsAutoEvaluating = false;
                }

                foreach (var unansweredCoding in Items.Where(i => i.IsCoding && !i.IsAnswered))
                {
                    unansweredCoding.ClearStaleEvaluationIfUnanswered();
                }
            }

            SubmittingStatusMessage = "Sınavınız sunucuya gönderiliyor...";

            var answers = Items.Select(i => i.ToAnswer()).ToList();
        var questions = Items.Select(i => i.Question).ToList();
        var now = DateTime.Now;

        var submission = new Submission
        {
            ExamId = _exam.Id,
            ExamTitle = _exam.Title,
            StudentId = user.Id,
            StudentName = user.FullName,
            StudentNumber = user.StudentNumber,
            StudentUsername = user.Username,
            IsAutoSubmitted = auto,
            SubmittedAt = now,
            Answers = answers // Puan burada hesaplanmaz: doğru cevaplar yalnızca eğitmen bilgisayarındadır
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
        // (eğitmen aynı bilgisayardaysa sunucu bunu puanıyla birlikte zaten kaydetmiştir, üzerine yazma)
        bool savedByLocalServer = AppServices.Submissions.GetByExam(_exam.Id)
            .Any(s => s.StudentId == user.Id && s.SubmittedAt >= now.AddSeconds(-1));
        if (deliveryStatus != SubmissionDeliveryStatus.Rejected && !savedByLocalServer)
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
            AppServices.Logs.Log($"Sınav gönderimi: [Öğrenci: {user.Username} - {user.FullName}] [Sınav: {_exam.Title}] [Tarih-Saat: {now:yyyy-MM-dd HH:mm:ss}] (Otomatik: {(auto ? "Evet" : "Hayır")}, Sunucu: Onaylandı)");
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
        finally
        {
            IsAutoEvaluating = false;
            SubmittingStatusMessage = "";
            IsSubmitting = false;
        }
    }
}
