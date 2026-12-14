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

    public static IAuthService Auth { get; } = new SqliteAuthService();
    public static IQuestionRepository Questions { get; } = new SqliteQuestionRepository();
    public static IExamRepository Exams { get; } = new SqliteExamRepository();
    public static ISubmissionRepository Submissions { get; } = new SqliteSubmissionRepository();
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

    static AppServices()
    {
        // Ağdan gelen her sınav gönderimi doğrudan veritabanına işlenir
        _server.SubmissionReceived += s => Submissions.Add(s);
    }

    /// <summary>Aktif oturumdaki kullanıcı; giriş yapılmamışsa null olur.</summary>
    public static User? CurrentUser { get; set; }
}
