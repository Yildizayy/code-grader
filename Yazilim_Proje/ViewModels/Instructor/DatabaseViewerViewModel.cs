using System;
using System.Collections.ObjectModel;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using ProgLab.Core;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Network;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// Eğitmen panelinde SQLite veritabanı tablolarını salt-okunur görüntüleme, filtreleme,
/// CSV olarak dışa aktarma ve tutarlı veritabanı yedeği alma ViewModel'i.
/// </summary>
public class DatabaseViewerViewModel : ObservableObject, IDisposable
{
    private bool _disposed;
    private DataTable? _rawTable;
    private DataView? _tableDataView;
    private DatabaseTableInfo? _selectedTable;
    private string _searchText = "";
    private string _status = "";
    private bool _isErrorStatus;
    private bool _isLoadingTables;

    public ObservableCollection<DatabaseTableInfo> Tables { get; } = new();

    public DatabaseTableInfo? SelectedTable
    {
        get => _selectedTable;
        set
        {
            if (Set(ref _selectedTable, value) && !_isLoadingTables)
            {
                LoadSelectedTable();
            }
        }
    }

    public DataView? TableDataView
    {
        get => _tableDataView;
        private set => Set(ref _tableDataView, value);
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

    public string DatabasePath => DbConnectionFactory.DatabasePath;

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public bool IsErrorStatus
    {
        get => _isErrorStatus;
        private set => Set(ref _isErrorStatus, value);
    }

    public string CountSummary
    {
        get
        {
            if (SelectedTable == null || _rawTable == null)
                return "Tablo seçilmedi";

            int totalRows = _rawTable.Rows.Count;
            int visibleRows = TableDataView?.Count ?? 0;
            int colCount = _rawTable.Columns.Count;
            string tableLabel = string.IsNullOrWhiteSpace(SelectedTable.TurkishName) ? SelectedTable.Name : SelectedTable.TurkishName;
            return $"Tablo: {tableLabel} | Toplam Satır: {totalRows} | Gösterilen: {visibleRows} | Sütun: {colCount}";
        }
    }

    public ICommand RefreshCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand ExportTableCsvCommand { get; }
    public ICommand BackupDatabaseCommand { get; }
    public ICommand OpenDatabaseFolderCommand { get; }

    public DatabaseViewerViewModel()
    {
        if (AppServices.CurrentUser != null && AppServices.CurrentUser.Role != UserRole.Instructor)
        {
            AppServices.Logs.Log($"Yetkisiz erişim engellendi: '{AppServices.CurrentUser.Username}' Veritabanı Görüntüleyiciye erişmeye çalıştı!");
            throw new UnauthorizedAccessException("Veritabanı Görüntüleyici ekranına yalnızca eğitmenler erişebilir.");
        }

        RefreshCommand = new RelayCommand(ReloadAll);
        ClearFilterCommand = new RelayCommand(() => SearchText = "");
        ExportTableCsvCommand = new RelayCommand(ExportCurrentTableCsv);
        BackupDatabaseCommand = new RelayCommand(BackupDatabase);
        OpenDatabaseFolderCommand = new RelayCommand(OpenDatabaseFolder);

        ReloadAll();

        AppServices.TcpServer.UserSynced += OnRemoteDataChanged;
        AppServices.TcpServer.SubmissionReceived += OnSubmissionReceived;
    }

    private void OnRemoteDataChanged(UserSyncDto _) =>
        Application.Current?.Dispatcher?.InvokeAsync(ReloadAll);

    private void OnSubmissionReceived(Submission _) =>
        Application.Current?.Dispatcher?.InvokeAsync(ReloadAll);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        AppServices.TcpServer.UserSynced -= OnRemoteDataChanged;
        AppServices.TcpServer.SubmissionReceived -= OnSubmissionReceived;
    }

    private void ReloadAll()
    {
        string? prevTableName = SelectedTable?.Name;
        try
        {
            _isLoadingTables = true;
            Tables.Clear();
            foreach (var t in SqliteDatabaseBrowserService.GetTables())
            {
                Tables.Add(t);
            }

            SelectedTable = Tables.FirstOrDefault(t => string.Equals(t.Name, prevTableName, StringComparison.Ordinal))
                            ?? Tables.FirstOrDefault();
            _isLoadingTables = false;

            LoadSelectedTable();
        }
        catch (Exception ex)
        {
            _isLoadingTables = false;
            SetStatus($"Veritabanı tabloları yüklenemedi: {ex.Message}", true);
        }
    }

