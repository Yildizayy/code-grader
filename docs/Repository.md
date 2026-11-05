# Repository Rehberi (Kişi 1 → ekip)

Veriye **her zaman** `AppServices` üzerinden erişin, SQLite'a doğrudan bağlanmayın:

```csharp
var sorular = AppServices.Questions.GetAll();
```

Arayüzler (`Services/Interfaces.cs`) değişmedi; sizin kodunuz aynen çalışır.

## Veritabanı dosyası

- Konum: `%LocalAppData%\ProgLab\proglab.db` (her bilgisayarda kendi kopyası; repoya girmez).
- İlk çalıştırmada dosya, tablolar ve örnek veriler **otomatik** oluşur.
- Sıfırlamak için uygulama kapalıyken `proglab.db`, `proglab.db-wal`, `proglab.db-shm` dosyalarını silin.
- Örnek giriş hesapları (şifre hepsi `123`): `hoca` (eğitmen), `ogrenci`, `ogrenci2`, `ogrenci3` (öğrenci).

## IQuestionRepository: `AppServices.Questions`

| Metot | Ne yapar / ne döner |
|---|---|
| `GetAll()` | Tüm soruları Id sırasıyla döner. Şıklar (`Options`, `CorrectOptionIndex`) ve test case'ler (`TestCases`) dolu gelir. |
| `GetById(id)` | Tek soru döner, yoksa `null`. |
| `Add(q)` | Soruyu, şıklarını ve test case'lerini ekler. `q.Id` otomatik doldurulur. Ekleyen kullanıcı `CreatedBy` olarak yazılır. |
| `Update(q)` | Soruyu günceller (şıklar ve test case'ler dahil). |
| `Delete(id)` | Soruyu siler. **Soru bir sınavda kullanılıyorsa `InvalidOperationException` fırlatır** (mesajı kullanıcıya gösterilebilir). |

## IExamRepository: `AppServices.Exams`

| Metot | Ne yapar / ne döner |
|---|---|
| `GetAll()` | Tüm sınavları döner. `QuestionIds` sınavdaki soru sırasıyla dolu gelir. |
| `Add(e)` | Sınavı ve soru listesini ekler, `e.Id` doldurulur. Veritabanında olmayan bir soru Id'si verilirse hata fırlatır. |
| `Delete(id)` | Sınavı siler. **Sınava ait öğrenci gönderimleri de silinir.** |

## ISubmissionRepository: `AppServices.Submissions`

| Metot | Ne yapar / ne döner |
|---|---|
| `GetAll()` | Tüm gönderimleri (cevaplarıyla) döner. `StudentName` doludur. |
| `GetByExam(examId)` | Bir sınavın gönderimlerini döner. |
| `Add(s)` | Gönderimi, cevaplarını ve kod değerlendirme sonuçlarını (`Answer.Evaluation`) tek işlemde kaydeder, `s.Id` doldurulur. `s.StudentId` Users tablosunda var olmalı. **Aynı öğrenci aynı sınavı tekrar gönderirse eskisinin yerini yenisi alır.** |

Cevap alanları: çoktan seçmeli için `SelectedOptionIndex` (şık sırası, 0'dan; seçilmediyse `-1`), klasik için `Text`, kodlama için `Code` + `Evaluation`.
`SubmittedAt` gönderim tarih-saatidir (veritabanında ISO 8601 metin).

## Çoklu yazma güvenliği

Tüm repository metotları ortak bir `lock` (`DbConnectionFactory.SyncRoot`) içinde çalışır; aynı anda gelen öğrenci gönderimleri sıraya girer.
Her bağlantıda `PRAGMA foreign_keys=ON`, `journal_mode=WAL` ve `busy_timeout=5000` ayarlanır. Çok adımlı kayıtlar (soru+şıklar, gönderim+cevaplar) **tek transaction**'dadır, yarım kayıt kalmaz.

## IAuthService: `AppServices.Auth` (SqliteAuthService)

- `Login(username, password)`: PBKDF2 + salt ile doğrular. Başarılıysa `User` nesnesi döner, hatalıysa `null`.
- `Register(username, password, fullName, role, className)`: Yeni kullanıcı kaydı açar. Şifre PBKDF2 hashlenerek saklanır.

## ILogService: `AppServices.Logs` (SqliteLogService)

- `Log(message)`: Olayı hem `Logs` tablosuna hem de fiziksel `%LocalAppData%\ProgLab\logs\proglab.log` dosyasına yazar.
- `GetAll()`: Tüm logları kronolojik sırayla döner (en yeni kayıtlar en üstte).
- `GetRecent(limit)`: En son kaydedilen logları döner.

Kaydedilen zorunlu olaylar:
1. Başarılı giriş / çıkış
2. Başarısız giriş denemeleri ve 5 denemede 30 sn hesap kilitleme
3. Soru ekleme / silme
4. Sınav oluşturma / silme / dağıtma
5. Sınav gönderim tarih-saati (`Submissions.SubmittedAt` + detaylı log)
6. Yetkisiz rol erişim girişimleri

## Eğitmen Log Yönetimi Ekranı (`LogsView`)

Eğitmen ana menüsünde **Sistem Logları** başlığı altında yer alır:
- Öğrencilerin tüm sınav gönderim tarih ve saatlerini ayrıntılı olarak listeler.
- Arama kutusu ile öğrenci adı, sınav adı veya işlem filtrelenebilir.
- **"Sadece Sınav Gönderimleri"** filtresi ile yalnızca öğrenci teslimleri görülebilir.
- **"Log Dosyasını Aç (.log)"** butonu ile diskteki fiziksel log dosyası doğrudan Not Defteri ile açılabilir.

## Oturum Yönetimi & Rol Kontrolü

- **Tek Noktadan Oturum**: `AppServices.CurrentUser` o an giriş yapmış kullanıcıyı tutar. Çıkış yapıldığında oturum temizlenir (`null`) ve `LoginWindow` ekranına dönülür.
- **Rol Kontrolü (Güvenlik)**: 
  - Öğrenci, eğitmen ekranlarına (`QuestionBank`, `ExamManager`, `Results`, `Logs`) erişemez.
  - Eğitmen, öğrenci sınav çözme ekranlarına (`StudentHome`, `Exam`) erişemez.
  - Yetkisiz geçişler hem `MainViewModel.Navigate` seviyesinde engellenir hem de ViewModel kurucularında `UnauthorizedAccessException` fırlatılarak `Logs` tablosuna yazılır.

## Dosyalar

| Dosya | İçerik |
|---|---|
| `Data/Schema.sql` | Tablolar (exe içine gömülür) |
| `Data/DbConnectionFactory.cs` | Bağlantı, PRAGMA'lar, otomatik kurulum, lock |
| `Data/SeedData.cs` | Örnek veriler (1 eğitmen, 3 öğrenci, örnek sorular) |
| `Data/SqliteQuestionRepository.cs` | Soru bankası veritabanı erişimi |
| `Data/SqliteExamRepository.cs` | Sınav veritabanı erişimi |
| `Data/SqliteSubmissionRepository.cs` | Gönderim ve cevaplar erişimi |
| `Data/SqliteAuthService.cs` | PBKDF2 tabanlı kimlik doğrulama servisi |
| `Data/SqliteLogService.cs` | Olay ve denetim log servisi (SQLite + Dosya) |
| `Data/PasswordHasher.cs` | PBKDF2 (Rfc2898DeriveBytes) hash/doğrulama |
| `ViewModels/Instructor/LogsViewModel.cs` | Eğitmen log arayüzü görünüm modeli |
| `Views/Instructor/LogsView.xaml` | Eğitmen log arayüzü görsel tasarımı |
