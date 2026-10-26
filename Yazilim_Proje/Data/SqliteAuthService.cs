using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// SQLite tabanlı kimlik doğrulama servisi (Kişi 1).
/// Şifreleri PBKDF2 + Salt ile doğrular ve yeni kullanıcıları (öğrenci/eğitmen) veritabanına kaydeder.
/// </summary>
public class SqliteAuthService : IAuthService
{
    public SqliteAuthService() => DbConnectionFactory.EnsureInitialized();

    /// <summary>
    /// Kullanıcı adı ve şifreyi doğrular. Başarılı ise User nesnesi döner, aksi halde null.
    /// </summary>
    public User? Login(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            return null;

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var cmd = Sql.Cmd(conn, null,
                "SELECT Id, Username, PasswordHash, Salt, FullName, Role, ClassName FROM Users WHERE Username = $u",
                ("$u", username.Trim()));

            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                return null;

            int id = reader.GetInt32(0);
            string uname = reader.GetString(1);
            string hash = reader.GetString(2);
            string salt = reader.GetString(3);
            string fullName = reader.GetString(4);
            int roleVal = reader.GetInt32(5);

            if (!PasswordHasher.Verify(password, hash, salt))
                return null;

            return new User
            {
                Id = id,
                Username = uname,
                PasswordHash = hash,
                FullName = fullName,
                Role = (UserRole)roleVal
            };
        }
    }

    /// <summary>
    /// Yeni kullanıcı kaydı oluşturur. Kullanıcı adı benzersiz olmalıdır.
    /// </summary>
    public (bool Success, string Message) Register(string username, string password, string fullName, UserRole role = UserRole.Student, string? className = null)
    {
        if (string.IsNullOrWhiteSpace(username))
            return (false, "Kullanıcı adı boş bırakılamaz.");

        if (string.IsNullOrWhiteSpace(password) || password.Length < 3)
            return (false, "Şifre en az 3 karakter olmalıdır.");

        if (string.IsNullOrWhiteSpace(fullName))
            return (false, "Ad Soyad alanı boş bırakılamaz.");

        username = username.Trim();
        fullName = fullName.Trim();
        className = string.IsNullOrWhiteSpace(className) ? null : className.Trim();

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();

            // Kullanıcı adı daha önce alınmış mı kontrol et
            var existing = Sql.Scalar(conn, null, "SELECT 1 FROM Users WHERE Username = $u", ("$u", username));
            if (existing != null)
                return (false, $"'{username}' kullanıcı adı zaten kullanımda.");

            var (hash, salt) = PasswordHasher.Hash(password);

            try
            {
                Sql.Exec(conn, null,
                    "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName) " +
                    "VALUES ($u, $h, $s, $f, $r, $c)",
                    ("$u", username), ("$h", hash), ("$s", salt), ("$f", fullName),
                    ("$r", (int)role), ("$c", className));

                return (true, "Kayıt başarıyla oluşturuldu. Giriş yapabilirsiniz.");
            }
            catch (SqliteException ex) when (Sql.IsConstraintViolation(ex))
            {
                return (false, "Bu kullanıcı adı zaten mevcut.");
            }
            catch (Exception ex)
            {
                return (false, $"Kayıt oluşturulurken hata meydana geldi: {ex.Message}");
            }
        }
    }
}
