using Microsoft.Data.Sqlite;

namespace ProgLab.Data;

/// <summary>Repository'lerin ortak kullandığı küçük SQL yardımcıları (ADO.NET üstüne ince katman).</summary>
internal static class Sql
{
    public static SqliteCommand Cmd(SqliteConnection c, SqliteTransaction? t, string sql, params (string Name, object? Value)[] ps)
    {
        var cmd = c.CreateCommand();
        cmd.Transaction = t;
        cmd.CommandText = sql;
        foreach (var (name, value) in ps) cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return cmd;
    }

    public static int Exec(SqliteConnection c, SqliteTransaction? t, string sql, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, t, sql, ps);
        return cmd.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection c, SqliteTransaction? t, string sql, params (string, object?)[] ps)
    {
        using var cmd = Cmd(c, t, sql, ps);
        var v = cmd.ExecuteScalar();
        return v is DBNull ? null : v;
    }

    /// <summary>Son eklenen satırın Id'si (aynı bağlantıda INSERT'ten hemen sonra çağrılmalı).</summary>
    public static int LastId(SqliteConnection c, SqliteTransaction? t)
        => Convert.ToInt32(Scalar(c, t, "SELECT last_insert_rowid()"));

    /// <summary>SQLite hata kodu 19 = kısıt ihlali (FOREIGN KEY, UNIQUE, CHECK...).</summary>
    public static bool IsConstraintViolation(SqliteException ex) => ex.SqliteErrorCode == 19;
}
