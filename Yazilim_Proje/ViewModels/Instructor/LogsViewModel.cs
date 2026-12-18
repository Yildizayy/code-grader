using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// Eğitmenin sistem olay kayıtlarını ve toplanan öğrenci cevap günlüklerini inceleyip
/// filtreleyebildiği, ayrıca ham .log dosyalarını açabildiği ekran ViewModel'i.
/// </summary>
public class LogsViewModel : ObservableObject, IDisposable
{
    private readonly List<LogEntry> _allLogs = new();
    private ObservableCollection<LogEntry> _logs = new();
    private LogEntry? _selectedLog;
    private string _searchText = "";
    private bool _onlySubmissions;
    private string _status = "";

    public ObservableCollection<LogEntry> Logs
    {
        get => _logs;
        set => Set(ref _logs, value);
    }

    public LogEntry? SelectedLog
    {
        get => _selectedLog;
        set
        {
            if (Set(ref _selectedLog, value))
            {
                OnPropertyChanged(nameof(HasSelectedLog));
            }
        }
    }

    public bool HasSelectedLog => SelectedLog != null;

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value))
            {
                ApplyFilter();
            }
        }
    }

    public bool OnlySubmissions
    {
        get => _onlySubmissions;
        set
        {
            if (Set(ref _onlySubmissions, value))
            {
                ApplyFilter();
            }
        }
    }

    public string LogFilePath => SqliteLogService.LogFilePath;
    public string AnswerCollectionLogFilePath => SqliteLogService.AnswerCollectionLogFilePath;

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }

    public int TotalCount => _allLogs.Count;
    public int FilteredCount => Logs.Count;
    public string CountSummary => $"Toplam Kayıt: {TotalCount} | Gösterilen: {FilteredCount}";

    public ICommand RefreshCommand { get; }
    public ICommand OpenLogFileCommand { get; }
    public ICommand OpenAnswerLogFileCommand { get; }
    public ICommand OpenLogFolderCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand ExportQuestionsCommand { get; }
    public ICommand ExportResultsCommand { get; }

    /// <summary>Ham .log dosyaları herkesin kayıtlarını içerdiği için yalnızca yöneticiye açılır.</summary>
    public bool IsAdmin => AppServices.IsAdmin;

    public string Subtitle => IsAdmin
        ? "Sistemdeki tüm kullanıcıların ve tüm eğitmenlerin kayıtları. Kullanıcı, rol, tarih ve saat aralığı, sınav ve kayıt türüne göre süzebilirsiniz."
        : "Kendi sınavlarınızın gönderimleri, sınav işlemleri ve bu bilgisayardaki oturum kayıtları. Sınav ve kayıt türüne göre süzebilir, sınavın sorularını veya sonuçlarını CSV olarak alabilirsiniz.";

    /// <summary>Sınav filtresi: ilk seçenek "Tüm Sınavlarım" (Exam = null), sonra eğitmenin kendi sınavları.</summary>
    public ObservableCollection<ExamChoice> Exams { get; } = new();

    private ExamChoice? _selectedExam;
    public ExamChoice? SelectedExam
    {
        get => _selectedExam;
        set
        {
            if (Set(ref _selectedExam, value))
            {
                OnPropertyChanged(nameof(HasSelectedExam));
                ApplyFilter();
            }
        }
    }

    public bool HasSelectedExam => SelectedExam?.Exam != null;

    // ---------------- Yöneticiye özel ayrıntılı filtreler ----------------

    /// <summary>Kullanıcı filtresi: tümü, kimliksiz kayıtlar veya tek bir kullanıcı.</summary>
    public ObservableCollection<UserChoice> Users { get; } = new();

    private UserChoice? _selectedUser;
    public UserChoice? SelectedUser
    {
        get => _selectedUser;
        set { if (Set(ref _selectedUser, value)) ApplyFilter(); }
    }

    public string[] Roles { get; } = { "Tüm Roller", "Yönetici", "Eğitmen", "Öğrenci", "Kimliksiz" };

    private string _selectedRole = "Tüm Roller";
    public string SelectedRole
    {
        get => _selectedRole;
        set { if (Set(ref _selectedRole, value)) ApplyFilter(); }
    }

    private DateTime? _dateFrom;
    public DateTime? DateFrom
    {
        get => _dateFrom;
        set { if (Set(ref _dateFrom, value)) ApplyFilter(); }
    }

    private DateTime? _dateTo;
    public DateTime? DateTo
    {
        get => _dateTo;
        set { if (Set(ref _dateTo, value)) ApplyFilter(); }
    }

    private string _timeFrom = "";
    /// <summary>Saat aralığı (SS:dd), ör. sınav saatini daraltmak için; boşsa uygulanmaz.</summary>
    public string TimeFrom
    {
        get => _timeFrom;
        set { if (Set(ref _timeFrom, value)) ApplyFilter(); }
    }

    private string _timeTo = "";
    public string TimeTo
    {
        get => _timeTo;
        set { if (Set(ref _timeTo, value)) ApplyFilter(); }
    }

    public string[] SortOrders { get; } = { "En yeni önce", "En eski önce" };

    private string _selectedSortOrder = "En yeni önce";
    public string SelectedSortOrder
    {
        get => _selectedSortOrder;
        set { if (Set(ref _selectedSortOrder, value)) ApplyFilter(); }
    }

    public ICommand ExportLogsCommand { get; }
    public ICommand TodayCommand { get; }

    public string[] Categories { get; } = LogCategories.All;

    private string _selectedCategory = LogCategories.Any;
    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (Set(ref _selectedCategory, value))
                ApplyFilter();
        }
    }

    public LogsViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sistem Loglarına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Sistem Logları ekranına yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(Reload);
        OpenLogFileCommand = new RelayCommand(OpenLogFile);
        OpenAnswerLogFileCommand = new RelayCommand(OpenAnswerLogFile);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        ClearFilterCommand = new RelayCommand(ClearFilter);
        ExportQuestionsCommand = new RelayCommand(() => ExportExam(results: false));
        ExportResultsCommand = new RelayCommand(() => ExportExam(results: true));
        ExportLogsCommand = new RelayCommand(ExportLogs);
        TodayCommand = new RelayCommand(() =>
        {
            _dateFrom = DateTime.Today;
            _dateTo = DateTime.Today;
            OnPropertyChanged(nameof(DateFrom));
            OnPropertyChanged(nameof(DateTo));
            ApplyFilter();
        });

        // Yönetici bütün eğitmenlerin sınavlarını görür; sınav adının yanında sahibi yazar
        var owners = IsAdmin ? ReadUserNames() : new Dictionary<int, string>();
        Exams.Add(new ExamChoice(null, IsAdmin ? "Tüm Sınavlar" : "Tüm Sınavlarım"));
        foreach (var exam in AppServices.Exams.GetAll().OrderByDescending(e => e.Id))
            Exams.Add(new ExamChoice(exam, Owner: exam.CreatedBy is { } o && owners.TryGetValue(o, out var n) ? n : null));
        _selectedExam = Exams[0];

        // Yeni sınav gönderimi geldikçe log listesini arka plandan UI thread'ine aktararak yenile
        AppServices.SubmissionsChanged += OnSubmissionsChanged;

        Reload();
    }

    private void OnSubmissionsChanged(Submission _) => Application.Current?.Dispatcher?.InvokeAsync(Reload);

    public void Dispose() => AppServices.SubmissionsChanged -= OnSubmissionsChanged;

    public void Reload()
    {
        try
        {
            _allLogs.Clear();
            var logs = AppServices.Logs.GetAll();
            _allLogs.AddRange(logs);
            RebuildUserChoices();

            ApplyFilter();
            Status = $"Loglar yüklendi ({DateTime.Now:HH:mm:ss}) | Cevap Logu: {Path.GetFileName(AnswerCollectionLogFilePath)}";
        }
        catch (Exception ex)
        {
            Status = $"Loglar yüklenirken hata oluştu: {ex.Message}";
        }
    }

    private void ApplyFilter()
    {
        IEnumerable<LogEntry> query = _allLogs;

        if (OnlySubmissions)
            query = query.Where(l => LogCategories.Of(l) == LogCategories.Submissions);

        if (SelectedCategory != LogCategories.Any)
            query = query.Where(l => LogCategories.Of(l) == SelectedCategory);

        if (SelectedExam?.Exam is { } exam)
            query = query.Where(l => LogCategories.MentionsExam(l, exam));

        if (SelectedUser is { } user && user.Kind != UserChoice.ChoiceKind.All)
            query = user.Kind == UserChoice.ChoiceKind.Anonymous
                ? query.Where(l => l.UserId == null)
                : query.Where(l => l.UserId == user.UserId);

        if (SelectedRole != "Tüm Roller")
            query = SelectedRole == "Kimliksiz"
                ? query.Where(l => l.UserId == null)
                : query.Where(l => l.UserLabel.EndsWith($"({SelectedRole})", StringComparison.Ordinal));

        if (DateFrom is { } from)
            query = query.Where(l => l.Time.Date >= from.Date);
        if (DateTo is { } to)
            query = query.Where(l => l.Time.Date <= to.Date);
        if (TimeSpan.TryParse(TimeFrom, out var tFrom))
            query = query.Where(l => l.Time.TimeOfDay >= tFrom);
        if (TimeSpan.TryParse(TimeTo, out var tTo))
            query = query.Where(l => l.Time.TimeOfDay <= tTo);

        if (SelectedSortOrder == "En eski önce")
            query = query.Reverse();

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var search = SearchText.Trim();
            query = query.Where(l =>
                l.Action.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                l.Detail.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                l.Message.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                l.UserLabel.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                l.Time.ToString("dd.MM.yyyy HH:mm:ss").Contains(search));
        }

        Logs = new ObservableCollection<LogEntry>(query);
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(CountSummary));
    }

    private void ExportExam(bool results)
    {
        if (SelectedExam?.Exam is not { } exam)
        {
            Status = "Önce yukarıdan bir sınav seçin.";
            return;
        }

        string kind = results ? "Sonuclari" : "Sorulari";
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = results ? "Sınav Sonuçlarını CSV Olarak Kaydet" : "Sınav Sorularını CSV Olarak Kaydet",
            Filter = "CSV dosyası (*.csv)|*.csv",
            FileName = $"LabRat_{string.Concat(exam.Title.Split(Path.GetInvalidFileNameChars()))}_{kind}_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            if (results) ExamDataExport.WriteResults(dlg.FileName, exam);
            else ExamDataExport.WriteQuestions(dlg.FileName, exam);
            string what = results ? "sonuçları" : "soruları";
            AppServices.Logs.Log($"Sınav {what} CSV olarak dışa aktarıldı: [ID: {exam.Id}] '{exam.Title}' -> {Path.GetFileName(dlg.FileName)}");
            Status = $"Sınav {what} kaydedildi: {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            Status = $"CSV kaydedilemedi: {ex.Message}";
        }
    }

    /// <summary>Kullanıcı listesini loglarda görünen kullanıcılardan kurar; seçimi korur.</summary>
    private void RebuildUserChoices()
    {
        var previous = SelectedUser;
        Users.Clear();
        Users.Add(new UserChoice(UserChoice.ChoiceKind.All, null, "Tüm Kullanıcılar"));
        Users.Add(new UserChoice(UserChoice.ChoiceKind.Anonymous, null, "Kimliksiz kayıtlar (giriş öncesi)"));
        foreach (var g in _allLogs.Where(l => l.UserId != null).GroupBy(l => l.UserId).OrderBy(g => g.First().UserLabel, StringComparer.CurrentCulture))
            Users.Add(new UserChoice(UserChoice.ChoiceKind.User, g.Key, $"{g.First().UserLabel} · {g.Count()} kayıt"));

        _selectedUser = Users.FirstOrDefault(u => previous != null && u.Kind == previous.Kind && u.UserId == previous.UserId) ?? Users[0];
        OnPropertyChanged(nameof(SelectedUser));
    }

    private static Dictionary<int, string> ReadUserNames()
    {
        var map = new Dictionary<int, string>();
        try
        {
            foreach (System.Data.DataRow row in SqliteDatabaseBrowserService.LoadTable("Users").Rows)
            {
                if (int.TryParse(row["Id"]?.ToString(), out int id))
                    map[id] = row["FullName"]?.ToString() ?? "";
            }
        }
        catch { /* sahip adı gösterilemezse yalnızca sınav adı yazılır */ }
        return map;
    }

    /// <summary>Ekranda süzülmüş log listesini CSV olarak kaydeder.</summary>
    private void ExportLogs()
    {
        if (Logs.Count == 0)
        {
            Status = "Dışa aktarılacak log kaydı yok.";
            return;
        }

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Logları CSV Olarak Kaydet",
            Filter = "CSV dosyası (*.csv)|*.csv",
            FileName = $"LabRat_Loglar_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() != true) return;

        try
        {
            CsvExporter.WriteCsv(dlg.FileName,
                new[] { "Tarih - Saat", "Kullanıcı", "Tür", "İşlem", "Ayrıntı" },
                Logs.Select(l => (IReadOnlyList<string>)new[]
                {
                    l.Time.ToString("dd.MM.yyyy HH:mm:ss"), l.UserLabel, LogCategories.Of(l), l.Action, l.Detail
                }));
            AppServices.Logs.Log($"Loglar CSV olarak dışa aktarıldı: {Logs.Count} kayıt -> {Path.GetFileName(dlg.FileName)}");
            Status = $"{Logs.Count} log kaydı kaydedildi: {Path.GetFileName(dlg.FileName)}";
        }
        catch (Exception ex)
        {
            Status = $"CSV kaydedilemedi: {ex.Message}";
        }
    }

    private void ClearFilter()
    {
        _selectedUser = Users.FirstOrDefault();
        _selectedRole = "Tüm Roller";
        _dateFrom = null;
        _dateTo = null;
        _timeFrom = "";
        _timeTo = "";
        _selectedSortOrder = "En yeni önce";
        foreach (var p in new[] { nameof(SelectedUser), nameof(SelectedRole), nameof(DateFrom), nameof(DateTo), nameof(TimeFrom), nameof(TimeTo), nameof(SelectedSortOrder) })
            OnPropertyChanged(p);
        SearchText = "";
        OnlySubmissions = false;
        _selectedCategory = LogCategories.Any;
        OnPropertyChanged(nameof(SelectedCategory));
        _selectedExam = Exams.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedExam));
        OnPropertyChanged(nameof(HasSelectedExam));
        ApplyFilter();
    }

    private void OpenLogFile()
    {
        try
        {
            SqliteLogService.EnsureLogFilesExist();
            Process.Start(new ProcessStartInfo
            {
                FileName = LogFilePath,
                UseShellExecute = true
            });
            Status = "Sistem log dosyası (proglab.log) açıldı.";
        }
        catch (Exception ex)
        {
            Status = $"Dosya açılamadı: {ex.Message}";
        }
    }

    private void OpenAnswerLogFile()
    {
        try
        {
            SqliteLogService.EnsureLogFilesExist();
            Process.Start(new ProcessStartInfo
            {
                FileName = AnswerCollectionLogFilePath,
                UseShellExecute = true
            });
            Status = "Merkezi cevap toplama log dosyası (cevap_toplama.log) açıldı.";
        }
        catch (Exception ex)
        {
            Status = $"Cevap log dosyası açılamadı: {ex.Message}";
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            SqliteLogService.EnsureLogFilesExist();
            var dir = Path.GetDirectoryName(AnswerCollectionLogFilePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{AnswerCollectionLogFilePath}\"",
                    UseShellExecute = true
                });
                Status = "Log klasörü açıldı.";
            }
        }
        catch (Exception ex)
        {
            Status = $"Klasör açılamadı: {ex.Message}";
        }
    }
}
