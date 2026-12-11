using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Network;

/// <summary>
/// Bağlı bir öğrenciyi temsil eder. Her istemci için tek bir writer tutulur
/// ve yazma işlemleri kilitle korunur (aynı anda iki mesaj iç içe girmesin).
/// </summary>
internal sealed class ClientConnection
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private long _lastSeenTick = Environment.TickCount64;

    public TcpClient Client { get; }
    public StreamWriter Writer { get; }
    public string Endpoint { get; }

    public int StudentId { get; set; }
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public string Username { get; set; } = "";
    public DateTime ConnectedAt { get; } = DateTime.Now;
    public bool HasSubmitted { get; set; }

    public ClientConnection(TcpClient client)
    {
        Client = client;
        Writer = new StreamWriter(client.GetStream()) { AutoFlush = true };

        try { Endpoint = client.Client.RemoteEndPoint?.ToString() ?? "?"; }
        catch { Endpoint = "?"; }
    }

    public long LastSeenTick => Volatile.Read(ref _lastSeenTick);

    public void Touch() => Volatile.Write(ref _lastSeenTick, Environment.TickCount64);

    public async Task SendAsync(string jsonLine)
    {
        await _writeLock.WaitAsync();
        try
        {
            await Writer.WriteLineAsync(jsonLine);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Close()
    {
        try { Client.Close(); } catch { /* zaten kapalı */ }
    }
}

public class TcpNetworkServer : INetworkServer, IDisposable
{
    private const int ToleranceMinutes = 1;      // Ağ gecikmesi toleransı
    private const int ClientTimeoutMs = 20000;   // Bu süre sessiz kalan istemci kopmuş sayılır
    private const int MonitorIntervalMs = 5000;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly List<ClientConnection> _clients = new();
    private readonly object _lock = new();
    private volatile bool _isRunning;

    // Sunucu tarafı süre kontrolü (UTC ticks, 0 = aktif sınav yok)
    private long _examEndTicks;

    // Sınavdan sonra bağlanan / yeniden bağlanan öğrencilere göndermek için
    private string? _currentExamLine;

    public event Action<Submission>? SubmissionReceived;
    public event Action<int>? ClientCountChanged;
    public event Action? ConnectedStudentsChanged;

    public int ClientCount
    {
        get { lock (_lock) { return _clients.Count; } }
    }

    public IReadOnlyList<ConnectedStudentInfo> GetConnectedStudents()
    {
        lock (_lock)
        {
            return _clients
                .Select(c => new ConnectedStudentInfo
                {
                    Endpoint = c.Endpoint,
                    StudentId = c.StudentId,
                    FullName = c.FullName,
                    StudentNumber = c.StudentNumber,
                    ConnectedAt = c.ConnectedAt,
                    HasSubmitted = c.HasSubmitted
                })
                .ToList();
        }
    }

    // ------------------------------------------------------------------
    // Başlatma / Durdurma
    // ------------------------------------------------------------------

    public Task StartAsync(int port)
    {
        if (_isRunning) return Task.CompletedTask;

        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _isRunning = true;

        _ = AcceptClientsAsync(_cts.Token);
        _ = MonitorClientsAsync(_cts.Token);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;

        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }

        List<ClientConnection> snapshot;
        lock (_lock)
        {
            snapshot = _clients.ToList();
            _clients.Clear();
        }

        foreach (var c in snapshot) c.Close();
        ClientCountChanged?.Invoke(0);
        ConnectedStudentsChanged?.Invoke();
    }

    public void Dispose() => Stop();

    // ------------------------------------------------------------------
    // Bağlantı kabul
    // ------------------------------------------------------------------

    private async Task AcceptClientsAsync(CancellationToken ct)
    {
        while (_isRunning && !ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var tcp = await _listener.AcceptTcpClientAsync();
                tcp.NoDelay = true;

                var conn = new ClientConnection(tcp);
                int count;
                lock (_lock)
                {
                    _clients.Add(conn);
                    count = _clients.Count;
                }

                AppServices.Logs.Log($"Öğrenci bağlandı: {conn.Endpoint}");
                ClientCountChanged?.Invoke(count);
                ConnectedStudentsChanged?.Invoke();

                // Her öğrenci için ayrı dinleme görevi (çoklu istemci)
                _ = HandleClientAsync(conn);
            }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (!_isRunning) { break; }
            catch (Exception ex)
            {
                if (!_isRunning) break;
                AppServices.Logs.Log($"Bağlantı kabul hatası: {ex.Message}");
                await Task.Delay(500);
            }
        }
    }

    // ------------------------------------------------------------------
    // İstemci dinleme
    // ------------------------------------------------------------------

    private async Task HandleClientAsync(ClientConnection conn)
    {
        try
        {
            using var reader = new StreamReader(conn.Client.GetStream());

            // Sınav zaten başladıysa geç bağlanan / yeniden bağlanan öğrenciye hemen gönder
            await SendCurrentExamIfActiveAsync(conn);

            while (_isRunning && conn.Client.Connected)
            {
                string? line = await reader.ReadLineAsync();
                if (line == null) break;       // Karşı taraf bağlantıyı kapattı
                conn.Touch();
                if (line.Length == 0) continue; // Boş satır bağlantıyı kapatmasın

                try
                {
                    await ProcessMessageAsync(conn, line);
                }
                catch (JsonException)
                {
                    AppServices.Logs.Log($"Bozuk mesaj yok sayıldı ({conn.Endpoint}).");
                }
                catch (Exception ex) when (ex is not IOException and not ObjectDisposedException)
                {
                    AppServices.Logs.Log($"Mesaj işlenirken hata ({conn.Endpoint}): {ex.Message}");
                }
            }
        }
        catch (IOException) { /* Öğrenci bağlantıyı aniden kapattı */ }
        catch (ObjectDisposedException) { /* Soket kapatıldı */ }
        catch (SocketException) { }
        finally
        {
            RemoveClient(conn);
        }
    }

    private async Task ProcessMessageAsync(ClientConnection conn, string line)
    {
        var message = JsonSerializer.Deserialize<NetworkMessage>(line);
        if (message == null) return;

        switch (message.Type)
        {
            case NetworkMessageType.BaglantiKontrol:
                // Ping geldi -> Pong dön
                await SendAsync(conn, NetworkMessageType.BaglantiKontrol, "pong");
                break;

            case NetworkMessageType.OgrenciTanit:
                HandleStudentIdentity(conn, message.Payload);
                break;

            case NetworkMessageType.CevapGonder:
                await HandleSubmissionAsync(conn, message.Payload);
                break;
        }
    }

    private void HandleStudentIdentity(ClientConnection conn, string payload)
    {
        var dto = JsonSerializer.Deserialize<StudentIdentityDto>(payload);
        if (dto == null) return;

        conn.StudentId = dto.StudentId;
        conn.FullName = dto.FullName?.Trim() ?? "";
        conn.StudentNumber = dto.StudentNumber?.Trim() ?? "";
        conn.Username = dto.Username?.Trim() ?? "";

        try
        {
            var activeExamIds = AppServices.Exams.GetAll().Where(e => e.IsPublished).Select(e => e.Id).ToList();
            if (activeExamIds.Count > 0)
            {
                conn.HasSubmitted = activeExamIds.Any(eid =>
                    AppServices.Submissions.GetByExam(eid).Any(s =>
                        (conn.StudentId > 0 && s.StudentId == conn.StudentId) ||
                        (!string.IsNullOrWhiteSpace(conn.FullName) && string.Equals(s.StudentName, conn.FullName, StringComparison.OrdinalIgnoreCase))));
            }
        }
        catch { }

        string noLabel = string.IsNullOrWhiteSpace(conn.StudentNumber) ? "-" : conn.StudentNumber;
        AppServices.Logs.Log($"Öğrenci ağa katıldı: {conn.FullName} (Öğrenci No: {noLabel}, IP: {conn.Endpoint})");
        ConnectedStudentsChanged?.Invoke();
    }

    private async Task HandleSubmissionAsync(ClientConnection conn, string payload)
    {
        var submission = JsonSerializer.Deserialize<Submission>(payload);
        if (submission == null)
        {
            await SendAsync(conn, NetworkMessageType.CevapReddedildi, "Cevap verisi okunamadı.");
            return;
        }

        Exam? exam = null;
        List<Question> questions = new();

        // Sunucu tarafındaki soru ve cevap anahtarı ile puanı doğrula / yeniden hesapla
        try
        {
            exam = AppServices.Exams.GetAll().FirstOrDefault(e => e.Id == submission.ExamId);
            if (exam != null)
            {
                questions = exam.QuestionIds
                    .Select(id => AppServices.Questions.GetById(id))
                    .Where(q => q != null)
                    .Cast<Question>()
                    .ToList();

                if (questions.Count > 0)
                {
                    submission.Score = AppServices.Scoring.Score(exam, questions, submission.Answers, exam.Weights ?? AppServices.Weights);
                }
            }
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Sunucu puan hesaplama uyarısı: {ex.Message}");
        }

        try
        {
            // AppServices veritabanına kaydeder ve Sonuçlar ekranını canlı tetikler.
            SubmissionReceived?.Invoke(submission);

            conn.HasSubmitted = true;
            if (string.IsNullOrWhiteSpace(conn.FullName) && !string.IsNullOrWhiteSpace(submission.StudentName))
                conn.FullName = submission.StudentName;
            ConnectedStudentsChanged?.Invoke();

            // Öğrenci cevaplarını merkezi cevap toplama log dosyasına (cevap_toplama.log) ve sistem loglarına yaz
            SqliteLogService.LogCollectedSubmission(submission, exam, questions, conn.Endpoint);
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"SubmissionReceived işlenirken hata: {ex.Message}");
            await SendAsync(conn, NetworkMessageType.CevapReddedildi, "Cevap sunucuda işlenemedi.");
            return;
        }

        await SendAsync(conn, NetworkMessageType.CevapAlindi, "");
    }

    // ------------------------------------------------------------------
    // Sınav dağıtımı
    // ------------------------------------------------------------------

    public async Task BroadcastExamAsync(Exam exam)
    {
        if (exam.Questions == null || exam.Questions.Count == 0)
        {
            exam.Questions = exam.QuestionIds
                .Select(id => AppServices.Questions.GetById(id))
                .Where(q => q != null)
                .Cast<Question>()
                .ToList();
        }

        var msg = new NetworkMessage
        {
            Type = NetworkMessageType.SinavGonder,
            Payload = JsonSerializer.Serialize(exam)
        };
        string jsonLine = JsonSerializer.Serialize(msg);

        // Süreyi sunucu tarafında kaydet (+tolerans) ve sınavı geç bağlananlar için sakla
        long endTicks = DateTime.UtcNow.AddMinutes(exam.DurationMinutes + ToleranceMinutes).Ticks;
        lock (_lock)
        {
            _currentExamLine = jsonLine;
        }
        Interlocked.Exchange(ref _examEndTicks, endTicks);

        List<ClientConnection> snapshot;
        lock (_lock)
        {
            snapshot = _clients.ToList();
        }

        // Tüm öğrencilere AYNI ANDA gönder (sıralı await yerine paralel)
        await Task.WhenAll(snapshot.Select(c => SendToClientSafeAsync(c, jsonLine)));
    }

    private async Task SendCurrentExamIfActiveAsync(ClientConnection conn)
    {
        try
        {
            // Yayında olan tüm sınavları (sorularıyla birlikte) yeni bağlanan öğrenciye hemen ilet
            var publishedExams = AppServices.Exams.GetAll().Where(e => e.IsPublished).ToList();
            foreach (var exam in publishedExams)
            {
                exam.Questions = exam.QuestionIds
                    .Select(id => AppServices.Questions.GetById(id))
                    .Where(q => q != null)
                    .Cast<Question>()
                    .ToList();

                var msg = new NetworkMessage
                {
                    Type = NetworkMessageType.SinavGonder,
                    Payload = JsonSerializer.Serialize(exam)
                };
                await conn.SendAsync(JsonSerializer.Serialize(msg));
            }
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Yeni bağlanan öğrenciye aktif sınavlar gönderilirken uyarı: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------
    // Yardımcılar
    // ------------------------------------------------------------------

    private async Task SendToClientSafeAsync(ClientConnection conn, string jsonLine)
    {
        try
        {
            await conn.SendAsync(jsonLine);
        }
        catch
        {
            // Kopmuş soket: listeden çıkar, diğer öğrencileri etkileme
            RemoveClient(conn);
        }
    }

    private Task SendAsync(ClientConnection conn, NetworkMessageType type, string payload)
    {
        var msg = new NetworkMessage { Type = type, Payload = payload };
        return SendToClientSafeAsync(conn, JsonSerializer.Serialize(msg));
    }

    private void RemoveClient(ClientConnection conn)
    {
        bool removed;
        int count;
        lock (_lock)
        {
            removed = _clients.Remove(conn);
            count = _clients.Count;
        }

        conn.Close();

        if (removed)
        {
            string studentDesc = string.IsNullOrWhiteSpace(conn.FullName)
                ? conn.Endpoint
                : $"{conn.FullName} (No: {(string.IsNullOrWhiteSpace(conn.StudentNumber) ? "-" : conn.StudentNumber)}, IP: {conn.Endpoint})";
            AppServices.Logs.Log($"Öğrenci bağlantısı koptu: {studentDesc}");
            ClientCountChanged?.Invoke(count);
            ConnectedStudentsChanged?.Invoke();
        }
    }

    /// <summary>
    /// Ping göndermeyen (yarı açık / ağı kopmuş) istemcileri tespit edip kapatır.
    /// Kapatılan istemcinin dinleme döngüsü sonlanır ve finally içinde listeden çıkarılır.
    /// </summary>
    private async Task MonitorClientsAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(MonitorIntervalMs, ct);

                List<ClientConnection> snapshot;
                lock (_lock)
                {
                    snapshot = _clients.ToList();
                }

                long now = Environment.TickCount64;
                foreach (var c in snapshot)
                {
                    if (now - c.LastSeenTick > ClientTimeoutMs)
                    {
                        AppServices.Logs.Log($"Öğrenci yanıt vermiyor, bağlantı kapatılıyor: {c.Endpoint}");
                        c.Close();
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
