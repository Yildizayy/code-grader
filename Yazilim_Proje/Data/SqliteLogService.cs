using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// Olay kayıtları servisi (SQLite + Fiziksel Dosya - Kişi 1).
/// 1. SQLite: Logs tablosuna kaydeder (Id, Time, UserId, Action, Detail).
/// 2. Dosya: %LocalAppData%\ProgLab\logs\proglab.log dosyasına satır satır ekler.
/// - Öğrenci sınav gönderimleri (tarih-saat, sınav, puan, durum)
/// - Giriş / çıkış
/// - Soru ekleme / silme
/// - Sınav oluşturma / silme / dağıtma
/// - Başarısız giriş denemeleri ve kilitlenmeler
/// - Yetkisiz rol erişim denemeleri
/// </summary>
public class SqliteLogService : ILogService
{
    /// <summary>Fiziksel log dosyası yolu (öğrenci gönderimleri ve olaylar metin olarak da burada tutulur).</summary>
    public static string LogFilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ProgLab", "logs", "proglab.log");

    public SqliteLogService()
    {
        DbConnectionFactory.EnsureInitialized();
        EnsureLogFileExists();
    }

    /// <summary>
    /// ILogService sözleşmesi: Gelen metni varsa ikiye ayırır (Action ve Detail),
    /// sisteme o an giriş yapmış kullanıcının (AppServices.CurrentUser) Id'siyle hem SQLite'a hem log dosyasına yazar.
    /// </summary>
    public void Log(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;

        string action;
        string detail = "";

        int colonIndex = message.IndexOf(':');
        if (colonIndex > 0)
        {
            action = message.Substring(0, colonIndex).Trim();
            detail = message.Substring(colonIndex + 1).Trim();
        }
        else
        {
            action = message.Trim();
        }

        int? userId = AppServices.CurrentUser?.Id;
        LogDirect(action, detail, userId, DateTime.Now);
    }

    /// <summary>
    /// Yapılandırılmış doğrudan log kaydı (hem veritabanına hem log dosyasına yazar).
    /// </summary>
    public void LogDirect(string action, string detail, int? userId = null, DateTime? time = null)
    {
        var logTime = time ?? DateTime.Now;

        // 1. SQLite Veritabanına Yaz
        lock (DbConnectionFactory.SyncRoot)
        {
            try
            {
                using var conn = DbConnectionFactory.Open();
                Sql.Exec(conn, null,
                    "INSERT INTO Logs (Time, UserId, Action, Detail) VALUES ($t, $u, $a, $d)",
                    ("$t", DbConnectionFactory.ToDb(logTime)),
                    ("$u", (object?)userId ?? DBNull.Value),
                    ("$a", action),
                    ("$d", detail));
            }
            catch
            {
                // DB loglama hatası ana akışı engellememeli
            }
        }

        // 2. Fiziksel Metin Log Dosyasına Yaz (Vize gereksinimi: log dosyalarında tutulması)
        AppendToFile(logTime, userId, action, detail);
    }

    private static void AppendToFile(DateTime logTime, int? userId, string action, string detail)
    {
        try
        {
            var dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string userStr = userId.HasValue ? $"[User: {userId.Value}]" : "[User: -]";
            string detailStr = string.IsNullOrWhiteSpace(detail) ? "" : $" -> {detail}";
            string line = $"[{logTime:yyyy-MM-dd HH:mm:ss}] {userStr} [{action}]{detailStr}";
            File.AppendAllText(LogFilePath, line + Environment.NewLine);
        }
        catch
        {
            // Dosyaya yazma hatası ana akışı engellememeli
        }
    }

    private static void EnsureLogFileExists()
    {
        try
        {
            var dir = Path.GetDirectoryName(LogFilePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            if (!File.Exists(LogFilePath))
            {
                File.WriteAllText(LogFilePath, $"# ProgLab Sistem Olay Günlüğü ({DateTime.Now:yyyy-MM-dd HH:mm:ss}){Environment.NewLine}");
            }
        }
        catch { }
    }

    /// <summary>
    /// Veritabanındaki tüm logları yeniden eskiye (en son olaylar üstte) getirir.
    /// </summary>
    public IReadOnlyList<LogEntry> GetAll()
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<LogEntry>();

            using var cmd = Sql.Cmd(conn, null,
                "SELECT Id, Time, Action, Detail FROM Logs ORDER BY Time DESC, Id DESC");
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt32(0);
                var time = DbConnectionFactory.FromDb(r.GetString(1));
                var action = r.GetString(2);
                var detail = r.IsDBNull(3) ? "" : r.GetString(3);

                string formatted = string.IsNullOrEmpty(detail)
                    ? action
                    : $"{action}: {detail}";

                list.Add(new LogEntry
                {
                    Id = id,
                    Time = time,
                    Action = action,
                    Detail = detail,
                    Message = formatted
                });
            }
            return list;
        }
    }

    /// <summary>
    /// En son gerçekleşen N log kaydını getirir (yeniden eskiye).
    /// </summary>
    public IReadOnlyList<LogEntry> GetRecent(int limit = 50)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<LogEntry>();

            using var cmd = Sql.Cmd(conn, null,
                "SELECT Id, Time, Action, Detail FROM Logs ORDER BY Time DESC, Id DESC LIMIT $l",
                ("$l", limit));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var id = r.GetInt32(0);
                var time = DbConnectionFactory.FromDb(r.GetString(1));
                var action = r.GetString(2);
                var detail = r.IsDBNull(3) ? "" : r.GetString(3);

                list.Add(new LogEntry
                {
                    Id = id,
                    Time = time,
                    Action = action,
                    Detail = detail,
                    Message = string.IsNullOrEmpty(detail) ? action : $"{action}: {detail}"
                });
            }
            return list;
        }
    }

    /// <summary>Fiziksel log dosyasının metin içeriğini okur.</summary>
    public static string ReadLogFileContent()
    {
        try
        {
            return File.Exists(LogFilePath) ? File.ReadAllText(LogFilePath) : "Log dosyası henüz oluşmadı.";
        }
        catch (Exception ex)
        {
            return $"Log dosyası okunamadı: {ex.Message}";
        }
    }
}
