using ProgLab.Models;

namespace ProgLab.Services;

// Katmanlar arası bağımlılığı soyutlayan servis ve repository arayüzleri.
// Uygulama genelinde somut sınıflar yerine bu sözleşmeler üzerinden iletişim kurulur.

/// <summary>Kullanıcı girişi, yeni kayıt ve şifre sıfırlama işlemleri.</summary>
public interface IAuthService
{
    User? Login(string username, string password);
    (bool Success, string Message) Register(string username, string password, string fullName, UserRole role = UserRole.Student, string? className = null, string? email = null, bool isAdmin = false);
    (bool Success, string Message) ResetPassword(string username, string verificationValue, string newPassword);
}

/// <summary>Soru bankası veritabanı erişim arayüzü.</summary>
public interface IQuestionRepository
{
    IReadOnlyList<Question> GetAll();
    Question? GetById(int id);
    void Add(Question q);
    void Update(Question q);
    void Delete(int id);
}

public interface IExamRepository
{
    IReadOnlyList<Exam> GetAll();
    Exam? GetById(int id);
    void Add(Exam e);
    void Update(Exam e);
    void Delete(int id);
}

public interface ISubmissionRepository
{
    IReadOnlyList<Submission> GetByExam(int examId);
    IReadOnlyList<Submission> GetAll();
    void Add(Submission s);
    void SetEvaluated(int submissionId, bool isEvaluated);
    void UpdateCodeEvaluation(int submissionId, int questionId, EvaluationResult evaluation, double? updatedTotalScore = null, bool? isEvaluated = null);
    void UpdateSubmissionEvaluation(Submission submission);
    void UpdateScore(int submissionId, double score);
    void SaveManualOverrides(int submissionId, IEnumerable<(int QuestionId, double? ManualScore, string InstructorNote)> overrides, double totalScore, bool isEvaluated);
}

public interface ILogService
{
    void Log(string message);
    IReadOnlyList<LogEntry> GetAll();
}

/// <summary>Eğitmen tarafında sınav dağıtan ve cevap toplayan TCP sunucu arayüzü.</summary>
public interface INetworkServer
{
    Task StartAsync(int port);
    Task BroadcastExamAsync(Exam exam);
    Task EndExamAsync(int examId, string? reason = null);
    Task ExtendExamTimeAsync(Exam exam, int extraMinutes);
    event Action<Submission>? SubmissionReceived;
}

/// <summary>Öğrenci tarafında sunucuyu otomatik bulup sınav alıp gönderen istemci arayüzü.</summary>
public interface INetworkClient
{
    Task ConnectAsync(string ip, int port);
    Task<bool> ConnectAutomaticallyAsync(CancellationToken cancellationToken = default);
    Task SubmitAsync(Submission submission);
    event Action<Exam>? ExamReceived;
}

/// <summary>C kodu derleme, test çalıştırma ve karmaşıklık analizi arayüzü.</summary>
public interface ICodeEvaluator
{
    Task<EvaluationResult> EvaluateAsync(string cCode, Question question);
}

/// <summary>Sınav ve soru tipine göre otomatik puan hesaplama arayüzü.</summary>
public interface IScoringService
{
    double Score(Exam exam, IEnumerable<Question> questions, IEnumerable<Answer> answers, ScoreWeights weights);
    (double EarnedPoints, double MaxPoints) CalculateQuestionScore(Exam? exam, Question question, Answer? answer, int totalQuestionCount, ScoreWeights? weights = null);
    double CalculateClassicScore(string studentAnswer, string answerKey);
}
