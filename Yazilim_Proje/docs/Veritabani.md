# Veritabanı Tasarımı ve Ekip Kararları (Kişi 1)

## Teknoloji kararı

- **Veritabanı:** SQLite (tek `.db` dosyası, kurulum yok, internet yok; veri eğitmen bilgisayarında kalır).
- **NuGet paketi:** `Microsoft.Data.Sqlite` (düz ADO.NET). Entity Framework **kullanılmıyor**; Repository/DAO sınıfları elle yazılacak.
  Dapper opsiyonel, şimdilik kullanılmıyor.
- **Şifre:** PBKDF2 + salt (`Rfc2898DeriveBytes`), SHA-256 değil.
- **Bağlantı ayarları:** `PRAGMA foreign_keys=ON`, `PRAGMA journal_mode=WAL`.
- **Şema dosyası:** [`Yazilim_Proje/Data/Schema.sql`](../Yazilim_Proje/Data/Schema.sql)

> Paket henüz `ProgLab.csproj`'a eklenmedi; Hafta 2'de `DbConnectionFactory` ile birlikte eklenecek ve ekibe haber verilecek.

## Branch adlandırma kuralı

`kisiN/konu` biçiminde, küçük harf ve tire ile. Örnekler:

- `kisi1/db-log` , `kisi2/tcp-sunucu`, `kisi3/soru-bankasi-duzenleme`, `kisi4/kod-motoru`

`main`'e doğrudan push yok, Pull Request ile birleşir (GitHub ayarı depo sahibi tarafından açılır).

## Tablolar

| Tablo | Amaç | Anahtarlar |
|---|---|---|
| `Users` | Eğitmen ve öğrenciler | PK `Id`; `Username` UNIQUE |
| `Questions` | Soru bankası | PK `Id`; FK `CreatedBy` -> Users |
| `QuestionOptions` | Çoktan seçmeli şıklar | PK `Id`; FK `QuestionId` -> Questions |
| `TestCases` | Kodlama sorusu test girdi/çıktıları | PK `Id`; FK `QuestionId` -> Questions |
| `Exams` | Sınavlar, süre ve puan ağırlıkları | PK `Id`; FK `CreatedBy` -> Users |
| `ExamQuestions` | Sınav-soru (çoktan çoğa) | Bileşik PK (`ExamId`,`QuestionId`) |
| `Submissions` | Öğrenci sınav gönderimi | PK `Id`; FK `ExamId`, `StudentId`; UNIQUE (`ExamId`,`StudentId`) |
| `Answers` | Gönderimdeki cevaplar | PK `Id`; FK `SubmissionId`, `QuestionId`, `SelectedOptionId` |
| `CodeResults` | Kod değerlendirme sonucu (1-1 Answers) | PK/FK `AnswerId` |
| `Logs` | Olay kayıtları | PK `Id`; FK `UserId` -> Users |

## İlişkiler (silme davranışı)

- Soru silinirse şıkları ve test case'leri de silinir (`CASCADE`).
- Bir sınavda kullanılan soru silinemez (`ExamQuestions` -> Questions `RESTRICT`).
- Sınav silinirse sınav-soru kayıtları ve gönderimler silinir (`CASCADE`).
- Kullanıcı silinirse `CreatedBy`/`Logs.UserId` boşalır (`SET NULL`), öğrencinin gönderimleri silinir.

## ER diyagramı

Aşağıdaki diyagram GitHub'da otomatik çizilir. draw.io / dbdiagram.io için kod bloğu altta.

