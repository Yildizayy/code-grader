using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Network;

public class TcpNetworkClient : INetworkClient, IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private const int StreamBufferSize = 64 * 1024;
    private const int ConnectTimeoutMs = 4000;
    private const int ReconnectDelayMs = 2000;
    private const int PingIntervalMs = 5000;
    private const int ServerTimeoutMs = 20000; // Sunucudan bu kadar süre ses gelmezse kopmuş say

    private static readonly string ClientId = Guid.NewGuid().ToString("N");

    private TcpClient? _client;
    private StreamWriter? _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _wakeAutoLoop = new(0, 1);

    // Bağlantı yokken gönderilemeyen cevaplar FIFO sırasıyla burada bekler, bağlantı gelince otomatik yollanır
    private readonly List<Submission> _pending = new();
    private readonly object _pendingLock = new();

    // Sunucudan gelen en güncel sınav süre senkronizasyonları (ExamId -> (Dto, LocalTickMs))
    private readonly ConcurrentDictionary<int, (TimeSyncDto Sync, long ReceivedTickMs)> _latestTimeSyncs = new();

    private CancellationTokenSource? _cts;
    private string _ip = "";
    private int _port = AppServices.DefaultPort;
    private string _serverDisplayName = "";
    private volatile bool _isConnected;
    private volatile bool _hasEverConnected;
    private volatile bool _autoLoopStarted;
    private volatile ClientConnectionState _connectionState = ClientConnectionState.Disconnected;
    private long _lastReceivedTick;

    // NOT: Bu olaylar arka plan thread'inde tetiklenir.
    // WPF'te UI güncellerken Dispatcher.Invoke kullanılmalı.
    public event Action<Exam>? ExamReceived;
    public event Action<bool>? ConnectionStateChanged; // true = bağlandı, false = koptu
    public event Action<ClientConnectionState>? DetailedStateChanged;
    public event Action<string>? SubmissionRejected;   // Parametre: reddedilme sebebi
    public event Action? SubmissionAccepted;
    public event Action<SubmissionReceiptDto?>? SubmissionReceiptReceived;
    public event Action<TimeSyncDto>? TimeSynced;
    public event Action<ExamEndDto>? ExamEnded;
    public event Action<ExtraTimeDto>? ExtraTimeAdded;
    public event Action<int>? PendingCountChanged;

    public bool IsConnected => _isConnected;
    public ClientConnectionState ConnectionState => _connectionState;
    public string ConnectedServerName => _serverDisplayName;

    public int PendingSubmissionCount
    {
        get
        {
            lock (_pendingLock) { return _pending.Count; }
        }
    }

    public bool TryGetLatestTimeSync(int examId, out TimeSyncDto? sync, out long receivedTickMs)
    {
        if (_latestTimeSyncs.TryGetValue(examId, out var entry))
        {
            sync = entry.Sync;
            receivedTickMs = entry.ReceivedTickMs;
            return true;
        }

        sync = null;
        receivedTickMs = 0;
        return false;
    }

    // ------------------------------------------------------------------
    // Otomatik keşif ve bağlantı yönetimi
    // ------------------------------------------------------------------

    /// <summary>
    /// Arka planda sürekli çalışan otomatik sunucu keşfi ve yeniden bağlanma döngüsünü başlatır.
    /// Öğrenci hiçbir IP adresi görmez veya girmez.
    /// </summary>
    public void StartAutoConnect()
    {
        if (_autoLoopStarted && _cts != null && !_cts.IsCancellationRequested)
        {
            if (_isConnected)
                _ = ResyncCurrentAndLocalStudentsAsync();
            return;
        }

        _cts = new CancellationTokenSource();
        _autoLoopStarted = true;
        _ = AutoConnectLoopAsync(_cts.Token);
    }

    /// <summary>
    /// Aktif bağlantıda mevcut öğrencinin kimliğini ve yerel veritabanındaki tüm öğrenci hesaplarını
    /// sunucuya yeniden senkronize eder.
    /// </summary>
    public async Task ResyncCurrentAndLocalStudentsAsync()
    {
        await SendStudentIdentityAsync().ConfigureAwait(false);
        await SyncAllLocalStudentsAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Yerel ağdaki eğitmen sunucusunu UDP broadcast ile anında arayıp bağlanmayı dener.
    /// Bulunamazsa arka plan otomatik arama döngüsü çalışmaya devam eder.
    /// </summary>
    public async Task<bool> ConnectAutomaticallyAsync(CancellationToken cancellationToken = default)
    {
        if (_isConnected)
        {
            await SendStudentIdentityAsync().ConfigureAwait(false);
            await TryFlushPendingSafeAsync().ConfigureAwait(false);
            return true;
        }

        bool connected = await DiscoverAndConnectOnceAsync(cancellationToken).ConfigureAwait(false);

        // Bağlantı kurulsa da kurulmasa da arka planda dinleme / otomatik yeniden bağlanma döngüsü çalışsın
        if (!_autoLoopStarted || _cts == null || _cts.IsCancellationRequested)
        {
            StartAutoConnect();
        }

        return connected;
    }

    /// <summary>
    /// INetworkClient sözleşmesi için doğrudan adresle bağlantı desteği.
    /// </summary>
    public async Task ConnectAsync(string ip, int port)
    {
        string cleanHost = string.IsNullOrWhiteSpace(ip) ? "127.0.0.1" : ip.Trim();
        int effectivePort = port > 0 ? port : AppServices.DefaultPort;

        await _connectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_isConnected && string.Equals(_ip, cleanHost, StringComparison.OrdinalIgnoreCase) && _port == effectivePort)
            {
                await SendStudentIdentityAsync().ConfigureAwait(false);
                return;
            }

            CloseCurrentConnection();
            _ip = cleanHost;
            _port = effectivePort;
            await OpenConnectionAsync(CancellationToken.None).ConfigureAwait(false);
            await TryFlushPendingSafeAsync().ConfigureAwait(false);
        }
        finally
        {
            _connectGate.Release();
        }

        if (!_autoLoopStarted || _cts == null || _cts.IsCancellationRequested)
        {
            StartAutoConnect();
        }
    }

    public void ClearPendingSubmissions()
    {
        lock (_pendingLock)
        {
            _pending.Clear();
        }
        PendingCountChanged?.Invoke(0);
    }

    public void Disconnect()
    {
        _autoLoopStarted = false;
        _hasEverConnected = false;
        _ip = "";
        _serverDisplayName = "";
        _latestTimeSyncs.Clear();

        try { _cts?.Cancel(); } catch { }
        CloseCurrentConnection();
        SetConnectionState(ClientConnectionState.Disconnected, connected: false);
    }

    public void Dispose() => Disconnect();

    private async Task<bool> DiscoverAndConnectOnceAsync(CancellationToken ct)
    {
        await _connectGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_isConnected)
                return true;

            SetConnectionState(_hasEverConnected ? ClientConnectionState.Reconnecting : ClientConnectionState.Searching, connected: false);

            var discovered = await LanServerDiscovery.DiscoverAsync(
                AppServices.DiscoveryPort,
                TimeSpan.FromMilliseconds(2200),
                ct).ConfigureAwait(false);

            if (discovered != null)
            {
                _ip = discovered.Host;
                _port = discovered.TcpPort;
                _serverDisplayName = string.IsNullOrWhiteSpace(discovered.InstructorName)
                    ? discovered.ServerName
                    : discovered.InstructorName;

                SetConnectionState(ClientConnectionState.Connecting, connected: false);
                try
                {
                    await OpenConnectionAsync(ct).ConfigureAwait(false);
                    await TryFlushPendingSafeAsync().ConfigureAwait(false);
                    return true;
                }
                catch
                {
                    CloseCurrentConnection();
                    SetConnectionState(_hasEverConnected ? ClientConnectionState.Reconnecting : ClientConnectionState.Searching, connected: false);
                    return false;
                }
            }

            // UDP yayını geçici olarak yanıt vermezse bilinen son sunucu adresiyle hızlı bir TCP denemesi yap
            if (!string.IsNullOrWhiteSpace(_ip))
            {
                SetConnectionState(ClientConnectionState.Reconnecting, connected: false);
                try
                {
                    await OpenConnectionAsync(ct).ConfigureAwait(false);
                    await TryFlushPendingSafeAsync().ConfigureAwait(false);
                    return true;
                }
                catch
                {
                    CloseCurrentConnection();
                }
            }

            SetConnectionState(_hasEverConnected ? ClientConnectionState.Reconnecting : ClientConnectionState.Searching, connected: false);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task OpenConnectionAsync(CancellationToken ct)
    {
        var client = new TcpClient();
        try
        {
            using var timeoutCts = new CancellationTokenSource(ConnectTimeoutMs);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            await client.ConnectAsync(_ip, _port, linkedCts.Token).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        client.NoDelay = true;
        var writer = new StreamWriter(client.GetStream(), Utf8NoBom, StreamBufferSize, leaveOpen: true)
        {
            AutoFlush = true
        };

        _client = client;
        _writer = writer;
        _hasEverConnected = true;
        Volatile.Write(ref _lastReceivedTick, Environment.TickCount64);
        SetConnectionState(ClientConnectionState.Connected, connected: true);

        // Bağlantı kurulur kurulmaz (veya yeniden bağlanınca) aktif öğrenci kimliğini ve
        // sunucu kapalıyken açılmış olabilecek tüm yerel öğrenci hesaplarını sunucuya senkronize et
        await SendStudentIdentityAsync().ConfigureAwait(false);
        await SyncAllLocalStudentsAsync().ConfigureAwait(false);

        // Arka plan dinleme döngüsü beklemedeyse hemen uyandır ki ListenServerAsync gecikmeden başlasın
        SignalAutoLoopWake();
    }

    private void SignalAutoLoopWake()
    {
        try
        {
            if (_wakeAutoLoop.CurrentCount == 0)
                _wakeAutoLoop.Release();
        }
        catch (SemaphoreFullException) { }
    }

    /// <summary>
    /// Bağlanan öğrencinin Ad Soyad ve Öğrenci Numarası kimlik bilgisini ve tam profilini
    /// (KullaniciSenkronize) eğitmen sunucusuna bildirir.
    /// </summary>
    public async Task SendStudentIdentityAsync()
    {
        if (!_isConnected || AppServices.CurrentUser is not { Role: UserRole.Student } u)
            return;

        try
        {
            var identity = new StudentIdentityDto
            {
                StudentId = u.Id,
                FullName = u.FullName,
                StudentNumber = u.StudentNumber,
                Username = u.Username,
                ClientId = ClientId
            };

            await SendAsync(NetworkProtocol.CreateMessage(NetworkMessageType.OgrenciTanit, identity)).ConfigureAwait(false);

            var userSync = SqliteAuthService.GetUserSyncDtoByUsername(u.Username) ?? new UserSyncDto
            {
                Id = u.Id,
                FullName = u.FullName,
                Username = u.Username,
                Email = u.Email,
                StudentNumber = u.StudentNumber,
                Role = u.Role,
                PasswordHash = u.PasswordHash
            };

            await SendAsync(NetworkProtocol.CreateMessage(NetworkMessageType.KullaniciSenkronize, userSync)).ConfigureAwait(false);
        }
        catch
        {
            // Anlık ağ hatasında ana döngü yeniden bağlandığında kimliği tekrar gönderecektir
        }
    }

    /// <summary>
    /// Sunucu kapalıyken yerel veritabanında oluşturulmuş tüm öğrenci hesaplarını (<see cref="UserRole.Student"/>)
    /// bağlantı kurulduğunda toplu olarak sunucuya <see cref="NetworkMessageType.KullaniciSenkronize"/> ile iletir.
    /// </summary>
    public async Task SyncAllLocalStudentsAsync()
    {
        if (!_isConnected)
            return;

        try
        {
            var localStudents = SqliteAuthService.GetAllStudentSyncDtos();
            foreach (var student in localStudents)
            {
                if (!_isConnected)
                    break;

                await SendAsync(NetworkProtocol.CreateMessage(NetworkMessageType.KullaniciSenkronize, student)).ConfigureAwait(false);
            }
        }
        catch
        {
            // Anlık ağ hatasında sonraki yeniden bağlantıda tekrar denenecektir
        }
    }

    /// <summary>
    /// Yeni kayıt olan veya oturum açan kullanıcının profil bilgilerini eğitmen sunucusuna
    /// <see cref="NetworkMessageType.KullaniciSenkronize"/> mesajıyla iletir.
    /// Bağlantı henüz açık değilse kayıtlı sunucu adresini veya kısa UDP keşfini kullanarak arka planda gönderir.
    /// </summary>
    public async Task<bool> TrySyncUserInBackgroundAsync(UserSyncDto dto)
    {
        if (dto == null)
            return false;

        if (_isConnected)
        {
            try
            {
                await SendAsync(NetworkProtocol.CreateMessage(NetworkMessageType.KullaniciSenkronize, dto)).ConfigureAwait(false);
                return true;
            }
            catch
            {
                // Aktif bağlantı koptuysa aşağıdaki tek seferlik denemeye geç
            }
        }

        if (await FindServerAsync().ConfigureAwait(false) is not { } server)
            return false;

        try
        {
            using var tempClient = new TcpClient();
            using var timeoutCts = new CancellationTokenSource(2500);
            await tempClient.ConnectAsync(server.Host, server.Port, timeoutCts.Token).ConfigureAwait(false);
            tempClient.NoDelay = true;

            using var writer = new StreamWriter(tempClient.GetStream(), Utf8NoBom, StreamBufferSize, leaveOpen: false)
            {
                AutoFlush = true
            };
            string line = NetworkProtocol.SerializeLine(NetworkMessageType.KullaniciSenkronize, dto);
            await writer.WriteLineAsync(line.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await writer.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Bilinen son sunucu adresi; yoksa kısa bir UDP keşfi yapar.</summary>
    private async Task<(string Host, int Port)?> FindServerAsync()
    {
        if (!string.IsNullOrWhiteSpace(_ip))
            return (_ip, _port > 0 ? _port : AppServices.DefaultPort);

        try
        {
            using var discoverCts = new CancellationTokenSource(1500);
            var discovered = await LanServerDiscovery.DiscoverAsync(
                AppServices.DiscoveryPort,
                TimeSpan.FromMilliseconds(1400),
                discoverCts.Token).ConfigureAwait(false);
            if (discovered == null)
                return null;

            _ip = discovered.Host;
            _port = discovered.TcpPort;
            return (_ip, _port);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Hesabını başka bir bilgisayarda açmış öğrencinin girişini eğitmen sunucusunda doğrular ve hesabı
    /// bu bilgisayara kaydeder; ardından normal yerel giriş yapılabilir.
    /// </summary>
    public async Task<bool> TryImportAccountAsync(string username, string password)
    {
        if (await FindServerAsync().ConfigureAwait(false) is not { } server)
            return false;

        try
        {
            using var tempClient = new TcpClient();
            using var cts = new CancellationTokenSource(5000);
            await tempClient.ConnectAsync(server.Host, server.Port, cts.Token).ConfigureAwait(false);

            using var writer = new StreamWriter(tempClient.GetStream(), Utf8NoBom, StreamBufferSize, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(tempClient.GetStream(), Utf8NoBom, false, StreamBufferSize, leaveOpen: true);

            async Task<LoginResponseDto?> Ask(string hash)
            {
                string line = NetworkProtocol.SerializeLine(NetworkMessageType.GirisIstegi,
                    new LoginRequestDto { Username = username.Trim(), PasswordHash = hash });
                await writer.WriteLineAsync(line.AsMemory(), cts.Token).ConfigureAwait(false);

                // Sunucu yeni bağlantıya önce yayındaki sınavları yollar; yanıta kadar olanları atla
                while (await reader.ReadLineAsync(cts.Token).ConfigureAwait(false) is { } reply)
                {
                    if (NetworkProtocol.TryDeserializeAndVerify(reply, out var msg, out _) && msg!.Type == NetworkMessageType.GirisYaniti)
                        return NetworkProtocol.DeserializePayload<LoginResponseDto>(msg.Payload);
                }
                return null;
            }

            var challenge = await Ask("").ConfigureAwait(false);
            if (string.IsNullOrEmpty(challenge?.Salt))
                return false;

            var result = await Ask(PasswordHasher.HashWithSalt(password, challenge.Salt)).ConfigureAwait(false);
            return result is { Success: true, User: not null } && SqliteAuthService.UpsertSyncedUser(result.User);
        }
        catch
        {
            return false;
        }
    }

    private void CloseCurrentConnection()
    {
        var oldClient = Interlocked.Exchange(ref _client, null);
        _writer = null;
        try { oldClient?.Close(); } catch { }
        try { oldClient?.Dispose(); } catch { }
    }

    private void SetConnectionState(ClientConnectionState state, bool connected)
    {
        bool boolChanged = _isConnected != connected;
        bool stateChanged = _connectionState != state;

        _isConnected = connected;
        _connectionState = state;

        if (boolChanged) ConnectionStateChanged?.Invoke(connected);
        if (stateChanged) DetailedStateChanged?.Invoke(state);
    }

    /// <summary>
    /// Ana arka plan döngüsü: sunucuyu otomatik bul -> bağlan -> kuyruktaki cevapları ilet -> dinle -> koparsa yeniden bul ve bağlan.
    /// </summary>
    private async Task AutoConnectLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!_isConnected || _client == null)
                {
                    bool ok = await DiscoverAndConnectOnceAsync(ct).ConfigureAwait(false);
                    if (!ok)
                    {
                        await WaitForReconnectOrWakeAsync(ct).ConfigureAwait(false);
                        continue;
                    }
                }

                var activeClient = _client;
                if (activeClient != null)
                {
                    try
                    {
                        await ListenServerAsync(activeClient, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                    catch
                    {
                        // Kopma olarak değerlendirilip yeniden keşfe geçilecek
                    }
                }

                CloseCurrentConnection();
                if (!ct.IsCancellationRequested)
                {
                    SetConnectionState(_hasEverConnected ? ClientConnectionState.Reconnecting : ClientConnectionState.Searching, connected: false);
                    await WaitForReconnectOrWakeAsync(ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    private async Task WaitForReconnectOrWakeAsync(CancellationToken ct)
    {
        try
        {
            await _wakeAutoLoop.WaitAsync(ReconnectDelayMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch { }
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
            using var reader = new StreamReader(client.GetStream(), Utf8NoBom, detectEncodingFromByteOrderMarks: false, StreamBufferSize, leaveOpen: true);

            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == null) break; // Sunucu bağlantıyı kapattı

                Volatile.Write(ref _lastReceivedTick, Environment.TickCount64);
                if (line.Length == 0) continue;

                try
                {
                    HandleMessage(line);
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
        if (!NetworkProtocol.TryDeserializeAndVerify(line, out var message, out var error) || message == null)
        {
            AppServices.Logs.Log($"İstemci bozuk mesajı yok saydı: {error}");
            return;
        }

        switch (message.Type)
        {
            case NetworkMessageType.SinavGonder:
                var exam = NetworkProtocol.DeserializePayload<Exam>(message.Payload);
                if (exam != null)
                {
                    // NOT: Yeniden bağlanınca sunucu sınavı tekrar gönderebilir.
                    // UI tarafı aynı sınav zaten açıksa cevapları sıfırlamamalı.
                    ExamReceived?.Invoke(exam);
                }
                break;

            case NetworkMessageType.SureSenkronize:
                var sync = NetworkProtocol.DeserializePayload<TimeSyncDto>(message.Payload);
                if (sync != null)
                {
                    _latestTimeSyncs[sync.ExamId] = (sync, Environment.TickCount64);
                    TimeSynced?.Invoke(sync);
                }
                break;

            case NetworkMessageType.SinavBitir:
                var endDto = NetworkProtocol.DeserializePayload<ExamEndDto>(message.Payload);
                if (endDto != null)
                {
                    _latestTimeSyncs[endDto.ExamId] = (new TimeSyncDto
                    {
                        ExamId = endDto.ExamId,
                        ServerUtcMs = endDto.ServerUtcMs,
                        ExamEndUtcMs = endDto.ServerUtcMs,
                        RemainingSeconds = 0,
                        IsEnded = true,
                        Reason = endDto.Reason
                    }, Environment.TickCount64);

                    ExamEnded?.Invoke(endDto);
                }
                break;

            case NetworkMessageType.EkSureEklendi:
                var extraDto = NetworkProtocol.DeserializePayload<ExtraTimeDto>(message.Payload);
                if (extraDto != null)
                {
                    _latestTimeSyncs[extraDto.ExamId] = (new TimeSyncDto
                    {
                        ExamId = extraDto.ExamId,
                        ServerUtcMs = extraDto.ServerUtcMs,
                        ExamEndUtcMs = extraDto.NewExamEndUtcMs,
                        RemainingSeconds = extraDto.NewRemainingSeconds,
                        IsEnded = false,
                        Reason = extraDto.Message
                    }, Environment.TickCount64);

                    ExtraTimeAdded?.Invoke(extraDto);
                }
                break;

            case NetworkMessageType.CevapAlindi:
                SubmissionReceiptDto? receipt = null;
                if (!string.IsNullOrWhiteSpace(message.Payload))
                {
                    try { receipt = NetworkProtocol.DeserializePayload<SubmissionReceiptDto>(message.Payload); }
                    catch { }
                }
                SubmissionReceiptReceived?.Invoke(receipt);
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
                await Task.Delay(PingIntervalMs, token).ConfigureAwait(false);

                if (Environment.TickCount64 - Volatile.Read(ref _lastReceivedTick) > ServerTimeoutMs)
                {
                    try { client.Close(); } catch { }
                    return;
                }

                await SendAsync(NetworkProtocol.CreateMessage(NetworkMessageType.BaglantiKontrol, "ping")).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            try { client.Close(); } catch { }
        }
    }

    // ------------------------------------------------------------------
    // Gönderme ve kuyruk yönetimi
    // ------------------------------------------------------------------

    private async Task SendAsync(NetworkMessage msg)
    {
        var writer = _writer;
        if (writer == null || !_isConnected)
            throw new IOException("Sunucu bağlantısı yok.");

        string jsonLine = NetworkProtocol.SerializeLine(msg);

        using var timeoutCts = new CancellationTokenSource(5000);
        await _writeLock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        try
        {
            await writer.WriteLineAsync(jsonLine.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await writer.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    /// <summary>
    /// Öğrencinin bir kodlama sorusunu derleyip çalıştırdığında elde edilen C kodu, test ve karmaşıklık
    /// sonuçlarını sunucuya güvenli (SHA-256 doğrulamalı) şekilde iletir.
    /// </summary>
    public async Task<bool> SendCodeEvaluationAsync(CodeEvaluationTransferDto dto)
    {
        if (!_isConnected)
            return false;

        try
        {
            if (dto.EvaluatedAtUtcMs <= 0)
                dto.EvaluatedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            await SendAsync(NetworkProtocol.CreateMessage(NetworkMessageType.KodSonucuGonder, dto)).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// true  = cevap sunucuya SHA-256 bütünlük doğrulamasıyla gönderildi.
    /// false = bağlantı yok/koptu; cevap kuyruğa alındı, sunucu otomatik bulunduğunda gönderilecek.
    /// (Cevabın kabul/ret sonucu SubmissionAccepted / SubmissionRejected olaylarıyla gelir.)
    /// </summary>
    public async Task<bool> SubmitAsync(Submission submission)
    {
        var msg = NetworkProtocol.CreateMessage(NetworkMessageType.CevapGonder, submission);

        try
        {
            await SendAsync(msg).ConfigureAwait(false);
            return true;
        }
        catch
        {
            EnqueuePending(submission);

            // Kopuk soketi kapatıp arka plan otomatik keşif ve yeniden bağlanma döngüsünü garantiye al
            CloseCurrentConnection();
            SetConnectionState(ClientConnectionState.Reconnecting, connected: false);
            StartAutoConnect();
            return false;
        }
    }

    Task INetworkClient.SubmitAsync(Submission submission) => SubmitAsync(submission);

    private void EnqueuePending(Submission submission)
    {
        int count;
        lock (_pendingLock)
        {
            // Aynı öğrenci aynı sınavı kuyrukta tekrar bekletiyorsa son halini tut
            int existingIdx = _pending.FindIndex(x => x.ExamId == submission.ExamId && x.StudentId == submission.StudentId);
            if (existingIdx >= 0)
                _pending[existingIdx] = submission;
            else
                _pending.Add(submission);

            count = _pending.Count;
        }
        PendingCountChanged?.Invoke(count);
    }

    private async Task TryFlushPendingSafeAsync()
    {
        try
        {
            await FlushPendingAsync().ConfigureAwait(false);
        }
        catch
        {
            // Gönderim sırasında bağlantı tekrar koparsa cevap kuyrukta korunur
        }
    }

    private async Task FlushPendingAsync()
    {
        while (true)
        {
            Submission? next;
            lock (_pendingLock)
            {
                if (_pending.Count == 0)
                    return;

                next = _pending[0];
            }

            try
            {
                await SendAsync(NetworkProtocol.CreateMessage(NetworkMessageType.CevapGonder, next)).ConfigureAwait(false);

                int remainingCount;
                lock (_pendingLock)
                {
                    if (_pending.Count > 0 && ReferenceEquals(_pending[0], next))
                        _pending.RemoveAt(0);
                    remainingCount = _pending.Count;
                }
                PendingCountChanged?.Invoke(remainingCount);
                AppServices.Logs.Log($"Kuyrukta bekleyen sınav gönderimi bağlantı gelince sunucuya iletildi (Sınav #{next.ExamId}).");
            }
            catch
            {
                // Tekrar koptu: cevap kuyruğun başında kalır, sonraki bağlantıda sırasıyla tekrar denenir
                throw;
            }
        }
    }
}
