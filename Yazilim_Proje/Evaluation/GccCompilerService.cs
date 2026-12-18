using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace ProgLab.Evaluation;

/// <summary>
/// Öğrenci C kodlarını izole geçici klasörde <c>gcc</c> ile gerçek zamanlı derleyen,
/// paralel akış okuma ile deadlock'u önleyen ve zaman aşımı koruması sağlayan derleme servisi.
/// </summary>
public sealed class GccCompilerService
{
    private const string SourceFileName = "main.c";
    private const string ExecutableFileName = "main.exe";
    private const int MaxCompilerOutputBytes = 16 * 1024;
    private const string TruncationNotice = "\n... [Derleyici çıktısı 16 KB sınırını aştığı için kısaltıldı]";

    private static readonly Regex IncludeDirectiveRegex = new(
        @"#\s*include\s*[<""](?<target>[^"">\r\n]+)[>""]",
        RegexOptions.Compiled);

    private static readonly Regex LineContinuationRegex = new(
        @"\\\r?\n",
        RegexOptions.Compiled);

    private static readonly TimeSpan DefaultCompileTimeout = TimeSpan.FromSeconds(10);
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static readonly string TempRootDirectory = Path.Combine(Path.GetTempPath(), "ProgLab");

    private readonly TimeSpan _compileTimeout;

    public GccCompilerService(TimeSpan? compileTimeout = null)
    {
        _compileTimeout = compileTimeout is { Ticks: > 0 } timeout ? timeout : DefaultCompileTimeout;
    }

