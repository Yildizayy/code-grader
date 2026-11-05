namespace ProgLab.Network;

public enum NetworkMessageType
{
    SinavGonder,      // Sunucu -> İstemci (Sınav dağıtımı)
    CevapGonder,      // İstemci -> Sunucu (Öğrenci sınav teslimi)
    BaglantiKontrol,  // Çift yönlü: Ping (istemci) / Pong (sunucu)

    // NOT: Yeni değerler sona eklendi; JSON'da enum sayı olarak gittiği için
    // mevcut değerlerin sırası değiştirilmemeli. İki taraf da aynı sürümü kullanmalı.
    CevapAlindi,      // Sunucu -> İstemci (Cevap kabul edildi)
    CevapReddedildi   // Sunucu -> İstemci (Cevap reddedildi, Payload = sebep)
}

public class NetworkMessage
{
    public NetworkMessageType Type { get; set; }
    public string Payload { get; set; } = ""; // JSON formatına çevrilmiş nesne (veya düz metin)
}