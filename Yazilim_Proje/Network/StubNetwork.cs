using System.Diagnostics;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Network;

// KİŞİ 2: PROTOTİP için sahte (stub) ağ katmanı. Hiçbir şey ağa gitmez.
// TODO(Kişi 2): TcpListener tabanlı gerçek sunucu + TcpClient tabanlı istemci yaz.
//   - JSON mesaj protokolü: SINAV_GONDER, CEVAP_GONDER, BAGLANTI_KONTROL ...
//   - Süre bitince gönderimi sunucu tarafında reddet.

public class StubNetworkServer : INetworkServer
{
    public event Action<Submission>? SubmissionReceived;

    public Task StartAsync(int port)
    {
        Debug.WriteLine($"[STUB] Sunucu {port} portunda başlatıldı (gerçek değil).");
        return Task.CompletedTask;
    }

    public Task BroadcastExamAsync(Exam exam)
    {
        Debug.WriteLine($"[STUB] '{exam.Title}' sınavı öğrencilere gönderildi (gerçek değil).");
        return Task.CompletedTask;
    }

    // Stub'da aynı süreçte çalıştığı için istemci bunu doğrudan çağırabilir.
    public void RaiseSubmission(Submission s) => SubmissionReceived?.Invoke(s);
}

public class StubNetworkClient : INetworkClient
{
    private readonly StubNetworkServer _server;
    public StubNetworkClient(StubNetworkServer server) => _server = server;

    public event Action<Exam>? ExamReceived;

    public Task ConnectAsync(string ip, int port)
    {
        Debug.WriteLine($"[STUB] {ip}:{port} adresine bağlanıldı (gerçek değil).");
        return Task.CompletedTask;
    }

    public Task SubmitAsync(Submission submission)
    {
        _server.RaiseSubmission(submission);
        return Task.CompletedTask;
    }
}
