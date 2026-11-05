using System.Diagnostics;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Network;

// KİŞİ 2: PROTOTİP için sahte (stub) ağ katmanı.
// Aynı süreç içinde sınav yayınlandığında ve başlatıldığında istemciyi bilgilendirir.

public class StubNetworkServer : INetworkServer
{
    public event Action<Submission>? SubmissionReceived;
    public event Action<Exam>? ExamBroadcasted;

    public Task StartAsync(int port)
    {
        Debug.WriteLine($"[STUB] Sunucu {port} portunda başlatıldı (gerçek değil).");
        return Task.CompletedTask;
    }

    public Task BroadcastExamAsync(Exam exam)
    {
        Debug.WriteLine($"[STUB] '{exam.Title}' sınavı öğrencilere gönderildi.");
        ExamBroadcasted?.Invoke(exam);
        return Task.CompletedTask;
    }

    // Stub'da aynı süreçte çalıştığı için istemci bunu doğrudan çağırabilir.
    public void RaiseSubmission(Submission s) => SubmissionReceived?.Invoke(s);
}

public class StubNetworkClient : INetworkClient
{
    private readonly StubNetworkServer _server;

    public StubNetworkClient(StubNetworkServer server)
    {
        _server = server;
        _server.ExamBroadcasted += exam => ExamReceived?.Invoke(exam);
    }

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
