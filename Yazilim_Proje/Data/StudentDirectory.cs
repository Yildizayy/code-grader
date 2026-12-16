using System.Globalization;
using Microsoft.Data.Sqlite;
using ProgLab.Models;

namespace ProgLab.Data;

/// <summary>
/// Ağdan gelen öğrenciyi bu bilgisayardaki Users kaydıyla eşleştirir.
/// Her bilgisayar kendi Id'lerini ürettiği için uzak Id HİÇBİR ZAMAN kimlik olarak kullanılmaz;
/// eşleştirme kullanıcı adı, öğrenci numarası ve ad-soyad üzerinden yapılır.
/// </summary>
internal static class StudentDirectory
{
    private const string PlaceholderPrefix = "ag_ogrenci_";
    private static readonly StringComparer NameComparer = StringComparer.Create(new CultureInfo("tr-TR"), ignoreCase: true);

    private sealed record Row(int Id, string Username, string FullName, string Number);

    /// <summary>Eşleşen öğrencinin yerel Id'si; yoksa null.</summary>
    public static int? Find(SqliteConnection conn, SqliteTransaction? tx, string? username, string? studentNumber, string? fullName)
    {
        string user = Clean(username), number = Clean(studentNumber), name = Clean(fullName);

        var rows = new List<Row>();
        using (var cmd = Sql.Cmd(conn, tx,
            "SELECT Id, Username, FullName, COALESCE(ClassName, '') FROM Users WHERE Role = $r ORDER BY Id", ("$r", (int)UserRole.Student)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                rows.Add(new Row(r.GetInt32(0), r.GetString(1), r.GetString(2).Trim(), r.GetString(3).Trim()));
        }

        // Numaralar ikisinde de doluysa aynı olmalı; aksi halde bunlar farklı kişilerdir
        bool NumberCompatible(Row x) => number == "" || x.Number == "" || NameComparer.Equals(x.Number, number);

        Row? match = null;
        if (user != "")
            match = rows.FirstOrDefault(x => string.Equals(x.Username, user, StringComparison.OrdinalIgnoreCase) && NumberCompatible(x));

        if (match == null && number != "" && name != "")
            match = rows.FirstOrDefault(x => NameComparer.Equals(x.Number, number) && NameComparer.Equals(x.FullName, name));

        // Yalnızca adla eşleştirme: kullanıcı adı bilinmiyorsa veya kayıt eski sürümün açtığı geçici kayıtsa
        if (match == null && name != "")
            match = rows.FirstOrDefault(x => NameComparer.Equals(x.FullName, name) && NumberCompatible(x) &&
                                             (user == "" || x.Username.StartsWith(PlaceholderPrefix, StringComparison.Ordinal)));
        return match?.Id;
    }

    /// <summary>İstenen kullanıcı adı başka birine aitse çakışmayan bir ad üretir.</summary>
    public static string FreeUsername(SqliteConnection conn, SqliteTransaction? tx, string? username, string? studentNumber)
    {
        string user = Clean(username), number = Clean(studentNumber);
        foreach (var candidate in new[] { user, user != "" && number != "" ? $"{user}_{number}" : "" })
        {
            if (candidate != "" && Sql.Scalar(conn, tx, "SELECT 1 FROM Users WHERE lower(Username) = lower($u)", ("$u", candidate)) == null)
                return candidate;
        }
        return $"{PlaceholderPrefix}{Guid.NewGuid():N}"[..20];
    }

    private static string Clean(string? s) => (s ?? "").Trim();
}
