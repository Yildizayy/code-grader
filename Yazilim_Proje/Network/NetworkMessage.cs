using System;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProgLab.Models;

namespace ProgLab.Network;

public enum NetworkMessageType
{
    SinavGonder,      // 0: Sunucu -> İstemci (Sınav dağıtımı)
    CevapGonder,      // 1: İstemci -> Sunucu (Öğrenci sınav teslimi)
    BaglantiKontrol,  // 2: Çift yönlü: Ping (istemci) / Pong (sunucu)

    // NOT: Yeni değerler sona eklendi; JSON'da enum sayı olarak gittiği için
    // mevcut değerlerin sırası değiştirilmemeli. İki taraf da aynı sürümü kullanmalı.
    CevapAlindi,      // 3: Sunucu -> İstemci (Cevap kabul edildi, Payload = SubmissionReceiptDto JSON)
    CevapReddedildi,  // 4: Sunucu -> İstemci (Cevap reddedildi, Payload = sebep)
    OgrenciTanit,     // 5: İstemci -> Sunucu (Bağlanan öğrencinin Ad Soyad ve Öğrenci No bilgisi)
    SureSenkronize,   // 6: Sunucu -> İstemci (Sunucu tarafı kesin kalan süre senkronizasyonu)
    SinavBitir,          // 7: Sunucu -> İstemci (Süre doldu veya eğitmen sınavı sonlandırdı -> otomatik teslim)
    KodSonucuGonder,     // 8: İstemci -> Sunucu (C kodu derleme/test ve karmaşıklık ara/sonuç bildirimi)
    KullaniciSenkronize, // 9: İstemci -> Sunucu (Yeni kayıt olan / giriş yapan kullanıcı profilini sunucu Users tablosuna aktarır)
    GirisIstegi,         // 10: İstemci -> Sunucu (Bu bilgisayarda hesabı olmayan öğrencinin girişi, Payload = LoginRequestDto JSON)
    GirisYaniti,         // 11: Sunucu -> İstemci (Payload = LoginResponseDto JSON)
    EkSureEklendi        // 12: Sunucu -> İstemci (Eğitmen aktif sınava ek süre verdi, Payload = ExtraTimeDto JSON)
}

public enum ClientConnectionState
{
    Disconnected,
    Searching,
    Connecting,
    Connected,
    Reconnecting
}

public class NetworkMessage
{
    public NetworkMessageType Type { get; set; }
    public string Payload { get; set; } = ""; // JSON formatına çevrilmiş nesne (veya düz metin)

    /// <summary>
    /// <c>"{Type}|{TimestampUtcMs}|{SequenceNumber}|{Payload}"</c> metninin zorunlu bütünlük özeti
    /// (oturum öncesi SHA-256, oturum doğrulandıktan sonra sunucu oturum anahtarı ile HMAC-SHA256).
    /// Boş veya geçersiz özetli mesajlar reddedilir.
    /// </summary>
    public string Checksum { get; set; } = "";

    /// <summary>Sunucu tarafından kimlik doğrulaması sonrası verilen tekil oturum anahtarı.</summary>
    public string? SessionToken { get; set; }

    /// <summary>Mesajın oluşturulduğu UTC zaman damgası (Unix ms).</summary>
    public long TimestampUtcMs { get; set; }

    /// <summary>Tekrar oynatma (Replay) saldırılarını önlemek için bağlantı boyunca monoton artan mesaj sıra numarası.</summary>
    public long SequenceNumber { get; set; }
}

/// <summary>
/// JSON tabanlı ağ protokolü yardımcıları: serileştirme, zorunlu SHA-256/HMAC-SHA256,
/// zaman penceresi (±5 dk) ve monoton sıra numarası (Replay/Type-Confusion) doğrulaması.
/// </summary>
public static class NetworkProtocol
{
    /// <summary>Tek bir JSON mesaj satırı için izin verilen azami karakter sayısı (büyük C kodları dahil ~10 MB).</summary>
    public const int MaxMessageLength = 10 * 1024 * 1024;

