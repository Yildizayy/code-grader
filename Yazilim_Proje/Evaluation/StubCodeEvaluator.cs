using ProgLab.Models;
using ProgLab.Services;

namespace ProgLab.Evaluation;

// C kodu derleme ve test çalıştırma motoru bağlanana kadar kullanılan geçici değerlendirici.
// Gerçek motor eklendiğinde geçici dosyada gcc ile derleme, timeout'lu test çalıştırma
// ve girdi boyutuna göre zaman/bellek karmaşıklığı tahmini bu arayüz arkasında yapılacaktır.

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
