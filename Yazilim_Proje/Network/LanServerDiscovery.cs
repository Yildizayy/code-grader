using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using ProgLab.Services;

namespace ProgLab.Network;

public sealed record DiscoveredServer(
    string Host,
    int TcpPort,
    string ServerName,
    string InstructorName,
    DateTime DiscoveredAtUtc);

internal sealed class DiscoveryProbePacket
{
    public string Magic { get; set; } = "";
    public long TimestampUtcMs { get; set; }
}

internal sealed class DiscoveryResponsePacket
{
    public string Magic { get; set; } = "";
    public int TcpPort { get; set; }
    public string ServerName { get; set; } = "";
    public string InstructorName { get; set; } = "";
    public long TimestampUtcMs { get; set; }
}

/// <summary>
/// Aynı yerel ağ (Wi-Fi / LAN / Hotspot) ve yerel makine üzerinde eğitmen sunucusunu
/// hiçbir IP adresi girmeden UDP broadcast ile otomatik bulan keşif servisi.
/// </summary>
public static class LanServerDiscovery
{
    public const int DefaultDiscoveryPort = 5001;
    public const string ProbeMagic = "PROGLAB_DISCOVER_V1";
    public const string ResponseMagic = "PROGLAB_SERVER_V1";

    private const int SioUdpConnReset = -1744830452;

