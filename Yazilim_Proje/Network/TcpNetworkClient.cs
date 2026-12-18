using System.Collections.Concurrent;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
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
    private const int HandshakeAndAuthTimeoutMs = 8000;
    private const int ReconnectDelayMs = 2000;
    private const int PingIntervalMs = 5000;
    private const int ServerTimeoutMs = 20000; // Sunucudan bu kadar süre ses gelmezse kopmuş say
    private const int DefaultAckTimeoutMs = 8000;
    private const int FlushAckTimeoutMs = 8000;

    private static readonly string ClientId = Guid.NewGuid().ToString("N");

    private readonly record struct SubmissionAckResult(
        bool Accepted,
        bool Rejected,
        string Reason,
        SubmissionReceiptDto? Receipt);

    private TcpClient? _client;
    private SslStream? _sslStream;
    private StreamWriter? _writer;
    private StreamReader? _reader;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private readonly SemaphoreSlim _flushLock = new(1, 1);
    private readonly SemaphoreSlim _wakeAutoLoop = new(0, 1);

    private static readonly string PendingQueueFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ProgLab",
        "pending_submissions.json");

    // Bağlantı yokken gönderilemeyen veya ACK alınamayan cevaplar FIFO sırasıyla burada ve diskte bekler
    private readonly List<Submission> _pending = new();
    private readonly object _pendingLock = new();
    private readonly object _diskQueueLock = new();

    // Eşleşen (ExamId, VerifiedChecksum) CevapAlindi makbuzu bekleyen gönderimler
    private readonly ConcurrentDictionary<(int ExamId, string Checksum), TaskCompletionSource<SubmissionAckResult>> _ackWaiters = new();

    // Sunucudan gelen en güncel sınav süre senkronizasyonları (ExamId -> (Dto, LocalTickMs))
    private readonly ConcurrentDictionary<int, (TimeSyncDto Sync, long ReceivedTickMs)> _latestTimeSyncs = new();

    private CancellationTokenSource? _cts;
    private CancellationTokenSource? _connCts;
    private string _ip = "";
    private int _port = AppServices.DefaultPort;
    private string _serverDisplayName = "";
    private volatile bool _isConnected;
    private volatile bool _hasEverConnected;
    private volatile bool _autoLoopStarted;
    private volatile ClientConnectionState _connectionState = ClientConnectionState.Disconnected;
    private long _lastReceivedTick;
    private long _outboundSequence;
    private long _lastReceivedSequence;

    // Aktif oturum kimlik doğrulama bilgileri (yalnızca bellekte tutulur, çıkışta silinir)
    private string _sessionUsername = "";
    private string _sessionPassword = "";
    private volatile string _sessionToken = "";
    private volatile string _authenticatedUsername = "";

    public TcpNetworkClient()
    {
        LoadPendingFromDisk();
    }

    /// <summary>
    /// Opsiyonel LAN sertifika sabitleme (thumbprint pinning). Boş bırakılırsa
    /// <c>CN=ProgLab-Server</c> self-signed sunucu sertifikasına izin verilir.
    /// </summary>
    public string? ExpectedServerThumbprint { get; set; }

    public bool IsSessionAuthenticated => _isConnected && !string.IsNullOrEmpty(_sessionToken);

    /// <summary>Öğrenci giriş yaptıktan sonra TLS bağlantısının sunucu doğrulaması için oturum parolasını bellekte saklar.</summary>
    public void SetSessionCredentials(string username, string password)
    {
        _sessionUsername = (username ?? "").Trim();
        _sessionPassword = password ?? "";
    }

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
        bool requiresAuth = AppServices.CurrentUser is { Role: UserRole.Student };
        if (_isConnected && (!requiresAuth || IsSessionAuthenticated))
        {
            await SendStudentIdentityAsync().ConfigureAwait(false);
            await TryFlushPendingSafeAsync().ConfigureAwait(false);
            return true;
        }

        if (_isConnected && requiresAuth && !IsSessionAuthenticated)
        {
            CloseCurrentConnection();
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
        List<Submission> snapshot;
        lock (_pendingLock)
        {
            _pending.Clear();
            snapshot = new List<Submission>();
        }
        SavePendingToDisk(snapshot);
        PendingCountChanged?.Invoke(0);
    }

    public void Disconnect()
    {
        _autoLoopStarted = false;
        _hasEverConnected = false;
        _ip = "";
        _serverDisplayName = "";
        _sessionUsername = "";
        _sessionPassword = "";
        _sessionToken = "";
        _authenticatedUsername = "";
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

    private async Task<SslStream> AuthenticateSslClientAsync(TcpClient client, CancellationToken ct)
    {
        var sslStream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false, ValidateServerCertificate);
        try
        {
            var options = new SslClientAuthenticationOptions
            {
                TargetHost = TcpNetworkServer.ServerCertificateCn,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };

            await sslStream.AuthenticateAsClientAsync(options, ct).ConfigureAwait(false);
            return sslStream;
        }
        catch
        {
            sslStream.Dispose();
            throw;
        }
    }

    private bool ValidateServerCertificate(
        object sender,
        X509Certificate? certificate,
        X509Chain? chain,
        SslPolicyErrors sslPolicyErrors)
    {
        if (certificate == null)
            return false;

        if (!string.IsNullOrWhiteSpace(ExpectedServerThumbprint))
        {
            string actualThumbprint = certificate is X509Certificate2 cert2
                ? cert2.Thumbprint
                : certificate.GetCertHashString();
            return string.Equals(actualThumbprint, ExpectedServerThumbprint.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        // LAN içi self-signed sertifika için yalnızca ProgLab sunucu sertifikasını (CN=ProgLab-Server) kabul et
        return certificate.Subject.Contains($"CN={TcpNetworkServer.ServerCertificateCn}", StringComparison.OrdinalIgnoreCase);
    }

    private async Task OpenConnectionAsync(CancellationToken ct)
    {
        var client = new TcpClient();
        SslStream? sslStream = null;
        try
        {
            using (var connectTimeoutCts = new CancellationTokenSource(ConnectTimeoutMs))
            using (var connectLinkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, connectTimeoutCts.Token))
            {
                await client.ConnectAsync(_ip, _port, connectLinkedCts.Token).ConfigureAwait(false);
            }

            client.NoDelay = true;

            using var authTimeoutCts = new CancellationTokenSource(HandshakeAndAuthTimeoutMs);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, authTimeoutCts.Token);
            sslStream = await AuthenticateSslClientAsync(client, linkedCts.Token).ConfigureAwait(false);

            var writer = new StreamWriter(sslStream, Utf8NoBom, StreamBufferSize, leaveOpen: true)
            {
                AutoFlush = true
            };
            var reader = new StreamReader(sslStream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, StreamBufferSize, leaveOpen: true);

            string sessionToken = "";
            string authenticatedUsername = "";
            long outboundSeq = 0;
            long lastReceivedSeq = 0;

            if (AppServices.CurrentUser is { Role: UserRole.Student } u)
            {
                // Yeni kayıt olmuş yerel öğrenci sunucu veritabanında yoksa önce profilini aktar
                var localDto = SqliteAuthService.GetUserSyncDtoByUsername(u.Username) ?? new UserSyncDto
                {
                    Id = u.Id,
                    FullName = u.FullName,
                    Username = u.Username,
                    Email = u.Email,
                    StudentNumber = u.StudentNumber,
                    Role = u.Role,
                    PasswordHash = u.PasswordHash
                };

                string syncLine = NetworkProtocol.SerializeLine(
                    NetworkMessageType.KullaniciSenkronize,
                    localDto,
                    hmacKey: null,
                    sessionToken: null,
                    sequenceNumber: ++outboundSeq);
                await writer.WriteLineAsync(syncLine.AsMemory(), linkedCts.Token).ConfigureAwait(false);
                await writer.FlushAsync(linkedCts.Token).ConfigureAwait(false);

                // İki adımlı GirisIstegi ile sunucudan tekil SessionToken al (şifre düz metin gitmez)
                var authResult = await AuthenticateStudentSessionAsync(
                    writer, reader, u.Username, localDto, outboundSeq, lastReceivedSeq, linkedCts.Token).ConfigureAwait(false);

                outboundSeq = authResult.OutboundSequence;
                lastReceivedSeq = authResult.LastReceivedSequence;

                if (!authResult.Success || string.IsNullOrEmpty(authResult.SessionToken))
                    throw new AuthenticationException("Sunucu öğrenci oturum doğrulamasını reddetti.");

                sessionToken = authResult.SessionToken;
                authenticatedUsername = authResult.AuthenticatedUsername;
            }

            _client = client;
            _sslStream = sslStream;
            _writer = writer;
            _reader = reader;
            _connCts = new CancellationTokenSource();
            _sessionToken = sessionToken;
            _authenticatedUsername = authenticatedUsername;
            _outboundSequence = outboundSeq;
            _lastReceivedSequence = lastReceivedSeq;
            _hasEverConnected = true;
            Volatile.Write(ref _lastReceivedTick, Environment.TickCount64);
            SetConnectionState(ClientConnectionState.Connected, connected: true);

            // Bağlantı ve oturum anahtarı hazır: kimliği HMAC-SHA256 ile bildir ve yerel hesapları eşitle
            await SendStudentIdentityAsync().ConfigureAwait(false);
            await SyncAllLocalStudentsAsync().ConfigureAwait(false);

            // Arka plan dinleme döngüsü beklemedeyse hemen uyandır ki ListenServerAsync gecikmeden başlasın
            SignalAutoLoopWake();
        }
        catch
        {
            try { sslStream?.Dispose(); } catch { }
            try { client.Dispose(); } catch { }
            throw;
        }
    }

    private async Task<(bool Success, string SessionToken, string AuthenticatedUsername, long OutboundSequence, long LastReceivedSequence)>
        AuthenticateStudentSessionAsync(
            StreamWriter writer,
            StreamReader reader,
            string username,
            UserSyncDto localDto,
            long outboundSeq,
            long lastReceivedSeq,
            CancellationToken ct)
    {
        async Task<LoginResponseDto?> AskAsync(string hash)
        {
            string line = NetworkProtocol.SerializeLine(
                NetworkMessageType.GirisIstegi,
                new LoginRequestDto { Username = username.Trim(), PasswordHash = hash },
                hmacKey: null,
                sessionToken: null,
                sequenceNumber: ++outboundSeq);
            await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
            await writer.FlushAsync(ct).ConfigureAwait(false);

            while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } reply)
            {
                if (NetworkProtocol.TryDeserializeAndVerify(
                        reply,
                        out var msg,
                        out _,
                        hmacKey: null,
                        minExpectedSequenceNumber: lastReceivedSeq + 1) &&
                    msg != null)
                {
                    lastReceivedSeq = msg.SequenceNumber;
                    if (msg.Type == NetworkMessageType.GirisYaniti)
                        return NetworkProtocol.DeserializePayload<LoginResponseDto>(msg.Payload);
                }
            }
            return null;
        }

        var challenge = await AskAsync("").ConfigureAwait(false);
        if (string.IsNullOrEmpty(challenge?.Salt))
            return (false, "", "", outboundSeq, lastReceivedSeq);

        string computedHash = "";
        if (!string.IsNullOrEmpty(_sessionPassword) &&
            string.Equals(_sessionUsername, username.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            computedHash = PasswordHasher.HashWithSalt(_sessionPassword, challenge.Salt);
        }
        else if (!string.IsNullOrEmpty(localDto.PasswordHash) &&
                 string.Equals(localDto.PasswordSalt, challenge.Salt, StringComparison.Ordinal))
        {
            computedHash = localDto.PasswordHash;
        }

        if (string.IsNullOrEmpty(computedHash))
            return (false, "", "", outboundSeq, lastReceivedSeq);

        var result = await AskAsync(computedHash).ConfigureAwait(false);
        if (result is { Success: true } && !string.IsNullOrEmpty(result.SessionToken))
            return (true, result.SessionToken, result.User?.Username ?? username.Trim(), outboundSeq, lastReceivedSeq);

        return (false, "", "", outboundSeq, lastReceivedSeq);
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
    /// Doğrulanmış oturum üzerinde öğrencinin Ad Soyad, Öğrenci No ve ClientId bilgisini sunucuya bildirir.
    /// </summary>
    public async Task SendStudentIdentityAsync()
    {
        if (!_isConnected || string.IsNullOrEmpty(_sessionToken) || AppServices.CurrentUser is not { Role: UserRole.Student } u)
            return;

        try
        {
            var identity = new StudentIdentityDto
            {
                StudentId = u.Id,
                FullName = u.FullName,
                StudentNumber = u.StudentNumber,
                Username = string.IsNullOrEmpty(_authenticatedUsername) ? u.Username : _authenticatedUsername,
                ClientId = ClientId
            };

            await SendAsync(CreateOutgoingMessage(NetworkMessageType.OgrenciTanit, identity)).ConfigureAwait(false);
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

                await SendAsync(CreateOutgoingMessage(NetworkMessageType.KullaniciSenkronize, student)).ConfigureAwait(false);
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
                await SendAsync(CreateOutgoingMessage(NetworkMessageType.KullaniciSenkronize, dto)).ConfigureAwait(false);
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
            using var timeoutCts = new CancellationTokenSource(5000);
            await tempClient.ConnectAsync(server.Host, server.Port, timeoutCts.Token).ConfigureAwait(false);
            tempClient.NoDelay = true;

            using var sslStream = await AuthenticateSslClientAsync(tempClient, timeoutCts.Token).ConfigureAwait(false);
            using var writer = new StreamWriter(sslStream, Utf8NoBom, StreamBufferSize, leaveOpen: true)
            {
                AutoFlush = true
            };
            string line = NetworkProtocol.SerializeLine(NetworkMessageType.KullaniciSenkronize, dto);
            await writer.WriteLineAsync(line.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await writer.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            await TryShutdownGracefullyAsync(sslStream, tempClient, drainPeer: true).ConfigureAwait(false);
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
    /// Hesabını başka bir bilgisayarda açmış öğrencinin girişini eğitmen sunucusunda TLS üzerinden doğrular
    /// ve hesabı bu bilgisayara kaydeder; ardından normal yerel giriş yapılabilir.
    /// </summary>
    public async Task<bool> TryImportAccountAsync(string username, string password)
    {
        if (await FindServerAsync().ConfigureAwait(false) is not { } server)
            return false;

        try
        {
            using var tempClient = new TcpClient();
            using var cts = new CancellationTokenSource(HandshakeAndAuthTimeoutMs);
            await tempClient.ConnectAsync(server.Host, server.Port, cts.Token).ConfigureAwait(false);
            tempClient.NoDelay = true;

            using var sslStream = await AuthenticateSslClientAsync(tempClient, cts.Token).ConfigureAwait(false);
            using var writer = new StreamWriter(sslStream, Utf8NoBom, StreamBufferSize, leaveOpen: true) { AutoFlush = true };
            using var reader = new StreamReader(sslStream, Utf8NoBom, false, StreamBufferSize, leaveOpen: true);

            long tempOutboundSeq = 0;
            long tempLastRecvSeq = 0;

            async Task<LoginResponseDto?> Ask(string hash)
            {
                string line = NetworkProtocol.SerializeLine(
                    NetworkMessageType.GirisIstegi,
                    new LoginRequestDto { Username = username.Trim(), PasswordHash = hash },
                    hmacKey: null,
                    sessionToken: null,
                    sequenceNumber: ++tempOutboundSeq);
                await writer.WriteLineAsync(line.AsMemory(), cts.Token).ConfigureAwait(false);
                await writer.FlushAsync(cts.Token).ConfigureAwait(false);

                while (await reader.ReadLineAsync(cts.Token).ConfigureAwait(false) is { } reply)
                {
                    if (NetworkProtocol.TryDeserializeAndVerify(
                            reply,
                            out var msg,
                            out _,
                            hmacKey: null,
                            minExpectedSequenceNumber: tempLastRecvSeq + 1) &&
                        msg != null)
                    {
                        tempLastRecvSeq = msg.SequenceNumber;
                        if (msg.Type == NetworkMessageType.GirisYaniti)
                            return NetworkProtocol.DeserializePayload<LoginResponseDto>(msg.Payload);
                    }
                }
                return null;
            }

            var challenge = await Ask("").ConfigureAwait(false);
            if (string.IsNullOrEmpty(challenge?.Salt))
            {
                await TryShutdownGracefullyAsync(sslStream, tempClient, drainPeer: true).ConfigureAwait(false);
                return false;
            }

            var result = await Ask(PasswordHasher.HashWithSalt(password, challenge.Salt)).ConfigureAwait(false);
            await TryShutdownGracefullyAsync(sslStream, tempClient, drainPeer: true).ConfigureAwait(false);
            return result is { Success: true, User: not null } && SqliteAuthService.UpsertSyncedUser(result.User);
        }
        catch
        {
            return false;
        }
    }

    private static async Task TryShutdownGracefullyAsync(SslStream? sslStream, TcpClient? client, bool drainPeer = false)
    {
        if (sslStream != null)
        {
            try
            {
                if (sslStream.CanWrite && (client?.Connected ?? false))
                {
                    using var cts = new CancellationTokenSource(300);
                    await sslStream.ShutdownAsync().WaitAsync(cts.Token).ConfigureAwait(false);
                }
            }
            catch { }
        }

        if (client != null)
        {
            try
            {
                if (client.Connected)
                    client.Client.Shutdown(SocketShutdown.Send);
            }
            catch { }
        }

        // Geçici bağlantılarda (eşzamanlı okuyucu yokken) karşı tarafın close_notify/FIN paketini kısa süre bekle;
        // okunmamış veri varken closesocket() çağrılırsa Windows TCP RST gönderip sunucuda IOException üretir.
        if (drainPeer && sslStream != null && sslStream.CanRead && (client?.Connected ?? false))
        {
            try
            {
                using var drainCts = new CancellationTokenSource(150);
                byte[] drainBuf = new byte[256];
                while (await sslStream.ReadAsync(drainBuf, drainCts.Token).ConfigureAwait(false) > 0)
                {
                }
            }
            catch { }
        }
    }

    private void CloseCurrentConnection()
    {
        var oldConnCts = Interlocked.Exchange(ref _connCts, null);
        var oldClient = Interlocked.Exchange(ref _client, null);
        var oldSsl = Interlocked.Exchange(ref _sslStream, null);
        var oldReader = Interlocked.Exchange(ref _reader, null);
        _writer = null;
        _sessionToken = "";
        _authenticatedUsername = "";
        _outboundSequence = 0;
        _lastReceivedSequence = 0;

        try { oldConnCts?.Cancel(); } catch { }

        foreach (var kv in _ackWaiters)
        {
            if (_ackWaiters.TryRemove(kv.Key, out var waiter))
                waiter.TrySetResult(new SubmissionAckResult(false, false, "Bağlantı kapandı.", null));
        }

        if (oldSsl == null && oldClient == null && oldReader == null)
            return;

        // Sunucu tarafında TCP RST / "bağlantı zorla kapatıldı" hatası oluşmaması için
        // kısa ve UI thread'ini kilitlemeyen zarif TLS close_notify + FIN kapanışı uygula
        try
        {
            Task.Run(async () =>
            {
                bool acquired = false;
                try { acquired = await _writeLock.WaitAsync(200).ConfigureAwait(false); } catch { }
                try
                {
                    await TryShutdownGracefullyAsync(oldSsl, oldClient).ConfigureAwait(false);
                }
                finally
                {
                    if (acquired)
                    {
                        try { _writeLock.Release(); } catch { }
                    }

                    try { oldReader?.Dispose(); } catch { }
                    try { oldSsl?.Dispose(); } catch { }
                    try { oldClient?.Close(); } catch { }
                    try { oldClient?.Dispose(); } catch { }
                }
            }).Wait(400);
        }
        catch { }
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
                var activeReader = _reader;
                if (activeClient != null && activeReader != null)
                {
                    try
                    {
                        await ListenServerAsync(activeClient, activeReader, ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (OperationCanceledException)
                    {
                        // Mevcut bağlantı yenilenmek üzere kapatıldı; yeniden bağlanma döngüsü sürer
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

    private async Task ListenServerAsync(TcpClient client, StreamReader reader, CancellationToken ct)
    {
        var activeConnToken = _connCts?.Token ?? CancellationToken.None;
        using var connCts = CancellationTokenSource.CreateLinkedTokenSource(ct, activeConnToken);
        var listenToken = connCts.Token;
        _ = PingLoopAsync(client, listenToken);
        // Dinleme döngüsü aktifken kuyruktaki gönderimleri arka planda (gerçek ACK bekleyerek) ilet
        _ = Task.Run(TryFlushPendingSafeAsync, listenToken);

        try
        {
            while (!listenToken.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(listenToken).ConfigureAwait(false);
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
        string? hmacKey = string.IsNullOrEmpty(_sessionToken) ? null : _sessionToken;
        if (!NetworkProtocol.TryDeserializeAndVerify(
                line,
                out var message,
                out var error,
                hmacKey,
                minExpectedSequenceNumber: _lastReceivedSequence + 1) || message == null)
        {
            AppServices.Logs.Log($"İstemci bozuk/doğrulanamayan mesajı yok saydı: {error}");
            return;
        }

        _lastReceivedSequence = message.SequenceNumber;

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

                if (receipt != null && !string.IsNullOrWhiteSpace(receipt.VerifiedChecksum))
                {
                    var key = (receipt.ExamId, receipt.VerifiedChecksum.Trim().ToUpperInvariant());
                    if (_ackWaiters.TryRemove(key, out var waiter))
                    {
                        waiter.TrySetResult(new SubmissionAckResult(true, false, "", receipt));
                    }
                }

                SubmissionReceiptReceived?.Invoke(receipt);
                SubmissionAccepted?.Invoke();
                break;

            case NetworkMessageType.CevapReddedildi:
                string rejectReason = string.IsNullOrWhiteSpace(message.Payload)
                    ? "Sınav gönderimi sunucu tarafından reddedildi."
                    : message.Payload;

                foreach (var kv in _ackWaiters)
                {
                    if (_ackWaiters.TryRemove(kv.Key, out var waiter))
                    {
                        waiter.TrySetResult(new SubmissionAckResult(false, true, rejectReason, null));
                    }
                }

                SubmissionRejected?.Invoke(rejectReason);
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

                await SendAsync(CreateOutgoingMessage(NetworkMessageType.BaglantiKontrol, "ping")).ConfigureAwait(false);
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

    private NetworkMessage CreateOutgoingMessage<T>(NetworkMessageType type, T data)
    {
        string? token = string.IsNullOrEmpty(_sessionToken) ? null : _sessionToken;
        return NetworkProtocol.CreateMessage(type, data, token, token);
    }

    private NetworkMessage CreateOutgoingMessage(NetworkMessageType type, string payload)
    {
        string? token = string.IsNullOrEmpty(_sessionToken) ? null : _sessionToken;
        return NetworkProtocol.CreateMessage(type, payload, token, token);
    }

    private async Task SendAsync(NetworkMessage msg, Action<string>? beforeWriteWithChecksum = null)
    {
        if (_writer == null || !_isConnected)
            throw new IOException("Sunucu bağlantısı yok.");

        using var timeoutCts = new CancellationTokenSource(5000);
        await _writeLock.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        try
        {
            var writer = _writer;
            var ssl = _sslStream;
            if (writer == null || ssl == null || !_isConnected || !ssl.CanWrite)
                throw new IOException("Sunucu bağlantısı yok.");

            string? token = string.IsNullOrEmpty(_sessionToken) ? null : _sessionToken;
            if (string.IsNullOrEmpty(msg.SessionToken) && token != null)
                msg.SessionToken = token;

            // Sıra numarası, zaman damgası ve HMAC imzası tel sırasıyla birebir örtüşmesi için _writeLock içinde üretilir
            long seq = ++_outboundSequence;
            long ts = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            msg.SequenceNumber = seq;
            msg.TimestampUtcMs = ts;
            string signedContent = NetworkProtocol.BuildSignedContent(msg.Type, ts, seq, msg.Payload);
            msg.Checksum = NetworkProtocol.ComputeChecksumHex(signedContent, token);

            beforeWriteWithChecksum?.Invoke(msg.Checksum);

            string jsonLine = NetworkProtocol.SerializeLine(msg, token);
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
    /// sonuçlarını sunucuya TLS + HMAC-SHA256 korumalı şekilde iletir.
    /// </summary>
    public async Task<bool> SendCodeEvaluationAsync(CodeEvaluationTransferDto dto)
    {
        if (!_isConnected || string.IsNullOrEmpty(_sessionToken))
            return false;

        try
        {
            if (dto.EvaluatedAtUtcMs <= 0)
                dto.EvaluatedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

            await SendAsync(CreateOutgoingMessage(NetworkMessageType.KodSonucuGonder, dto)).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Gönderimi TLS + HMAC-SHA256 + SessionToken ile iletir ve sunucudan eşleşen
    /// <c>(ExamId, VerifiedChecksum)</c> içeren <see cref="NetworkMessageType.CevapAlindi"/> makbuzunu bekler.
    /// Belirtilen sürede ACK gelmezse veya bağlantı koparsa gönderim kalıcı kuyruğa alınır ve
    /// <see cref="SubmissionAckStatus.QueuedOffline"/> döner.
    /// </summary>
    public async Task<(SubmissionAckStatus Status, string Reason, SubmissionReceiptDto? Receipt)> SubmitWithAckAsync(
        Submission submission,
        int ackTimeoutMs = DefaultAckTimeoutMs)
    {
        if (!string.IsNullOrEmpty(_authenticatedUsername))
            submission.StudentUsername = _authenticatedUsername;

        if (!_isConnected || string.IsNullOrEmpty(_sessionToken))
        {
            EnqueuePending(submission);
            StartAutoConnect();
            return (SubmissionAckStatus.QueuedOffline, "Sunucu bağlantısı veya oturum doğrulaması yok.", null);
        }

        var (outcome, reason, receipt) = await SendAndAwaitAckAsync(submission, ackTimeoutMs).ConfigureAwait(false);
        if (outcome == SubmissionAckStatus.QueuedOffline)
        {
            EnqueuePending(submission);
            CloseCurrentConnection();
            SetConnectionState(ClientConnectionState.Reconnecting, connected: false);
            StartAutoConnect();
        }

        return (outcome, reason, receipt);
    }

    private async Task<(SubmissionAckStatus Status, string Reason, SubmissionReceiptDto? Receipt)> SendAndAwaitAckAsync(
        Submission submission,
        int ackTimeoutMs)
    {
        var msg = CreateOutgoingMessage(NetworkMessageType.CevapGonder, submission);
        var waiter = new TaskCompletionSource<SubmissionAckResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        (int ExamId, string Checksum)? registeredKey = null;
        string sentChecksum = "";

        try
        {
            await SendAsync(msg, checksum =>
            {
                sentChecksum = checksum;
                var key = (submission.ExamId, checksum.Trim().ToUpperInvariant());
                registeredKey = key;
                _ackWaiters[key] = waiter;
            }).ConfigureAwait(false);

            var completed = await Task.WhenAny(waiter.Task, Task.Delay(ackTimeoutMs)).ConfigureAwait(false);
            if (completed == waiter.Task)
            {
                var ack = await waiter.Task.ConfigureAwait(false);
                if (ack.Accepted && ack.Receipt != null &&
                    ack.Receipt.ExamId == submission.ExamId &&
                    NetworkProtocol.FixedTimeEqualsIgnoreCase(ack.Receipt.VerifiedChecksum, sentChecksum))
                {
                    return (SubmissionAckStatus.Accepted, "", ack.Receipt);
                }

                if (ack.Rejected)
                {
                    return (SubmissionAckStatus.Rejected, ack.Reason, null);
                }
            }

            // Süre içinde eşleşen (ExamId, VerifiedChecksum) ACK gelmedi: teslim edildi sayılmaz!
            return (SubmissionAckStatus.QueuedOffline, "Sunucudan teslim onayı (ACK) zamanında alınamadı.", null);
        }
        catch (Exception ex)
        {
            return (SubmissionAckStatus.QueuedOffline, ex.Message, null);
        }
        finally
        {
            if (registeredKey.HasValue)
                _ackWaiters.TryRemove(registeredKey.Value, out _);
        }
    }

    /// <summary>
    /// true  = sunucudan eşleşen ExamId + VerifiedChecksum içeren CevapAlindi makbuzu alındı.
    /// false = bağlantı yok/koptu veya ACK gelmedi (kuyruğa alındı) ya da sunucu reddetti.
    /// </summary>
    public async Task<bool> SubmitAsync(Submission submission)
    {
        var (status, _, _) = await SubmitWithAckAsync(submission, DefaultAckTimeoutMs).ConfigureAwait(false);
        return status == SubmissionAckStatus.Accepted;
    }

    Task INetworkClient.SubmitAsync(Submission submission) => SubmitAsync(submission);

    private void EnqueuePending(Submission submission)
    {
        List<Submission> snapshot;
        int count;
        lock (_pendingLock)
        {
            // Aynı öğrenci aynı sınavı kuyrukta tekrar bekletiyorsa son halini tut
            int existingIdx = _pending.FindIndex(x =>
                x.ExamId == submission.ExamId &&
                ((!string.IsNullOrWhiteSpace(x.StudentUsername) && !string.IsNullOrWhiteSpace(submission.StudentUsername) &&
                  string.Equals(x.StudentUsername, submission.StudentUsername, StringComparison.OrdinalIgnoreCase)) ||
                 x.StudentId == submission.StudentId));

            if (existingIdx >= 0)
                _pending[existingIdx] = submission;
            else
                _pending.Add(submission);

            count = _pending.Count;
            snapshot = _pending.ToList();
        }
        SavePendingToDisk(snapshot);
        PendingCountChanged?.Invoke(count);
    }

    private void LoadPendingFromDisk()
    {
        try
        {
            if (!File.Exists(PendingQueueFilePath))
                return;

            string json;
            lock (_diskQueueLock)
            {
                if (!File.Exists(PendingQueueFilePath))
                    return;
                json = File.ReadAllText(PendingQueueFilePath, Utf8NoBom);
            }

            var loaded = JsonSerializer.Deserialize<List<Submission>>(json, NetworkProtocol.JsonOptions);
            if (loaded == null || loaded.Count == 0)
                return;

            lock (_pendingLock)
            {
                _pending.Clear();
                _pending.AddRange(loaded);
            }
            AppServices.Logs.Log($"Diskteki kalıcı kuyruktan {loaded.Count} bekleyen sınav gönderimi yüklendi.");
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Kalıcı teslim kuyruğu okunurken uyarı: {ex.Message}");
        }
    }

    private void SavePendingToDisk(List<Submission> snapshot)
    {
        lock (_diskQueueLock)
        {
            try
            {
                string? dir = Path.GetDirectoryName(PendingQueueFilePath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                if (snapshot.Count == 0)
                {
                    if (File.Exists(PendingQueueFilePath))
                        File.Delete(PendingQueueFilePath);
                    return;
                }

                string tempPath = PendingQueueFilePath + $".{Guid.NewGuid():N}.tmp";
                string json = JsonSerializer.Serialize(snapshot, NetworkProtocol.JsonOptions);
                File.WriteAllText(tempPath, json, Utf8NoBom);
                File.Move(tempPath, PendingQueueFilePath, overwrite: true);
            }
            catch (Exception ex)
            {
                AppServices.Logs.Log($"Kalıcı teslim kuyruğu diske yazılamadı: {ex.Message}");
            }
        }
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
        await _flushLock.WaitAsync().ConfigureAwait(false);
        try
        {
            int index = 0;
            while (_isConnected && !string.IsNullOrEmpty(_sessionToken))
            {
                Submission? next;
                lock (_pendingLock)
                {
                    if (index >= _pending.Count)
                        return;

                    next = _pending[index];
                }

                // Diskten yüklenen başka bir öğrenciye ait gönderim varsa bu oturumla göndermeden koru
                if (!string.IsNullOrWhiteSpace(next.StudentUsername) &&
                    !string.IsNullOrEmpty(_authenticatedUsername) &&
                    !string.Equals(next.StudentUsername.Trim(), _authenticatedUsername, StringComparison.OrdinalIgnoreCase))
                {
                    index++;
                    continue;
                }

                if (!string.IsNullOrEmpty(_authenticatedUsername))
                    next.StudentUsername = _authenticatedUsername;

                var (status, reason, _) = await SendAndAwaitAckAsync(next, FlushAckTimeoutMs).ConfigureAwait(false);

                if (status == SubmissionAckStatus.Accepted)
                {
                    List<Submission> snapshot;
                    int remainingCount;
                    lock (_pendingLock)
                    {
                        int removeIdx = _pending.FindIndex(x => ReferenceEquals(x, next));
                        if (removeIdx >= 0)
                            _pending.RemoveAt(removeIdx);
                        remainingCount = _pending.Count;
                        snapshot = _pending.ToList();
                    }
                    SavePendingToDisk(snapshot);
                    PendingCountChanged?.Invoke(remainingCount);
                    AppServices.Logs.Log($"Kuyrukta bekleyen sınav gönderimi doğrulanan ACK ile sunucuya iletildi (Sınav #{next.ExamId}).");
                }
                else if (status == SubmissionAckStatus.Rejected)
                {
                    List<Submission> snapshot;
                    int remainingCount;
                    lock (_pendingLock)
                    {
                        int removeIdx = _pending.FindIndex(x => ReferenceEquals(x, next));
                        if (removeIdx >= 0)
                            _pending.RemoveAt(removeIdx);
                        remainingCount = _pending.Count;
                        snapshot = _pending.ToList();
                    }
                    SavePendingToDisk(snapshot);
                    PendingCountChanged?.Invoke(remainingCount);
                    AppServices.Logs.Log($"Kuyruktaki gönderim sunucu tarafından reddedildi (Sınav #{next.ExamId}): {reason}");
                }
                else
                {
                    // ACK alınamadı: öğe bellekten ve diskten SİLİNMEZ; bağlantı yenilenip tekrar denenir
                    AppServices.Logs.Log($"Kuyruktaki gönderim için sunucu onayı (ACK) alınamadı (Sınav #{next.ExamId}); kalıcı kuyrukta korunuyor.");
                    CloseCurrentConnection();
                    return;
                }
            }
        }
        finally
        {
            _flushLock.Release();
        }
    }
}
