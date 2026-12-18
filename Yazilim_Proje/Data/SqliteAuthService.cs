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
                "SELECT Id, Username, PasswordHash, Salt, FullName, Role, ClassName, Email, IsAdmin FROM Users WHERE Username = $u",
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
                Role = (UserRole)roleVal,
                IsAdmin = (UserRole)roleVal == UserRole.Instructor && reader.GetInt32(8) == 1
            };
        }
    }

    /// <summary>
    /// Yeni kullanıcı kaydı oluşturur. Kullanıcı adı benzersiz olmalıdır.
    /// </summary>
    public (bool Success, string Message) Register(string username, string password, string fullName, UserRole role = UserRole.Student, string? className = null, string? email = null, bool isAdmin = false)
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
                    "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName, Email, IsAdmin) " +
                    "VALUES ($u, $h, $s, $f, $r, $c, $e, $a)",
                    ("$u", username), ("$h", hash), ("$s", salt), ("$f", fullName),
                    ("$r", (int)role), ("$c", className), ("$e", email),
                    ("$a", isAdmin && role == UserRole.Instructor ? 1 : 0));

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
                "SELECT Id, Role, COALESCE(Email, ''), IsAdmin FROM Users WHERE Username = $u OR ClassName = $u LIMIT 1",
                ("$u", username));
            using var reader = cmd.ExecuteReader();

            if (!reader.Read())
                return (false, $"'{username}' kullanıcı adına ait bir kayıt bulunamadı.");

            int userId = reader.GetInt32(0);
            var role = (UserRole)reader.GetInt32(1);
            string storedEmail = reader.GetString(2).Trim();
            bool isAdmin = reader.GetInt32(3) == 1;
            reader.Close();

            if (role == UserRole.Instructor)
            {
                // Yönetici hesabı yalnızca yönetici koduyla sıfırlanır: eğitmen kodunu bilen biri yönetici olamaz
                string accessKey = isAdmin ? AppServices.AdminAccessKey : AppServices.InstructorAccessKey;
                bool matchesAccessKey = string.Equals(cleanVerify, accessKey, StringComparison.Ordinal);
                bool matchesEmail = !string.IsNullOrEmpty(storedEmail) &&
                                    string.Equals(cleanVerify, storedEmail, StringComparison.OrdinalIgnoreCase);

                if (!matchesAccessKey && !matchesEmail)
                    return (false, isAdmin
                        ? "Yönetici şifresini sıfırlamak için kayıtlı e-posta adresi veya Yönetici Kodu gereklidir."
                        : "Eğitmen şifresini sıfırlamak için kayıtlı e-posta adresi veya geçerli Eğitmen Yetki Kodu gereklidir.");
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

    private const string SyncColumns =
        "Id, Username, PasswordHash, Salt, FullName, Role, COALESCE(ClassName, ''), COALESCE(Email, '')";

    private static UserSyncDto ReadSyncDto(SqliteDataReader r) => new()
    {
        Id = r.GetInt32(0),
        Username = r.GetString(1),
        PasswordHash = r.GetString(2),
        PasswordSalt = r.GetString(3),
        FullName = r.GetString(4),
        Role = (UserRole)r.GetInt32(5),
        StudentNumber = r.GetString(6),
        Email = r.GetString(7)
    };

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
                $"SELECT {SyncColumns} FROM Users WHERE lower(Username) = lower($u) LIMIT 1", ("$u", username.Trim()));
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadSyncDto(r) : null;
        }
    }

    /// <summary>
    /// Yerel Users tablosundaki tüm öğrenci hesaplarını (Role = Student) ağ senkronizasyonu için döndürür.
    /// </summary>
    public static List<UserSyncDto> GetAllStudentSyncDtos()
    {
        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            var list = new List<UserSyncDto>();
            using var cmd = Sql.Cmd(conn, null,
                $"SELECT {SyncColumns} FROM Users WHERE Role = $r AND Username NOT LIKE 'ag_ogrenci_%' ORDER BY Id",
                ("$r", (int)UserRole.Student));
            using var r = cmd.ExecuteReader();
            while (r.Read())
                list.Add(ReadSyncDto(r));
            return list;
        }
    }

    /// <summary>
    /// Ağ üzerinden gelen öğrenci profilini yerel Users tablosuna ekler veya eksik bilgilerini tamamlar.
    /// Aynı kullanıcı adını farklı bilgisayarlarda farklı numarayla almış iki öğrenci ayrı kayıt olarak tutulur.
    /// Ağdan eğitmen hesabı oluşturulamaz; var olan bir şifre ağdan gelen bilgiyle değiştirilemez.
    /// </summary>
    /// <returns>Kayıt eklendiyse veya değiştiyse true; zaten günceldi ya da reddedildiyse false.</returns>
    public static bool UpsertSyncedUser(UserSyncDto dto)
    {
        string username = (dto?.Username ?? "").Trim();
        if (dto == null || username == "" || dto.Role != UserRole.Student)
            return false;

        string fullName = (dto.FullName ?? "").Trim();
        string number = (dto.StudentNumber ?? "").Trim();
        string email = (dto.Email ?? "").Trim();
        string hash = (dto.PasswordHash ?? "").Trim();
        string salt = (dto.PasswordSalt ?? "").Trim();
        if (hash == "" || salt == "") hash = salt = ""; // özet ve tuz yalnızca birlikte anlamlıdır

        lock (DbConnectionFactory.SyncRoot)
        {
            using var conn = DbConnectionFactory.Open();
            using var tx = conn.BeginTransaction();

            int changed;
            if (StudentDirectory.Find(conn, tx, username, number, fullName) is { } id)
            {
                changed = Sql.Exec(conn, tx,
                    "UPDATE Users SET " +
                    "ClassName = CASE WHEN COALESCE(ClassName, '') = '' AND $cn <> '' THEN $cn ELSE ClassName END, " +
                    "Email = CASE WHEN COALESCE(Email, '') = '' AND $em <> '' THEN $em ELSE Email END, " +
                    "PasswordHash = CASE WHEN Salt = '' AND $s <> '' THEN $h ELSE PasswordHash END, " +
                    "Salt = CASE WHEN Salt = '' AND $s <> '' THEN $s ELSE Salt END " +
                    "WHERE Id = $id AND ((COALESCE(ClassName, '') = '' AND $cn <> '') " +
                    "OR (COALESCE(Email, '') = '' AND $em <> '') OR (Salt = '' AND $s <> ''))",
                    ("$cn", number), ("$em", email), ("$h", hash), ("$s", salt), ("$id", id));

                // Eski sürümün açtığı geçici "ag_ogrenci_..." kaydı gerçek kullanıcı adını alır
                changed += Sql.Exec(conn, tx,
                    "UPDATE Users SET Username = $u WHERE Id = $id AND Username LIKE 'ag_ogrenci_%' " +
                    "AND NOT EXISTS (SELECT 1 FROM Users WHERE lower(Username) = lower($u))",
                    ("$u", username), ("$id", id));
            }
            else
            {
                changed = Sql.Exec(conn, tx,
                    "INSERT INTO Users (Username, PasswordHash, Salt, FullName, Role, ClassName, Email) " +
                    "VALUES ($u, $h, $s, $fn, $r, $cn, $em)",
                    ("$u", StudentDirectory.FreeUsername(conn, tx, username, number)),
                    ("$h", hash), ("$s", salt),
                    ("$fn", fullName != "" ? fullName : username),
                    ("$r", (int)UserRole.Student),
                    ("$cn", number == "" ? null : number),
                    ("$em", email == "" ? null : email));
            }

            tx.Commit();
            return changed > 0;
        }
    }
}
