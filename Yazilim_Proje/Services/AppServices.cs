using System.Net;
using System.Net.Sockets;
using ProgLab.Data;
using ProgLab.Evaluation;
using ProgLab.Models;
using ProgLab.Network;

namespace ProgLab.Services;

/// <summary>
/// Basit servis kaydı. Gerçek implementasyon:
///   Auth = new SqliteAuthService(...);   Server = new TcpNetworkServer(); Client = new TcpNetworkClient();
/// </summary>
public static class AppServices
{
    public const int DefaultPort = 5000;
    public static string ServerIp { get; set; } = "127.0.0.1";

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

    public static ICodeEvaluator Evaluator { get; } = new StubCodeEvaluator();
    public static IScoringService Scoring { get; } = new ScoringService();
    public static ScoreWeights Weights { get; } = new();

    static AppServices()
    {
        // TCP ağı üzerinden sunucuya gelen her öğrenci gönderimini kaydet
        _server.SubmissionReceived += s => Submissions.Add(s);
    }

    /// <summary>
    /// Eğitmenin yerel ağdaki (Wi-Fi / Ethernet) IP adresini döner.
    /// Öğrenciler aynı ağdan bağlanırken bu IP adresini kullanır.
    /// </summary>
    public static string GetLocalIpAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is IPEndPoint endPoint)
                return endPoint.Address.ToString();
        }
        catch { }

        try
        {
            var host = Dns.GetHostEntry(Dns.GetHostName());
            foreach (var ip in host.AddressList)
            {
                if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip))
                {
                    return ip.ToString();
                }
            }
        }
        catch { }

        return "127.0.0.1";
    }

    /// <summary>Giriş yapmış kullanıcı (oturum).</summary>
    public static User? CurrentUser { get; set; }
}
