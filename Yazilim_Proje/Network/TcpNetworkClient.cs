using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Network;

public class TcpNetworkClient : INetworkClient, IDisposable
{
    private const int ReconnectDelayMs = 3000;
    private const int PingIntervalMs = 5000;
    private const int ServerTimeoutMs = 20000; // Sunucudan bu kadar süre ses gelmezse kopmuş say

    private TcpClient? _client;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    // Bağlantı yokken gönderilemeyen cevaplar burada bekler, bağlantı gelince yollanır
    private readonly Queue<Submission> _pending = new();
    private readonly object _pendingLock = new();

    private CancellationTokenSource? _cts;
    private string _ip = "";
    private int _port;
    private volatile bool _isConnected;
    private bool _started;
    private long _lastReceivedTick;

    // NOT: Bu olaylar arka plan thread'inde tetiklenir.
    // WPF'te UI güncellerken Dispatcher.Invoke kullanılmalı.
    public event Action<Exam>? ExamReceived;
    public event Action<bool>? ConnectionStateChanged; // true = bağlandı, false = koptu
    public event Action<string>? SubmissionRejected;   // Parametre: reddedilme sebebi
    public event Action? SubmissionAccepted;

    public bool IsConnected => _isConnected;
    public string CurrentIp => _ip;
    public int CurrentPort => _port;

    // ------------------------------------------------------------------
    // Bağlantı
    // ------------------------------------------------------------------

    /// <summary>
    /// İlk bağlantı başarısız olursa istisna fırlatır (yanlış IP/port UI'da gösterilebilsin).
    /// Başarılı olursa sonraki kopmalarda otomatik yeniden bağlanır.
    /// Farklı bir IP girilirse eski bağlantıyı kapatıp yenisine bağlanır.
    /// </summary>
    public async Task ConnectAsync(string ip, int port)
    {
        if (_started)
        {
            if (_ip == ip && _port == port && _isConnected)
                return;

            Disconnect();
        }

        _ip = ip.Trim();
        _port = port;

        await OpenConnectionAsync();

        _started = true;
        _cts = new CancellationTokenSource();
        _ = RunAsync(_cts.Token);
    }

    public void Disconnect()
    {
        _started = false;

        try { _cts?.Cancel(); } catch { }
        CloseCurrentConnection();
        SetState(false);
    }

    public void Dispose() => Disconnect();

    private async Task OpenConnectionAsync()
    {
        var client = new TcpClient();
        try
        {
            var connectTask = client.ConnectAsync(_ip, _port);
            var delayTask = Task.Delay(4000);
            var completedTask = await Task.WhenAny(connectTask, delayTask);
            if (completedTask != connectTask)
            {
                client.Dispose();
                throw new TimeoutException($"Sunucuya ({_ip}:{_port}) 4 saniye içinde ulaşılamadı.");
            }
            await connectTask;
        }
        catch
        {
            client.Dispose();
            throw;
        }

        client.NoDelay = true;
        var writer = new StreamWriter(client.GetStream()) { AutoFlush = true };

        _client = client;
        _writer = writer;
        Volatile.Write(ref _lastReceivedTick, Environment.TickCount64);
        SetState(true);
    }

    private void CloseCurrentConnection()
    {
        try { _client?.Close(); } catch { }
    }

    private void SetState(bool connected)
    {
        bool changed = _isConnected != connected;
        _isConnected = connected;
        if (changed) ConnectionStateChanged?.Invoke(connected);
    }

    /// <summary>
    /// Ana döngü: dinle -> koparsa yeniden bağlanmayı dene -> bekleyen cevapları gönder -> tekrar dinle.
    /// </summary>
    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var client = _client;
            if (client != null)
            {
                try { await ListenServerAsync(client, ct); }
                catch (OperationCanceledException) { return; }
                catch { /* kopma olarak değerlendirilecek */ }
            }

            SetState(false);
            CloseCurrentConnection();

