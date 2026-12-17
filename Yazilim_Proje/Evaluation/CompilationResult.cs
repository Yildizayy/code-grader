namespace ProgLab.Evaluation;

/// <summary>
/// <see cref="GccCompilerService"/> tarafından üretilen C derleme sonucu modeli.
/// </summary>
public sealed record CompilationResult
{
    private readonly string _executablePath = string.Empty;
    private readonly string _workingDirectory = string.Empty;
    private readonly string _compilerOutput = string.Empty;

    /// <summary>Derleme başarılı oldu ve çalıştırılabilir dosya üretildiyse <c>true</c>.</summary>
    public bool Success { get; init; }

    /// <summary>Başarılı derleme sonucu oluşan <c>main.exe</c> tam yolu.</summary>
    public string ExecutablePath
    {
        get => _executablePath;
        init => _executablePath = value ?? string.Empty;
    }

    /// <summary>Derleme için oluşturulan izole geçici klasörün yolu.</summary>
    public string WorkingDirectory
    {
        get => _workingDirectory;
        init => _workingDirectory = value ?? string.Empty;
    }

    /// <summary>Derleyicinin hata/uyarı çıktısı (hiçbir zaman <c>null</c> olmaz).</summary>
    public string CompilerOutput
    {
        get => _compilerOutput;
        init => _compilerOutput = value ?? string.Empty;
    }

    /// <summary>Program kısıtlı (düşük bütünlük) klasörde üretildiyse <c>true</c>; bkz. <see cref="SandboxFolder"/>.</summary>
    public bool IsSandboxed { get; init; }

    /// <summary>Derleme işlemi zaman aşımına uğradıysa <c>true</c>.</summary>
    public bool TimedOut { get; init; }

    /// <summary>Derleme işleminin milisaniye cinsinden toplam süresi.</summary>
    public long DurationMs { get; init; }
}
