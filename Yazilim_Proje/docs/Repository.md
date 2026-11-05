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

## Henüz SQLite olmayanlar

`Auth` (giriş) ve `Logs` hâlâ `InMemory`. Bunlar sonraki adımda (Hafta 2–4) geçecek; kullanıcı Id'leri veritabanındaki ile aynı (1 = hoca, 2 = ogrenci) olduğu için gönderimler şimdiden çalışır.

## Dosyalar

| Dosya | İçerik |
|---|---|
| `Data/Schema.sql` | Tablolar (exe içine gömülür) |
| `Data/DbConnectionFactory.cs` | Bağlantı, PRAGMA'lar, otomatik kurulum, lock |
| `Data/SeedData.cs` | Örnek veriler |
| `Data/Sqlite*Repository.cs` | Üç repository |
| `Data/PasswordHasher.cs` | PBKDF2 hash/doğrulama |
