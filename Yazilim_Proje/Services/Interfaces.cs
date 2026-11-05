using ProgLab.Models;

namespace ProgLab.Services;

// SÖZLEŞMELER (interface): Ekip üyeleri birbirinin kodunu bu arayüzler üzerinden kullanır.
// Gerçek implementasyon hazır olana kadar Data/, Network/ ve Evaluation/ klasörlerindeki
// "InMemory / Stub" sınıfları kullanılır. İmzaları değiştirmeden önce ekibe haber verin.

/// <summary>Kişi 1: kimlik doğrulama ve oturum.</summary>
public interface IAuthService
{
    User? Login(string username, string password);
    (bool Success, string Message) Register(string username, string password, string fullName, UserRole role = UserRole.Student, string? className = null, string? email = null);
    (bool Success, string Message) ResetPassword(string username, string newPassword);
}

/// <summary>Kişi 1: veritabanı erişim katmanı (Repository).</summary>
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
    void Add(Exam e);
    void Update(Exam e);
    void Delete(int id);
}

public interface ISubmissionRepository
{
    IReadOnlyList<Submission> GetByExam(int examId);
    IReadOnlyList<Submission> GetAll();
    void Add(Submission s);
}

public interface ILogService
{
    void Log(string message);
    IReadOnlyList<LogEntry> GetAll();
}

/// <summary>Kişi 2: eğitmen tarafı TCP sunucu.</summary>
public interface INetworkServer
{
    Task StartAsync(int port);
    Task BroadcastExamAsync(Exam exam);
    event Action<Submission>? SubmissionReceived;
}

/// <summary>Kişi 2: öğrenci tarafı istemci.</summary>
public interface INetworkClient
{
    Task ConnectAsync(string ip, int port);
    Task SubmitAsync(Submission submission);
    event Action<Exam>? ExamReceived;
}

/// <summary>Kişi 4: C kodu derleme, test ve karmaşıklık analizi motoru.</summary>
public interface ICodeEvaluator
{
    Task<EvaluationResult> EvaluateAsync(string cCode, Question question);
}

/// <summary>Kişi 3: otomatik puanlama.</summary>
public interface IScoringService
{
    double Score(Exam exam, IEnumerable<Question> questions, IEnumerable<Answer> answers, ScoreWeights weights);
    double CalculateClassicScore(string studentAnswer, string answerKey);
}
