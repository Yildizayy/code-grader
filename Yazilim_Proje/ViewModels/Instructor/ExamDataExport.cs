using System.Globalization;
using System.IO;
using System.Text;
using ProgLab.Data;
using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.ViewModels.Instructor;

/// <summary>
/// Bir sınavın sorularını veya sonuçlarını CSV dosyasına yazar. Veritabanı ekranı yalnızca yöneticiye açık
/// olduğu için eğitmenler kendi sınavlarının verisini bu dosyalarla alır.
/// </summary>
public static class ExamDataExport
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    /// <summary>Sorular, şıklar, doğru cevaplar, puanlar ve beklenen karmaşıklıklar.</summary>
    public static void WriteQuestions(string filePath, Exam exam)
    {
        var questions = QuestionsOf(exam);
        var (sb, row) = NewCsv();
        void Row(params object?[] cells) => row(cells);
        Header(row, sb, exam, "LabRat Sınav Soruları", AppServices.Submissions.GetByExam(exam.Id).Count);

        Row("SORULAR");
        Row("Soru No", "Soru ID", "Tür", "Kategori", "Puan", "Soru Metni", "Şıklar", "Doğru Cevap / Cevap Anahtarı",
            "Beklenen Zaman", "Beklenen Bellek", "Test Sayısı");
        for (int i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            string options = string.Join(" | ", q.Options.Select((o, k) => $"{(char)('A' + k)}) {o}"));
            string correct = q.Type switch
            {
                QuestionType.MultipleChoice when q.CorrectOptionIndex >= 0 && q.CorrectOptionIndex < q.Options.Count
                    => $"{(char)('A' + q.CorrectOptionIndex)}) {q.Options[q.CorrectOptionIndex]}",
                QuestionType.Classic => q.AnswerKey,
                _ => ""
            };
            Row(i + 1, q.Id, ExamAnalysis.TypeLabel(q.Type), q.Category,
                ScoringService.ResolveQuestionMaxPoints(exam, q.Id, questions.Count).ToString("0.#", Tr),
                q.Text, options, correct, q.ExpectedTimeComplexity, q.ExpectedSpaceComplexity,
                q.Type == QuestionType.Coding ? q.TestCases.Count : "");
        }

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    /// <summary>Öğrenci puanları ve her öğrencinin her soruya verdiği cevap (kod, test ve karmaşıklık sonuçları dahil).</summary>
    public static void WriteResults(string filePath, Exam exam)
    {
        var questions = QuestionsOf(exam);
        var submissions = AppServices.Submissions.GetByExam(exam.Id).OrderBy(s => s.StudentName, StringComparer.Create(Tr, true)).ToList();
        var (sb, row) = NewCsv();
        void Row(params object?[] cells) => row(cells);
        Header(row, sb, exam, "LabRat Sınav Sonuçları", submissions.Count);

        Row("ÖĞRENCİ SONUÇLARI");
        Row("Öğrenci", "Öğrenci No", "Toplam Puan", "Gönderim", "Değerlendirildi");
        foreach (var s in submissions)
            Row(s.StudentName, s.DisplayStudentNumber, s.Score.ToString("0.0", Tr), s.SubmittedAt.ToString("dd.MM.yyyy HH:mm:ss", Tr),
                s.IsEvaluated ? "Evet" : "Hayır");
        sb.AppendLine();

        // Sınav sırasında bağlanıp gönderim yapmayanlar (yoklama kaydından)
        bool ended = !AppServices.TcpServer.IsExamRunning(exam.Id);
        var attendance = SqliteAttendanceRepository.GetByExam(exam.Id).Where(a => !a.HasSubmitted).ToList();
        Row("BAĞLANIP GÖNDERMEYEN ÖĞRENCİLER");
        if (attendance.Count == 0)
            Row("Yok");
        else
        {
            Row("Öğrenci", "Öğrenci No", "Durum", "İlk Bağlantı", "Son Görülme", "Kopma Sayısı");
            foreach (var a in attendance)
                Row(a.FullName, a.StudentNumber == "" ? "-" : a.StudentNumber, a.StatusText(ended),
                    a.FirstSeenAt.ToString("dd.MM.yyyy HH:mm:ss", Tr), a.LastSeenAt.ToString("dd.MM.yyyy HH:mm:ss", Tr), a.DisconnectCount);
        }
        sb.AppendLine();

        Row("ÖĞRENCİ CEVAPLARI");
        Row("Öğrenci", "Öğrenci No", "Soru No", "Tür", "Cevap", "Soru Puanı (%)", "Doğru mu",
            "Derlendi", "Geçen Test", "Zaman Karmaşıklığı", "Bellek Karmaşıklığı", "Çalışma Süresi", "Tepe Bellek");
        foreach (var s in submissions)
        {
            for (int i = 0; i < questions.Count; i++)
            {
                var q = questions[i];
                var a = s.Answers.FirstOrDefault(x => x.QuestionId == q.Id);
                var o = ExamAnalysis.Evaluate(q, a, exam.Weights);
                bool coding = q.Type == QuestionType.Coding && o.HasEvaluation;
                Row(s.StudentName, s.DisplayStudentNumber, i + 1, ExamAnalysis.TypeLabel(q.Type), AnswerText(q, a),
                    (o.Fraction * 100).ToString("0", Tr), o.IsEmpty ? "Boş" : o.IsCorrect ? "Evet" : "Hayır",
                    coding ? (o.Compiled ? "Evet" : "Hayır") : "",
                    coding ? $"{o.PassedTests}/{o.TotalTests}" : "",
                    coding ? o.MeasuredTime : "", coding ? o.MeasuredSpace : "",
                    coding ? ExamAnalysis.DisplayRunTime(o.RunTimeMs) : "",
                    coding ? ExamAnalysis.DisplayMemory(o.PeakMemory) : "");
            }
        }

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(true));
    }

    private static List<Question> QuestionsOf(Exam exam)
        => ExamAnalysis.QuestionsOf(exam, AppServices.Questions.GetAll().ToDictionary(q => q.Id));

    // Türkçe Excel için ';' ayırıcı ve BOM'lu UTF-8 (Raporlar ekranıyla aynı)
    private static (StringBuilder Sb, Action<object?[]> Row) NewCsv()
    {
        var sb = new StringBuilder();
        return (sb, cells => sb.AppendLine(string.Join(";", cells.Select(c => Csv(Convert.ToString(c, Tr) ?? "")))));
    }

    private static void Header(Action<object?[]> row, StringBuilder sb, Exam exam, string title, int submissionCount)
    {
        row(new object?[] { title });
        row(new object?[] { "Sınav", exam.Title });
        row(new object?[] { "Sınav ID", exam.Id });
        row(new object?[] { "Tarih", exam.ExamDateDisplayText, "Saat", $"{exam.StartTime} - {exam.EndTime}", "Süre (dk)", exam.DurationMinutes });
        row(new object?[] { "Gönderim Sayısı", submissionCount });
        row(new object?[] { "Dışa Aktarma", DateTime.Now.ToString("dd.MM.yyyy HH:mm", Tr) });
        sb.AppendLine();
    }

    private static string AnswerText(Question q, Answer? a)
    {
        if (a == null) return "";
        return q.Type switch
        {
            QuestionType.MultipleChoice => a.SelectedOptionIndex >= 0 && a.SelectedOptionIndex < q.Options.Count
                ? $"{(char)('A' + a.SelectedOptionIndex)}) {q.Options[a.SelectedOptionIndex]}"
                : "",
            QuestionType.Classic => a.Text?.Trim() ?? "",
            _ => a.Code?.Trim() ?? ""
        };
    }

    private static string Csv(string value)
        => value.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
}