    internal static void DisableUdpConnReset(UdpClient client)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            // Windows'ta hedef port kapalıyken dönen ICMP Port Unreachable paketinin
            // sonraki ReceiveAsync çağrısında SocketException (10054) üretmesini engeller.
            client.Client.IOControl((IOControlCode)SioUdpConnReset, new byte[] { 0, 0, 0, 0 }, null);
        }
        catch
        {
            // Desteklenmeyen ortamlarda sessizce devam et
        }
    }

    /// <summary>
    /// Aktif tüm IPv4 ağ arayüzleri (Wi-Fi, Ethernet, Hotspot) ve loopback üzerinden
    /// UDP keşif isteği göndererek eğitmen sunucusunu otomatik olarak bulur.
    /// </summary>
    public static async Task<DiscoveredServer?> DiscoverAsync(
        int discoveryPort = DefaultDiscoveryPort,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var effectiveTimeout = timeout is { TotalMilliseconds: > 0 } t
            ? t
            : TimeSpan.FromMilliseconds(2200);

        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var ct = linkedCts.Token;

        byte[] probeBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new DiscoveryProbePacket
        {
            Magic = ProbeMagic,
            TimestampUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
        }, NetworkProtocol.JsonOptions));

        var bindings = BuildProbeBindings(discoveryPort);
        var clients = new List<(UdpClient Client, List<IPEndPoint> Targets)>();

        try
        {
            foreach (var (localAddress, targets) in bindings)
            {
                try
                {
                    var udp = new UdpClient(new IPEndPoint(localAddress, 0));
                    udp.EnableBroadcast = true;
                    DisableUdpConnReset(udp);
                    clients.Add((udp, targets));
                }
                catch
                {
                    // Bağlanılamayan tekil arayüz diğer arayüzlerin keşfini engellemesin
                }
            }

            if (clients.Count == 0)
                return null;

            var tcs = new TaskCompletionSource<DiscoveredServer?>(TaskCreationOptions.RunContinuationsAsynchronously);

            // Tüm arayüzlerde eşzamanlı dinleme başlat
            var listenTasks = clients.Select(entry => ListenForResponseAsync(entry.Client, tcs, ct)).ToList();

            // Paket kaybına karşı timeout süresi boyunca belirli aralıklarla keşif isteğini tekrarla
            var sendTask = Task.Run(async () =>
            {
                try
                {
                    while (!ct.IsCancellationRequested && !tcs.Task.IsCompleted)
                    {
                        foreach (var (udp, targets) in clients)
                        {
                            foreach (var target in targets)
                            {
                                if (ct.IsCancellationRequested || tcs.Task.IsCompleted)
                                    break;

                                try
                                {
                                    await udp.SendAsync(probeBytes, probeBytes.Length, target).ConfigureAwait(false);
                                }
                                catch
                                {
                                    // Ulaşılamayan tekil alt ağ diğerlerini engellemesin
                                }
                            }
                        }

                        await Task.Delay(550, ct).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { }
            }, ct);

            using var reg = ct.Register(() => tcs.TrySetResult(null));

            var discovered = await tcs.Task.ConfigureAwait(false);

            // Diğer dinleyicileri durdur
            try { timeoutCts.Cancel(); } catch { }
            foreach (var (udp, _) in clients)
            {
                try { udp.Close(); } catch { }
            }

            try { await Task.WhenAny(Task.WhenAll(listenTasks), Task.Delay(150)).ConfigureAwait(false); } catch { }
            try { await Task.WhenAny(sendTask, Task.Delay(150)).ConfigureAwait(false); } catch { }

            return discovered;
        }
        finally
        {
            foreach (var (udp, _) in clients)
            {
                try { udp.Dispose(); } catch { }
            }
        }
    }

    private static async Task ListenForResponseAsync(
        UdpClient udp,
        TaskCompletionSource<DiscoveredServer?> tcs,
        CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !tcs.Task.IsCompleted)
            {
                UdpReceiveResult result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length == 0)
                    continue;

                string json = Encoding.UTF8.GetString(result.Buffer);
                DiscoveryResponsePacket? response;
                try
                {
                    response = JsonSerializer.Deserialize<DiscoveryResponsePacket>(json, NetworkProtocol.JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (response == null ||
                    !string.Equals(response.Magic, ResponseMagic, StringComparison.Ordinal) ||
                    response.TcpPort <= 0 || response.TcpPort > 65535)
                {
                    continue;
                }

                // Sunucunun gerçek erişilebilir IP adresini doğrudan UDP yanıtını gönderen kaynaktan al
                string serverHost = result.RemoteEndPoint.Address.ToString();
                tcs.TrySetResult(new DiscoveredServer(
                    Host: serverHost,
                    TcpPort: response.TcpPort,
                    ServerName: response.ServerName ?? "",
                    InstructorName: response.InstructorName ?? "",
                    DiscoveredAtUtc: DateTime.UtcNow));
                return;
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
    }

    private static List<(IPAddress LocalAddress, List<IPEndPoint> Targets)> BuildProbeBindings(int discoveryPort)
    {
        var result = new List<(IPAddress, List<IPEndPoint>)>();
        var addedLocalIps = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up)
                    continue;

                if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
                    continue;

                IPInterfaceProperties ipProps;
                try { ipProps = nic.GetIPProperties(); }
                catch { continue; }

                foreach (var unicast in ipProps.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily != AddressFamily.InterNetwork)
                        continue;

                    if (IPAddress.IsLoopback(unicast.Address))
                        continue;

                    string ipKey = unicast.Address.ToString();
                    if (!addedLocalIps.Add(ipKey))
                        continue;

                    var targets = new List<IPEndPoint>();
                    var directedBroadcast = CalculateDirectedBroadcast(unicast.Address, unicast.IPv4Mask);
                    if (directedBroadcast != null)
                        targets.Add(new IPEndPoint(directedBroadcast, discoveryPort));

                    targets.Add(new IPEndPoint(IPAddress.Broadcast, discoveryPort));
                    result.Add((unicast.Address, targets));
                }
            }
        }
        catch
        {
            // Ağ arayüzleri okunamazsa genel broadcast + loopback ile devam et
        }

        // Aynı makinede (eğitmen + öğrenci aynı bilgisayarda test edilirken) anında keşif için loopback
        result.Add((IPAddress.Loopback, new List<IPEndPoint>
        {
            new(IPAddress.Loopback, discoveryPort)
        }));

        // Hiç harici arayüz bulunamadıysa genel IPAddress.Any üzerinden broadcast dene
        if (addedLocalIps.Count == 0)
        {
            result.Add((IPAddress.Any, new List<IPEndPoint>
            {
                new(IPAddress.Broadcast, discoveryPort)
            }));
        }

        return result;
    }

    private static IPAddress? CalculateDirectedBroadcast(IPAddress address, IPAddress? mask)
    {
        if (mask == null)
            return null;

        byte[] ipBytes = address.GetAddressBytes();
        byte[] maskBytes = mask.GetAddressBytes();
        if (ipBytes.Length != 4 || maskBytes.Length != 4)
            return null;

        byte[] broadcastBytes = new byte[4];
        for (int i = 0; i < 4; i++)
        {
            broadcastBytes[i] = (byte)(ipBytes[i] | ~maskBytes[i]);
        }

        return new IPAddress(broadcastBytes);
    }
}