    /// <summary>Replay koruması için kabul edilen azami saat farkı / mesaj geçerlilik penceresi (±5 dakika).</summary>
    public const long MaxTimestampDriftMs = 5 * 60 * 1000;

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        MaxDepth = 64
    };

    /// <summary>Type-Confusion ve Replay saldırılarını önlemek için tüm kritik zarf alanlarını tek kanonik metinde birleştirir.</summary>
    public static string BuildSignedContent(NetworkMessageType type, long timestampUtcMs, long sequenceNumber, string? payload)
        => $"{(int)type}|{timestampUtcMs}|{sequenceNumber}|{payload ?? ""}";

    public static NetworkMessage CreateMessage(
        NetworkMessageType type,
        string payload,
        string? hmacKey = null,
        string? sessionToken = null,
        long sequenceNumber = 1)
    {
        string safePayload = payload ?? "";
        long timestampUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string? effectiveHmacKey = !string.IsNullOrWhiteSpace(hmacKey) ? hmacKey : sessionToken;
        return new NetworkMessage
        {
            Type = type,
            Payload = safePayload,
            TimestampUtcMs = timestampUtcMs,
            SequenceNumber = sequenceNumber,
            SessionToken = string.IsNullOrWhiteSpace(sessionToken) ? null : sessionToken,
            Checksum = ComputeChecksumHex(BuildSignedContent(type, timestampUtcMs, sequenceNumber, safePayload), effectiveHmacKey)
        };
    }

    public static NetworkMessage CreateMessage<T>(
        NetworkMessageType type,
        T data,
        string? hmacKey = null,
        string? sessionToken = null,
        long sequenceNumber = 1)
    {
        string payload = JsonSerializer.Serialize(data, JsonOptions);
        return CreateMessage(type, payload, hmacKey, sessionToken, sequenceNumber);
    }

    public static string SerializeLine(NetworkMessage message, string? hmacKey = null)
    {
        if (message.TimestampUtcMs <= 0)
            message.TimestampUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        if (message.SequenceNumber <= 0)
            message.SequenceNumber = 1;

        string? effectiveHmacKey = !string.IsNullOrWhiteSpace(hmacKey) ? hmacKey : message.SessionToken;
        if (string.IsNullOrWhiteSpace(message.Checksum))
        {
            string signedContent = BuildSignedContent(message.Type, message.TimestampUtcMs, message.SequenceNumber, message.Payload);
            message.Checksum = ComputeChecksumHex(signedContent, effectiveHmacKey);
        }

        return JsonSerializer.Serialize(message, JsonOptions);
    }

    public static string SerializeLine<T>(
        NetworkMessageType type,
        T data,
        string? hmacKey = null,
        string? sessionToken = null,
        long sequenceNumber = 1)
        => SerializeLine(CreateMessage(type, data, hmacKey, sessionToken, sequenceNumber), hmacKey);

    public static string SerializeLine(
        NetworkMessageType type,
        string payload,
        string? hmacKey = null,
        string? sessionToken = null,
        long sequenceNumber = 1)
        => SerializeLine(CreateMessage(type, payload, hmacKey, sessionToken, sequenceNumber), hmacKey);

    public static bool TryDeserializeAndVerify(
        string line,
        out NetworkMessage? message,
        out string error,
        string? hmacKey = null,
        long minExpectedSequenceNumber = 1)
    {
        message = null;
        error = "";

        if (string.IsNullOrWhiteSpace(line))
        {
            error = "Boş mesaj alındı.";
            return false;
        }

        if (line.Length > MaxMessageLength)
        {
            error = "Mesaj boyutu izin verilen sınırı aşıyor.";
            return false;
        }

        try
        {
            message = JsonSerializer.Deserialize<NetworkMessage>(line, JsonOptions);
        }
        catch (JsonException ex)
        {
            error = $"JSON ayrıştırma hatası: {ex.Message}";
            return false;
        }

        if (message == null)
        {
            error = "Mesaj nesnesi oluşturulamadı.";
            return false;
        }

        message.Payload ??= "";

        // Checksum zorunludur: boş/null özet taşıyan mesajlar kesinlikle reddedilir.
        if (string.IsNullOrWhiteSpace(message.Checksum))
        {
            message = null;
            error = "Mesaj bütünlük özeti (Checksum) eksik.";
            return false;
        }

        // Zaman penceresi doğrulaması (±5 dk) — eski yakalanmış paketlerin tekrar oynatılmasını engeller
        long nowUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (message.TimestampUtcMs <= 0 || Math.Abs(nowUtcMs - message.TimestampUtcMs) > MaxTimestampDriftMs)
        {
            message = null;
            error = "Mesaj zaman damgası geçersiz veya izin verilen pencere (±5 dk) dışında.";
            return false;
        }

        // Monoton sıra numarası doğrulaması — aynı oturumda paket tekrarı (Replay) engellenir
        long requiredSeq = minExpectedSequenceNumber > 0 ? minExpectedSequenceNumber : 1;
        if (message.SequenceNumber < requiredSeq)
        {
            long receivedSeq = message.SequenceNumber;
            message = null;
            error = $"Mesaj sıra numarası geçersiz veya tekrarlanmış (Beklenen >= {requiredSeq}, Gelen: {receivedSeq}).";
            return false;
        }

        string signedContent = BuildSignedContent(message.Type, message.TimestampUtcMs, message.SequenceNumber, message.Payload);
        string expected = ComputeChecksumHex(signedContent, hmacKey);
        if (!FixedTimeEqualsIgnoreCase(expected, message.Checksum.Trim()))
        {
            message = null;
            error = !string.IsNullOrWhiteSpace(hmacKey)
                ? "Mesaj veri bütünlüğü (HMAC-SHA256) doğrulaması başarısız oldu."
                : "Mesaj veri bütünlüğü (SHA-256) doğrulaması başarısız oldu.";
            return false;
        }

        return true;
    }

    public static T? DeserializePayload<T>(string payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
            return default;

        return JsonSerializer.Deserialize<T>(payload, JsonOptions);
    }

    public static string ComputeChecksumHex(string content, string? hmacKey = null)
        => !string.IsNullOrWhiteSpace(hmacKey)
            ? ComputeHmacSha256Hex(content, hmacKey)
            : ComputeSha256Hex(content);

    public static string ComputeSha256Hex(string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content ?? "");
        byte[] hash = SHA256.HashData(bytes);
        return Convert.ToHexString(hash);
    }

    public static string ComputeHmacSha256Hex(string content, string key)
    {
        byte[] keyBytes = Encoding.UTF8.GetBytes(key ?? "");
        byte[] contentBytes = Encoding.UTF8.GetBytes(content ?? "");
        byte[] hash = HMACSHA256.HashData(keyBytes, contentBytes);
        return Convert.ToHexString(hash);
    }

    public static bool FixedTimeEqualsIgnoreCase(string? a, string? b)
    {
        if (a == null || b == null)
            return false;

        byte[] bytesA = Encoding.UTF8.GetBytes(a.ToUpperInvariant());
        byte[] bytesB = Encoding.UTF8.GetBytes(b.ToUpperInvariant());
        return bytesA.Length == bytesB.Length && CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }
}

