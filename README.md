# ProgLab – Programlama Laboratuvarı Ödev/Sınav Değerlendirme Sistemi

Yazılım Geliştirme I dönem projesi. **C# + WPF (.NET 8, MVVM)**, **SQLite** ve **TLS üzerinden TCP/IP soket mimarisi** ile geliştirilmiştir. Kaynak koddaki proje/ad alanı adı `ProgLab`, uygulamanın ürün adı **LabRat**'tır.

---

## Çalıştırma

**Gereksinim:** Windows, Visual Studio 2022 (".NET masaüstü geliştirme" iş yükü) veya .NET 8 SDK.
Kodlama sorularını derlemek için hem öğrenci hem eğitmen bilgisayarında **GCC** (MSYS2 UCRT64/MinGW64 veya MinGW-w64) kurulu olmalıdır. `gcc.exe` önce PATH'te, sonra `C:\msys64\ucrt64\bin`, `C:\msys64\mingw64\bin` ve `C:\MinGW\bin` altında aranır.

```bash
git clone <repo-adresi>
cd yaz-l-m_gelistirme
dotnet run --project Yazilim_Proje/ProgLab.csproj
```

Veya `ProgLab.sln` dosyasını Visual Studio'da açıp **F5** ile çalıştırabilirsiniz.

### Tek Dosyalık Exe (Kurulumsuz Çalıştırma)

Uygulamayı .NET kurulu olmayan bilgisayarlarda da (ör. öğrenci makineleri) çift tıklayarak çalıştırmak için tek bir `LabRat.exe` üretebilirsiniz:

```bash
dotnet publish Yazilim_Proje/ProgLab.csproj -p:PublishProfile=LabRat-Exe
```

Çıktı: `Yazilim_Proje/bin/Publish/LabRat.exe` (~70 MB; .NET çalışma ortamı ve SQLite içine gömülüdür, GCC dahil değildir ve ayrıca kurulmalıdır). Bu dosyayı masaüstüne veya USB belleğe kopyalayıp doğrudan çalıştırabilirsiniz. Veritabanı ve loglar her bilgisayarda `%LocalAppData%\ProgLab` altında tutulur.

**Ayarlar (`appsettings.json`):** Exe'nin yanındaki bu dosyada `"SinavKilidi": true` iken öğrenci sınavdayken tam ekran kilidi açılır (Alt+Tab / Windows tuşu engellenir, sınav teslim edilmeden başka ekrana geçilemez ve çıkış yapılamaz). `false` yapılırsa bu kilitler kapanır; öğrenci başka ekrana geçmek isterse yalnızca "cevaplarınız kaybolur" uyarısıyla onay sorulur. Değişiklik uygulama yeniden açılınca geçerli olur.

**Kişiye özel ayar (`appsettings.local.json`):** `appsettings.json` ekibin ortak varsayılanıdır ve Git'te durur; kendi bilgisayarınızda farklı bir değer istiyorsanız onu değiştirmeyin. Bunun yerine `Yazilim_Proje/` klasöründe (yayınlanmış sürümde `LabRat.exe`'nin yanında) `appsettings.local.json` oluşturun, ör. `{ "SinavKilidi": false }`. Bu dosyadaki değer ortak dosyanın üzerine yazar ve dosya `.gitignore`'da olduğu için Git'e gitmez; kimsenin `git pull` işlemi bozulmaz.

**Varsayılan Demo Hesaplar:**
- **Eğitmenler:** `hoca` / `123`, `hoca2` / `123` (her eğitmen yalnızca kendi sorularını, sınavlarını ve sonuçlarını görür)
- **Yönetici:** `admin` / `123` ("Eğitmen Girişi" sekmesinden girer). Sınav yürütmez; menüsünde yalnızca **Sistem Logları** (tüm kullanıcılar; kullanıcı, rol, tarih/saat aralığı, sınav ve tür filtreleri) ve **Veritabanı** (tüm tablolar; iki koşullu sütun filtresi, CSV ve yedek) ile **Soru Yönetimi** (tüm eğitmenlerin soruları, havuzdakiler dahil; testi olmayan kodlama ve cevap anahtarı olmayan klasik soruları tek tıkla seçip silme; sınavda kullanılan sorular da silinir, önce otomatik yedek alınır) bulunur.
- **Öğrenciler:** `ogrenci` / `123`, `ogrenci2` / `123`, `ogrenci3` / `123`
- Ayrıca giriş ekranından yeni öğrenci/eğitmen kaydı ve şifre sıfırlama işlemleri yapılabilir.
- **Yetki kodları:** Eğitmen kaydında `PROGLAB2026` girilirse eğitmen, `ADMIN2026` girilirse yönetici hesabı açılır. Yönetici şifresi yalnızca `ADMIN2026` veya kayıtlı e-postayla sıfırlanabilir.
- Veritabanı ekranı yalnızca yöneticiye açıktır; eğitmenler kendi sınavlarının sorularını, cevaplarını ve sonuçlarını **Sistem Logları → Sınav Verisini CSV Olarak Al** ile indirir. Şifre özetleri hiçbir ekranda gösterilmez.

