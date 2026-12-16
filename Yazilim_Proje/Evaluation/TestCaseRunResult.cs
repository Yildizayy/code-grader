namespace ProgLab.Evaluation;

/// <summary>
/// <see cref="ProcessRunner"/> tarafından tek bir test senaryosu için üretilen çalıştırma sonucu modeli.
/// </summary>
public sealed record TestCaseRunResult
{
    private readonly string _actualOutput = string.Empty;
    private readonly string _expectedOutput = string.Empty;
    private readonly string _errorDetail = string.Empty;

    /// <summary>Test senaryosunun 1-tabanlı sıra numarası.</summary>
    public int TestIndex { get; init; }

    /// <summary>Program hatasız tamamlandı ve normalize edilen çıktı beklenen çıktıyla eşleştiyse <c>true</c>.</summary>
    public bool Passed { get; init; }

    /// <summary>Program belirlenen süre sınırını aştığı için sonlandırıldıysa <c>true</c>.</summary>
    public bool TimedOut { get; init; }

    /// <summary>Program sıfır dışı çıkış koduyla kapandı, çöktü veya çıktı sınırını aştıysa <c>true</c>.</summary>
    public bool RuntimeError { get; init; }

    /// <summary>Programın işletim sistemine döndürdüğü çıkış kodu (timeout durumunda -1).</summary>
    public int ExitCode { get; init; }

    /// <summary>Programın <c>stdout</c> çıktısı (hiçbir zaman <c>null</c> olmaz).</summary>
    public string ActualOutput
    {
        get => _actualOutput;
        init => _actualOutput = value ?? string.Empty;
    }

    /// <summary>Test senaryosunun beklediği çıktı (hiçbir zaman <c>null</c> olmaz).</summary>
    public string ExpectedOutput
    {
        get => _expectedOutput;
        init => _expectedOutput = value ?? string.Empty;
    }

    /// <summary>Test çalıştırmasının milisaniye cinsinden süresi.</summary>
    public long ElapsedMs { get; init; }

    /// <summary>Süreç boyunca ölçülen tepe bellek kullanımı (bayt cinsinden).</summary>
    public long PeakMemoryBytes { get; init; }

    /// <summary>Sürecin harcadığı toplam işlemci çevrimi (karmaşıklık ölçümü için).</summary>
    public long CpuCycles { get; init; }

    /// <summary>Sürecin ayırdığı en yüksek bellek, kullanılmamış sayfalar dahil (karmaşıklık ölçümü için).</summary>
    public long PeakCommitBytes { get; init; }

    /// <summary>Timeout, çalışma zamanı hatası veya <c>stderr</c> detayı (hiçbir zaman <c>null</c> olmaz).</summary>
    public string ErrorDetail
    {
        get => _errorDetail;
        init => _errorDetail = value ?? string.Empty;
    }
}
