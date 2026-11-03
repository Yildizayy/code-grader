using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Evaluation;

// KİŞİ 4: PROTOTİP için sahte değerlendirme motoru.
// TODO(Kişi 4):
//   1) Kodu geçici dosyaya yaz, gcc ile derle, hataları CompilerOutput'a koy.
//   2) Her TestCase için çalıştır (timeout ile), çıktıyı karşılaştır.
//   3) Artan girdi boyutlarıyla süre/bellek ölç, büyüme eğiliminden O(...) sınıfını bul.

public class StubCodeEvaluator : ICodeEvaluator
{
    public async Task<EvaluationResult> EvaluateAsync(string cCode, Question question)
    {
        await Task.Delay(300); // derleme simülasyonu

        if (string.IsNullOrWhiteSpace(cCode))
            return new EvaluationResult { Compiled = false, CompilerOutput = "Hata: kod boş." };

        return new EvaluationResult
        {
            Compiled = true,
            CompilerOutput = "[STUB] Derleme başarılı (gerçek derleme henüz yok).",
            PassedTests = 0,
            TotalTests = question.TestCases.Count,
            Complexity = new ComplexityResult { Time = "?", Space = "?" }
        };
    }
}