---

## Projenin Güncel Özellikleri (Tamamlanan Modüller)

1. **Kimlik Doğrulama ve Rol Tabanlı Erişim (`SqliteAuthService`):**
   - Eğitmen ve Öğrenci rolleri, **PBKDF2 (SHA-256, 100.000 tur) + kişiye özel tuz** ile güvenli şifre saklama, kayıt olma (Öğrenci No ve E-posta zorunlu) ve şifre sıfırlama.
   - Ekranlar arasında yetkisiz erişim koruması ve güvenlik loglaması.
   - Arayüzde art arda hatalı girişte 30 saniyelik bekleme; sunucu tarafında ayrıca ağ üzerinden en fazla 5 hatalı giriş denemesi sınırı (brute-force koruması).
   - Yönetici ayrı bir rol değildir: eğitmen hesabındaki `IsAdmin` alanıyla belirlenir.

2. **Kalıcı SQLite Veritabanı ve Loglama (`Data/`):**
   - Tüm kullanıcılar, soru bankası, sınavlar, öğrenci gönderimleri ve sistem logları yerel SQLite veritabanında (`SqliteQuestionRepository`, `SqliteExamRepository`, `SqliteSubmissionRepository`, `SqliteLogService`) kalıcı olarak tutulur.
   - Öğrenci sınav gönderimleri ayrıca detaylı olarak `cevap_toplama.log` dosyasına ve sistem loglarına kaydedilir. Log dosyaları `%LocalAppData%\ProgLab\logs` altındadır (`proglab.log`, `cevap_toplama.log`) ve Sistem Logları ekranından açılabilir.

3. **Gerçek Zamanlı TCP/IP Ağ İletişimi (`TcpNetworkServer` & `TcpNetworkClient`):**
   - Aynı Wi-Fi / Yerel Ağ (LAN) veya Hotspot üzerinde **5000/TCP** portu üzerinden gerçek TCP soket iletişimi sağlar. Bağlantı **TLS 1.2/1.3** ile şifrelenir (sunucu açılışta kendinden imzalı `CN=ProgLab-Server` sertifikası üretir).
   - **Otomatik Sunucu Keşfi:** Öğrenci uygulaması eğitmen sunucusunu **5001/UDP** yayınıyla bulur (`LanServerDiscovery`).
   - **Mesaj Güvenliği:** Her JSON mesajı tür, yük, UTC zaman damgası, sıra numarası, oturum anahtarı ve bütünlük özeti taşır; girişten sonra özet **HMAC-SHA256** ile oturum anahtarıyla imzalanır. Sunucu sıra numarasını, zaman penceresini ve oturumu denetler.
   - **Otomatik IP Tespiti:** Eğitmen ekranında bilgisayarın yerel ağ IPv4 adresi (`192.168.x.x:5000`) otomatik tespit edilip gösterilir.
   - **Öğrenci Kimlik Tanıtımı (`OgrenciTanit`):** Öğrenci bağlandığı anda Ad Soyad, Öğrenci Numarası ve IP bilgisi eğitmenin **"Bağlı Öğrenciler"** paneline canlı olarak düşer.
   - **Cevap Gizliliği:** Öğrenciye giden sınavda doğru şıklar ve cevap anahtarları bulunmaz; puan yalnızca eğitmen bilgisayarında hesaplanır. Kodlama sorularının test girdileri ve beklenen çıktıları, öğrencinin kendi kodunu deneyebilmesi için pakette kalır.
   - **Eşzamanlı Sınav Dağıtımı (`SinavGonder`):** Eğitmen sınavı yayınladığında veya başlattığında, sınav ve soruları JSON protokolüyle bağlı tüm öğrencilere paralel (`Task.WhenAll`) olarak iletilir. Sonradan bağlanan öğrencilere aktif sınav otomatik gönderilir.
   - **Bağlantı Kontrolü ve Kuyruk Yönetimi (`BaglantiKontrol` & `CevapGonder`):** 5 saniyede bir Ping/Pong kontrolü yapılır; kalan süre ayrıca `SureSenkronize` mesajlarıyla sunucudan gönderilir. Ağ kopması durumunda istemci 2 saniyede bir otomatik yeniden bağlanır.
   - **Makbuzlu Teslim:** Sunucu teslimi kaydettikten sonra makbuz gönderir. İstemci eşleşen makbuzu 8 saniye içinde alamazsa teslimi kabul edilmiş saymaz; gönderim `pending_submissions.json` dosyasında kalıcı kuyruğa alınır ve yeniden bağlanınca tekrar denenir.
   - **Sunucu Süre Kontrolü:** Teslimde öğrencinin saati değil sunucu saati esas alınır. Süre bittikten sonra gelen gönderimler reddedilir (otomatik süre sonu teslimi açık sınavlarda yalnızca 10 saniyelik ağ toleransı vardır) ve loga yazılır.

