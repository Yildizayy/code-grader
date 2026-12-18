using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Network;

/// <summary>
/// Bağlı bir öğrenciyi temsil eder. Her istemci için TLS (SslStream) üzerinde tek bir UTF-8 writer tutulur
/// ve eşzamanlı yazma çakışmasını önlemek için tüm yazma işlemleri <see cref="_writeLock"/> ile korunur.
/// </summary>
internal sealed class ClientConnection
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private const int StreamBufferSize = 64 * 1024;
    private const int SendTimeoutMs = 5000;

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly CancellationTokenSource _connCts = new();
    private long _lastSeenTick = Environment.TickCount64;
    private long _outboundSequence;
    private int _closed;

    public TcpClient Client { get; }
    public SslStream Stream { get; }
    public StreamWriter Writer { get; }
    public string Endpoint { get; }
    public bool IsClosed => Volatile.Read(ref _closed) != 0;
    public CancellationToken ConnectionToken => _connCts.Token;

    public int StudentId { get; set; }
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public string Username { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string IpAddress { get; } = "";
    public bool IsAuthenticated { get; set; }
    public string AuthenticatedUsername { get; set; } = "";
    public string SessionToken { get; set; } = "";
    public bool InitialExamsSent { get; set; }
    public long LastReceivedSequence { get; set; }
    public DateTime ConnectedAt { get; } = DateTime.Now;
    public bool HasSubmitted { get; set; }

    public ClientConnection(TcpClient client, SslStream sslStream)
    {
        Client = client;
        Stream = sslStream;
        Writer = new StreamWriter(sslStream, Utf8NoBom, StreamBufferSize, leaveOpen: true)
        {
            AutoFlush = true
        };

        try { Endpoint = client.Client.RemoteEndPoint?.ToString() ?? "?"; }
        catch { Endpoint = "?"; }

        try { IpAddress = (client.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? ""; }
        catch { /* soket hemen kapandıysa adres boş kalır */ }
    }

    public long LastSeenTick => Volatile.Read(ref _lastSeenTick);

    public void Touch() => Volatile.Write(ref _lastSeenTick, Environment.TickCount64);

    /// <summary>
    /// Eşzamanlı çoklu gönderimlerde sıra numarasının tel sırasıyla birebir örtüşmesi için
    /// <see cref="_outboundSequence"/> artışı, HMAC imzası ve yazma işlemi aynı <see cref="_writeLock"/> içinde yapılır.
    /// Bağlantı zaten kapatıldıysa <see cref="ObjectDisposedException"/> üretmeden <c>false</c> döner.
    /// </summary>
    public async Task<bool> SendMessageAsync(
        NetworkMessageType type,
        string payload,
        string? hmacKey = null,
        string? sessionToken = null,
        CancellationToken cancellationToken = default)
    {
        if (IsClosed || !Client.Connected)
            return false;

        using var timeoutCts = new CancellationTokenSource(SendTimeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _connCts.Token, timeoutCts.Token);

        bool lockAcquired = false;
        try
        {
            await _writeLock.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            lockAcquired = true;

            if (IsClosed || !Client.Connected || !Stream.CanWrite)
                return false;

            long seq = ++_outboundSequence;
            string jsonLine = NetworkProtocol.SerializeLine(type, payload, hmacKey, sessionToken, seq);
            await Writer.WriteLineAsync(jsonLine.AsMemory(), linkedCts.Token).ConfigureAwait(false);
            await Writer.FlushAsync(linkedCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (IsClosed)
        {
            return false;
        }
        finally
        {
            if (lockAcquired)
                _writeLock.Release();
        }
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
            return;

        try { _connCts.Cancel(); } catch { }

        bool acquired = false;
        try { acquired = _writeLock.Wait(300); } catch { }

        try
        {
            try
            {
                if (Client.Connected)
                    Client.Client.Shutdown(SocketShutdown.Send);
            }
            catch { /* zaten kapalı */ }
            try { Stream.Dispose(); } catch { /* zaten kapalı */ }
            try { Client.Close(); } catch { /* zaten kapalı */ }
        }
        finally
        {
            if (acquired)
            {
                try { _writeLock.Release(); } catch { }
            }
        }
    }
}

/// <summary>
/// Sunucu tarafında tek bir aktif sınavın kesin zaman sınırlarını ve sonlandırılma durumunu tutar.
/// </summary>
internal sealed class ActiveExamSession
{
    public int ExamId { get; init; }
    public string Title { get; set; } = "";
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    public bool IsEnded { get; set; }
    public bool EndedByInstructor { get; set; }
    public bool AutoSubmitOnTimeout { get; set; } = true;
    public DateTime? EndedAtUtc { get; set; }
    public bool ExpirationBroadcasted { get; set; }
}

public class TcpNetworkServer : INetworkServer, IDisposable
{
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private const int StreamBufferSize = 64 * 1024;

    /// <summary>
    /// Süre bittiğinde veya eğitmen sınavı sonlandırdığında yoldaki otomatik teslim paketleri
    /// için tanınan kısa ağ geçiş toleransı. Bu süreden sonraki tüm gönderimler kesin reddedilir.
    /// </summary>
    private static readonly TimeSpan AutoSubmitGracePeriod = TimeSpan.FromSeconds(10);

    private const int ClientTimeoutMs = 20000;   // Bu süre sessiz kalan istemci kopmuş sayılır
    private const int MonitorIntervalMs = 5000;
    private const int TimeSyncIntervalMs = 2000; // Öğrenci sayaçları 2 sn'de bir sunucuyla senkronize edilir
    private const int TlsHandshakeTimeoutMs = 10000;
    private const int MaxFailedLogins = 5;
    private static readonly TimeSpan FailedLoginTtl = TimeSpan.FromSeconds(60);
    public const string ServerCertificateCn = "ProgLab-Server";

    // Başlangıçta bellekte yalnızca BİR KEZ üretilen self-signed TLS sunucu sertifikası
    private static readonly Lazy<X509Certificate2> SharedServerCertificate = new(CreateSelfSignedServerCertificate);

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private readonly LanDiscoveryResponder _discoveryResponder = new();
    private readonly List<ClientConnection> _clients = new();
    private readonly ConcurrentDictionary<int, ActiveExamSession> _activeExams = new();
    // Sunucu genelinde (IP + Username) bazlı brute-force sayacı: yeni TCP bağlantısıyla sıfırlanamaz, 60 sn sonra otomatik temizlenir
    private readonly ConcurrentDictionary<string, (int Count, DateTime LastUtc)> _failedLogins = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private volatile bool _isRunning;
    private int _port;

    public string ServerCertificateThumbprint => SharedServerCertificate.Value.Thumbprint;

    private static X509Certificate2 CreateSelfSignedServerCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={ServerCertificateCn}",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, // TLS Server Authentication
            critical: false));

        DateTimeOffset now = DateTimeOffset.UtcNow;
        using var rawCert = request.CreateSelfSigned(now.AddMinutes(-5), now.AddYears(1));
        // Windows Schannel üzerinde SslStream.AuthenticateAsServerAsync için PFX üzerinden anahtar saklama ile yüklenir
        byte[] pfxBytes = rawCert.Export(X509ContentType.Pfx);
        return new X509Certificate2(
            pfxBytes,
            (string?)null,
            X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    public event Action<Submission>? SubmissionReceived;
    public event Action<CodeEvaluationTransferDto>? CodeEvaluationReceived;
    public event Action<UserSyncDto>? UserSynced;
    public event Action<int>? ClientCountChanged;
    public event Action? ConnectedStudentsChanged;
    public event Action<bool>? ServerStateChanged;
    public event Action<int, string>? ExamAutoEnded;

    public bool IsRunning => _isRunning;
    public bool IsDiscoveryActive => _discoveryResponder.IsRunning;
    public int Port => _port;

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

        // TLS sertifikasını başlangıçta bellekte yalnızca bir kez oluştur ve doğrula
        var cert = SharedServerCertificate.Value;

        _port = port > 0 ? port : AppServices.DefaultPort;
        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Start();
        _cts = new CancellationTokenSource();
        _isRunning = true;

        // Aynı yerel ağdaki öğrencilerin IP girmeden sunucuyu bulabilmesi için UDP keşif servisini başlat
        _discoveryResponder.Start(_port, AppServices.DiscoveryPort);

        // Veritabanında zaten yayında olan aktif sınavların süre oturumlarını belleğe yükle
        RestorePublishedExamSessions();

        _ = AcceptClientsAsync(_cts.Token);
        _ = MonitorClientsAsync(_cts.Token);
        _ = TimerSyncLoopAsync(_cts.Token);

        AppServices.Logs.Log($"Eğitmen TLS/TCP sunucusu başlatıldı (Port: {_port}, Sertifika: {ServerCertificateCn} [{cert.Thumbprint[..Math.Min(12, cert.Thumbprint.Length)]}...], Otomatik Ağ Keşfi: Aktif).");
        ServerStateChanged?.Invoke(true);
        return Task.CompletedTask;
    }

    public void Stop()
    {
        if (!_isRunning) return;
        _isRunning = false;

        _discoveryResponder.Stop();
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); } catch { }

        List<ClientConnection> snapshot;
        lock (_lock)
        {
            snapshot = _clients.ToList();
            _clients.Clear();
        }

        foreach (var c in snapshot) c.Close();
        _activeExams.Clear();

        ClientCountChanged?.Invoke(0);
        ConnectedStudentsChanged?.Invoke();
        ServerStateChanged?.Invoke(false);
    }

    public void Dispose() => Stop();

    private void RestorePublishedExamSessions()
    {
        try
        {
            var published = AppServices.Exams.GetAll().Where(e => e.IsPublished).ToList();
            foreach (var exam in published)
            {
                if (_activeExams.ContainsKey(exam.Id))
                    continue;

                var remaining = exam.CalculateRemainingTime(DateTime.Now);
                var nowUtc = DateTime.UtcNow;
                bool expired = remaining <= TimeSpan.Zero;

                _activeExams[exam.Id] = new ActiveExamSession
                {
                    ExamId = exam.Id,
                    Title = exam.Title,
                    StartUtc = nowUtc,
                    EndUtc = expired ? nowUtc : nowUtc.Add(remaining),
                    IsEnded = expired,
                    EndedByInstructor = false,
                    AutoSubmitOnTimeout = exam.AutoSubmitOnTimeout,
                    EndedAtUtc = expired ? nowUtc : null,
                    ExpirationBroadcasted = expired
                };
            }
        }
        catch
        {
            // Başlangıçta DB okuma uyarısı sunucunun açılmasını engellemesin
        }
    }

    // ------------------------------------------------------------------
    // Bağlantı kabul
    // ------------------------------------------------------------------

    private async Task AcceptClientsAsync(CancellationToken ct)
    {
        while (_isRunning && !ct.IsCancellationRequested && _listener != null)
        {
            try
            {
                var tcp = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                tcp.NoDelay = true;

                // TLS el sıkışması kabul döngüsünü bloklamasın diye her istemci bağımsız Task içinde işlenir
                _ = AcceptAndHandleClientAsync(tcp, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) when (!_isRunning) { break; }
            catch (Exception ex)
            {
                if (!_isRunning) break;
                AppServices.Logs.Log($"Bağlantı kabul hatası: {ex.Message}");
                try { await Task.Delay(500, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    private async Task AcceptAndHandleClientAsync(TcpClient tcp, CancellationToken ct)
    {
        string remoteEndpoint = "?";
        try { remoteEndpoint = tcp.Client.RemoteEndPoint?.ToString() ?? "?"; } catch { }

        SslStream? sslStream = null;
        try
        {
            sslStream = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            using var handshakeCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            handshakeCts.CancelAfter(TlsHandshakeTimeoutMs);

            var authOptions = new SslServerAuthenticationOptions
            {
                ServerCertificate = SharedServerCertificate.Value,
                ClientCertificateRequired = false,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck
            };

            await sslStream.AuthenticateAsServerAsync(authOptions, handshakeCts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { sslStream?.Dispose(); } catch { }
            try { tcp.Close(); } catch { }
            if (_isRunning && !ct.IsCancellationRequested && ex is not OperationCanceledException)
                AppServices.Logs.Log($"TLS el sıkışması başarısız ({remoteEndpoint}): {ex.Message}");
            return;
        }

        var conn = new ClientConnection(tcp, sslStream);
        int count;
        lock (_lock)
        {
            _clients.Add(conn);
            count = _clients.Count;
        }

        AppServices.Logs.Log($"İstemci TLS ile bağlandı ({conn.Endpoint}, {sslStream.SslProtocol}).");
        ClientCountChanged?.Invoke(count);
        ConnectedStudentsChanged?.Invoke();

        await HandleClientAsync(conn, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // İstemci dinleme
    // ------------------------------------------------------------------

    private async Task HandleClientAsync(ClientConnection conn, CancellationToken ct)
    {
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct, conn.ConnectionToken);
        var readToken = readCts.Token;

        try
        {
            using var reader = new StreamReader(conn.Stream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, StreamBufferSize, leaveOpen: true);

            while (_isRunning && !readToken.IsCancellationRequested && !conn.IsClosed && conn.Client.Connected)
            {
                string? line = await reader.ReadLineAsync(readToken).ConfigureAwait(false);
                if (line == null) break;       // Karşı taraf bağlantıyı kapattı
                conn.Touch();
                if (line.Length == 0) continue; // Boş satır bağlantıyı kapatmasın

                try
                {
                    await ProcessMessageAsync(conn, line, readToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not IOException and not ObjectDisposedException and not OperationCanceledException)
                {
                    AppServices.Logs.Log($"Mesaj işlenirken hata ({conn.Endpoint}): {ex.Message}");
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { /* Öğrenci bağlantıyı aniden kapattı */ }
        catch (ObjectDisposedException) { /* Soket kapatıldı */ }
        catch (SocketException) { }
        finally
        {
            RemoveClient(conn);
        }
    }

    private async Task ProcessMessageAsync(ClientConnection conn, string line, CancellationToken ct)
    {
        string? hmacKey = conn.IsAuthenticated ? conn.SessionToken : null;
        if (!NetworkProtocol.TryDeserializeAndVerify(
                line,
                out var message,
                out var error,
                hmacKey,
                minExpectedSequenceNumber: conn.LastReceivedSequence + 1) || message == null)
        {
            AppServices.Logs.Log($"Geçersiz/bozuk mesaj reddedildi ({conn.Endpoint}): {error}");
            if (line.Contains("\"Type\":1", StringComparison.Ordinal) || line.Contains("CevapGonder", StringComparison.OrdinalIgnoreCase))
            {
                await SendAsync(conn, NetworkMessageType.CevapReddedildi, $"Gönderim bütünlüğü doğrulanamadı: {error}").ConfigureAwait(false);
            }
            return;
        }

        conn.LastReceivedSequence = message.SequenceNumber;

        switch (message.Type)
        {
            case NetworkMessageType.BaglantiKontrol:
                // Ping geldi -> Pong dön
                await SendAsync(conn, NetworkMessageType.BaglantiKontrol, "pong").ConfigureAwait(false);
                break;

            case NetworkMessageType.OgrenciTanit:
                await HandleStudentIdentityAsync(conn, message.Payload, ct).ConfigureAwait(false);
                break;

            case NetworkMessageType.CevapGonder:
                await HandleSubmissionAsync(conn, message).ConfigureAwait(false);
                break;

            case NetworkMessageType.KodSonucuGonder:
                HandleCodeEvaluationTransfer(conn, message.Payload);
                break;

            case NetworkMessageType.KullaniciSenkronize:
                HandleUserSync(conn, message.Payload);
                break;

            case NetworkMessageType.GirisIstegi:
                await HandleLoginAsync(conn, message.Payload).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>
    /// Öğrenci kimliğini sunucu veritabanına göre doğrular ve başarılıysa bağlantıya tekil <c>SessionToken</c> atar.
    /// Başarısız denemeler sunucu genelinde (IP + Username) çifti bazlı sayılır; 60 sn sonra otomatik sıfırlanır.
    /// </summary>
    private async Task HandleLoginAsync(ClientConnection conn, string payload)
    {
        DateTime nowUtc = DateTime.UtcNow;
        CleanupExpiredFailedLogins(nowUtc);

        var request = NetworkProtocol.DeserializePayload<LoginRequestDto>(payload);
        string username = (request?.Username ?? "").Trim();
        string attemptKey = $"{conn.IpAddress}|{username.ToLowerInvariant()}";

        var response = new LoginResponseDto();
        if (string.IsNullOrEmpty(username))
        {
            response.Error = "Kullanıcı adı boş olamaz.";
            await SendPreAuthAsync(conn, NetworkMessageType.GirisYaniti, response).ConfigureAwait(false);
            return;
        }

        if (_failedLogins.TryGetValue(attemptKey, out var failureEntry))
        {
            if (nowUtc - failureEntry.LastUtc >= FailedLoginTtl)
            {
                _failedLogins.TryRemove(attemptKey, out _);
            }
            else if (failureEntry.Count >= MaxFailedLogins)
            {
                int remainingSec = Math.Max(1, (int)Math.Ceiling((FailedLoginTtl - (nowUtc - failureEntry.LastUtc)).TotalSeconds));
                response.Error = $"Çok fazla başarısız giriş denemesi. Lütfen {remainingSec} saniye sonra tekrar deneyin.";
                AppServices.Logs.Log($"Brute-force koruması: '{username}' ({conn.IpAddress}) limiti aştı ({failureEntry.Count}/{MaxFailedLogins}, kalan {remainingSec} sn).");
                await SendPreAuthAsync(conn, NetworkMessageType.GirisYaniti, response).ConfigureAwait(false);
                return;
            }
        }

        var account = SqliteAuthService.GetUserSyncDtoByUsername(username);
        bool isStepOneChallenge = string.IsNullOrEmpty(request!.PasswordHash);
        UserSyncDto? authenticatedAccount = null;
        string? issuedToken = null;

        if (account is { Role: UserRole.Student } && account.PasswordSalt != "")
        {
            if (isStepOneChallenge)
            {
                response.Salt = account.PasswordSalt;
            }
            else if (CryptographicOperations.FixedTimeEquals(
                         Encoding.UTF8.GetBytes(request.PasswordHash), Encoding.UTF8.GetBytes(account.PasswordHash)))
            {
                _failedLogins.TryRemove(attemptKey, out _);

                issuedToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
                authenticatedAccount = account;

                response.Success = true;
                response.User = account;
                response.SessionToken = issuedToken;
            }
            else
            {
                int failures = RecordFailedLogin(attemptKey, nowUtc);
                response.Error = "Kullanıcı adı veya şifre hatalı.";
                AppServices.Logs.Log($"Ağ üzerinden başarısız giriş denemesi ({failures}/{MaxFailedLogins}): '{account.Username}' ({conn.IpAddress})");
            }
        }
        else if (!isStepOneChallenge)
        {
            int failures = RecordFailedLogin(attemptKey, nowUtc);
            response.Error = "Kullanıcı adı veya şifre hatalı.";
            AppServices.Logs.Log($"Ağ üzerinden başarısız giriş denemesi ({failures}/{MaxFailedLogins}): '{username}' ({conn.IpAddress})");
        }

        // GirisYaniti istemci henüz SessionToken'ı almadan gittiği için SHA-256 ile imzalanır;
        // IsAuthenticated bayrağı GirisYaniti gönderildikten sonra açılarak TimerSyncLoopAsync'in
        // araya girip erken HMAC paketi yollaması önlenir.
        await SendPreAuthAsync(conn, NetworkMessageType.GirisYaniti, response).ConfigureAwait(false);

        if (authenticatedAccount != null && !string.IsNullOrEmpty(issuedToken) && !conn.IsClosed)
        {
            conn.AuthenticatedUsername = authenticatedAccount.Username;
            conn.SessionToken = issuedToken;
            conn.Username = authenticatedAccount.Username;
            if (string.IsNullOrWhiteSpace(conn.FullName)) conn.FullName = authenticatedAccount.FullName;
            if (string.IsNullOrWhiteSpace(conn.StudentNumber)) conn.StudentNumber = authenticatedAccount.StudentNumber;
            conn.IsAuthenticated = true;
            AppServices.Logs.Log($"Öğrenci oturumu doğrulandı ve oturum anahtarı verildi: {authenticatedAccount.Username} ({conn.IpAddress})");
        }
    }

    private int RecordFailedLogin(string attemptKey, DateTime nowUtc)
    {
        var updated = _failedLogins.AddOrUpdate(
            attemptKey,
            _ => (1, nowUtc),
            (_, prev) => nowUtc - prev.LastUtc >= FailedLoginTtl
                ? (1, nowUtc)
                : (prev.Count + 1, nowUtc));
        return updated.Count;
    }

    private void CleanupExpiredFailedLogins(DateTime nowUtc)
    {
        foreach (var kv in _failedLogins)
        {
            if (nowUtc - kv.Value.LastUtc >= FailedLoginTtl)
                _failedLogins.TryRemove(kv.Key, out _);
        }
    }

    private void HandleUserSync(ClientConnection conn, string payload)
    {
        var dto = NetworkProtocol.DeserializePayload<UserSyncDto>(payload);
        if (dto == null) return;

        try
        {
            if (SqliteAuthService.UpsertSyncedUser(dto))
            {
                if (!conn.IsAuthenticated)
                {
                    if (string.IsNullOrWhiteSpace(conn.FullName) && !string.IsNullOrWhiteSpace(dto.FullName))
                        conn.FullName = dto.FullName.Trim();
                    if (string.IsNullOrWhiteSpace(conn.StudentNumber) && !string.IsNullOrWhiteSpace(dto.StudentNumber))
                        conn.StudentNumber = dto.StudentNumber.Trim();
                    if (string.IsNullOrWhiteSpace(conn.Username) && !string.IsNullOrWhiteSpace(dto.Username))
                        conn.Username = dto.Username.Trim();
                }

                AppServices.Logs.Log($"Kullanıcı ağ üzerinden senkronize edildi (Öğrenci): {dto.Username} - {dto.FullName}");
                UserSynced?.Invoke(dto);
                ConnectedStudentsChanged?.Invoke();
            }
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Kullanıcı senkronizasyon uyarısı: {ex.Message}");
        }
    }

    private async Task HandleStudentIdentityAsync(ClientConnection conn, string payload, CancellationToken ct)
    {
        var dto = NetworkProtocol.DeserializePayload<StudentIdentityDto>(payload);
        if (dto == null) return;

        if (!conn.IsAuthenticated || string.IsNullOrEmpty(conn.AuthenticatedUsername))
        {
            AppServices.Logs.Log($"Doğrulanmamış bağlantıdan OgrenciTanit reddedildi ({conn.Endpoint}).");
            return;
        }

        conn.StudentId = dto.StudentId;
        if (!string.IsNullOrWhiteSpace(dto.FullName))
            conn.FullName = dto.FullName.Trim();
        if (!string.IsNullOrWhiteSpace(dto.StudentNumber))
            conn.StudentNumber = dto.StudentNumber.Trim();
        // Oturum açmış kullanıcı adı istemci beyanıyla değiştirilemez
        conn.Username = conn.AuthenticatedUsername;
        conn.ClientId = dto.ClientId?.Trim() ?? "";

        // Aynı öğrenci anlık kopma sonrası hızlıca yeniden bağlandıysa eski yarı-açık bağlantısını temizle
        List<ClientConnection> staleDuplicates = new();
        lock (_lock)
        {
            foreach (var other in _clients)
            {
                if (ReferenceEquals(other, conn)) continue;

                // StudentId kullanılmaz: her bilgisayar kendi Id'sini ürettiği için iki farklı öğrencide aynı olabilir
                bool sameClient = conn.ClientId != ""
                    ? other.ClientId == conn.ClientId &&
                      string.Equals(other.AuthenticatedUsername, conn.AuthenticatedUsername, StringComparison.OrdinalIgnoreCase)
                    : conn.AuthenticatedUsername != "" && other.ClientId == "" && other.IpAddress == conn.IpAddress &&
                      string.Equals(other.AuthenticatedUsername, conn.AuthenticatedUsername, StringComparison.OrdinalIgnoreCase);
                if (sameClient)
                {
                    staleDuplicates.Add(other);
                }
            }

            foreach (var stale in staleDuplicates)
            {
                _clients.Remove(stale);
            }
        }

        foreach (var stale in staleDuplicates)
        {
            stale.Close();
        }

        RefreshSubmittedFlag(conn);
        foreach (int examId in RunningExamIds())
            SqliteAttendanceRepository.MarkPresent(examId, conn.Username, conn.FullName, conn.StudentNumber);

        string noLabel = string.IsNullOrWhiteSpace(conn.StudentNumber) ? "-" : conn.StudentNumber;
        AppServices.Logs.Log($"Doğrulanmış öğrenci ağa katıldı: {conn.FullName} ({conn.AuthenticatedUsername}, Öğrenci No: {noLabel}){RunningExamsTag()}");
        ClientCountChanged?.Invoke(ClientCount);
        ConnectedStudentsChanged?.Invoke();

        if (!conn.InitialExamsSent)
        {
            conn.InitialExamsSent = true;
            await SendCurrentExamsAndSyncAsync(conn, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Öğrencinin yayındaki sınavlardan birini teslim edip etmediğini yerel kayıtlardan bulur.</summary>
    private static void RefreshSubmittedFlag(ClientConnection conn)
    {
        try
        {
            int? localId = SqliteSubmissionRepository.FindLocalStudentId(conn.Username, conn.StudentNumber, conn.FullName);
            conn.HasSubmitted = localId != null &&
                AppServices.Exams.GetAll().Where(e => e.IsPublished && !e.IsExpired)
                    .Any(e => AppServices.Submissions.GetByExam(e.Id).Any(s => s.StudentId == localId));
        }
        catch { }
    }

    private void HandleCodeEvaluationTransfer(ClientConnection conn, string payload)
    {
        if (!conn.IsAuthenticated)
            return;

        var dto = NetworkProtocol.DeserializePayload<CodeEvaluationTransferDto>(payload);
        if (dto == null) return;

        if (string.IsNullOrWhiteSpace(dto.StudentName) && !string.IsNullOrWhiteSpace(conn.FullName))
            dto.StudentName = conn.FullName;

        string studentLabel = string.IsNullOrWhiteSpace(dto.StudentName) ? $"Öğrenci #{dto.StudentId}" : dto.StudentName;
        var ev = dto.Evaluation;
        string evalInfo = ev == null
            ? "Değerlendirme yok"
            : $"Derlendi={(ev.Compiled ? "Evet" : "Hayır")}, Test={ev.PassedTests}/{ev.TotalTests}, Zaman={ev.Complexity?.Time ?? "?"}, Bellek={ev.Complexity?.Space ?? "?"}" +
              (ev.PeakMemory.HasValue ? $", TepeBellek={ev.PeakMemory.Value}B" : "");

        AppServices.Logs.Log($"Kod değerlendirme verisi alındı: [Öğrenci: {studentLabel}] [Sınav #{dto.ExamId}] [Soru #{dto.QuestionId}] [Kod: {dto.Code?.Length ?? 0} karakter] [{evalInfo}]");
        CodeEvaluationReceived?.Invoke(dto);
    }

    private async Task HandleSubmissionAsync(ClientConnection conn, NetworkMessage rawMessage)
    {
        // ------------------------------------------------------------------
        // OTURUM VE TOKEN DOĞRULAMASI (kimlik taklidi / spoofing koruması)
        // ------------------------------------------------------------------
        if (!conn.IsAuthenticated ||
            string.IsNullOrEmpty(conn.SessionToken) ||
            !NetworkProtocol.FixedTimeEqualsIgnoreCase(rawMessage.SessionToken, conn.SessionToken))
        {
            AppServices.Logs.Log($"Yetkisiz sınav gönderimi reddedildi ({conn.Endpoint}): Geçersiz veya eksik oturum anahtarı.");
            await SendAsync(conn, NetworkMessageType.CevapReddedildi, "Oturum doğrulaması başarısız. Lütfen yeniden bağlanın.").ConfigureAwait(false);
            return;
        }

        var submission = NetworkProtocol.DeserializePayload<Submission>(rawMessage.Payload);
        if (submission == null)
        {
            await SendAsync(conn, NetworkMessageType.CevapReddedildi, "Cevap verisi okunamadı.").ConfigureAwait(false);
            return;
        }

        string submittedUsername = (submission.StudentUsername ?? "").Trim();
        if (string.IsNullOrWhiteSpace(submittedUsername) ||
            !string.Equals(submittedUsername, conn.AuthenticatedUsername, StringComparison.OrdinalIgnoreCase))
        {
            AppServices.Logs.Log(
                $"Kimlik uyuşmazlığı nedeniyle sınav gönderimi reddedildi ({conn.Endpoint}): " +
                $"Oturum='{conn.AuthenticatedUsername}', Gönderilen='{submittedUsername}'.");
            await SendAsync(conn, NetworkMessageType.CevapReddedildi, "Öğrenci kimliği aktif oturumla uyuşmuyor.").ConfigureAwait(false);
            return;
        }

        // ------------------------------------------------------------------
        // SUNUCU TARAFI KESİN SÜRE KONTROLÜ (istemci saatine güvenilmez)
        // ------------------------------------------------------------------
        var nowUtc = DateTime.UtcNow;
        if (TryGetSubmissionRejectionReason(submission.ExamId, nowUtc, out string rejectionReason))
        {
            string lateStudent = string.IsNullOrWhiteSpace(submission.StudentName) ? conn.FullName : submission.StudentName;
            AppServices.Logs.Log($"Geç sınav gönderimi reddedildi (Sunucu Süre Kontrolü): [Öğrenci: {lateStudent}] [Sınav #{submission.ExamId}] -> {rejectionReason}");
            if (IsExamOver(submission.ExamId, nowUtc)) // başlamamış sınava erken gönderim "geç kaldı" sayılmaz
                SqliteAttendanceRepository.MarkLate(submission.ExamId, submission.StudentUsername, lateStudent,
                    string.IsNullOrWhiteSpace(submission.StudentNumber) ? conn.StudentNumber : submission.StudentNumber);
            await SendAsync(conn, NetworkMessageType.CevapReddedildi, rejectionReason).ConfigureAwait(false);
            return;
        }

        // Sunucu saatini ve doğrulanmış oturum kimliğini esas al; istemciden gelen Evaluation/AnswerKey verisine güvenme
        submission.SubmittedAt = DateTime.Now;
        submission.StudentUsername = conn.AuthenticatedUsername;
        submission.Answers ??= new List<Answer>();
        int codingAnswerCount = 0;
        var clientSubmittedEvalQuestionIds = new HashSet<int>();

        foreach (var ans in submission.Answers)
        {
            ans.Text ??= "";
            ans.Code ??= "";
            ans.Category ??= "";
            ans.QuestionText ??= "";
            ans.AnswerKey = ""; // Cevap anahtarı istemciden alınmaz, aşağıda sunucunun veritabanından doldurulur
            ans.ManualScore = null; // Manuel puan yalnızca eğitmen ekranından verilebilir
            ans.InstructorNote = "";

            bool hadClientEvaluation = ans.Evaluation != null;
            // İstemci tarafından gönderilen derleme/test/karmaşıklık sonucu güvenilir kabul edilmez;
            // boş kod + sahte Evaluation bypass'ını kapatmak için başlangıçta temizlenir.
            ans.Evaluation = null;

            if (!ScoringService.IsBlankCodingAnswer(null, ans.Code))
            {
                codingAnswerCount++;
                if (hadClientEvaluation)
                    clientSubmittedEvalQuestionIds.Add(ans.QuestionId);
            }
        }

        Exam? exam = null;
        List<Question> questions = new();

        // Sunucu tarafındaki soru, cevap anahtarı, test/karmaşıklık ağırlıkları ile ilk puanı hesapla
        // (Kod soruları doğrulanmamış/0 puan başlar; gerçek kod puanı SubmissionVerifier tamamlanınca yazılır)
        try
        {
            exam = AppServices.Exams.GetById(submission.ExamId);
            if (exam != null)
            {
                submission.ExamTitle = exam.Title;
                foreach (var qId in exam.QuestionIds)
                {
                    var dbQ = AppServices.Questions.GetById(qId);
                    var matchingAns = submission.Answers.FirstOrDefault(a => a.QuestionId == qId);
                    if (dbQ != null)
                    {
                        // Klasik soru için 3 kademeli cevap anahtarı çözümlemesi:
                        // 1) dbQ.AnswerKey -> 2) matchingAns.AnswerKey -> 3) aynı metne sahip DB sorusunun dolu AnswerKey'i
                        if (dbQ.Type == QuestionType.Classic)
                        {
                            string effectiveKey = SqliteQuestionRepository.ResolveEffectiveAnswerKey(dbQ, matchingAns);
                            if (!string.IsNullOrWhiteSpace(effectiveKey))
                            {
                                dbQ.AnswerKey = effectiveKey;
                                if (matchingAns != null)
                                    matchingAns.AnswerKey = effectiveKey;
                            }
                        }
                        else if (dbQ.Type == QuestionType.Coding)
                        {
                            if (matchingAns != null &&
                                !ScoringService.IsBlankCodingAnswer(dbQ, matchingAns.Code) &&
                                (exam.AutoEvaluateOnSubmit || clientSubmittedEvalQuestionIds.Contains(qId)))
                            {
                                // Eğitmen bilgisayarında doğrulanana kadar 0 puanlı "doğrulanmadı" yer tutucusu
                                matchingAns.Evaluation = SubmissionVerifier.CreateUnverifiedPlaceholder(dbQ.TestCases?.Count ?? 0);
                            }
                        }
                        else if (matchingAns != null && string.IsNullOrWhiteSpace(matchingAns.AnswerKey) && !string.IsNullOrWhiteSpace(dbQ.AnswerKey))
                        {
                            matchingAns.AnswerKey = dbQ.AnswerKey.Trim();
                        }

                        if (matchingAns != null)
                        {
                            matchingAns.QuestionType = dbQ.Type;
                            if (string.IsNullOrWhiteSpace(matchingAns.Category))
                                matchingAns.Category = dbQ.Category ?? "";
                            if (string.IsNullOrWhiteSpace(matchingAns.QuestionText))
                                matchingAns.QuestionText = dbQ.Text ?? "";
                        }

                        questions.Add(dbQ);
                    }
                    else if (matchingAns != null)
                    {
                        string effectiveKey = SqliteQuestionRepository.ResolveEffectiveAnswerKey(null, matchingAns);
                        if (!string.IsNullOrWhiteSpace(effectiveKey))
                            matchingAns.AnswerKey = effectiveKey;

                        questions.Add(new Question
                        {
                            Id = qId,
                            Type = matchingAns.QuestionType ?? QuestionType.Classic,
                            Category = matchingAns.Category ?? "Genel",
                            Text = string.IsNullOrWhiteSpace(matchingAns.QuestionText) ? $"Soru #{qId}" : matchingAns.QuestionText,
                            AnswerKey = effectiveKey
                        });
                    }
                }

                if (questions.Count > 0)
                {
                    submission.Score = AppServices.Scoring.Score(exam, questions, submission.Answers, exam.Weights ?? AppServices.Weights);
                }
            }
            else
            {
                // Sınav kaydı bulunamasa bile cevaplardaki orijinal AnswerKey bilgisini DB'den tamamla
                foreach (var ans in submission.Answers)
                {
                    var dbQ = AppServices.Questions.GetById(ans.QuestionId);
                    string effectiveKey = SqliteQuestionRepository.ResolveEffectiveAnswerKey(dbQ, ans);
                    if (!string.IsNullOrWhiteSpace(effectiveKey))
                        ans.AnswerKey = effectiveKey;
                }
            }
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Sunucu puan hesaplama uyarısı: {ex.Message}");
        }

        SubmissionVerifier.MarkUnverified(submission);

        try
        {
            // AppServices veritabanına kaydeder (Submissions + Answers + CodeResults) ve Sonuçlar ekranını canlı tetikler.
            SubmissionReceived?.Invoke(submission);

            conn.HasSubmitted = true;
            SqliteAttendanceRepository.MarkSubmitted(submission.ExamId, submission.StudentUsername, submission.StudentName,
                submission.StudentNumber, submission.IsAutoSubmitted);
            if (string.IsNullOrWhiteSpace(conn.FullName) && !string.IsNullOrWhiteSpace(submission.StudentName))
                conn.FullName = submission.StudentName;
            if (string.IsNullOrWhiteSpace(conn.StudentNumber) && !string.IsNullOrWhiteSpace(submission.StudentNumber))
                conn.StudentNumber = submission.StudentNumber;
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"SubmissionReceived işlenirken hata: {ex.Message}");
            await SendAsync(conn, NetworkMessageType.CevapReddedildi, "Cevap sunucuda işlenemedi.").ConfigureAwait(false);
            return;
        }

        // Veritabanına kayıt tamamlandığı anda öğrenciye CevapAlindi makbuzunu gecikmeden gönder
        // (dosya loglama veya UI bildirimleri ACK süresini uzatmasın)
        var receipt = new SubmissionReceiptDto
        {
            ExamId = submission.ExamId,
            AcceptedAtUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            VerifiedChecksum = rawMessage.Checksum ?? "",
            TotalAnswerCount = submission.Answers.Count,
            CodingAnswerCount = codingAnswerCount
        };

        await SendAsync(conn, NetworkMessageType.CevapAlindi, JsonSerializer.Serialize(receipt, NetworkProtocol.JsonOptions)).ConfigureAwait(false);

        try
        {
            ConnectedStudentsChanged?.Invoke();
            // Öğrenci cevaplarını, C kodlarını ve karmaşıklık analizlerini merkezi cevap toplama loguna ve sistem loglarına yaz
            SqliteLogService.LogCollectedSubmission(submission, exam, questions, conn.Endpoint);
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Gönderim sonrası log/bildirim uyarısı: {ex.Message}");
        }
    }

    private bool TryGetSubmissionRejectionReason(int examId, DateTime nowUtc, out string reason)
    {
        reason = "";

        // Başlama saati gelmemiş (veya hocanın henüz başlatmadığı) sınava gönderim kabul edilmez
        try
        {
            if (AppServices.Exams.GetById(examId) is { IsPublished: true } plannedExam && !HasBegun(plannedExam, DateTime.Now))
            {
                reason = "Sınav henüz başlamadığı için gönderiminiz sunucu tarafından reddedildi.";
                return true;
            }
        }
        catch { /* sınav okunamazsa aşağıdaki süre kontrolleri uygulanır */ }

        if (_activeExams.TryGetValue(examId, out var session))
        {
            if (session.IsEnded)
            {
                if (!session.EndedByInstructor && !session.AutoSubmitOnTimeout)
                {
                    reason = "Sınav süresi dolduğu için gönderiminiz sunucu tarafından reddedildi.";
                    return true;
                }

                DateTime endedReference = session.EndedAtUtc ?? session.EndUtc;
                if (nowUtc > endedReference.Add(AutoSubmitGracePeriod))
                {
                    reason = session.EndedByInstructor
                        ? "Sınav eğitmen tarafından sonlandırıldığı için gönderiminiz sunucu tarafından reddedildi."
                        : "Sınav süresi dolduğu için geç gönderiminiz sunucu tarafından reddedildi.";
                    return true;
                }
                return false;
            }

            TimeSpan grace = session.AutoSubmitOnTimeout ? AutoSubmitGracePeriod : TimeSpan.Zero;
            if (nowUtc > session.EndUtc.Add(grace))
            {
                session.IsEnded = true;
                session.EndedAtUtc ??= session.EndUtc;
                reason = "Sınav süresi dolduğu için geç gönderiminiz sunucu tarafından reddedildi.";
                return true;
            }

            return false;
        }

        // Oturum bellekte yoksa veritabanındaki sınav planlanan bitiş saatine göre doğrula
        try
        {
            var dbExam = AppServices.Exams.GetById(examId);
            if (dbExam != null &&
                !string.IsNullOrWhiteSpace(dbExam.StartTime) &&
                !string.IsNullOrWhiteSpace(dbExam.EndTime))
            {
                TimeSpan grace = dbExam.AutoSubmitOnTimeout ? AutoSubmitGracePeriod : TimeSpan.Zero;
                var remainingWithGrace = dbExam.CalculateRemainingTime(DateTime.Now - grace);
                if (remainingWithGrace <= TimeSpan.Zero)
                {
                    reason = "Sınav süresi dolduğu için geç gönderiminiz sunucu tarafından reddedildi.";
                    return true;
                }
            }
        }
        catch { }

        return false;
    }

    // ------------------------------------------------------------------
    // Sınav dağıtımı, sonlandırma ve süre senkronizasyonu
    // ------------------------------------------------------------------

    public async Task BroadcastExamAsync(Exam exam)
    {
        HydrateExamQuestionsForBroadcast(exam);

        // Sunucu tarafı kesin bitiş zamanını hesapla ve kaydet
        var nowUtc = DateTime.UtcNow;
        var remaining = exam.CalculateRemainingTime(DateTime.Now);
        bool alreadyExpired = remaining <= TimeSpan.Zero;

        var session = new ActiveExamSession
        {
            ExamId = exam.Id,
            Title = exam.Title,
            StartUtc = nowUtc,
            EndUtc = alreadyExpired ? nowUtc : nowUtc.Add(remaining),
            IsEnded = alreadyExpired,
            EndedByInstructor = false,
            AutoSubmitOnTimeout = exam.AutoSubmitOnTimeout,
            EndedAtUtc = alreadyExpired ? nowUtc : null,
            ExpirationBroadcasted = alreadyExpired
        };
        _activeExams[exam.Id] = session;

        string examPayload = JsonSerializer.Serialize(CopyForStudents(exam), NetworkProtocol.JsonOptions);
        string syncPayload = JsonSerializer.Serialize(BuildTimeSyncDto(session, nowUtc), NetworkProtocol.JsonOptions);

        var snapshot = GetClientSnapshot().Where(c => c.IsAuthenticated).ToList();
        bool takeAttendance = !alreadyExpired && RunningExamIds().Contains(exam.Id);
        foreach (var c in snapshot)
        {
            c.InitialExamsSent = true;
            RefreshSubmittedFlag(c);
            if (takeAttendance && (c.Username != "" || c.FullName != ""))
                SqliteAttendanceRepository.MarkPresent(exam.Id, c.Username, c.FullName, c.StudentNumber);
        }
        ConnectedStudentsChanged?.Invoke();
        var sw = Stopwatch.StartNew();

        // Tüm doğrulanmış bağlı öğrencilere AYNI ANDA paralel gönderim (her istemci kendi SessionToken'ı ile HMAC imzalı)
        await Task.WhenAll(snapshot.Select(c =>
            BroadcastPayloadsToSingleClientAsync(
                c,
                NetworkMessageType.SinavGonder, examPayload,
                NetworkMessageType.SureSenkronize, syncPayload))).ConfigureAwait(false);

        sw.Stop();
        AppServices.Logs.Log($"Sınav eş zamanlı dağıtıldı: [ID: {exam.Id}] '{exam.Title}' -> {snapshot.Count} öğrenciye {sw.ElapsedMilliseconds} ms içinde gönderildi.");
    }

    /// <summary>
    /// Eğitmen sınavı erken sonlandırdığında sunucu oturumunu kapatır, sonraki geç gönderimleri engeller
    /// ve bağlı tüm öğrencilere otomatik teslim yapmaları için <see cref="NetworkMessageType.SinavBitir"/> yayınlar.
    /// </summary>
    public async Task EndExamAsync(int examId, string? reason = null)
    {
        var nowUtc = DateTime.UtcNow;
        string finalReason = string.IsNullOrWhiteSpace(reason)
            ? "Sınav eğitmen tarafından sonlandırıldı."
            : reason.Trim();

        var session = _activeExams.AddOrUpdate(
            examId,
            id => new ActiveExamSession
            {
                ExamId = id,
                Title = $"Sınav #{id}",
                StartUtc = nowUtc,
                EndUtc = nowUtc,
                IsEnded = true,
                EndedByInstructor = true,
                EndedAtUtc = nowUtc,
                ExpirationBroadcasted = true
            },
            (_, existing) =>
            {
                existing.EndUtc = nowUtc;
                existing.IsEnded = true;
                existing.EndedByInstructor = true;
                existing.EndedAtUtc = nowUtc;
                existing.ExpirationBroadcasted = true;
                return existing;
            });

        var endDto = new ExamEndDto
        {
            ExamId = examId,
            Reason = finalReason,
            ServerUtcMs = new DateTimeOffset(nowUtc).ToUnixTimeMilliseconds(),
            EndedByInstructor = true
        };

        string endPayload = JsonSerializer.Serialize(endDto, NetworkProtocol.JsonOptions);
        string syncPayload = JsonSerializer.Serialize(BuildTimeSyncDto(session, nowUtc, finalReason), NetworkProtocol.JsonOptions);

        var snapshot = GetClientSnapshot().Where(c => c.IsAuthenticated).ToList();
        await Task.WhenAll(snapshot.Select(c =>
            BroadcastPayloadsToSingleClientAsync(
                c,
                NetworkMessageType.SureSenkronize, syncPayload,
                NetworkMessageType.SinavBitir, endPayload))).ConfigureAwait(false);

        AppServices.Logs.Log($"Sınav sonlandırma komutu yayınlandı: [ID: {examId}] '{session.Title}' ({snapshot.Count} bağlı öğrenciye iletildi).");
        LogMissingSubmissionsLater(examId, session.Title);
    }

    /// <summary>
    /// Eğitmen aktif (veya yeni dolmuş) bir sınava ek süre eklediğinde sunucu tarafındaki bitiş
    /// zamanını uzatır ve bağlı tüm öğrencilerin sayaçlarına ek süreyi anında eş zamanlı yayınlar.
    /// </summary>
    public async Task ExtendExamTimeAsync(Exam exam, int extraMinutes)
    {
        if (extraMinutes <= 0)
            return;

        HydrateExamQuestionsForBroadcast(exam);

        var nowUtc = DateTime.UtcNow;
        var calculatedRemaining = exam.CalculateRemainingTime(DateTime.Now);

        var session = _activeExams.AddOrUpdate(
            exam.Id,
            id =>
            {
                TimeSpan effectiveRemaining = calculatedRemaining > TimeSpan.Zero
                    ? calculatedRemaining
                    : TimeSpan.FromMinutes(extraMinutes);

                return new ActiveExamSession
                {
                    ExamId = id,
                    Title = exam.Title,
                    StartUtc = nowUtc,
                    EndUtc = nowUtc.Add(effectiveRemaining),
                    IsEnded = false,
                    EndedByInstructor = false,
                    AutoSubmitOnTimeout = exam.AutoSubmitOnTimeout,
                    EndedAtUtc = null,
                    ExpirationBroadcasted = false
                };
            },
            (_, existing) =>
            {
                DateTime baseEndUtc = (!existing.IsEnded && existing.EndUtc > nowUtc)
                    ? existing.EndUtc
                    : nowUtc;

                DateTime newEndUtc = baseEndUtc.AddMinutes(extraMinutes);

                // Eğer veritabanındaki planlanan bitiş saati daha ileri ise en güncelini koru
                DateTime examEndUtc = calculatedRemaining > TimeSpan.Zero
                    ? nowUtc.Add(calculatedRemaining)
                    : newEndUtc;
                if (examEndUtc > newEndUtc && (examEndUtc - newEndUtc).TotalSeconds <= 60)
                    newEndUtc = examEndUtc;

                existing.Title = exam.Title;
                existing.EndUtc = newEndUtc;
                existing.IsEnded = false;
                existing.EndedByInstructor = false;
                existing.AutoSubmitOnTimeout = exam.AutoSubmitOnTimeout;
                existing.EndedAtUtc = null;
                existing.ExpirationBroadcasted = false;
                return existing;
            });

        int remainingSeconds = Math.Max(1, (int)Math.Ceiling((session.EndUtc - nowUtc).TotalSeconds));
        string notice = $"Eğitmen sınava +{extraMinutes} dakika ek süre ekledi.";

        var extraDto = new ExtraTimeDto
        {
            ExamId = exam.Id,
            AddedMinutes = extraMinutes,
            NewRemainingSeconds = remainingSeconds,
            ServerUtcMs = new DateTimeOffset(nowUtc).ToUnixTimeMilliseconds(),
            NewExamEndUtcMs = new DateTimeOffset(session.EndUtc).ToUnixTimeMilliseconds(),
            NewExamDate = exam.ExamDate ?? DateTime.Today.ToString("yyyy-MM-dd"),
            NewEndTime = exam.EndTime,
            NewDurationMinutes = exam.DurationMinutes,
            Message = notice
        };

        string examPayload = JsonSerializer.Serialize(CopyForStudents(exam), NetworkProtocol.JsonOptions);
        string syncPayload = JsonSerializer.Serialize(BuildTimeSyncDto(session, nowUtc, notice), NetworkProtocol.JsonOptions);
        string extraPayload = JsonSerializer.Serialize(extraDto, NetworkProtocol.JsonOptions);

        var snapshot = GetClientSnapshot().Where(c => c.IsAuthenticated).ToList();
        ConnectedStudentsChanged?.Invoke();
        await Task.WhenAll(snapshot.Select(c =>
            BroadcastMessagesToSingleClientAsync(
                c,
                (NetworkMessageType.SinavGonder, examPayload),
                (NetworkMessageType.SureSenkronize, syncPayload),
                (NetworkMessageType.EkSureEklendi, extraPayload)))).ConfigureAwait(false);

        AppServices.Logs.Log(
            $"Sınava ek süre verildi: [ID: {exam.Id}] '{exam.Title}' (+{extraMinutes} dk, yeni bitiş: {exam.EndTime}, {snapshot.Count} bağlı öğrenciye iletildi).");
    }

    private async Task BroadcastMessagesToSingleClientAsync(
        ClientConnection conn,
        params (NetworkMessageType Type, string Payload)[] messages)
    {
        if (conn.IsClosed)
        {
            RemoveClient(conn);
            return;
        }

        try
        {
            string? token = conn.IsAuthenticated ? conn.SessionToken : null;
            foreach (var (type, payload) in messages)
            {
                if (!await conn.SendMessageAsync(type, payload, token, token).ConfigureAwait(false))
                {
                    RemoveClient(conn);
                    return;
                }
            }
        }
        catch
        {
            RemoveClient(conn);
        }
    }

    private async Task BroadcastPayloadsToSingleClientAsync(
        ClientConnection conn,
        NetworkMessageType firstType, string firstPayload,
        NetworkMessageType secondType, string secondPayload)
    {
        if (conn.IsClosed)
        {
            RemoveClient(conn);
            return;
        }

        try
        {
            string? token = conn.IsAuthenticated ? conn.SessionToken : null;
            if (!await conn.SendMessageAsync(firstType, firstPayload, token, token).ConfigureAwait(false) ||
                !await conn.SendMessageAsync(secondType, secondPayload, token, token).ConfigureAwait(false))
            {
                RemoveClient(conn);
            }
        }
        catch
        {
            RemoveClient(conn);
        }
    }

    /// <summary>
    /// Öğrenciye gidecek sınav: doğru şıklar ve cevap anahtarları çıkarılmış kopya. Test senaryoları kalır,
    /// çünkü öğrenci kodunu kendi bilgisayarında onlarla dener.
    /// </summary>
    private static Exam CopyForStudents(Exam exam)
    {
        var copy = JsonSerializer.Deserialize<Exam>(JsonSerializer.Serialize(exam, NetworkProtocol.JsonOptions), NetworkProtocol.JsonOptions)!;
        foreach (var q in copy.Questions ?? new List<Question>())
        {
            q.CorrectOptionIndex = -1;
            q.AnswerKey = "";
        }
        return copy;
    }

    private static void HydrateExamQuestionsForBroadcast(Exam exam)
    {
        var freshQuestions = exam.QuestionIds
            .Select(id => AppServices.Questions.GetById(id))
            .Where(q => q != null)
            .Cast<Question>()
            .ToList();

        if (freshQuestions.Count > 0)
        {
            exam.Questions = freshQuestions;
        }

        if (exam.Questions != null)
        {
            foreach (var q in exam.Questions)
            {
                if (q.Type == QuestionType.Classic && string.IsNullOrWhiteSpace(q.AnswerKey))
                {
                    string fallbackKey = SqliteQuestionRepository.FindAnswerKeyByQuestionText(q.Text);
                    if (!string.IsNullOrWhiteSpace(fallbackKey))
                        q.AnswerKey = fallbackKey;
                }
            }
        }
    }

    private async Task SendCurrentExamsAndSyncAsync(ClientConnection conn, CancellationToken ct)
    {
        if (!conn.IsAuthenticated)
            return;

        try
        {
            var publishedExams = AppServices.Exams.GetAll().Where(e => e.IsPublished && !e.IsExpired).ToList();
            var nowUtc = DateTime.UtcNow;
            string? token = conn.SessionToken;

            foreach (var exam in publishedExams)
            {
                HydrateExamQuestionsForBroadcast(exam);

                string examPayload = JsonSerializer.Serialize(CopyForStudents(exam), NetworkProtocol.JsonOptions);
                await conn.SendMessageAsync(NetworkMessageType.SinavGonder, examPayload, token, token, ct).ConfigureAwait(false);

                // Yeni veya yeniden bağlanan öğrenciye aktif sınavın sunucu kalan süresini hemen senkronize et
                if (_activeExams.TryGetValue(exam.Id, out var session))
                {
                    string syncPayload = JsonSerializer.Serialize(BuildTimeSyncDto(session, nowUtc), NetworkProtocol.JsonOptions);
                    await conn.SendMessageAsync(NetworkMessageType.SureSenkronize, syncPayload, token, token, ct).ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppServices.Logs.Log($"Yeni bağlanan öğrenciye aktif sınavlar gönderilirken uyarı: {ex.Message}");
        }
    }

    /// <summary>
    /// Aktif sınavlar için her 2 saniyede bir tüm öğrencilere sunucu kaynaklı kalan süreyi yayınlar.
    /// Süre sunucu saatine göre sıfıra indiğinde tüm öğrencilere otomatik teslim emri (SinavBitir) gönderir.
    /// </summary>
    private async Task TimerSyncLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && _isRunning)
            {
                await Task.Delay(TimeSyncIntervalMs, ct).ConfigureAwait(false);

                if (_activeExams.IsEmpty)
                    continue;

                var nowUtc = DateTime.UtcNow;
                var snapshot = GetClientSnapshot().Where(c => c.IsAuthenticated).ToList();

                foreach (var session in _activeExams.Values)
                {
                    if (!session.IsEnded && nowUtc >= session.EndUtc)
                    {
                        session.IsEnded = true;
                        session.EndedAtUtc ??= session.EndUtc;
                    }

                    if (session.IsEnded && !session.ExpirationBroadcasted)
                    {
                        session.ExpirationBroadcasted = true;
                        string expireReason = "Sınav süresi sunucu saatine göre sona erdi.";

                        var endDto = new ExamEndDto
                        {
                            ExamId = session.ExamId,
                            Reason = expireReason,
                            ServerUtcMs = new DateTimeOffset(nowUtc).ToUnixTimeMilliseconds(),
                            EndedByInstructor = false
                        };

                        string syncPayload = JsonSerializer.Serialize(BuildTimeSyncDto(session, nowUtc, expireReason), NetworkProtocol.JsonOptions);
                        string endPayload = JsonSerializer.Serialize(endDto, NetworkProtocol.JsonOptions);

                        if (snapshot.Count > 0)
                        {
                            await Task.WhenAll(snapshot.Select(c =>
                                BroadcastPayloadsToSingleClientAsync(
                                    c,
                                    NetworkMessageType.SureSenkronize, syncPayload,
                                    NetworkMessageType.SinavBitir, endPayload))).ConfigureAwait(false);
                        }

                        AppServices.Logs.Log($"Sınav süresi sunucu tarafından sonlandırıldı: [ID: {session.ExamId}] '{session.Title}' ({snapshot.Count} öğrenciye bildirildi).");
                        LogMissingSubmissionsLater(session.ExamId, session.Title);
                        ExamAutoEnded?.Invoke(session.ExamId, expireReason);
                    }
                    else if (!session.IsEnded && snapshot.Count > 0)
                    {
                        string syncPayload = JsonSerializer.Serialize(BuildTimeSyncDto(session, nowUtc), NetworkProtocol.JsonOptions);
                        await Task.WhenAll(snapshot.Select(c => SendAsync(c, NetworkMessageType.SureSenkronize, syncPayload))).ConfigureAwait(false);
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Şu an gerçekten süren sınavlar (yoklama bunlar için tutulur): sunucu oturumu bitmemiş, sınav başlama
    /// saatine gelinmiş ve "Hoca Başlatır" modundaysa hoca başlatmış olmalı. Yarına planlanmış yayındaki bir
    /// sınav bugün bağlanan öğrencileri yoklamaya yazmaz.
    /// </summary>
    private List<int> RunningExamIds()
    {
        var now = DateTime.Now;
        var running = new List<int>();
        foreach (var session in _activeExams.Values.Where(s => !s.IsEnded))
        {
            try
            {
                if (AppServices.Exams.GetById(session.ExamId) is { IsPublished: true } exam && !exam.IsExpiredAt(now) && HasBegun(exam, now))
                    running.Add(session.ExamId);
            }
            catch { /* veritabanı okunamazsa yoklama atlanır */ }
        }
        return running;
    }

    private static bool HasBegun(Exam exam, DateTime now)
    {
        if (exam.IsInstructorStarted)
            return exam.IsStarted;
        if (!TimeSpan.TryParse(exam.StartTime, out var start))
            return true;
        DateTime day = DateTime.TryParse(exam.ExamDate, out var d) ? d.Date : now.Date;
        return now >= day.Add(start);
    }

    /// <summary>Sınav sürüyorsa bağlantı loglarının sonuna eklenen sınav etiketi: " [Sınav #5]".</summary>
    private string RunningExamsTag()
    {
        var ids = RunningExamIds();
        return ids.Count == 0 ? "" : " " + string.Join(" ", ids.Select(id => $"[Sınav #{id}]"));
    }

    private bool IsExamOver(int examId, DateTime nowUtc)
        => _activeExams.TryGetValue(examId, out var s) ? s.IsEnded || nowUtc > s.EndUtc : AppServices.Exams.GetById(examId)?.IsExpired == true;

    /// <summary>Sınavın sunucu oturumu sürüyor mu? (Katılım ekranında "Sınavda" / "Göndermedi" ayrımı için)</summary>
    public bool IsExamRunning(int examId) => _activeExams.TryGetValue(examId, out var s) && !s.IsEnded;

    /// <summary>Sınav bittiğinde gelmekte olan otomatik teslimleri bekler, sonra göndermeyenleri loga yazar.</summary>
    private static void LogMissingSubmissionsLater(int examId, string title)
    {
        int? userId = AppServices.CurrentUser?.Id;
        _ = Task.Run(async () =>
        {
            await Task.Delay(AutoSubmitGracePeriod + TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            var missing = SqliteAttendanceRepository.GetByExam(examId).Where(a => a.NotSubmitted(examEnded: true)).ToList();
            string detail = missing.Count == 0
                ? $"[ID: {examId}] '{title}' -> Bağlanan öğrencilerin hepsi teslim etti."
                : $"[ID: {examId}] '{title}' -> {missing.Count} öğrenci: " +
                  string.Join(", ", missing.Select(a => $"{a.FullName} ({(a.StudentNumber == "" ? "-" : a.StudentNumber)})"));
            (AppServices.Logs as SqliteLogService)?.LogDirect("Sınavı göndermeyen öğrenciler", detail, userId);
        });
    }

    private static TimeSyncDto BuildTimeSyncDto(ActiveExamSession session, DateTime nowUtc, string? reason = null)
    {
        int remainingSec = session.IsEnded
            ? 0
            : Math.Max(0, (int)Math.Ceiling((session.EndUtc - nowUtc).TotalSeconds));

        return new TimeSyncDto
        {
            ExamId = session.ExamId,
            ServerUtcMs = new DateTimeOffset(nowUtc).ToUnixTimeMilliseconds(),
            ExamEndUtcMs = new DateTimeOffset(session.EndUtc).ToUnixTimeMilliseconds(),
            RemainingSeconds = remainingSec,
            IsEnded = session.IsEnded || remainingSec <= 0,
            Reason = reason
        };
    }

    // ------------------------------------------------------------------
    // Yardımcılar
    // ------------------------------------------------------------------

    private List<ClientConnection> GetClientSnapshot()
    {
        lock (_lock)
        {
            return _clients.Where(c => !c.IsClosed).ToList();
        }
    }

    private async Task SendMessageSafeAsync(
        ClientConnection conn,
        NetworkMessageType type,
        string payload,
        string? hmacKey,
        string? sessionToken)
    {
        if (conn.IsClosed)
        {
            RemoveClient(conn);
            return;
        }

        try
        {
            if (!await conn.SendMessageAsync(type, payload, hmacKey, sessionToken).ConfigureAwait(false))
            {
                RemoveClient(conn);
            }
        }
        catch
        {
            // Kopmuş soket: listeden çıkar, diğer öğrencileri etkileme
            RemoveClient(conn);
        }
    }

    private Task SendPreAuthAsync<T>(ClientConnection conn, NetworkMessageType type, T data)
    {
        string payload = JsonSerializer.Serialize(data, NetworkProtocol.JsonOptions);
        return SendMessageSafeAsync(conn, type, payload, hmacKey: null, sessionToken: null);
    }

    private Task SendAsync(ClientConnection conn, NetworkMessageType type, string payload)
    {
        string? token = conn.IsAuthenticated ? conn.SessionToken : null;
        return SendMessageSafeAsync(conn, type, payload, token, token);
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
                : $"{conn.FullName} (No: {(string.IsNullOrWhiteSpace(conn.StudentNumber) ? "-" : conn.StudentNumber)})";
            foreach (int examId in RunningExamIds())
                SqliteAttendanceRepository.MarkDisconnected(examId, conn.Username, conn.FullName, conn.StudentNumber);
            AppServices.Logs.Log($"Öğrenci bağlantısı koptu: {studentDesc}{(string.IsNullOrWhiteSpace(conn.FullName) ? "" : RunningExamsTag())}");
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
                await Task.Delay(MonitorIntervalMs, ct).ConfigureAwait(false);

                CleanupExpiredFailedLogins(DateTime.UtcNow);

                var snapshot = GetClientSnapshot();
                long now = Environment.TickCount64;
                foreach (var c in snapshot)
                {
                    if (now - c.LastSeenTick > ClientTimeoutMs)
                    {
                        AppServices.Logs.Log($"Öğrenci yanıt vermiyor, bağlantı kapatılıyor: {(string.IsNullOrWhiteSpace(c.FullName) ? c.Endpoint : c.FullName)}");
                        c.Close();
                    }
                }
            }
        }
        catch (OperationCanceledException) { }
    }
}
