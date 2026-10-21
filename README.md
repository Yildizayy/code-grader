# ProgLab – Programlama Laboratuvarı Ödev/Sınav Değerlendirme Sistemi

Yazılım Geliştirme I dönem projesi. C# + WPF (.NET 8, MVVM).

## Çalıştırma

Gereksinim: Windows, Visual Studio 2022 (".NET masaüstü geliştirme" iş yükü) veya .NET 8 SDK.

```bash
git clone <repo-adresi>
cd ProgLab
dotnet run --project ProgLab
```

Veya `ProgLab.sln` dosyasını Visual Studio'da açıp F5.

**Demo hesaplar:** `hoca / 123` (eğitmen), `ogrenci / 123` (öğrenci)

## Prototipte neler var?

- Rol tabanlı giriş (eğitmen / öğrenci), şifre SHA-256 ile hash'li
- Eğitmen: soru bankası (ekle/sil), sınav oluşturma, "öğrencilere gönder", sonuç listesi
- Öğrenci: sınav listesi, geri sayımlı sınav ekranı, çoktan seçmeli / klasik / kodlama sorusu, cevap gönderme
- Çoktan seçmeli otomatik puanlama
- **Sahte (stub) olanlar:** veritabanı (bellekte), ağ (TCP yok), C derleme/karmaşıklık (gcc yok). Bunlar aşağıdaki kişilerin görevi.

## Mimari

```
ProgLab/
├── Core/          MVVM yardımcıları (ObservableObject, RelayCommand)
├── Models/        Ortak veri modelleri (User, Question, Exam, Submission ...)
├── Services/      Arayüzler (Interfaces.cs), ScoringService, AppServices (servis kaydı)
├── Data/          Repository implementasyonları           -> Kişi 1
├── Network/       TCP sunucu / istemci                    -> Kişi 2
├── Evaluation/    C derleme, test, karmaşıklık motoru     -> Kişi 4
├── ViewModels/    Instructor/ (Kişi 3), Student/ (Kişi 4), Login (Kişi 1)
└── Views/         XAML ekranları (ViewModel ile eşleşir; App.xaml'de DataTemplate)
```

**Temel fikir:** Modüller birbirini doğrudan değil, `Services/Interfaces.cs` içindeki arayüzler üzerinden kullanır.
Şu an her arayüzün `InMemory...` / `Stub...` bir implementasyonu var. Kendi modülünüzü yazınca sınıfı değiştirip
`Services/AppServices.cs` içindeki tek satırı güncellemeniz yeterli; diğer kişilerin kodu bozulmaz.

## Görev dağılımı ve nereden başlanır

| Kişi | Modül | Başlangıç dosyaları |
|------|-------|---------------------|
| 1 | Altyapı, giriş, veritabanı, loglar, entegrasyon | `Data/InMemoryData.cs`, `ViewModels/LoginViewModel.cs` |
| 2 | Ağ: TCP sunucu/istemci, JSON protokol, süre kontrolü | `Network/StubNetwork.cs`, `INetworkServer/Client` |
| 3 | Eğitmen arayüzü, soru bankası, puanlama, raporlama | `ViewModels/Instructor/*`, `Views/Instructor/*`, `Services/ScoringService.cs` |
| 4 | Öğrenci arayüzü, C kod motoru, karmaşıklık analizi | `ViewModels/Student/*`, `Views/Student/*`, `Evaluation/StubCodeEvaluator.cs` |

Kodda `TODO(Kişi N)` yorumları kimin neyi yapacağını gösterir: `Ctrl+Shift+F` ile "TODO(Kişi 2)" aratabilirsiniz.

## Git düzeni

- `main` korumalı kabul edilir: **doğrudan push yok**, Pull Request ile birleşir.
- Branch adı: `kisi2/tcp-sunucu`, `kisi3/soru-bankasi-duzenleme` gibi (kişi no / konu).
- Küçük ve sık commit; PR'dan önce `git pull origin main` ile güncelleyin ve projenin **derlendiğinden** emin olun.
- Ortak dosyaları (`Models/Models.cs`, `Services/Interfaces.cs`, `AppServices.cs`) değiştirirken ekibe haber verin;
  çakışmaların çoğu buradan çıkar. Kendi klasörünüzün dışına mümkün olduğunca dokunmayın.
- Yeni ekran eklerken: `ViewModel` + `View (UserControl)` oluşturun, `App.xaml`'e bir `DataTemplate` satırı ekleyin.

## Notlar

- Hedef: Windows. Kod değerlendirme için gcc (ör. MinGW-w64) PATH'te olmalı; hangi derleyici/işletim sistemi
  kullanılacağı ders forumunda netleştirilecek.
- Veritabanı seçimi (SQLite önerilir) Kişi 1 tarafından belirlenir; NuGet paketi eklerken ekibe haber verin.
