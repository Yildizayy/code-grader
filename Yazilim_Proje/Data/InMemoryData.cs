using System.Security.Cryptography;
using System.Text;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Data;

// Testler ve veritabanı olmadan hızlı prototipleme için bellek içi sahte servis uygulamaları.
// Canlı uygulamada AppServices üzerinden SQLite tabanlı sınıflar kullanılır.

public static class Hasher
{
    public static string Sha256(string text)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
}

public class InMemoryAuthService : IAuthService
{
    private readonly List<User> _users = new()
    {
        new User { Id = 1, Username = "hoca",    PasswordHash = Hasher.Sha256("123"), FullName = "Örnek Eğitmen", Email = "hoca@proglab.local", Role = UserRole.Instructor },
        new User { Id = 2, Username = "ogrenci", PasswordHash = Hasher.Sha256("123"), FullName = "Örnek Öğrenci", Email = "ogrenci@proglab.local", Role = UserRole.Student },
    };

    public User? Login(string username, string password)
    {
        var hash = Hasher.Sha256(password);
        return _users.FirstOrDefault(u => u.Username == username && u.PasswordHash == hash);
    }

    public (bool Success, string Message) Register(string username, string password, string fullName, UserRole role = UserRole.Student, string? className = null, string? email = null, bool isAdmin = false)
    {
        if (_users.Any(u => u.Username == username))
            return (false, "Kullanıcı adı kullanımda.");
        _users.Add(new User { Id = _users.Count + 1, Username = username, PasswordHash = Hasher.Sha256(password), FullName = fullName, Email = email ?? "", Role = role, IsAdmin = isAdmin });
        return (true, "Kayıt başarılı.");
    }

    public (bool Success, string Message) ResetPassword(string username, string verificationValue, string newPassword)
    {
        if (string.IsNullOrWhiteSpace(username))
            return (false, "Lütfen kullanıcı adınızı girin.");

        if (string.IsNullOrWhiteSpace(verificationValue))
            return (false, "Lütfen doğrulama için kayıtlı e-posta adresinizi (eğitmenler için yetki kodunu) girin.");

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < 3)
            return (false, "Yeni şifre en az 3 karakter olmalıdır.");

        var user = _users.FirstOrDefault(u => u.Username == username.Trim());
        if (user == null)
            return (false, $"'{username.Trim()}' kullanıcı adına ait bir kayıt bulunamadı.");

        string cleanVerify = verificationValue.Trim();
        string storedEmail = (user.Email ?? "").Trim();

        if (user.Role == UserRole.Instructor)
        {
            bool matchesAccessKey = string.Equals(cleanVerify, user.IsAdmin ? AppServices.AdminAccessKey : AppServices.InstructorAccessKey, StringComparison.Ordinal);
            bool matchesEmail = !string.IsNullOrEmpty(storedEmail) &&
                                string.Equals(cleanVerify, storedEmail, StringComparison.OrdinalIgnoreCase);

            if (!matchesAccessKey && !matchesEmail)
                return (false, "Eğitmen şifresini sıfırlamak için kayıtlı e-posta adresi veya geçerli Eğitmen Yetki Kodu gereklidir.");
        }
        else
        {
            if (string.IsNullOrEmpty(storedEmail))
                return (false, "Bu hesapta kayıtlı e-posta adresi bulunmuyor. Şifre sıfırlama için eğitmeninize başvurun.");

            if (!string.Equals(cleanVerify, storedEmail, StringComparison.OrdinalIgnoreCase))
                return (false, "Girilen e-posta adresi bu hesapla eşleşmiyor.");
        }

        user.PasswordHash = Hasher.Sha256(newPassword);
        return (true, "Yeni şifreniz başarıyla oluşturuldu. Giriş yapabilirsiniz.");
    }
}

public class InMemoryQuestionRepository : IQuestionRepository
{
    private readonly List<Question> _items = new()
    {
        new Question
        {
            Id = 1, Type = QuestionType.MultipleChoice, Category = "Genel",
            Text = "C dilinde int türü genellikle kaç bayttır?",
            Options = new() { "1", "2", "4", "16" }, CorrectOptionIndex = 2
        },
        new Question
        {
            Id = 2, Type = QuestionType.MultipleChoice, Category = "Algoritma",
            Text = "İkili aramanın (binary search) zaman karmaşıklığı nedir?",
            Options = new() { "O(1)", "O(log n)", "O(n)", "O(n²)" }, CorrectOptionIndex = 1
        },
        new Question
        {
            Id = 3, Type = QuestionType.Coding, Category = "Diziler",
            Text = "Girdi olarak verilen n sayının toplamını yazdıran C programını yazın.",
            TestCases = new() { new TestCase { Input = "3\n1 2 3", ExpectedOutput = "6" } },
            ExpectedTimeComplexity = "O(n)", ExpectedSpaceComplexity = "O(1)"
        },
    };
    private int _nextId = 4;

