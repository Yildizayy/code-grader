using System;

namespace ProgLab.Network;

public enum NetworkMessageType
{
    SinavGonder,      // Sunucu -> İstemci (Sınav dağıtımı)
    CevapGonder,      // İstemci -> Sunucu (Öğrenci sınav teslimi)
    BaglantiKontrol,  // Çift yönlü: Ping (istemci) / Pong (sunucu)

    // NOT: Yeni değerler sona eklendi; JSON'da enum sayı olarak gittiği için
    // mevcut değerlerin sırası değiştirilmemeli. İki taraf da aynı sürümü kullanmalı.
    CevapAlindi,      // Sunucu -> İstemci (Cevap kabul edildi)
    CevapReddedildi,  // Sunucu -> İstemci (Cevap reddedildi, Payload = sebep)
    OgrenciTanit      // İstemci -> Sunucu (Bağlanan öğrencinin Ad Soyad ve Öğrenci No bilgisi)
}

public class NetworkMessage
{
    public NetworkMessageType Type { get; set; }
    public string Payload { get; set; } = ""; // JSON formatına çevrilmiş nesne (veya düz metin)
}

public class StudentIdentityDto
{
    public int StudentId { get; set; }
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public string Username { get; set; } = "";
}

public class ConnectedStudentInfo
{
    public string Endpoint { get; set; } = "";
    public string IpOnly => Endpoint.Contains(':') ? Endpoint.Split(':')[0] : Endpoint;
    public int StudentId { get; set; }
    public string FullName { get; set; } = "";
    public string StudentNumber { get; set; } = "";
    public DateTime ConnectedAt { get; set; } = DateTime.Now;
    public bool HasSubmitted { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(FullName) ? $"Bağlanan Öğrenci ({IpOnly})" : FullName;
    public string DisplayNumber => string.IsNullOrWhiteSpace(StudentNumber) ? "Belirtilmedi" : StudentNumber;
    public string ConnectedTimeText => $"{ConnectedAt:HH:mm:ss} • {IpOnly}";
    public string StatusText => HasSubmitted ? "Teslim Etti ✅" : "Aktif / Bekliyor";
    public string StatusBackground => HasSubmitted ? "#DCFCE7" : "#EFF6FF";
    public string StatusForeground => HasSubmitted ? "#15803D" : "#1D4ED8";
}