```mermaid
erDiagram
    Users ||--o{ Questions : "olusturur (CreatedBy)"
    Users ||--o{ Exams : "olusturur (CreatedBy)"
    Users ||--o{ Submissions : "gonderir (StudentId)"
    Users ||--o{ Logs : "uretir (UserId)"
    Questions ||--o{ QuestionOptions : "sikleri"
    Questions ||--o{ TestCases : "test case"
    Exams ||--o{ ExamQuestions : "icerir"
    Questions ||--o{ ExamQuestions : "yer alir"
    Exams ||--o{ Submissions : "gonderimleri"
    Submissions ||--o{ Answers : "cevaplari"
    Questions ||--o{ Answers : "cevaplanir"
    QuestionOptions |o--o{ Answers : "secilen sik"
    Answers ||--o| CodeResults : "kod sonucu"

    Users {
        int Id PK
        string Username UK
        string PasswordHash
        string Salt
        string FullName
        int Role
        string ClassName
    }
    Questions {
        int Id PK
        int Type
        string Category
        string Text
        string AnswerKey
        string ExpectedTime
        string ExpectedSpace
        int CreatedBy FK
    }
    QuestionOptions {
        int Id PK
        int QuestionId FK
        string OptionText
        int IsCorrect
    }
    TestCases {
        int Id PK
        int QuestionId FK
        string Input
        string ExpectedOutput
    }
    Exams {
        int Id PK
        string Title
        int DurationMinutes
        int CreatedBy FK
        string StartTime
        real WeightTests
        real WeightTime
        real WeightSpace
    }
    ExamQuestions {
        int ExamId PK, FK
        int QuestionId PK, FK
        int OrderNo
        real Points
    }
    Submissions {
        int Id PK
        int ExamId FK
        int StudentId FK
        string SubmittedAt
        real TotalScore
    }
    Answers {
        int Id PK
        int SubmissionId FK
        int QuestionId FK
        int SelectedOptionId FK
        string TextAnswer
        string Code
    }
    CodeResults {
        int AnswerId PK, FK
        int Compiled
        int PassedTests
        int TotalTests
        string TimeComplexity
        string SpaceComplexity
        int PeakMemory
        int RunTimeMs
        string CompilerOutput
    }
    Logs {
        int Id PK
        string Time
        int UserId FK
        string Action
        string Detail
    }
```

### dbdiagram.io kodu

```dbml
Table Users { Id int [pk, increment]  Username varchar [unique, not null]  PasswordHash varchar [not null]  Salt varchar [not null]  FullName varchar [not null]  Role int [not null]  ClassName varchar }
Table Questions { Id int [pk, increment]  Type int [not null]  Category varchar  Text text [not null]  AnswerKey text  ExpectedTime varchar  ExpectedSpace varchar  CreatedBy int [ref: > Users.Id] }
Table QuestionOptions { Id int [pk, increment]  QuestionId int [ref: > Questions.Id]  OptionText text  IsCorrect int }
Table TestCases { Id int [pk, increment]  QuestionId int [ref: > Questions.Id]  Input text  ExpectedOutput text }
Table Exams { Id int [pk, increment]  Title varchar  DurationMinutes int  CreatedBy int [ref: > Users.Id]  StartTime varchar  WeightTests real  WeightTime real  WeightSpace real }
Table ExamQuestions { ExamId int [ref: > Exams.Id]  QuestionId int [ref: > Questions.Id]  OrderNo int  Points real  indexes { (ExamId, QuestionId) [pk] } }
Table Submissions { Id int [pk, increment]  ExamId int [ref: > Exams.Id]  StudentId int [ref: > Users.Id]  SubmittedAt varchar  TotalScore real }
Table Answers { Id int [pk, increment]  SubmissionId int [ref: > Submissions.Id]  QuestionId int [ref: > Questions.Id]  SelectedOptionId int [ref: > QuestionOptions.Id]  TextAnswer text  Code text }
Table CodeResults { AnswerId int [pk, ref: - Answers.Id]  Compiled int  PassedTests int  TotalTests int  TimeComplexity varchar  SpaceComplexity varchar  PeakMemory int  RunTimeMs int  CompilerOutput text }
Table Logs { Id int [pk, increment]  Time varchar  UserId int [ref: > Users.Id]  Action varchar  Detail text }
```

## Mevcut modellerle farklar (Hafta 2'de repository'de çevrilecek)

- `Question.Options` + `CorrectOptionIndex` -> `QuestionOptions` satırları (`IsCorrect`).
- `Question.TestCases` -> `TestCases` tablosu.
- `Exam.QuestionIds` -> `ExamQuestions` tablosu.
- `Answer.SelectedOptionIndex` -> `Answers.SelectedOptionId`; `Answer.Evaluation` -> `CodeResults`.
- `User.ClassName`, `Exam.StartTime`, `Exam.Weight*` modelde henüz yok; gerektiğinde `Models.cs`'e PR ile eklenecek.
- Tarihler SQLite'ta ISO 8601 metin olarak tutulur.