4. **Eğitmen Paneli (`ViewModels/Instructor/`):**
   - **Soru Havuzu:** Soru eklerken "Soru havuzuna ekle" işaretlenirse soruyu tüm eğitmenler görür ve sınavlarında kullanabilir; düzenleyip silebilen yalnızca ekleyen eğitmendir. İşaretlenmezse soruyu yalnızca ekleyen görür. Soru Bankası'nda "Kaynak" filtresiyle kendi soruları ve havuzdakiler ayrılır.
   - **Soru Bankası:** Çoktan seçmeli (dinamik 2-5 şık şablonlu), Klasik ve Kodlama sorusu ekleme, düzenleme, silme, kategori filtreleme ve canlı metin arama.
   - **Soru Bankası (Kodlama):** Kodlama sorularına test senaryoları (girdi / beklenen çıktı) ile beklenen zaman ve bellek karmaşıklığı eklenir.
   - **Sınav Yönetimi:** Soru bankasından soru seçme, soru başına puan (veya eşit dağıtma), kodlama puan ağırlıkları (varsayılan Test %70 / Zaman %20 / Bellek %10), başlangıç/bitiş saati planlama, başlatma modu seçimi (*Eğitmen Başlatır* veya *Öğrenci Başlatır*), sınav yayınlama/başlatma, sınava **ek süre verme** ve **erken bitirme**, bağlı öğrencileri canlı izleme.
   - **Sınav Katılımı (Yoklama):** Sınav sürerken sunucuya bağlanan her öğrenci kaydedilir. Sınavlar ekranında "Teslim etti / Otomatik teslim / Sınavda / Bağlantısı koptu / Göndermedi / Geç kaldı" durumları görünür. Sınav bitince göndermeyenler loga yazılır; Raporlar ve sonuç CSV'sinde de yer alır.
   - **Sonuçlar ve Sınav Kağıdı İnceleme:** Ağdan gelen öğrenci cevaplarının anlık listelenmesi ve seçilen öğrencinin sınav kağıdının soru bazlı doğru/yanlış/benzerlik oranlarıyla detaylı görüntülenmesi. Eğitmen soru bazında **manuel puan** verip **not** ekleyebilir, otomatik puana geri dönebilir ve kağıdı "değerlendirildi" olarak işaretleyebilir; sonuçlar CSV olarak alınabilir.
   - **Raporlar:** Seçilen sınav için sınıf ortalaması, medyan, en düşük/en yüksek puan, geçme oranı (50 ve üzeri), puan dağılımı grafiği, soru bazında doğru sayısı, öğrenci bazında doğru sayısı / test / zaman / bellek / çalışma süresi ve karmaşıklık dağılımı; CSV dışa aktarım.
   - **Kod Karşılaştırma:** Bir kodlama sorusu için öğrencilerin kodlarını, geçen test sayılarını ve ölçülen karmaşıklıklarını beklenen karmaşıklıkla yan yana gösterir.
   - **Log Kayıtları:** Tüm sistem, oturum, sınav ve ağ olaylarının canlı takibi ve dışa aktarımı.