/// <summary>
/// Eğitmen sunucusunda arka planda çalışan UDP keşif yanıtlayıcısı.
/// Aynı ağdaki öğrencilerden gelen keşif isteklerine TCP port bilgisini otomatik yanıtlar.
/// </summary>
public sealed class LanDiscoveryResponder : IDisposable
{
    private UdpClient? _udpClient;
    private CancellationTokenSource? _cts;
    private volatile bool _isRunning;
    private int _tcpPort;
    private int _discoveryPort;

    public bool IsRunning => _isRunning;

    public void Start(int tcpPort, int discoveryPort = LanServerDiscovery.DefaultDiscoveryPort)
    {
        if (_isRunning)
            return;

        _tcpPort = tcpPort;
        _discoveryPort = discoveryPort;

        try
        {
            var udp = new UdpClient();
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.ExclusiveAddressUse = false;
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, _discoveryPort));
            udp.EnableBroadcast = true;
            LanServerDiscovery.DisableUdpConnReset(udp);

            _udpClient = udp;
            _cts = new CancellationTokenSource();
            _isRunning = true;

            _ = ListenLoopAsync(_cts.Token);
            AppServices.Logs.Log($"Otomatik ağ keşif yayını başlatıldı (UDP Port: {_discoveryPort}, TCP Port: {_tcpPort}).");
        }
        catch (Exception ex)
        {
            AppServices.Logs.Log($"Otomatik ağ keşif servisi başlatılamadı (UDP Port: {_discoveryPort}): {ex.Message}");
            Stop();
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        var udp = _udpClient;
        if (udp == null)
            return;

        while (_isRunning && !ct.IsCancellationRequested)
        {
            try
            {
                UdpReceiveResult result = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                if (result.Buffer.Length == 0)
                    continue;

                string text = Encoding.UTF8.GetString(result.Buffer);
                DiscoveryProbePacket? probe;
                try
                {
                    probe = JsonSerializer.Deserialize<DiscoveryProbePacket>(text, NetworkProtocol.JsonOptions);
                }
                catch (JsonException)
                {
                    continue;
                }

                if (probe == null || !string.Equals(probe.Magic, LanServerDiscovery.ProbeMagic, StringComparison.Ordinal))
                    continue;

                var response = new DiscoveryResponsePacket
                {
                    Magic = LanServerDiscovery.ResponseMagic,
                    TcpPort = _tcpPort,
                    ServerName = Environment.MachineName,
                    InstructorName = AppServices.CurrentUser?.FullName ?? "Eğitmen",
                    TimestampUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()
                };

                byte[] responseBytes = Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(response, NetworkProtocol.JsonOptions));

                await udp.SendAsync(responseBytes, responseBytes.Length, result.RemoteEndPoint).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException) when (!_isRunning || ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!_isRunning) break;
                AppServices.Logs.Log($"Ağ keşif yanıt hatası: {ex.Message}");
                try { await Task.Delay(250, ct).ConfigureAwait(false); } catch { break; }
            }
        }
    }

    public void Stop()
    {
        if (!_isRunning && _udpClient == null)
            return;

        _isRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _udpClient?.Close(); } catch { }
        try { _udpClient?.Dispose(); } catch { }
        _udpClient = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    public void Dispose() => Stop();
}