    /// <summary>
    /// Verilen C kaynak kodunu izole bir geçici klasörde GCC ile derler.
    /// Başarılı derleme sonrası dönen <see cref="CompilationResult.WorkingDirectory"/> klasörünü
    /// işiniz bittiğinde <see cref="Cleanup(string)"/> ile temizlemelisiniz.
    /// </summary>
    public async Task<CompilationResult> CompileAsync(string cCode, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(cCode))
        {
            stopwatch.Stop();
            return new CompilationResult
            {
                Success = false,
                CompilerOutput = "Hata: Derlenecek C kodu boş olamaz.",
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }

        if (TryFindDisallowedIncludePath(cCode, out string blockedInclude))
        {
            stopwatch.Stop();
            return new CompilationResult
            {
                Success = false,
                CompilerOutput = $"Güvenlik hatası: Yerel dosya yolu veya üst dizin geçişi içeren #include yönergesi engellendi ({blockedInclude}).",
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }

        if (!CompilerLocator.TryLocate(out string gccPath, out string locatorError))
        {
            stopwatch.Stop();
            return new CompilationResult
            {
                Success = false,
                CompilerOutput = locatorError,
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }

        string workingDir = Path.Combine(TempRootDirectory, $"eval_{Guid.NewGuid():N}");
        string sourcePath = Path.Combine(workingDir, SourceFileName);
        string executablePath = Path.Combine(workingDir, ExecutableFileName);

        try
        {
            Directory.CreateDirectory(workingDir);
            bool sandboxed = await SandboxFolder.TryRestrictAsync(workingDir, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(sourcePath, cCode, Utf8NoBom, cancellationToken).ConfigureAwait(false);

            var startInfo = BuildProcessStartInfo(gccPath, workingDir);

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start())
            {
                Cleanup(workingDir);
                stopwatch.Stop();
                return new CompilationResult
                {
                    Success = false,
                    CompilerOutput = "Hata: GCC derleyici süreci başlatılamadı.",
                    DurationMs = stopwatch.ElapsedMilliseconds
                };
            }

            // Deadlock'u önlemek için stdout ve stderr akışları süreç bitmeden paralel okunur
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
            Task<string> stderrTask = process.StandardError.ReadToEndAsync();

            using var timeoutCts = new CancellationTokenSource(_compileTimeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

            bool timedOut = false;
            try
            {
                await process.WaitForExitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                timedOut = true;
                TryKillProcessTree(process);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                Cleanup(workingDir);
                throw;
            }

            if (timedOut)
            {
                string partialOutput = await ReadPartialOutputSafelyAsync(stdoutTask, stderrTask, workingDir).ConfigureAwait(false);
                Cleanup(workingDir);
                stopwatch.Stop();

                string timeoutMessage = $"Hata: Derleme işlemi {(int)_compileTimeout.TotalSeconds} saniye zaman aşımına uğradı ve sonlandırıldı.";
                string combinedTimeoutOutput = string.IsNullOrWhiteSpace(partialOutput)
                    ? timeoutMessage
                    : TruncateToMaxBytes($"{timeoutMessage}\n{partialOutput}", MaxCompilerOutputBytes);

                return new CompilationResult
                {
                    Success = false,
                    CompilerOutput = combinedTimeoutOutput,
                    TimedOut = true,
                    DurationMs = stopwatch.ElapsedMilliseconds
                };
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            string formattedOutput = FormatCompilerOutput(stdout, stderr, workingDir);

            bool succeeded = process.ExitCode == 0 && File.Exists(executablePath);
            stopwatch.Stop();

            if (!succeeded)
            {
                Cleanup(workingDir);
                return new CompilationResult
                {
                    Success = false,
                    CompilerOutput = string.IsNullOrWhiteSpace(formattedOutput)
                        ? $"Derleme başarısız oldu (çıkış kodu: {process.ExitCode})."
                        : formattedOutput,
                    TimedOut = false,
                    DurationMs = stopwatch.ElapsedMilliseconds
                };
            }

            return new CompilationResult
            {
                Success = true,
                ExecutablePath = executablePath,
                WorkingDirectory = workingDir,
                IsSandboxed = sandboxed,
                CompilerOutput = formattedOutput,
                TimedOut = false,
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }
        catch (OperationCanceledException)
        {
            Cleanup(workingDir);
            throw;
        }
        catch (Exception ex)
        {
            Cleanup(workingDir);
            stopwatch.Stop();
            return new CompilationResult
            {
                Success = false,
                CompilerOutput = TruncateToMaxBytes($"Derleme sırasında beklenmeyen hata: {ex.Message}", MaxCompilerOutputBytes),
                TimedOut = false,
                DurationMs = stopwatch.ElapsedMilliseconds
            };
        }
    }

    /// <summary>
    /// Karmaşıklık ölçümü için aynı kaynağı ikinci kez derler: optimizasyon kapalıdır (derleyici döngüleri
    /// silmesin), dizi sınırı aşımı programı hemen durdurur ve yığın büyüktür. Başarısızsa null döner.
    /// </summary>
    public async Task<string?> CompileForMeasurementAsync(string workingDirectory, CancellationToken cancellationToken = default)
    {
        const string outputName = "olcum.exe";
        if (!CompilerLocator.TryLocate(out string gccPath, out _))
            return null;

        try
        {
            var startInfo = BuildProcessStartInfo(gccPath, workingDirectory);
            startInfo.ArgumentList.Clear();
            foreach (var arg in new[]
            {
                "-O0", "-w", "-std=c11", "-fsanitize=bounds", "-fsanitize-undefined-trap-on-error",
                SourceFileName, "-o", outputName, "-lm", "-Wl,--stack,268435456"
            })
                startInfo.ArgumentList.Add(arg);

            using var process = new Process { StartInfo = startInfo };
            if (!process.Start()) return null;
            Task reads = Task.WhenAll(process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(_compileTimeout);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
                await reads.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                TryKillProcessTree(process);
                throw;
            }

            string path = Path.Combine(workingDirectory, outputName);
            return process.ExitCode == 0 && File.Exists(path) ? path : null;
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// Derleme için oluşturulan geçici klasörü güvenli biçimde siler.
    /// Dosya kilidi veya erişim hatası durumunda istisna fırlatmaz.
    /// </summary>
    public void Cleanup(string workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
            return;

        try
        {
            string fullRoot = Path.GetFullPath(TempRootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            string fullTarget = Path.GetFullPath(workingDirectory);

            // Güvenlik: yalnızca ProgLab geçici kök dizini altındaki klasörlerin silinmesine izin ver
            if (!fullTarget.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
                return;

            if (!Directory.Exists(fullTarget))
                return;

            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    Directory.Delete(fullTarget, recursive: true);
                    return;
                }
                catch (IOException) when (attempt < 2)
                {
                    Thread.Sleep(40);
                }
                catch (UnauthorizedAccessException) when (attempt < 2)
                {
                    Thread.Sleep(40);
                }
            }
        }
        catch
        {
            // Dosya kilidi veya yetki sorunlarında uygulamanın akışını bozma
        }
    }

    private static ProcessStartInfo BuildProcessStartInfo(string gccPath, string workingDir)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = gccPath,
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // gcc -O2 -Wall -Wextra -std=c11 main.c -o main.exe -lm
        startInfo.ArgumentList.Add("-O2");
        startInfo.ArgumentList.Add("-Wall");
        startInfo.ArgumentList.Add("-Wextra");
        startInfo.ArgumentList.Add("-std=c11");
        startInfo.ArgumentList.Add(SourceFileName);
        startInfo.ArgumentList.Add("-o");
        startInfo.ArgumentList.Add(ExecutableFileName);
        startInfo.ArgumentList.Add("-lm");

        // gcc PATH dışında bir MSYS2/MinGW dizininde bulunduysa alt araçları (cc1, ld, DLL'ler) bulabilmesi için PATH'e ekle
        string? gccDir = Path.GetDirectoryName(gccPath);
        if (!string.IsNullOrWhiteSpace(gccDir))
        {
            string currentPath = startInfo.Environment.TryGetValue("PATH", out string? existing) && existing != null
                ? existing
                : Environment.GetEnvironmentVariable("PATH") ?? string.Empty;

            if (!currentPath.Contains(gccDir, StringComparison.OrdinalIgnoreCase))
            {
                startInfo.Environment["PATH"] = string.IsNullOrEmpty(currentPath)
                    ? gccDir
                    : $"{gccDir}{Path.PathSeparator}{currentPath}";
            }
        }

        return startInfo;
    }

    private static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Süreç tam bu anda kendiliğinden kapanmış olabilir
        }
    }

    private static async Task<string> ReadPartialOutputSafelyAsync(Task<string> stdoutTask, Task<string> stderrTask, string workingDir)
    {
        try
        {
            Task allReads = Task.WhenAll(stdoutTask, stderrTask);
            Task finished = await Task.WhenAny(allReads, Task.Delay(500)).ConfigureAwait(false);
            if (finished != allReads)
                return string.Empty;

            return FormatCompilerOutput(await stdoutTask.ConfigureAwait(false), await stderrTask.ConfigureAwait(false), workingDir);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static string FormatCompilerOutput(string stdout, string stderr, string workingDir)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(stderr))
            sb.Append(stderr.Trim());

        if (!string.IsNullOrWhiteSpace(stdout))
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.Append(stdout.Trim());
        }

        if (sb.Length == 0)
            return string.Empty;

        string cleaned = SanitizeWorkingDirectoryPaths(sb.ToString(), workingDir);
        return TruncateToMaxBytes(cleaned, MaxCompilerOutputBytes);
    }

    private static string SanitizeWorkingDirectoryPaths(string output, string workingDir)
    {
        if (string.IsNullOrEmpty(output) || string.IsNullOrEmpty(workingDir))
            return output;

        string fullDir = Path.GetFullPath(workingDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string slashDir = fullDir.Replace('\\', '/');

        string result = output;
        result = result.Replace(fullDir + "\\", string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace(fullDir + "/", string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace(slashDir + "/", string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace(slashDir + "\\", string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace(fullDir, string.Empty, StringComparison.OrdinalIgnoreCase);
        result = result.Replace(slashDir, string.Empty, StringComparison.OrdinalIgnoreCase);
        return result;
    }

    private static string TruncateToMaxBytes(string text, int maxBytes)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        byte[] bytes = Encoding.UTF8.GetBytes(text);
        if (bytes.Length <= maxBytes)
            return text;

        byte[] noticeBytes = Encoding.UTF8.GetBytes(TruncationNotice);
        int allowedContentBytes = Math.Max(0, maxBytes - noticeBytes.Length);

        // Çok baytlı UTF-8 karakterlerini (örn. Türkçe karakterler) ortadan bölmemek için sınır geriye çekilir
        int cutLength = allowedContentBytes;
        while (cutLength > 0 && (bytes[cutLength] & 0b1100_0000) == 0b1000_0000)
        {
            cutLength--;
        }

        string truncated = Encoding.UTF8.GetString(bytes, 0, cutLength).TrimEnd();
        return truncated + TruncationNotice;
    }

    /// <summary>
    /// <c>#include</c> yönergelerinde mutlak yerel yol (<c>/</c>, <c>\</c>, <c>:</c>) veya üst dizin geçişi
    /// (<c>..</c>) bulunup bulunmadığını denetler. Standart C başlıklarına (<c>&lt;stdio.h&gt;</c> vb.) izin verilir.
    /// </summary>
    private static bool TryFindDisallowedIncludePath(string cCode, out string blockedTarget)
    {
        blockedTarget = "";
        string unfolded = LineContinuationRegex.Replace(cCode, string.Empty);

        foreach (Match match in IncludeDirectiveRegex.Matches(unfolded))
        {
            string target = match.Groups["target"].Value.Trim();
            if (target.Length == 0)
                continue;

            bool disallowed =
                target.StartsWith("/", StringComparison.Ordinal) ||
                target.StartsWith("\\", StringComparison.Ordinal) ||
                target.StartsWith("..", StringComparison.Ordinal) ||
                target.StartsWith(":", StringComparison.Ordinal) ||
                target.Contains("..", StringComparison.Ordinal) ||
                target.Contains(':', StringComparison.Ordinal);

            if (disallowed)
            {
                blockedTarget = target;
                return true;
            }
        }

        return false;
    }
}