    private void LoadSelectedTable()
    {
        if (SelectedTable == null)
        {
            _rawTable = null;
            TableDataView = null;
            OnPropertyChanged(nameof(CountSummary));
            return;
        }

        try
        {
            _rawTable = SqliteDatabaseBrowserService.LoadTable(SelectedTable.Name);
            ApplyFilter();
            string tableLabel = string.IsNullOrWhiteSpace(SelectedTable.TurkishName) ? SelectedTable.Name : SelectedTable.TurkishName;
            SetStatus($"'{tableLabel}' tablosu yüklendi ({DateTime.Now:HH:mm:ss}).", false);
        }
        catch (Exception ex)
        {
            _rawTable = null;
            TableDataView = null;
            OnPropertyChanged(nameof(CountSummary));
            SetStatus($"Tablo okunamadı: {ex.Message}", true);
        }
    }

    private void ApplyFilter()
    {
        if (_rawTable == null)
        {
            TableDataView = null;
            OnPropertyChanged(nameof(CountSummary));
            return;
        }

        if (string.IsNullOrWhiteSpace(SearchText))
        {
            TableDataView = _rawTable.DefaultView;
            OnPropertyChanged(nameof(CountSummary));
            return;
        }

        string search = SearchText.Trim();
        var filtered = _rawTable.Clone();

        foreach (DataRow row in _rawTable.Rows)
        {
            bool match = false;
            for (int i = 0; i < _rawTable.Columns.Count; i++)
            {
                string cell = row[i]?.ToString() ?? "";
                if (cell.Contains(search, StringComparison.OrdinalIgnoreCase))
                {
                    match = true;
                    break;
                }
            }

            if (match)
                filtered.ImportRow(row);
        }

        TableDataView = filtered.DefaultView;
        OnPropertyChanged(nameof(CountSummary));
    }

    private void ExportCurrentTableCsv()
    {
        var table = TableDataView?.Table;
        if (SelectedTable == null || table == null)
        {
            SetStatus("Dışa aktarılacak tablo bulunamadı.", true);
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = "Tabloyu CSV Olarak Dışa Aktar",
            Filter = "CSV Dosyası (*.csv)|*.csv",
            FileName = $"{SelectedTable.Name}_{DateTime.Now:yyyyMMdd_HHmm}.csv",
            DefaultExt = ".csv"
        };

        if (dlg.ShowDialog() != true)
            return;

        try
        {
            CsvExporter.WriteDataTable(dlg.FileName, table);
            AppServices.Logs.Log($"Veritabanı tablosu CSV dışa aktarıldı: '{SelectedTable.Name}' ({table.Rows.Count} satır) -> {Path.GetFileName(dlg.FileName)}");
            SetStatus($"'{SelectedTable.Name}' tablosu CSV olarak kaydedildi: {Path.GetFileName(dlg.FileName)}", false);
        }
        catch (Exception ex)
        {
            SetStatus($"CSV dışa aktarma hatası: {ex.Message}", true);
        }
    }

    private void BackupDatabase()
    {
        var dlg = new SaveFileDialog
        {
            Title = "SQLite Veritabanı Yedeği Kaydet",
            Filter = "SQLite Veritabanı (*.db)|*.db",
            FileName = $"proglab_yedek_{DateTime.Now:yyyyMMdd_HHmm}.db",
            DefaultExt = ".db"
        };

        if (dlg.ShowDialog() != true)
            return;

        try
        {
            SqliteDatabaseBrowserService.BackupDatabase(dlg.FileName);
            AppServices.Logs.Log($"Veritabanı yedeği alındı: {Path.GetFileName(dlg.FileName)}");
            SetStatus($"Veritabanı yedeği başarıyla kaydedildi: {Path.GetFileName(dlg.FileName)}", false);
        }
        catch (Exception ex)
        {
            SetStatus($"Yedek alma hatası: {ex.Message}", true);
        }
    }

    private void OpenDatabaseFolder()
    {
        try
        {
            DbConnectionFactory.EnsureInitialized();
            if (File.Exists(DatabasePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{DatabasePath}\"",
                    UseShellExecute = true
                });
                SetStatus("Veritabanı klasörü açıldı.", false);
            }
            else
            {
                SetStatus("Veritabanı dosyası henüz oluşturulmamış.", true);
            }
        }
        catch (Exception ex)
        {
            SetStatus($"Klasör açılamadı: {ex.Message}", true);
        }
    }

    private void SetStatus(string message, bool isError)
    {
        IsErrorStatus = isError;
        Status = message;
    }
}
