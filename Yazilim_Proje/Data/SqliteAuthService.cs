using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

/// <summary>
/// SQLite tabanlı kullanıcı kimlik doğrulama, kayıt ve şifre sıfırlama servisi.
/// Parolalar veritabanında düz metin yerine tuzlanmış PBKDF2 özeti olarak tutulur.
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
                "SELECT Id, Username, PasswordHash, Salt, FullName, Role, ClassName, Email FROM Users WHERE Username = $u",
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
            string studentNo = reader.IsDBNull(6) ? "" : reader.GetString(6);
            string email = reader.IsDBNull(7) ? "" : reader.GetString(7);

            if (!PasswordHasher.Verify(password, hash, salt))
                return null;

            return new User
            {
                Id = id,
                Username = uname,
                PasswordHash = hash,
                FullName = fullName,
                StudentNumber = studentNo,
                Email = email,
                Role = (UserRole)roleVal
            };
        }
    }

    /// <summary>
    /// Yeni kullanıcı kaydı oluşturur. Kullanıcı adı benzersiz olmalıdır.
    /// </summary>
    public (bool Success, string Message) Register(string username, string password, string fullName, UserRole role = UserRole.Student, string? className = null, string? email = null)
    {
        if (string.IsNullOrWhiteSpace(username))
            return (false, "Kullanıcı adı boş bırakılamaz.");

        if (string.IsNullOrWhiteSpace(password) || password.Length < 3)
            return (false, "Şifre en az 3 karakter olmalıdır.");

        if (string.IsNullOrWhiteSpace(fullName))
            return (false, "Ad ve Soyad alanları boş bırakılamaz.");

        username = username.Trim();
        fullName = fullName.Trim();
        className = string.IsNullOrWhiteSpace(className) ? null : className.Trim();
        email = string.IsNullOrWhiteSpace(email) ? null : email.Trim();

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();

            // Aynı kullanıcı adıyla ikinci bir hesap açılmasını önle
            var existing = Sql.Scalar(conn, null, "SELECT 1 FROM Users WHERE Username = $u", ("$u", username));
            if (existing != null)
                return (false, $"'{username}' kullanıcı adı zaten kullanımda.");

            var (hash, salt) = PasswordHasher.Hash(password);

            try
            {
                Sql.Exec(conn, null,
                    "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName, Email) " +
                    "VALUES ($u, $h, $s, $f, $r, $c, $e)",
                    ("$u", username), ("$h", hash), ("$s", salt), ("$f", fullName),
                    ("$r", (int)role), ("$c", className), ("$e", email));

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

    /// <summary>
    /// Kullanıcı adına (veya öğrenci numarasına) göre şifreyi sıfırlar / yeni şifre belirler.
    /// </summary>
    public (bool Success, string Message) ResetPassword(string username, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(username))
            return (false, "Lütfen kullanıcı adınızı girin.");

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 3)
            return (false, "Yeni şifre en az 3 karakter olmalıdır.");

        username = username.Trim();

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();

            var existingId = Sql.Scalar(conn, null,
                "SELECT Id FROM Users WHERE Username = $u OR ClassName = $u LIMIT 1",
                ("$u", username));
            if (existingId == null)
                return (false, $"'{username}' kullanıcı adına ait bir kayıt bulunamadı.");

            var (hash, salt) = PasswordHasher.Hash(newPassword);

            Sql.Exec(conn, null,
                "UPDATE Users SET PasswordHash = $h, Salt = $s WHERE Id = $id",
                ("$h", hash), ("$s", salt), ("$id", existingId));

            return (true, "Yeni şifreniz başarıyla oluşturuldu. Giriş yapabilirsiniz.");
        }
    }
}