    public IReadOnlyList<Question> GetAll() => _items.ToList();
    public Question? GetById(int id) => _items.FirstOrDefault(q => q.Id == id);
    public void Add(Question q) { q.Id = _nextId++; _items.Add(q); }
    public void Update(Question q)
    {
        var i = _items.FindIndex(x => x.Id == q.Id);
        if (i >= 0) _items[i] = q;
    }
    public void Delete(int id) => _items.RemoveAll(q => q.Id == id);
}

public class InMemoryExamRepository : IExamRepository
{
    private readonly List<Exam> _items = new()
    {
        new Exam { Id = 1, Title = "Örnek Vize", DurationMinutes = 20, QuestionIds = new() { 1, 2, 3 } }
    };
    private int _nextId = 2;

    public IReadOnlyList<Exam> GetAll() => _items.ToList();
    public Exam? GetById(int id) => _items.FirstOrDefault(e => e.Id == id);
    public void Add(Exam e) { e.Id = _nextId++; _items.Add(e); }
    public void Update(Exam e)
    {
        var idx = _items.FindIndex(x => x.Id == e.Id);
        if (idx >= 0) _items[idx] = e;
    }
    public void Delete(int id) => _items.RemoveAll(e => e.Id == id);
}

public class InMemorySubmissionRepository : ISubmissionRepository
{
    private readonly List<Submission> _items = new();
    private int _nextId = 1;

    public IReadOnlyList<Submission> GetAll() => _items.ToList();
    public IReadOnlyList<Submission> GetByExam(int examId) => _items.Where(s => s.ExamId == examId).ToList();
    public void Add(Submission s) { s.Id = _nextId++; _items.Add(s); }
    public void SetEvaluated(int submissionId, bool isEvaluated)
    {
        var item = _items.FirstOrDefault(s => s.Id == submissionId);
        if (item != null) item.IsEvaluated = isEvaluated;
    }

    public void UpdateCodeEvaluation(int submissionId, int questionId, EvaluationResult evaluation, double? updatedTotalScore = null, bool? isEvaluated = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var item = _items.FirstOrDefault(s => s.Id == submissionId)
            ?? throw new InvalidOperationException($"Gönderim bulunamadı (Id: {submissionId}).");

        var ans = item.Answers.FirstOrDefault(a => a.QuestionId == questionId);
        if (ans == null)
        {
            ans = new Answer { QuestionId = questionId };
            item.Answers.Add(ans);
        }
        ans.Evaluation = evaluation;

        if (updatedTotalScore.HasValue) item.Score = updatedTotalScore.Value;
        if (isEvaluated.HasValue) item.IsEvaluated = isEvaluated.Value;
    }

    public void UpdateScore(int submissionId, double score)
    {
        if (GetAll().FirstOrDefault(s => s.Id == submissionId) is { } s) s.Score = score;
    }

    public void SaveManualOverrides(
        int submissionId,
        IEnumerable<(int QuestionId, double? ManualScore, string InstructorNote)> overrides,
        double totalScore,
        bool isEvaluated)
    {
        var item = _items.FirstOrDefault(s => s.Id == submissionId)
            ?? throw new InvalidOperationException($"Gönderim bulunamadı (Id: {submissionId}).");

        foreach (var (questionId, manualScore, instructorNote) in overrides)
        {
            var ans = item.Answers.FirstOrDefault(a => a.QuestionId == questionId);
            if (ans == null)
            {
                ans = new Answer { QuestionId = questionId };
                item.Answers.Add(ans);
            }
            ans.ManualScore = manualScore;
            ans.InstructorNote = instructorNote ?? "";
        }

        item.Score = totalScore;
        item.IsEvaluated = isEvaluated;
    }

    public void UpdateSubmissionEvaluation(Submission submission)
    {
        ArgumentNullException.ThrowIfNull(submission);
        var item = _items.FirstOrDefault(s => s.Id == submission.Id)
            ?? throw new InvalidOperationException($"Gönderim bulunamadı (Id: {submission.Id}).");

        item.Score = submission.Score;
        item.IsEvaluated = submission.IsEvaluated;

        foreach (var ans in submission.Answers)
        {
            if (ans.Evaluation == null) continue;
            var target = item.Answers.FirstOrDefault(a => a.QuestionId == ans.QuestionId);
            if (target == null)
            {
                target = new Answer { QuestionId = ans.QuestionId, Code = ans.Code ?? "" };
                item.Answers.Add(target);
            }
            target.Evaluation = ans.Evaluation;
        }
    }
}

public class InMemoryLogService : ILogService
{
    private readonly List<LogEntry> _items = new();
    public void Log(string message) => _items.Add(new LogEntry { Message = message });
    public IReadOnlyList<LogEntry> GetAll() => _items.ToList();
}