5. **Öğrenci Paneli ve Sınav Çözme Ekranı (`ViewModels/Student/`):**
   - **Ağ Bağlantı Ekranı:** Eğitmen sunucusunu otomatik bulma, yayınlanan sınavları canlı görme ve sınav başlangıç kontrolü.
   - **Tam Ekran Sınav Modu:** Canlı geri sayım sayacı, soru navigasyon kutucukları (*Cevaplandı*, *Boş Geçildi*, *Aktif Soru* renk kodları), süre bitiminde otomatik gönderim ve sınav bitiş özeti. Sınav kilidi (`ExamKioskGuard`) `SinavKilidi` ayarıyla açılır/kapanır.
   - **C Kod Editörü:** Satır numaralı, sözdizimi renklendirmeli editör. **Çalıştır** ile kod anında derlenir; derleme hataları, test sonuçları (geçti / başarısız / zaman aşımı / çalışma hatası), tepe bellek ve sistemin hesapladığı zaman ve bellek karmaşıklığı gösterilir.

6. **Otomatik Puanlama Motoru (`ScoringService`):**
   - **Çoktan Seçmeli Sorular:** Doğru şık eşleşmesi üzerinden otomatik puanlama.
   - **Klasik Sorular:** Türkçe karakter duyarlı normalizasyon, bağlaç/edat (stop-words) filtreleme, **Levenshtein** yazım mesafesi, kök/ek uyumu ve **Jaccard** küme benzerliği ile cevap anahtarına göre otomatik puanlama.
   - **Kodlama Soruları:** `puan oranı = Test ağırlığı × geçen test oranı + Zaman ağırlığı × (zaman karmaşıklığı beklenenle aynıysa 1) + Bellek ağırlığı × (bellek karmaşıklığı beklenenle aynıysa 1)`. Ağırlıklar toplamlarına bölünerek normalize edilir. Boş kod, değiştirilmemiş başlangıç şablonu ve derlenemeyen kod 0 alır. Karmaşıklık birebir eşitlikle karşılaştırılır (beklenenden daha iyi karmaşıklık eşleşme sayılmaz) ve karmaşıklık puanı geçen test oranıyla çarpılmaz.
   - **Toplam Puan:** Her sorunun azami puanı (özel puan yoksa 100 / soru sayısı) ile oranı çarpılır; eğitmenin manuel puanı varsa o kullanılır. Toplam 100 üzerinden, bir ondalıkla verilir.

7. **Kod Değerlendirme (`Evaluation/`, gcc gerekir):**
   - Kod GCC ile geçici bir klasörde derlenir; derleme hataları öğrenciye gösterilir. Her test senaryosu 2 sn zaman sınırı, stdout ve stderr için ayrı ayrı 1 MB çıktı sınırı ve Windows Job Object ile 256 MB bellek / tek süreç sınırıyla çalıştırılır. Sonuçta geçen test sayısı, tepe bellek ve en uzun test süresi gösterilir.
   - **Karmaşıklık:** Öğrenci karmaşıklığı giremez veya değiştiremez; sistem hesaplar. En az bir test geçtiyse `GrowthAnalyzer` programı büyüyen girdilerle çalıştırıp (koşu başına 1,2 sn, toplam 4 sn bütçe) süre ve bellek büyümesini log–log eğimiyle ölçer (n, n², n³, 2ⁿ); `ComplexityAnalyzer` koddaki döngü, özyineleme ve fonksiyon çağrılarını inceleyip log n çarpanını ayırır. Ölçüm için test girdilerinin şu biçimlerden birinde olması gerekir: tek tam sayı; `n` ve ardından n sayı (sonunda en çok 2 ek sayı); `n` ve ardından bir ya da iki n×n matris. Diğer biçimlerde yalnızca statik analiz kullanılır.
   - **Eğitmen bilgisayarında doğrulama:** Öğrenciden gelen kod sonucuna güvenilmez; `SubmissionVerifier` her kodu eğitmen bilgisayarında yeniden derleyip test eder ve puanı buna göre günceller. Bunun için eğitmen bilgisayarında da GCC kurulu olmalıdır.
   - Öğrenci kodu düşük bütünlük düzeyinde çalışır: kullanıcının dosyalarını değiştiremez veya silemez (okumayı ve ağ erişimini engellemez).

---

## Mimari ve Klasör Yapısı

