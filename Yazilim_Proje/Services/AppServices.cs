using System.Net;
using System.Net.Sockets;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Network;

namespace ProgLab.Services;

/// <summary>
/// Uygulama genelindeki servis örneklerini ve aktif oturum bilgisini tutan merkezi erişim noktası.
/// </summary>
public static class AppServices
{
    public const int DefaultPort = 5000;
    public const string InstructorAccessKey = "PROGLAB2026";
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

    public static IScoringService Scoring { get; } = new ScoringService();
    public static ScoreWeights Weights { get; } = new();

    static AppServices()
    {
        // Ağdan gelen her sınav gönderimi doğrudan veritabanına işlenir
        _server.SubmissionReceived += s => Submissions.Add(s);
    }

    /// <summary>
    /// Makinenin yerel ağdaki (Wi-Fi / Ethernet) IPv4 adresini bulmaya çalışır.
    /// Öğrenci istemcileri eğitmen bilgisayarına bağlanırken bu adresi kullanır.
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

    /// <summary>Aktif oturumdaki kullanıcı; giriş yapılmamışsa null olur.</summary>
    public static User? CurrentUser { get; set; }
}
