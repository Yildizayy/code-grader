using ProgLab.Models;

namespace ProgLab.Services;

// KİŞİ 3: Otomatik puanlama. Her soru eşit ağırlıklı, toplam 100 puan.
// Prototipte: çoktan seçmeli -> cevap anahtarı, klasik -> elle (0), kodlama -> ağırlıklı formül.
// TODO(Kişi 3): klasik soru puanlama, ağırlıkların eğitmen ekranından ayarlanması.
public class ScoringService : IScoringService
{
    public double Score(Exam exam, IEnumerable<Question> questions, IEnumerable<Answer> answers, ScoreWeights w)
    {
        var qs = questions.ToList();
        if (qs.Count == 0) return 0;

        double total = 0;
        foreach (var q in qs)
        {
            var a = answers.FirstOrDefault(x => x.QuestionId == q.Id);
            if (a == null) continue;

            switch (q.Type)
            {
                case QuestionType.MultipleChoice:
                    if (a.SelectedOptionIndex == q.CorrectOptionIndex) total += 1;
                    break;

                case QuestionType.Coding when a.Evaluation is { Compiled: true } ev:
                    double tests = ev.TotalTests == 0 ? 0 : (double)ev.PassedTests / ev.TotalTests;
                    double time = ev.Complexity.Time == q.ExpectedTimeComplexity ? 1 : 0;
                    double space = ev.Complexity.Space == q.ExpectedSpaceComplexity ? 1 : 0;
                    total += w.TestCases * tests + w.TimeComplexity * time + w.SpaceComplexity * space;
                    break;
            }
        }
        return Math.Round(total / qs.Count * 100, 1);
    }
}