public class StudentIdentityDto
{
    public int StudentId { get; set; }
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public string Username { get; set; } = "";

    /// <summary>Çalışan uygulamanın kimliği: aynı uygulamanın yeniden bağlandığını anlamak için.</summary>
    public string ClientId { get; set; } = "";
}

/// <summary>
/// İki adımlı giriş: önce yalnızca kullanıcı adı gönderilir ve tuz alınır, sonra o tuzla üretilen özet
/// gönderilir. Şifrenin kendisi ağa hiç çıkmaz.
/// </summary>
public class LoginRequestDto
{
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
}

public class LoginResponseDto
{
    public string Salt { get; set; } = "";
    public bool Success { get; set; }
    public UserSyncDto? User { get; set; }

    /// <summary>Başarılı girişte sunucunun bu TCP bağlantısı için ürettiği tekil oturum ve HMAC anahtarı.</summary>
    public string SessionToken { get; set; } = "";

    public string Error { get; set; } = "";
}

public enum SubmissionAckStatus
{
    Accepted,
    Rejected,
    QueuedOffline
}

public class UserSyncDto
{
    public int Id { get; set; }
    public string FullName { get; set; } = "";
    public string Username { get; set; } = "";
    public string Email { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public UserRole Role { get; set; } = UserRole.Student;
    public string PasswordHash { get; set; } = "";
    public string PasswordSalt { get; set; } = "";
}

public class TimeSyncDto
{
    public int ExamId { get; set; }
    public long ServerUtcMs { get; set; }
    public long ExamEndUtcMs { get; set; }
    public int RemainingSeconds { get; set; }
    public bool IsEnded { get; set; }
    public string? Reason { get; set; }
}

public class ExamEndDto
{
    public int ExamId { get; set; }
    public string Reason { get; set; } = "";
    public long ServerUtcMs { get; set; }
    public bool EndedByInstructor { get; set; }
}

public class ExtraTimeDto
{
    public int ExamId { get; set; }
    public int AddedMinutes { get; set; }
    public int NewRemainingSeconds { get; set; }
    public long ServerUtcMs { get; set; }
    public long NewExamEndUtcMs { get; set; }
    public string NewExamDate { get; set; } = "";
    public string NewEndTime { get; set; } = "";
    public int NewDurationMinutes { get; set; }
    public string Message { get; set; } = "";
}

public class SubmissionReceiptDto
{
    public int ExamId { get; set; }
    public long AcceptedAtUtcMs { get; set; }
    public string VerifiedChecksum { get; set; } = "";
    public int TotalAnswerCount { get; set; }
    public int CodingAnswerCount { get; set; }
}

public class CodeEvaluationTransferDto
{
    public int ExamId { get; set; }
    public int StudentId { get; set; }
    public string StudentName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public int QuestionId { get; set; }
    public string Code { get; set; } = "";
    public EvaluationResult? Evaluation { get; set; }
    public long EvaluatedAtUtcMs { get; set; }
}

public class ConnectedStudentInfo
{
    public string Endpoint { get; set; } = "";
    public string IpOnly => Endpoint.Contains(':') ? Endpoint.Split(':')[0] : Endpoint;
    public int StudentId { get; set; }
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public DateTime ConnectedAt { get; set; } = DateTime.Now;
    public bool HasSubmitted { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(FullName) ? "Bağlanan Öğrenci" : FullName;
    public string DisplayNumber => string.IsNullOrWhiteSpace(StudentNumber) ? "Belirtilmedi" : StudentNumber;
    public string ConnectedTimeText => $"{ConnectedAt:HH:mm:ss}";
    public string StatusText => HasSubmitted ? "Teslim Etti ✅" : "Aktif / Bekliyor";
    public string StatusBackground => HasSubmitted ? "#DCFCE7" : "#EFF6FF";
    public string StatusForeground => HasSubmitted ? "#15803D" : "#1D4ED8";
}
