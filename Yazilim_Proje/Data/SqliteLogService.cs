using System;
using System.Collections.Generic;
using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// Olay kayıtları servisi (SQLite - Kişi 1).
/// Logs tablosuna kaydeder: Id, Time, UserId, Action, Detail.
/// - Giriş / çıkış
/// - Soru ekleme / silme
/// - Sınav oluşturma / silme / dağıtma
/// - Sınav gönderimleri (tarih-saat, öğrenci, sınav adı, puan)
/// - Başarısız giriş denemeleri ve kilitlenmeler
/// - Yetkisiz rol erişim denemeleri
/// </summary>
public class SqliteLogService : ILogService
{
    public SqliteLogService() => DbConnectionFactory.EnsureInitialized();

    /// <summary>
    /// ILogService sözleşmesi: Gelen metni varsa ikiye ayırır (Action ve Detail),
    /// sisteme o an giriş yapmış kullanıcının (AppServices.CurrentUser) Id'siyle Logs tablosuna yazar.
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
    /// Yapılandırılmış doğrudan log kaydı.
    /// </summary>
    public void LogDirect(string action, string detail, int? userId = null, DateTime? time = null)
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            try
            {
                using var conn = DbConnectionFactory.Open();
                var logTime = time ?? DateTime.Now;

                Sql.Exec(conn, null,
                    "INSERT INTO Logs (Time, UserId, Action, Detail) VALUES ($t, $u, $a, $d)",
                    ("$t", DbConnectionFactory.ToDb(logTime)),
                    ("$u", (object?)userId ?? DBNull.Value),
                    ("$a", action),
                    ("$d", detail));
            }
            catch
            {
                // Loglama hatası sistemin ana akışını engellememeli
            }
        }
    }

    /// <summary>
    /// Veritabanındaki tüm logları kronolojik sırayla (eskiden yeniye) getirir.
    /// </summary>
    public IReadOnlyList<LogEntry> GetAll()
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<LogEntry>();

            using var cmd = Sql.Cmd(conn, null,
                "SELECT Time, Action, Detail FROM Logs ORDER BY Time ASC, Id ASC");
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var time = DbConnectionFactory.FromDb(r.GetString(0));
                var action = r.GetString(1);
                var detail = r.IsDBNull(2) ? "" : r.GetString(2);

                string formatted = string.IsNullOrEmpty(detail)
                    ? action
                    : $"{action}: {detail}";

                list.Add(new LogEntry
                {
                    Time = time,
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
                "SELECT Time, Action, Detail FROM Logs ORDER BY Id DESC LIMIT $l",
                ("$l", limit));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var time = DbConnectionFactory.FromDb(r.GetString(0));
                var action = r.GetString(1);
                var detail = r.IsDBNull(2) ? "" : r.GetString(2);

                list.Add(new LogEntry
                {
                    Time = time,
                    Message = string.IsNullOrEmpty(detail) ? action : $"{action}: {detail}"
                });
            }
            return list;
        }
    }
}
