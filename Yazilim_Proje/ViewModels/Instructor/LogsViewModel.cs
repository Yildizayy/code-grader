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
/// Eğitmen Log ve Merkezi Cevap Toplama Yönetimi ViewModel'i (Kişi 1).
/// - Öğrencilerin sınav gönderim tarih/saatleri ve toplanan cevap özetlerinin listelenmesi
/// - Giriş / çıkış, ağ bağlantısı, soru ve sınav işlemleri
/// - Arama ve "Sadece Sınav Gönderimleri" filtreleme
/// - Fiziksel proglab.log ve cevap_toplama.log dosyalarını doğrudan açma ve klasörünü gösterme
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
        OpenAnswerLogFileCommand = new RelayCommand(OpenAnswerLogFile);
        OpenLogFolderCommand = new RelayCommand(OpenLogFolder);
        ClearFilterCommand = new RelayCommand(ClearFilter);

        // Ağ üzerinden yeni öğrenci cevabı toplandığında log ekranını canlı güncelle
        AppServices.TcpServer.SubmissionReceived += _ =>
        {
            Application.Current?.Dispatcher?.InvokeAsync(Reload);
        };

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
        {
            query = query.Where(l =>
                l.Action.Contains("gönderim", StringComparison.OrdinalIgnoreCase) ||
                l.Action.Contains("cevap toplama", StringComparison.OrdinalIgnoreCase) ||
                l.Action.Contains("sınav kağıdı", StringComparison.OrdinalIgnoreCase) ||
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
