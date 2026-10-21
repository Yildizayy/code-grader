using ProgLab.Data;
using ProgLab.Evaluation;
using ProgLab.Models;
using ProgLab.Network;

namespace ProgLab.Services;

/// <summary>
/// Basit servis kaydı. Gerçek implementasyon hazır olunca YALNIZCA burada değiştirilir:
///   Auth = new SqliteAuthService(...);   Server = new TcpNetworkServer(); ...
/// </summary>
public static class AppServices
{
    public static IAuthService Auth { get; } = new InMemoryAuthService();
    public static IQuestionRepository Questions { get; } = new InMemoryQuestionRepository();
    public static IExamRepository Exams { get; } = new InMemoryExamRepository();
    public static ISubmissionRepository Submissions { get; } = new InMemorySubmissionRepository();
    public static ILogService Logs { get; } = new InMemoryLogService();

    private static readonly StubNetworkServer _server = new();
    public static INetworkServer Server => _server;
    public static INetworkClient Client { get; } = new StubNetworkClient(_server);

    public static ICodeEvaluator Evaluator { get; } = new StubCodeEvaluator();
    public static IScoringService Scoring { get; } = new ScoringService();
    public static ScoreWeights Weights { get; } = new();

    static AppServices()
    {
        // Sunucuya gelen her gönderimi kaydet (Kişi 2 gerçek ağ katmanını yazınca da çalışır).
        _server.SubmissionReceived += s => Submissions.Add(s);
    }

    /// <summary>Giriş yapmış kullanıcı (oturum).</summary>
    public static User? CurrentUser { get; set; }
}
