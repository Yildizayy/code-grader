-- ProgLab veritabanı şeması (SQLite)
-- Sahibi: Kişi 1. Değişiklik gerekirse ekibe haber verin (Pull Request).
-- Script tekrar çalıştırılabilir (IF NOT EXISTS). Bağlantı açılırken şunlar ayarlanmalı:
--   PRAGMA foreign_keys = ON;   (SQLite'ta varsayılan KAPALI, her bağlantıda açılmalı)
--   PRAGMA journal_mode = WAL;  (çoklu öğrenci yazımında çakışmayı azaltır)

-- ------------------------------------------------------------
-- Users: eğitmen ve öğrenciler
-- Role: 0 = Instructor, 1 = Student (UserRole enum sırasıyla aynı)
-- PasswordHash/Salt: PBKDF2 (Rfc2898DeriveBytes), Base64 metin olarak saklanır
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Users (
    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
    Username      TEXT    NOT NULL UNIQUE,
    PasswordHash  TEXT    NOT NULL,
    Salt          TEXT    NOT NULL,
    FullName      TEXT    NOT NULL,
    Role          INTEGER NOT NULL CHECK (Role IN (0, 1)),
    IsAdmin       INTEGER NOT NULL DEFAULT 0, -- 1 = yönetici eğitmen (Veritabanı ekranı ve tüm loglar)
    ClassName     TEXT    NULL,           -- ÖĞRENCİ NUMARASI (sütun adı eski sürümden kaldı; eğitmen için boş)
    Email         TEXT    NULL            -- öğrenci e-posta adresi
);

-- ------------------------------------------------------------
-- Questions: soru bankası
-- Type: 0 = MultipleChoice, 1 = Classic, 2 = Coding (QuestionType enum sırasıyla aynı)
-- AnswerKey: klasik soru cevap anahtarı
-- ExpectedTime/ExpectedSpace: kodlama sorusu için beklenen karmaşıklık (örn. "O(n log n)")
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Questions (
    Id                 INTEGER PRIMARY KEY AUTOINCREMENT,
    Type               INTEGER NOT NULL CHECK (Type IN (0, 1, 2)),
    Category           TEXT    NOT NULL DEFAULT '',
    Text               TEXT    NOT NULL,
    AnswerKey          TEXT    NOT NULL DEFAULT '',
    ExpectedTime       TEXT    NOT NULL DEFAULT '',
    ExpectedSpace      TEXT    NOT NULL DEFAULT '',
    ProvideStarterCode INTEGER NOT NULL DEFAULT 1,
    CreatedBy          INTEGER NULL,
    IsShared           INTEGER NOT NULL DEFAULT 0, -- 1 = soru havuzunda: tüm eğitmenler görür ve sınavlarında kullanabilir
    FOREIGN KEY (CreatedBy) REFERENCES Users(Id) ON DELETE SET NULL
);

-- ------------------------------------------------------------
-- QuestionOptions: çoktan seçmeli şıklar (soru başına 1 doğru şık beklenir)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS QuestionOptions (
    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
    QuestionId INTEGER NOT NULL,
    OptionText TEXT    NOT NULL,
    IsCorrect  INTEGER NOT NULL DEFAULT 0 CHECK (IsCorrect IN (0, 1)),
    FOREIGN KEY (QuestionId) REFERENCES Questions(Id) ON DELETE CASCADE
);

-- ------------------------------------------------------------
-- TestCases: kodlama sorusu test girdi/çıktıları (FİNAL)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS TestCases (
    Id             INTEGER PRIMARY KEY AUTOINCREMENT,
    QuestionId     INTEGER NOT NULL,
    Input          TEXT    NOT NULL DEFAULT '',
    ExpectedOutput TEXT    NOT NULL DEFAULT '',
    FOREIGN KEY (QuestionId) REFERENCES Questions(Id) ON DELETE CASCADE
);

-- ------------------------------------------------------------
-- Exams: sınavlar
-- StartTime / EndTime: sınav başlangıç ve bitiş saati (örn. "14:00", "14:30")
-- Weight*: puanlama ağırlıkları (ScoreWeights ile aynı; varsayılan 0.70 / 0.20 / 0.10)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Exams (
    Id                  INTEGER PRIMARY KEY AUTOINCREMENT,
    Title               TEXT    NOT NULL,
    DurationMinutes     INTEGER NOT NULL DEFAULT 30 CHECK (DurationMinutes > 0),
    CreatedBy            INTEGER NULL,
    ExamDate             TEXT    NULL,
    StartTime            TEXT    NULL,
    EndTime             TEXT    NULL,
    IsPublished         INTEGER NOT NULL DEFAULT 0,
    IsStarted           INTEGER NOT NULL DEFAULT 0,
    IsInstructorStarted INTEGER NOT NULL DEFAULT 0,
    AutoSubmitOnTimeout  INTEGER NOT NULL DEFAULT 1,
    AutoEvaluateOnSubmit INTEGER NOT NULL DEFAULT 1,
    WeightTests          REAL    NOT NULL DEFAULT 0.70,
    WeightTime          REAL    NOT NULL DEFAULT 0.20,
    WeightSpace         REAL    NOT NULL DEFAULT 0.10,
    FOREIGN KEY (CreatedBy) REFERENCES Users(Id) ON DELETE SET NULL
);

-- ------------------------------------------------------------
-- ExamQuestions: sınav-soru ilişkisi (çoktan çoğa), sıra ve puan ile
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS ExamQuestions (
    ExamId     INTEGER NOT NULL,
    QuestionId INTEGER NOT NULL,
    OrderNo    INTEGER NOT NULL DEFAULT 0,
    Points     REAL    NOT NULL DEFAULT 10,
    PRIMARY KEY (ExamId, QuestionId),
    FOREIGN KEY (ExamId)     REFERENCES Exams(Id)     ON DELETE CASCADE,
    FOREIGN KEY (QuestionId) REFERENCES Questions(Id) ON DELETE RESTRICT
);

-- ------------------------------------------------------------
-- Submissions: öğrencinin sınav gönderimi
-- SubmittedAt: gönderim tarih-saati (vizede istenen alan), ISO 8601 metin
-- Bir öğrenci aynı sınavı yalnızca bir kez gönderebilir (UNIQUE)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Submissions (
    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
    ExamId      INTEGER NOT NULL,
    StudentId   INTEGER NOT NULL,
    SubmittedAt TEXT    NOT NULL,
    TotalScore  REAL    NOT NULL DEFAULT 0,
    IsEvaluated INTEGER NOT NULL DEFAULT 0,
    UNIQUE (ExamId, StudentId),
    FOREIGN KEY (ExamId)    REFERENCES Exams(Id) ON DELETE CASCADE,
    FOREIGN KEY (StudentId) REFERENCES Users(Id) ON DELETE CASCADE
);

-- ------------------------------------------------------------
-- Answers: gönderimdeki tek tek cevaplar
-- Soru tipine göre: SelectedOptionId (çoktan seçmeli), TextAnswer (klasik), Code (kodlama)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Answers (
    Id                INTEGER PRIMARY KEY AUTOINCREMENT,
    SubmissionId      INTEGER NOT NULL,
    QuestionId        INTEGER NOT NULL,
    SelectedOptionId  INTEGER NULL,
    TextAnswer        TEXT    NOT NULL DEFAULT '',
    Code              TEXT    NOT NULL DEFAULT '',
    FallbackAnswerKey TEXT    NOT NULL DEFAULT '',
    ManualScore       REAL    NULL,
    InstructorNote    TEXT    NOT NULL DEFAULT '',
    UNIQUE (SubmissionId, QuestionId),
    FOREIGN KEY (SubmissionId)     REFERENCES Submissions(Id)     ON DELETE CASCADE,
    FOREIGN KEY (QuestionId)       REFERENCES Questions(Id)       ON DELETE RESTRICT,
    FOREIGN KEY (SelectedOptionId) REFERENCES QuestionOptions(Id) ON DELETE SET NULL
);

-- ------------------------------------------------------------
-- CodeResults: kodlama cevabının değerlendirme sonucu (FİNAL; başta boş kalabilir)
-- Answers ile 1-1 ilişki (AnswerId hem PK hem FK)
-- PeakMemory: bayt cinsinden en yüksek bellek kullanımı
-- RunTimeMs: en uzun süren testin çalışma süresi (ms)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS CodeResults (
    AnswerId        INTEGER PRIMARY KEY,
    Compiled        INTEGER NOT NULL DEFAULT 0 CHECK (Compiled IN (0, 1)),
    PassedTests     INTEGER NOT NULL DEFAULT 0,
    TotalTests      INTEGER NOT NULL DEFAULT 0,
    TimeComplexity  TEXT    NOT NULL DEFAULT '?',
    SpaceComplexity TEXT    NOT NULL DEFAULT '?',
    PeakMemory      INTEGER NULL,
    RunTimeMs       INTEGER NULL,
    CompilerOutput  TEXT    NOT NULL DEFAULT '',
    FOREIGN KEY (AnswerId) REFERENCES Answers(Id) ON DELETE CASCADE
);

-- ------------------------------------------------------------
-- Logs: olay kayıtları (giriş, sınav gönderimi, soru ekleme vb.)
-- Time: ISO 8601 metin. UserId boş olabilir (örn. bilinmeyen kullanıcıyla başarısız giriş)
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS Logs (
    Id     INTEGER PRIMARY KEY AUTOINCREMENT,
    Time   TEXT    NOT NULL,
    UserId INTEGER NULL,
    Action TEXT    NOT NULL,
    Detail TEXT    NOT NULL DEFAULT '',
    FOREIGN KEY (UserId) REFERENCES Users(Id) ON DELETE SET NULL
);

-- ------------------------------------------------------------
-- ExamAttendance: sınav sırasında sunucuya bağlanan öğrencilerin yoklaması.
-- Öğrenci başka bilgisayardan geldiği için kullanıcı Id'si yerine StudentKey (kullanıcı adı) tutulur.
-- Status: Sınavda | Koptu | Teslim | Otomatik | Geç
-- ------------------------------------------------------------
CREATE TABLE IF NOT EXISTS ExamAttendance (
    ExamId          INTEGER NOT NULL,
    StudentKey      TEXT    NOT NULL,
    FullName        TEXT    NOT NULL DEFAULT '',
    StudentNumber   TEXT    NOT NULL DEFAULT '',
    Username        TEXT    NOT NULL DEFAULT '',
    FirstSeenAt     TEXT    NOT NULL,
    LastSeenAt      TEXT    NOT NULL,
    DisconnectCount INTEGER NOT NULL DEFAULT 0,
    Status          TEXT    NOT NULL,
    SubmittedAt     TEXT    NULL,
    PRIMARY KEY (ExamId, StudentKey),
    FOREIGN KEY (ExamId) REFERENCES Exams(Id) ON DELETE CASCADE
);

-- ------------------------------------------------------------
-- İndeksler (sık yapılan sorgular için)
-- ------------------------------------------------------------
CREATE INDEX IF NOT EXISTS IX_QuestionOptions_QuestionId ON QuestionOptions(QuestionId);
CREATE INDEX IF NOT EXISTS IX_TestCases_QuestionId       ON TestCases(QuestionId);
CREATE INDEX IF NOT EXISTS IX_ExamQuestions_QuestionId   ON ExamQuestions(QuestionId);
CREATE INDEX IF NOT EXISTS IX_Submissions_StudentId      ON Submissions(StudentId);
CREATE INDEX IF NOT EXISTS IX_Answers_SubmissionId       ON Answers(SubmissionId);
CREATE INDEX IF NOT EXISTS IX_Logs_Time                  ON Logs(Time);
CREATE INDEX IF NOT EXISTS IX_Logs_UserId                ON Logs(UserId);
