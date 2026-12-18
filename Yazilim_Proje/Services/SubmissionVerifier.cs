using System.Threading.Channels;
using ProgLab.Data;
using ProgLab.Evaluation;
using ProgLab.Models;

namespace ProgLab.Services;

/// <summary>
/// Öğrenciden gelen kod sonuçlarına güvenmez: kodları eğitmen bilgisayarında sırayla yeniden derleyip
/// test eder ve puanı bu sonuca göre günceller. Öğrenci kodu kısıtlı klasörde çalıştırılır
/// (bkz. SandboxFolder); kısıtlama kurulamazsa veya gcc yoksa kod çalıştırılmaz ve sonuç "doğrulanmadı" kalır.
/// </summary>
public sealed class SubmissionVerifier
{
    internal const string UnverifiedMark = "[Öğrenci bilgisayarının sonucu - eğitmen bilgisayarında henüz doğrulanmadı]";

    private readonly Channel<int> _queue = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });
    private readonly GccCodeEvaluator _evaluator = new(requireSandbox: true);
    private readonly SqliteSubmissionRepository _submissions;
    private readonly Action<Submission> _onUpdated;

    public SubmissionVerifier(SqliteSubmissionRepository submissions, Action<Submission> onUpdated)
    {
        _submissions = submissions;
        _onUpdated = onUpdated;
        _ = Task.Run(WorkAsync);
    }

    /// <summary>
    /// Sunucuda ilk kayıt anında istemci sonuçlarına güvenmeden oluşturulan 0 puanlı yer tutucu.
    /// Gerçek puan yalnızca <see cref="VerifyAsync"/> eğitmen bilgisayarında tamamlandığında yazılır.
    /// </summary>
    internal static EvaluationResult CreateUnverifiedPlaceholder(int totalTests) => new()
    {
        Compiled = false,
        PassedTests = 0,
        TotalTests = Math.Max(0, totalTests),
        Complexity = new ComplexityResult { Time = "?", Space = "?" },
        PeakMemory = null,
        RunTimeMs = null,
        CompilerOutput = UnverifiedMark
    };

    /// <summary>Ağdan gelen kod sonuçlarını "doğrulanmadı" olarak işaretler; işaret doğrulamadan sonra kalkar.</summary>
    public static void MarkUnverified(Submission submission)
    {
        foreach (var answer in submission.Answers)
        {
            if (answer.Evaluation is { } ev && !ev.CompilerOutput.StartsWith(UnverifiedMark, StringComparison.Ordinal))
                ev.CompilerOutput = $"{UnverifiedMark}\n{ev.CompilerOutput}";
        }
    }

    public void Enqueue(Submission submission)
    {
        if (submission.Answers.Any(a => !string.IsNullOrWhiteSpace(a.Code) || a.Evaluation != null))
            _queue.Writer.TryWrite(submission.Id);
    }

    /// <summary>Uygulama doğrulama bitmeden kapatıldıysa yarım kalanları yeniden sıraya alır.</summary>
    public void EnqueueUnfinished()
    {
        foreach (var s in _submissions.GetAll())
        {
            if (s.Answers.Any(a => a.Evaluation?.CompilerOutput.StartsWith(UnverifiedMark, StringComparison.Ordinal) == true))
                _queue.Writer.TryWrite(s.Id);
        }
    }

    private async Task WorkAsync()
    {
        await foreach (int id in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                await VerifyAsync(id).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppServices.Logs.Log($"Kod doğrulama yapılamadı (Gönderim #{id}), kod puanı doğrulanmamış/0 olarak bırakıldı: {ex.Message}");
            }
        }
    }

    private async Task VerifyAsync(int submissionId)
    {
        if (_submissions.GetById(submissionId) is not { } submission || AppServices.Exams.GetById(submission.ExamId) is not { } exam)
            return; // Öğrenci yeniden teslim etmiş ya da sınav silinmiş

        var questions = exam.QuestionIds.Select(AppServices.Questions.GetById).OfType<Question>().ToList();
        int changed = 0, verified = 0;

        foreach (var answer in submission.Answers)
        {
            var question = questions.FirstOrDefault(q => q.Id == answer.QuestionId);
            if (question is not { Type: QuestionType.Coding })
                continue;

            // Boş kod + sahte Evaluation bypass'ını kapat: kod boşsa gelen Evaluation sıfırlanır ve 0 puan yazılır
            if (string.IsNullOrWhiteSpace(answer.Code))
            {
                if (answer.Evaluation != null)
                {
                    var zeroEval = new EvaluationResult
                    {
                        Compiled = false,
                        PassedTests = 0,
                        TotalTests = question.TestCases?.Count ?? 0,
                        Complexity = new ComplexityResult { Time = "?", Space = "?" },
                        PeakMemory = null,
                        RunTimeMs = null,
                        CompilerOutput = "Boş kod gönderildiği için değerlendirme sıfırlandı (0 puan)."
                    };
                    answer.Evaluation = zeroEval;
                    _submissions.UpdateCodeEvaluation(submissionId, question.Id, zeroEval);
                    verified++;
                    changed++;
                }
                continue;
            }

            if (answer.Evaluation == null && !exam.AutoEvaluateOnSubmit)
                continue; // Sınav ayarı gereği öğrencinin çalıştırmadığı kod değerlendirilmez

            if (!CompilerLocator.TryLocate(out _, out _))
                throw new InvalidOperationException("Bu bilgisayarda GCC bulunamadı.");

            var claimed = answer.Evaluation;
            var actual = await _evaluator.EvaluateAsync(answer.Code, question).ConfigureAwait(false);
            verified++;
            if (claimed != null &&
                !claimed.CompilerOutput.StartsWith(UnverifiedMark, StringComparison.Ordinal) &&
                (claimed.Compiled != actual.Compiled || claimed.PassedTests != actual.PassedTests))
            {
                changed++;
                AppServices.Logs.Log(
                    $"UYARI: Kod sonucu uyuşmuyor: [Öğrenci: {submission.StudentName}] [Sınav #{exam.Id}] [Soru #{question.Id}] " +
                    $"öğrenciden gelen {claimed.PassedTests}/{claimed.TotalTests}, eğitmen bilgisayarında {actual.PassedTests}/{actual.TotalTests}. Eğitmen bilgisayarının sonucu geçerli sayıldı.");
            }

            answer.Evaluation = actual;
            _submissions.UpdateCodeEvaluation(submissionId, question.Id, actual);
        }

        if (verified == 0)
            return;

        foreach (var question in questions)
        {
            if (question.Type == QuestionType.Classic)
            {
                var matchingAns = submission.Answers.FirstOrDefault(a => a.QuestionId == question.Id);
                string effectiveKey = SqliteQuestionRepository.ResolveEffectiveAnswerKey(question, matchingAns);
                if (!string.IsNullOrWhiteSpace(effectiveKey))
                    question.AnswerKey = effectiveKey;
            }
        }

        submission.Score = AppServices.Scoring.Score(exam, questions, submission.Answers, exam.Weights ?? AppServices.Weights);
        _submissions.UpdateScore(submissionId, submission.Score);
        AppServices.Logs.Log($"Kodlar eğitmen bilgisayarında doğrulandı: [Öğrenci: {submission.StudentName}] [Sınav: {exam.Title}] [{verified} soru, {changed} uyuşmazlık] [Puan: {submission.Score:F1}]");
        _onUpdated(submission);
    }
}