```text
Yazilim_Proje/
├── Core/          MVVM temel sınıfları (ObservableObject, RelayCommand), AppSettings, ExamKioskGuard (sınav kilidi)
├── Models/        Veri modelleri (User, Question, TestCase, Exam, ScoreWeights, Submission, Answer,
│                  EvaluationResult, ComplexityResult, ExamAttendance, LogEntry)
├── Services/      Arayüzler (Interfaces.cs), ScoringService, SubmissionVerifier, AppServices (Merkezi Servis Kaydı)
├── Data/          SQLite Repository sınıfları, Schema.sql, SeedData, PasswordHasher, CsvExporter
├── Network/       TLS/TCP Sunucu (TcpNetworkServer), İstemci (TcpNetworkClient), UDP keşif (LanServerDiscovery), NetworkMessage
├── Evaluation/    GCC derleme (GccCompilerService), test çalıştırma (ProcessRunner), GccCodeEvaluator,
│                  karmaşıklık analizi (GrowthAnalyzer, ComplexityAnalyzer), SandboxFolder
├── ViewModels/    Instructor/ (Eğitmen ve yönetici ekranları), Student/ (Öğrenci ekranları), LoginViewModel, MainViewModel
├── Views/         WPF XAML arayüzleri (Instructor/, Student/, LoginWindow, MainWindow)
├── Themes/        Neumorphism arayüz teması
└── Assets/        Uygulama simgesi ve logo
```

### `AppServices` Servis Bağlantı Yapısı
Servisler `Services/Interfaces.cs` içindeki arayüzlerle tanımlanır ve `Services/AppServices.cs` içerisinde gerçek sınıflara bağlanır (bazı ekranlar ağ olayları için somut `TcpNetworkServer` / `TcpNetworkClient` sınıflarını doğrudan kullanır):

- `IAuthService` → `SqliteAuthService`
- `IQuestionRepository` → `SqliteQuestionRepository`
- `IExamRepository` → `SqliteExamRepository`
- `ISubmissionRepository` → `SqliteSubmissionRepository`
- `ILogService` → `SqliteLogService`
- `INetworkServer` → `TcpNetworkServer`
- `INetworkClient` → `TcpNetworkClient`
- `IScoringService` → `ScoringService`
- `ICodeEvaluator` → `GccCodeEvaluator`
- `SubmissionVerifier`: gelen teslimleri kuyruğa alıp kodları eğitmen bilgisayarında yeniden değerlendirir.

---

## Wi-Fi / Yerel Ağ Üzerinden Test Etme Adımları

1. **Eğitmen Bilgisayarında:**
   - Uygulamayı açıp `hoca / 123` ile giriş yapın ve **Sınavlar** sekmesine geçin.
   - Üst barda görünen yerel IP adresini (ör. `192.168.1.45:5000`) not edin.
   - Windows Güvenlik Duvarı'nda (Firewall) **5000 (TCP)** ve **5001 (UDP)** portlarına gelen bağlantılara izin verildiğinden emin olun.

2. **Öğrenci Bilgisayarında (Aynı Wi-Fi veya Mobil Hotspot Ağı):**
   - Uygulamayı açıp bir öğrenci hesabıyla giriş yapın. Hesap başka bir bilgisayarda açıldıysa ve eğitmen uygulaması açıksa giriş eğitmen sunucusundan doğrulanır.
   - IP yazmaya gerek yoktur: sunucu UDP yayınıyla otomatik bulunur. Bulunamazsa **Bağlantıyı Yenile** butonuna tıklayın.
   - Eğitmen ekranında öğrencinin ağa bağlandığı anında görüntülenecektir.

3. **Sınav Akışı:**
   - Eğitmen sınavı seçip **Yayınla** dediğinde sınav öğrenci listesine düşer. Başlatma modu *Eğitmen Başlatır* ise öğrenciler eğitmen **Başlat**'a basınca, *Öğrenci Başlatır* ise planlanan saatte sınava girebilir.
   - Öğrenci sınavı tamamlayıp **Sınavı Bitir ve Gönder** dediğinde (veya süre dolunca otomatik) teslim TLS üzerinden eğitmen ekranındaki **Sonuçlar** sekmesine düşer. Çoktan seçmeli ve klasik puanlar hemen, kodlama puanları eğitmen bilgisayarındaki doğrulama bitince güncellenir.

---

## Belgeler ve Yardımcı Araçlar

- `docs/Veritabani.md`: Veritabanı tasarımı ve tablolar.
- `docs/Repository.md`: Veriye `AppServices` üzerinden erişim rehberi.
- `tools/ornek_veri.py`: Rapor ve Kod Karşılaştırma ekranlarını tanıtmak için örnek öğrenci sonuçları ekler/kaldırır (LabRat kapalıyken `python tools/ornek_veri.py ekle` / `kaldir`; eklemeden önce yedek alır).
