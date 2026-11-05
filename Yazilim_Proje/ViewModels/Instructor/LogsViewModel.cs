using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows.Input;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// Eğitmen Log Yönetimi ViewModel'i (Kişi 1).
/// - Öğrencilerin sınav gönderim tarih ve saatlerinin listelenmesi
/// - Giriş / çıkış, soru ve sınav işlemleri
/// - Arama ve "Yalnızca Sınav Gönderimleri" filtreleme
/// - Fiziksel .log dosyasını doğrudan açma ve klasörünü gösterme
/// </summary>
public class LogsViewModel : ObservableObject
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
        set => Set(ref _selectedLog, value);
    }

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
    public ICommand OpenLogFolderCommand { get; }
    public ICommand ClearFilterCommand { get; }

    public LogsViewModel()
    {
        // Rol Güvenlik Kontrolü: Yalnızca eğitmen erişebilir
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Sistem Loglarına erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Sistem Logları ekranına yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(Reload);
        OpenLogFileCommand = new RelayCommand(OpenLogFile);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        ClearFilterCommand = new RelayCommand(ClearFilter);

        Reload();
    }

    public void Reload()
    {
        try
        {
            _allLogs.Clear();
            var logs = AppServices.Logs.GetAll();
            _allLogs.AddRange(logs);

            ApplyFilter();
            Status = $"Loglar başarıyla yüklendi ({DateTime.Now:HH:mm:ss}).";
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
        {
            query = query.Where(l =>
                l.Action.Contains("gönderim", StringComparison.OrdinalIgnoreCase) ||
                l.Action.Contains("submission", StringComparison.OrdinalIgnoreCase) ||
                l.Detail.Contains("gönderim", StringComparison.OrdinalIgnoreCase) ||
                l.Message.Contains("gönderim", StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchText))
        {
            var search = SearchText.Trim();
            query = query.Where(l =>
                l.Action.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                l.Detail.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                l.Message.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                l.Time.ToString("dd.MM.yyyy HH:mm:ss").Contains(search));
        }

        Logs = new ObservableCollection<LogEntry>(query);
        OnPropertyChanged(nameof(TotalCount));
        OnPropertyChanged(nameof(FilteredCount));
        OnPropertyChanged(nameof(CountSummary));
    }

    private void ClearFilter()
    {
        SearchText = "";
        OnlySubmissions = false;
        ApplyFilter();
    }

    private void OpenLogFile()
    {
        try
        {
            if (!File.Exists(LogFilePath))
            {
                var dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.WriteAllText(LogFilePath, $"# ProgLab Log Başlangıcı ({DateTime.Now:yyyy-MM-dd HH:mm:ss}){Environment.NewLine}");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = LogFilePath,
                UseShellExecute = true
            });
            Status = "Log dosyası açıldı.";
        }
        catch (Exception ex)
        {
            Status = $"Dosya açılamadı: {ex.Message}";
        }
    }

    private void OpenLogFolder()
    {
        try
        {
            var dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{LogFilePath}\"",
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
