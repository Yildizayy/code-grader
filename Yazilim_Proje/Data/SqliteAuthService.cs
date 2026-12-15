using Microsoft.Data.Sqlite;
using ProgLab.Models;
using ProgLab.Network;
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
    /// Kullanıcı adına (veya öğrenci numarasına) göre kayıtlı e-posta (veya eğitmen yetki kodu) doğrulamasıyla
    /// şifreyi sıfırlar / yeni şifre belirler.
    /// </summary>
    public (bool Success, string Message) ResetPassword(string username, string verificationValue, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(username))
            return (false, "Lütfen kullanıcı adınızı girin.");

        if (string.IsNullOrWhiteSpace(verificationValue))
            return (false, "Lütfen doğrulama için kayıtlı e-posta adresinizi (eğitmenler için yetki kodunu) girin.");

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 3)
            return (false, "Yeni şifre en az 3 karakter olmalıdır.");

        username = username.Trim();
        string cleanVerify = verificationValue.Trim();

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();

            using var cmd = Sql.Cmd(conn, null,
                "SELECT Id, Role, COALESCE(Email, '') FROM Users WHERE Username = $u OR ClassName = $u LIMIT 1",
                ("$u", username));
            using var reader = cmd.ExecuteReader();

            if (!reader.Read())
                return (false, $"'{username}' kullanıcı adına ait bir kayıt bulunamadı.");

            int userId = reader.GetInt32(0);
            var role = (UserRole)reader.GetInt32(1);
            string storedEmail = reader.GetString(2).Trim();
            reader.Close();

            if (role == UserRole.Instructor)
            {
                bool matchesAccessKey = string.Equals(cleanVerify, AppServices.InstructorAccessKey, StringComparison.Ordinal);
                bool matchesEmail = !string.IsNullOrEmpty(storedEmail) &&
                                    string.Equals(cleanVerify, storedEmail, StringComparison.OrdinalIgnoreCase);

                if (!matchesAccessKey && !matchesEmail)
                    return (false, "Eğitmen şifresini sıfırlamak için kayıtlı e-posta adresi veya geçerli Eğitmen Yetki Kodu gereklidir.");
            }
            else
            {
                if (string.IsNullOrEmpty(storedEmail))
                    return (false, "Bu hesapta kayıtlı e-posta adresi bulunmuyor. Şifre sıfırlama için eğitmeninize başvurun.");

                if (!string.Equals(cleanVerify, storedEmail, StringComparison.OrdinalIgnoreCase))
                    return (false, "Girilen e-posta adresi bu hesapla eşleşmiyor.");
            }

            var (hash, salt) = PasswordHasher.Hash(newPassword);

            Sql.Exec(conn, null,
                "UPDATE Users SET PasswordHash = $h, Salt = $s WHERE Id = $id",
                ("$h", hash), ("$s", salt), ("$id", userId));

            return (true, "Yeni şifreniz başarıyla oluşturuldu. Giriş yapabilirsiniz.");
        }
    }

    /// <summary>
    /// Kullanıcı adına göre yerel Users kaydından ağ senkronizasyonu için <see cref="UserSyncDto"/> üretir.
    /// </summary>
    public static UserSyncDto? GetUserSyncDtoByUsername(string username)
    {
        if (string.IsNullOrWhiteSpace(username))
            return null;

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var cmd = Sql.Cmd(conn, null,
                "SELECT Id, Username, PasswordHash, FullName, Role, COALESCE(ClassName, ''), COALESCE(Email, '') FROM Users WHERE lower(Username) = lower($u) LIMIT 1",
                ("$u", username.Trim()));
            using var r = cmd.ExecuteReader();
            if (!r.Read())
                return null;

            return new UserSyncDto
            {
                Id = r.GetInt32(0),
                Username = r.GetString(1),
                PasswordHash = r.GetString(2),
                FullName = r.GetString(3),
                Role = (UserRole)r.GetInt32(4),
                StudentNumber = r.GetString(5),
                Email = r.GetString(6)
            };
        }
    }

    /// <summary>
    /// Ağ üzerinden gelen kullanıcı profilini sunucudaki yerel Users tablosuna Username veya
    /// StudentNumber (ClassName) üzerinden UPSERT (INSERT / UPDATE) eder.
    /// Geçici 'ag_ogrenci_...' kaydı varsa gerçek kullanıcı bilgileriyle günceller.
    /// </summary>
    public static bool UpsertSyncedUser(UserSyncDto dto)
    {
        if (dto == null)
            return false;

        string username = (dto.Username ?? "").Trim();
        string fullName = (dto.FullName ?? "").Trim();
        string studentNumber = (dto.StudentNumber ?? "").Trim();
        string email = (dto.Email ?? "").Trim();
        string passwordHash = (dto.PasswordHash ?? "").Trim();

        if (string.IsNullOrEmpty(username) && string.IsNullOrEmpty(fullName))
            return false;

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            int? existingId = null;
            string existingUsername = "";
            string existingPasswordHash = "";

            // 1. Önce doğrudan Username ile eşleşen kayıt ara
            if (!string.IsNullOrEmpty(username))
            {
                using var cmd = Sql.Cmd(conn, tx,
                    "SELECT Id, Username, COALESCE(PasswordHash, '') FROM Users WHERE lower(Username) = lower($u) LIMIT 1",
                    ("$u", username));
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    existingId = r.GetInt32(0);
                    existingUsername = r.GetString(1);
                    existingPasswordHash = r.GetString(2);
                }
            }

            // 2. Username ile bulunamadıysa Öğrenci No (ClassName) üzerinden eşleştir
            if (!existingId.HasValue && !string.IsNullOrEmpty(studentNumber) && dto.Role == UserRole.Student)
            {
                using var cmd = Sql.Cmd(conn, tx,
                    "SELECT Id, Username, COALESCE(PasswordHash, '') FROM Users WHERE lower(ClassName) = lower($cn) AND Role = $r ORDER BY Id LIMIT 1",
                    ("$cn", studentNumber), ("$r", (int)UserRole.Student));
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    existingId = r.GetInt32(0);
                    existingUsername = r.GetString(1);
                    existingPasswordHash = r.GetString(2);
                }
            }

            // 3. Hâlâ bulunamadıysa daha önce sınav tesliminden oluşmuş geçici 'ag_ogrenci_...' kaydını isimle bul
            if (!existingId.HasValue && !string.IsNullOrEmpty(fullName) && dto.Role == UserRole.Student)
            {
                using var cmd = Sql.Cmd(conn, tx,
                    "SELECT Id, Username, COALESCE(PasswordHash, '') FROM Users WHERE Username LIKE 'ag_ogrenci_%' AND lower(FullName) = lower($fn) ORDER BY Id LIMIT 1",
                    ("$fn", fullName));
                using var r = cmd.ExecuteReader();
                if (r.Read())
                {
                    existingId = r.GetInt32(0);
                    existingUsername = r.GetString(1);
                    existingPasswordHash = r.GetString(2);
                }
            }

            if (existingId.HasValue)
            {
                string finalUsername = existingUsername;
                if (existingUsername.StartsWith("ag_ogrenci_", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrEmpty(username))
                {
                    var conflict = Sql.Scalar(conn, tx,
                        "SELECT Id FROM Users WHERE lower(Username) = lower($u) AND Id <> $id",
                        ("$u", username), ("$id", existingId.Value));
                    if (conflict == null)
                        finalUsername = username;
                }

                string finalHash = string.IsNullOrWhiteSpace(existingPasswordHash) ? passwordHash : existingPasswordHash;

                Sql.Exec(conn, tx,
                    "UPDATE Users SET " +
                    "Username = $u, " +
                    "FullName = CASE WHEN trim($fn) <> '' THEN $fn ELSE FullName END, " +
                    "ClassName = CASE WHEN trim($cn) <> '' THEN $cn ELSE ClassName END, " +
                    "Email = CASE WHEN trim($em) <> '' THEN $em ELSE Email END, " +
                    "PasswordHash = $h " +
                    "WHERE Id = $id",
                    ("$u", finalUsername),
                    ("$fn", fullName),
                    ("$cn", studentNumber),
                    ("$em", email),
                    ("$h", finalHash),
                    ("$id", existingId.Value));
            }
            else
            {
                string finalUsername = !string.IsNullOrEmpty(username)
                    ? username
                    : $"ag_ogrenci_{Guid.NewGuid():N}"[..20];
                string finalFullName = !string.IsNullOrEmpty(fullName) ? fullName : finalUsername;

                Sql.Exec(conn, tx,
                    "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName, Email) " +
                    "VALUES ($u, $h, '', $fn, $r, $cn, $em)",
                    ("$u", finalUsername),
                    ("$h", passwordHash),
                    ("$fn", finalFullName),
                    ("$r", (int)dto.Role),
                    ("$cn", string.IsNullOrEmpty(studentNumber) ? null : studentNumber),
                    ("$em", string.IsNullOrEmpty(email) ? null : email));
            }

            tx.Commit();
            return true;
        }
    }
}
