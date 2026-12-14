using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using Microsoft.Data.Sqlite;

namespace ProgLab.Data;

public sealed class DatabaseTableInfo
{
    public string Name { get; init; } = "";
    public long RowCount { get; init; }
    public string DisplayName => $"{Name} ({RowCount})";
}

/// <summary>
/// Eğitmen arayüzünden SQLite veritabanındaki tüm tabloları salt-okunur inceleme ve
/// tutarlı yedekleme (SQLite Online Backup API) işlemlerini sağlar.
/// </summary>
public static class SqliteDatabaseBrowserService
{
    public static IReadOnlyList<DatabaseTableInfo> GetTables()
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var names = ReadTableNames(conn);
            var result = new List<DatabaseTableInfo>(names.Count);

            foreach (var name in names)
            {
                string safeName = name.Replace("\"", "\"\"");
                var countObj = Sql.Scalar(conn, null, $"SELECT COUNT(*) FROM \"{safeName}\"{OwnerScope.TableFilter(name)}");
                long rowCount = countObj == null ? 0 : Convert.ToInt64(countObj);
                result.Add(new DatabaseTableInfo { Name = name, RowCount = rowCount });
            }

            return result;
        }
    }

    public static DataTable LoadTable(string tableName)
    {
        if (string.IsNullOrWhiteSpace(tableName))
            throw new ArgumentException("Tablo adı boş olamaz.", nameof(tableName));

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var allowedTables = ReadTableNames(conn);
            var matched = allowedTables.FirstOrDefault(t => string.Equals(t, tableName, StringComparison.Ordinal));
            if (matched == null)
                throw new ArgumentException($"Geçersiz veya bulunamayan tablo adı: '{tableName}'.", nameof(tableName));

            string safeName = matched.Replace("\"", "\"\"");
            var table = new DataTable(matched);

            using var cmd = Sql.Cmd(conn, null, $"SELECT * FROM \"{safeName}\"{OwnerScope.TableFilter(matched)}");
            using var reader = cmd.ExecuteReader();

            for (int i = 0; i < reader.FieldCount; i++)
            {
                table.Columns.Add(reader.GetName(i), typeof(string));
            }

            while (reader.Read())
            {
                var values = new object[reader.FieldCount];
                for (int i = 0; i < reader.FieldCount; i++)
                {
                    values[i] = reader.IsDBNull(i) ? "" : (reader.GetValue(i)?.ToString() ?? "");
                }
                table.Rows.Add(values);
            }

            return table;
        }
    }

    /// <summary>
    /// WAL modundaki aktif veritabanının tutarlı bir kopyasını hedef yola alır.
    /// </summary>
    public static void BackupDatabase(string destinationPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);

        var dir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        lock (DbConnectionFactory.SyncRoot)
        {
            using var source = DbConnectionFactory.Open();
            using var dest = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = destinationPath,
                Mode = SqliteOpenMode.ReadWriteCreate
            }.ToString());
            dest.Open();
            source.BackupDatabase(dest);
            dest.Close();
            SqliteConnection.ClearPool(dest);
        }
    }

    private static List<string> ReadTableNames(SqliteConnection conn)
    {
        var names = new List<string>();
        using var cmd = Sql.Cmd(conn, null,
            "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name");
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            names.Add(reader.GetString(0));
        }
        return names;
    }
}
