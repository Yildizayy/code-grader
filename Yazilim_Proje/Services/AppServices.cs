using ProgLab.Data;
using ProgLab.Evaluation;
using ProgLab.Models;
using ProgLab.Network;

namespace ProgLab.Services;

/// <summary>
/// Uygulama genelindeki servis örneklerini ve aktif oturum bilgisini tutan merkezi erişim noktası.
/// </summary>
public static class AppServices
{
    public const int DefaultPort = 5000;
    public const int DiscoveryPort = LanServerDiscovery.DefaultDiscoveryPort;
    public const string InstructorAccessKey = "PROGLAB2026";
    /// <summary>Bu kodla kayıt olan eğitmen yönetici olur (Veritabanı ekranı ve tüm loglar).</summary>
    public const string AdminAccessKey = "ADMIN2026";

    /// <summary>Oturumdaki kullanıcı yönetici mi?</summary>
    public static bool IsAdmin => CurrentUser is { Role: UserRole.Instructor, IsAdmin: true };

    public static IAuthService Auth { get; } = new SqliteAuthService();
    public static IQuestionRepository Questions { get; } = new SqliteQuestionRepository();
    public static IExamRepository Exams { get; } = new SqliteExamRepository();
    private static readonly SqliteSubmissionRepository _submissions = new();
    public static ISubmissionRepository Submissions => _submissions;
    public static ILogService Logs { get; } = new SqliteLogService();

    private static readonly TcpNetworkServer _server = new();
    public static INetworkServer Server => _server;
    public static TcpNetworkServer TcpServer => _server;

    private static readonly TcpNetworkClient _client = new();
    public static INetworkClient Client => _client;
    public static TcpNetworkClient TcpClient => _client;

    public static ICodeEvaluator Evaluator { get; } = new GccCodeEvaluator();
    public static IScoringService Scoring { get; } = new ScoringService();
    public static ScoreWeights Weights { get; } = new();

    /// <summary>Gelen kodları eğitmen bilgisayarında yeniden test eder.</summary>
    public static SubmissionVerifier Verifier { get; }

    /// <summary>Yeni gönderim kaydedildiğinde veya kod doğrulaması puanı güncellediğinde tetiklenir (arka plan thread'i).</summary>
    public static event Action<Submission>? SubmissionsChanged;

    static AppServices()
    {
        Verifier = new SubmissionVerifier(_submissions, s => SubmissionsChanged?.Invoke(s));

        // Ağdan gelen her sınav gönderimi doğrudan veritabanına işlenir
        _server.SubmissionReceived += s =>
        {
            Submissions.Add(s);
            Verifier.Enqueue(s);
            SubmissionsChanged?.Invoke(s);
        };
    }

    /// <summary>Aktif oturumdaki kullanıcı; giriş yapılmamışsa null olur.</summary>
    public static User? CurrentUser { get; set; }
}