            // Yeniden bağlanma döngüsü
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(ReconnectDelayMs, ct);
                    await OpenConnectionAsync();
                    await FlushPendingAsync();
                    break;
                }
                catch (OperationCanceledException) { return; }
                catch { /* sunucuya ulaşılamadı, tekrar dene */ }
            }
        }
    }

    // ------------------------------------------------------------------
    // Dinleme
    // ------------------------------------------------------------------

    private async Task ListenServerAsync(TcpClient client, CancellationToken ct)
    {
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _ = PingLoopAsync(client, connCts.Token);

        try
        {
            using var reader = new StreamReader(client.GetStream());

            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync();
                if (line == null) break; // Sunucu bağlantıyı kapattı

                Volatile.Write(ref _lastReceivedTick, Environment.TickCount64);
                if (line.Length == 0) continue;

                try
                {
                    HandleMessage(line);
                }
                catch (JsonException)
                {
                    // Bozuk tek mesaj yüzünden bağlantı kopmasın
                }
                catch (Exception ex) when (ex is not IOException and not ObjectDisposedException)
                {
                    // UI olay aboneleri hata verirse dinleme döngüsü ölmesin
                    AppServices.Logs.Log($"İstemci mesaj işleme hatası: {ex.Message}");
                }
            }
        }
        finally
        {
            connCts.Cancel(); // Ping döngüsünü durdur
        }
    }

    private void HandleMessage(string line)
    {
        var message = JsonSerializer.Deserialize<NetworkMessage>(line);
        if (message == null) return;

        switch (message.Type)
        {
            case NetworkMessageType.SinavGonder:
                var exam = JsonSerializer.Deserialize<Exam>(message.Payload);
                if (exam != null)
                {
                    // NOT: Yeniden bağlanınca sunucu sınavı tekrar gönderebilir.
                    // UI tarafı aynı sınav zaten açıksa cevapları sıfırlamamalı.
                    ExamReceived?.Invoke(exam);
                }
                break;

            case NetworkMessageType.CevapAlindi:
                SubmissionAccepted?.Invoke();
                break;

            case NetworkMessageType.CevapReddedildi:
                SubmissionRejected?.Invoke(message.Payload);
                break;

            case NetworkMessageType.BaglantiKontrol:
                // Pong: _lastReceivedTick zaten güncellendi
                break;
        }
    }

    /// <summary>
    /// Düzenli ping yollar; sunucudan uzun süre ses gelmezse bağlantıyı kopmuş sayıp kapatır.
    /// </summary>
    private async Task PingLoopAsync(TcpClient client, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                await Task.Delay(PingIntervalMs, token);

                if (Environment.TickCount64 - Volatile.Read(ref _lastReceivedTick) > ServerTimeoutMs)
                {
                    try { client.Close(); } catch { }
                    return;
                }

                await SendAsync(new NetworkMessage
                {
                    Type = NetworkMessageType.BaglantiKontrol,
                    Payload = "ping"
                });
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            try { client.Close(); } catch { }
        }
    }

    // ------------------------------------------------------------------
    // Gönderme
    // ------------------------------------------------------------------

    private async Task SendAsync(NetworkMessage msg)
    {
        var writer = _writer;
        if (writer == null || !_isConnected)
            throw new IOException("Sunucu bağlantısı yok.");

        string jsonLine = JsonSerializer.Serialize(msg);

        await _writeLock.WaitAsync();
        try
        {
            await writer.WriteLineAsync(jsonLine);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// true  = cevap sunucuya gönderildi.
    /// false = bağlantı yok/koptu; cevap kuyruğa alındı, bağlantı gelince otomatik gönderilecek.
    /// (Cevabın kabul/ret sonucu SubmissionAccepted / SubmissionRejected olaylarıyla gelir.)
    /// </summary>
    public async Task<bool> SubmitAsync(Submission submission)
    {
        var msg = new NetworkMessage
        {
            Type = NetworkMessageType.CevapGonder,
            Payload = JsonSerializer.Serialize(submission)
        };

        try
        {
            await SendAsync(msg);
            return true;
        }
        catch
        {
            lock (_pendingLock)
            {
                _pending.Enqueue(submission);
            }

            // Dinleme döngüsünü sonlandırıp yeniden bağlanmayı tetikle
            CloseCurrentConnection();
            return false;
        }
    }

    Task INetworkClient.SubmitAsync(Submission submission) => SubmitAsync(submission);

    private async Task FlushPendingAsync()
    {
        while (true)
        {
            Submission? next;
            lock (_pendingLock)
            {
                if (_pending.Count == 0) return;
                next = _pending.Dequeue();
            }

            try
            {
                await SendAsync(new NetworkMessage
                {
                    Type = NetworkMessageType.CevapGonder,
                    Payload = JsonSerializer.Serialize(next)
                });
            }
            catch
            {
                // Tekrar koptu: cevabı geri koy, sonraki bağlantıda yeniden denenecek
                lock (_pendingLock)
                {
                    _pending.Enqueue(next);
                }
                throw;
            }
        }
    }
}
