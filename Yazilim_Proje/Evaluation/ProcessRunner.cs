using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ProgLab.Evaluation;

/// <summary>
/// Derlenmiş C çalıştırılabilir dosyasını (<c>main.exe</c>) tek tek test senaryolarıyla
/// izole biçimde yürüten; zaman aşımı, aşırı çıktı koruması, çalışma süresi ve tepe bellek
/// ölçümü yapan test çalıştırıcı sınıfı.
/// </summary>
public sealed class ProcessRunner
{
    public const int DefaultTimeoutMs = 2000;
    public const int MaxOutputBytes = 1024 * 1024; // 1 MB (sonsuz printf koruması)
    public const long MaxProcessMemoryBytes = 256L * 1024 * 1024; // 256 MB RAM sınırı (Job Object)
    public const uint MaxActiveProcesses = 1; // Fork bomb / system() alt süreç engeli

    private const int MemoryPollIntervalMs = 5;
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <summary>
    /// Verilen çalıştırılabilir dosyayı <paramref name="input"/> girdisiyle yürütür,
    /// <paramref name="timeoutMs"/> süresi ve 1 MB çıktı sınırı içinde çalıştığını doğrular,
    /// tepe bellek kullanımını ölçer ve çıktıyı <paramref name="expectedOutput"/> ile karşılaştırır.
    /// </summary>
    public async Task<TestCaseRunResult> RunTestCaseAsync(
        string executablePath,
        string workingDirectory,
        string input,
        string expectedOutput,
        int testIndex = 1,
        int timeoutMs = DefaultTimeoutMs,
        CancellationToken cancellationToken = default)
    {
        string safeInput = input ?? string.Empty;
        string safeExpected = expectedOutput ?? string.Empty;
        int effectiveTimeoutMs = timeoutMs > 0 ? timeoutMs : DefaultTimeoutMs;

        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return new TestCaseRunResult
            {
                TestIndex = testIndex,
                Passed = false,
                RuntimeError = true,
                ExitCode = -1,
                ExpectedOutput = safeExpected,
                ErrorDetail = "Çalıştırılabilir program dosyası bulunamadı."
            };
        }

        string effectiveWorkingDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : Path.GetDirectoryName(executablePath) ?? string.Empty;

        var startInfo = BuildProcessStartInfo(executablePath, effectiveWorkingDir);
        var stopwatch = Stopwatch.StartNew();

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                stopwatch.Stop();
                return new TestCaseRunResult
                {
                    TestIndex = testIndex,
                    Passed = false,
                    RuntimeError = true,
                    ExitCode = -1,
                    ExpectedOutput = safeExpected,
                    ElapsedMs = stopwatch.ElapsedMilliseconds,
                    ErrorDetail = "Program süreci başlatılamadı."
                };
            }
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            return new TestCaseRunResult
            {
                TestIndex = testIndex,
                Passed = false,
                RuntimeError = true,
                ExitCode = -1,
                ExpectedOutput = safeExpected,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                ErrorDetail = $"Program başlatılırken hata oluştu: {ex.Message}"
            };
        }

        // Öğrenci sürecini Windows Job Object ile sınırla (fork bomb, RAM bombası ve yetim süreç koruması)
        using var jobSandbox = ProcessJobSandbox.TryCreateAndAssign(process, MaxProcessMemoryBytes, MaxActiveProcesses);

        long peakMemoryBytes = SamplePeakMemoryBytes(process);
        int outputLimitExceededFlag = 0;

        using var timeoutCts = new CancellationTokenSource(effectiveTimeoutMs);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        using var monitorCts = new CancellationTokenSource();

        // Sonsuz printf veya aşırı stderr üretimine karşı akışları 1 MB sınırıyla paralel oku
        Task<(string Text, bool LimitExceeded)> stdoutTask = ReadStreamBoundedAsync(
            process.StandardOutput.BaseStream,
            MaxOutputBytes,
            () =>
            {
                Interlocked.Exchange(ref outputLimitExceededFlag, 1);
                TryKillProcessTree(process);
            });

        Task<(string Text, bool LimitExceeded)> stderrTask = ReadStreamBoundedAsync(
            process.StandardError.BaseStream,
            MaxOutputBytes,
            () =>
            {
                Interlocked.Exchange(ref outputLimitExceededFlag, 1);
                TryKillProcessTree(process);
            });

        // Süreç çalışırken kısa aralıklarla tepe bellek kullanımını örnekle
        Task memoryMonitorTask = Task.Run(async () =>
        {
            try
            {
                while (!monitorCts.Token.IsCancellationRequested)
                {
                    long sample = SamplePeakMemoryBytes(process);
                    UpdateMax(ref peakMemoryBytes, sample);

                    if (HasExitedSafe(process))
                        break;

                    await Task.Delay(MemoryPollIntervalMs, monitorCts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal sonlandırma
            }
        });

        // Girdiyi BOM'suz UTF-8 olarak yaz, flush et ve EOF için akışı mutlaka kapat
        Task stdinTask = WriteStandardInputSafelyAsync(process, safeInput, linkedCts.Token);

        bool timedOut = false;
        long cpuCycles = 0;
        long peakCommitBytes = 0;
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
            monitorCts.Cancel();
            throw;
        }
        finally
        {
            stopwatch.Stop();

            // Süreç handle'ı kapanmadan önce tepe belleği son kez oku (çok kısa süren programlar dahil)
            UpdateMax(ref peakMemoryBytes, SamplePeakMemoryBytes(process));
            (cpuCycles, peakCommitBytes) = ReadFinalUsage(process);

            monitorCts.Cancel();
            try { await memoryMonitorTask.ConfigureAwait(false); } catch { }
        }

        // stdin yazma görevinin güvenli şekilde sonlanmasını bekle
        try { await Task.WhenAny(stdinTask, Task.Delay(200)).ConfigureAwait(false); } catch { }

        (string stdout, bool stdoutExceeded) = await AwaitBoundedOutputSafelyAsync(stdoutTask).ConfigureAwait(false);
        (string stderr, bool stderrExceeded) = await AwaitBoundedOutputSafelyAsync(stderrTask).ConfigureAwait(false);

        bool outputLimitExceeded = stdoutExceeded || stderrExceeded || Volatile.Read(ref outputLimitExceededFlag) == 1;
        string cleanActual = NormalizeLineEndings(stdout);

        if (outputLimitExceeded)
        {
            return new TestCaseRunResult
            {
                TestIndex = testIndex,
                Passed = false,
                TimedOut = false,
                RuntimeError = true,
                ExitCode = GetExitCodeSafe(process, -1),
                ActualOutput = cleanActual,
                ExpectedOutput = safeExpected,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                PeakMemoryBytes = Volatile.Read(ref peakMemoryBytes),
                CpuCycles = cpuCycles,
                PeakCommitBytes = peakCommitBytes,
                ErrorDetail = "Çıktı sınırı (1 MB) aşıldı (olası sonsuz yazdırma döngüsü); süreç sonlandırıldı."
            };
        }

        if (timedOut)
        {
            return new TestCaseRunResult
            {
                TestIndex = testIndex,
                Passed = false,
                TimedOut = true,
                RuntimeError = false,
                ExitCode = -1,
                ActualOutput = cleanActual,
                ExpectedOutput = safeExpected,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                PeakMemoryBytes = Volatile.Read(ref peakMemoryBytes),
                CpuCycles = cpuCycles,
                PeakCommitBytes = peakCommitBytes,
                ErrorDetail = $"Zaman aşımı: Program {effectiveTimeoutMs} ms içinde tamamlanamadı (olası sonsuz döngü) ve sonlandırıldı."
            };
        }

        int exitCode = GetExitCodeSafe(process, -1);
        if (exitCode != 0)
        {
            string crashDescription = DescribeExitCode(exitCode);
            string trimmedStderr = stderr.Trim();
            string errorDetail = string.IsNullOrWhiteSpace(trimmedStderr)
                ? crashDescription
                : $"{crashDescription}\nstderr: {trimmedStderr}";

            return new TestCaseRunResult
            {
                TestIndex = testIndex,
                Passed = false,
                TimedOut = false,
                RuntimeError = true,
                ExitCode = exitCode,
                ActualOutput = cleanActual,
                ExpectedOutput = safeExpected,
                ElapsedMs = stopwatch.ElapsedMilliseconds,
                PeakMemoryBytes = Volatile.Read(ref peakMemoryBytes),
                CpuCycles = cpuCycles,
                PeakCommitBytes = peakCommitBytes,
                ErrorDetail = errorDetail
            };
        }

        bool passed = string.Equals(
            NormalizeOutputForComparison(stdout),
            NormalizeOutputForComparison(safeExpected),
            StringComparison.Ordinal);

        return new TestCaseRunResult
        {
            TestIndex = testIndex,
            Passed = passed,
            TimedOut = false,
            RuntimeError = false,
            ExitCode = 0,
            ActualOutput = cleanActual,
            ExpectedOutput = safeExpected,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
            PeakMemoryBytes = Volatile.Read(ref peakMemoryBytes),
                CpuCycles = cpuCycles,
                PeakCommitBytes = peakCommitBytes,
            ErrorDetail = stderr.Trim()
        };
    }

    /// <summary>
    /// Çıktıları karşılaştırma öncesi normalize eder: <c>\r\n</c> → <c>\n</c>,
    /// her satırın sağındaki gereksiz boşlukları (<c>TrimEnd</c>) ve sondaki boş satırları temizler.
    /// </summary>
    public static string NormalizeOutputForComparison(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return string.Empty;

        string unified = NormalizeLineEndings(text);
        string[] rawLines = unified.Split('\n');

        int endIndex = rawLines.Length - 1;
        for (int i = 0; i < rawLines.Length; i++)
        {
            rawLines[i] = rawLines[i].TrimEnd(' ', '\t');
        }

        while (endIndex >= 0 && rawLines[endIndex].Length == 0)
        {
            endIndex--;
        }

        if (endIndex < 0)
            return string.Empty;

        return string.Join('\n', rawLines, 0, endIndex + 1);
    }

    private static string NormalizeLineEndings(string text)
        => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static ProcessStartInfo BuildProcessStartInfo(string executablePath, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        // MSYS2/MinGW ile derlenen exe'lerin çalışma zamanı DLL'lerini bulabilmesi için GCC dizinini PATH'e ekle
        string? gccPath = CompilerLocator.FindGccPath();
        string? gccDir = string.IsNullOrWhiteSpace(gccPath) ? null : Path.GetDirectoryName(gccPath);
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

    private static async Task WriteStandardInputSafelyAsync(Process process, string input, CancellationToken ct)
    {
        try
        {
            if (!string.IsNullOrEmpty(input))
            {
                await process.StandardInput.WriteAsync(input.AsMemory(), ct).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // Süreç girdi okunurken erken kapandıysa yoksay
        }
        catch (OperationCanceledException)
        {
            // Zaman aşımı veya iptal durumunda çıkış
        }
        catch (ObjectDisposedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
            }
            catch
            {
                // Akış zaten kapalı olabilir
            }
        }
    }

    private static async Task<(string Text, bool LimitExceeded)> ReadStreamBoundedAsync(
        Stream stream,
        int maxBytes,
        Action onLimitExceeded)
    {
        using var memoryStream = new MemoryStream();
        byte[] buffer = new byte[4096];
        int totalBytes = 0;
        bool limitExceeded = false;

        try
        {
            while (true)
            {
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
                if (read == 0)
                    break;

                int remaining = maxBytes - totalBytes;
                if (read <= remaining)
                {
                    memoryStream.Write(buffer, 0, read);
                    totalBytes += read;
                }
                else
                {
                    if (remaining > 0)
                    {
                        memoryStream.Write(buffer, 0, remaining);
                        totalBytes += remaining;
                    }

                    limitExceeded = true;
                    onLimitExceeded();
                    break;
                }
            }
        }
        catch (IOException)
        {
            // Süreç sonlandırıldığında pipe kapanabilir
        }
        catch (ObjectDisposedException)
        {
        }

        return (DecodeUtf8Safely(memoryStream.GetBuffer(), (int)memoryStream.Length), limitExceeded);
    }

    private static async Task<(string Text, bool LimitExceeded)> AwaitBoundedOutputSafelyAsync(
        Task<(string Text, bool LimitExceeded)> readTask)
    {
        try
        {
            Task finished = await Task.WhenAny(readTask, Task.Delay(500)).ConfigureAwait(false);
            if (finished == readTask)
                return await readTask.ConfigureAwait(false);
        }
        catch
        {
            // Akış kapatılırken hata oluşursa boş dön
        }

        return (string.Empty, false);
    }

    private static string DecodeUtf8Safely(byte[] bytes, int length)
    {
        if (length <= 0)
            return string.Empty;

        // Sınır kesiminde çok baytlı bir UTF-8 karakteri yarım kaldıysa geri çek
        int safeLength = length;
        int continuationCount = 0;
        while (safeLength > 0 && (bytes[safeLength - 1] & 0b1100_0000) == 0b1000_0000)
        {
            continuationCount++;
            safeLength--;
        }

        if (safeLength > 0 && continuationCount > 0)
        {
            byte lead = bytes[safeLength - 1];
            int expectedBytes = (lead & 0b1110_0000) == 0b1100_0000 ? 2
                : (lead & 0b1111_0000) == 0b1110_0000 ? 3
                : (lead & 0b1111_1000) == 0b1111_0000 ? 4
                : 1;

            if (1 + continuationCount == expectedBytes)
            {
                safeLength = length; // karakter tam, geri çekmeye gerek yok
            }
            else
            {
                safeLength--; // yarım kalan başlangıç baytını da çıkar
            }
        }

        return safeLength > 0 ? Encoding.UTF8.GetString(bytes, 0, safeLength) : string.Empty;
    }

    private static long SamplePeakMemoryBytes(Process process)
    {
        long managedPeak = 0;
        try
        {
            process.Refresh();
            if (!process.HasExited)
            {
                managedPeak = process.PeakWorkingSet64;
            }
        }
        catch
        {
            // Süreç tam bu anda kapanmış olabilir
        }

        long win32Peak = TryReadWin32PeakWorkingSet(process);
        return Math.Max(managedPeak, win32Peak);
    }

    private static long TryReadWin32PeakWorkingSet(Process process)
    {
        if (!OperatingSystem.IsWindows())
            return 0;

        try
        {
            if (K32GetProcessMemoryInfo(process.Handle, out PROCESS_MEMORY_COUNTERS counters, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>()))
            {
                return (long)counters.PeakWorkingSetSize;
            }
        }
        catch
        {
            // Handle geçersiz veya erişilemiyorsa 0 dön
        }

        return 0;
    }

    /// <summary>Sürecin harcadığı toplam işlemci çevrimi ve ayırdığı en yüksek bellek (dokunulmamış sayfalar dahil).</summary>
    private static (long Cycles, long PeakCommit) ReadFinalUsage(Process process)
    {
        try
        {
            nint handle = process.Handle;
            long cycles = QueryProcessCycleTime(handle, out ulong c) ? (long)c : 0;
            long commit = K32GetProcessMemoryInfo(handle, out PROCESS_MEMORY_COUNTERS m, (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>())
                ? (long)m.PeakPagefileUsage
                : 0;
            return (cycles, commit);
        }
        catch
        {
            return (0, 0);
        }
    }

    private static void UpdateMax(ref long target, long candidate)
    {
        long current = Volatile.Read(ref target);
        while (candidate > current)
        {
            long prev = Interlocked.CompareExchange(ref target, candidate, current);
            if (prev == current)
                return;
            current = prev;
        }
    }

    private static bool HasExitedSafe(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {
            return true;
        }
    }

    private static int GetExitCodeSafe(Process process, int fallback)
    {
        try
        {
            return process.HasExited ? process.ExitCode : fallback;
        }
        catch
        {
            return fallback;
        }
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
            // Süreç zaten kapanmış olabilir
        }
    }

    private static string DescribeExitCode(int exitCode)
    {
        return unchecked((uint)exitCode) switch
        {
            0xC0000005 => "Çalışma zamanı hatası: Bellek erişim ihlali / Segmentation Fault (0xC0000005).",
            0xC00000FD => "Çalışma zamanı hatası: Yığın taşması / Stack Overflow (0xC00000FD).",
            0xC0000094 => "Çalışma zamanı hatası: Sıfıra bölme hatası (0xC0000094).",
            0xC0000095 => "Çalışma zamanı hatası: Aritmetik taşma hatası (0xC0000095).",
            0xC000001D => "Çalışma zamanı hatası: Geçersiz işlemci komutu (0xC000001D).",
            0xC0000409 => "Çalışma zamanı hatası: Arabellek taşması / Stack Buffer Overrun (0xC0000409).",
            0xC0000374 => "Çalışma zamanı hatası: Bellek bozulması / Heap Corruption (0xC0000374).",
            0xC0000135 => "Çalışma zamanı hatası: Gerekli çalışma zamanı DLL dosyası bulunamadı (0xC0000135).",
            3 => "Çalışma zamanı hatası: Program abort() ile sonlandırıldı (çıkış kodu: 3).",
            _ => $"Çalışma zamanı hatası (çıkış kodu: {exitCode})."
        };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_MEMORY_COUNTERS
    {
        public uint cb;
        public uint PageFaultCount;
        public nuint PeakWorkingSetSize;
        public nuint WorkingSetSize;
        public nuint QuotaPeakPagedPoolUsage;
        public nuint QuotaPagedPoolUsage;
        public nuint QuotaPeakNonPagedPoolUsage;
        public nuint QuotaNonPagedPoolUsage;
        public nuint PagefileUsage;
        public nuint PeakPagefileUsage;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool K32GetProcessMemoryInfo(
        nint processHandle,
        out PROCESS_MEMORY_COUNTERS counters,
        uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryProcessCycleTime(nint processHandle, out ulong cycleTime);

    /// <summary>
    /// Windows Job Object sarmalayıcısı: aktif süreç sayısını (fork bomb engeli),
    /// bellek kullanımını (RAM bombası engeli) ve kapatma anında tüm alt süreçlerin
    /// çekirdek düzeyinde sonlandırılmasını (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>) zorlar.
    /// </summary>
    private sealed class ProcessJobSandbox : IDisposable
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JobObjectLimitActiveProcess = 0x00000008;
        private const uint JobObjectLimitProcessMemory = 0x00000100;
        private const uint JobObjectLimitKillOnJobClose = 0x00002000;

        private nint _jobHandle;

        private ProcessJobSandbox(nint jobHandle) => _jobHandle = jobHandle;

        public static ProcessJobSandbox? TryCreateAndAssign(Process process, long processMemoryLimitBytes, uint activeProcessLimit)
        {
            if (!OperatingSystem.IsWindows())
                return null;

            nint job = CreateJobObjectW(0, null);
            if (job == 0)
                return null;

            try
            {
                var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION
                {
                    BasicLimitInformation = new JOBOBJECT_BASIC_LIMIT_INFORMATION
                    {
                        LimitFlags = JobObjectLimitActiveProcess | JobObjectLimitProcessMemory | JobObjectLimitKillOnJobClose,
                        ActiveProcessLimit = activeProcessLimit
                    },
                    ProcessMemoryLimit = (nuint)processMemoryLimitBytes
                };

                uint length = (uint)Marshal.SizeOf<JOBOBJECT_EXTENDED_LIMIT_INFORMATION>();
                if (!SetInformationJobObject(job, JobObjectExtendedLimitInformation, ref info, length))
                {
                    CloseHandle(job);
                    return null;
                }

                // Süreç çok hızlı bitmişse AssignProcessToJobObject başarısız olabilir; sessizce bırak
                if (!AssignProcessToJobObject(job, process.Handle))
                {
                    CloseHandle(job);
                    return null;
                }

                return new ProcessJobSandbox(job);
            }
            catch
            {
                CloseHandle(job);
                return null;
            }
        }

        public void Dispose()
        {
            nint handle = Interlocked.Exchange(ref _jobHandle, 0);
            if (handle != 0)
                CloseHandle(handle);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            public nuint MinimumWorkingSetSize;
            public nuint MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public nuint Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public nuint ProcessMemoryLimit;
            public nuint JobMemoryLimit;
            public nuint PeakProcessMemoryUsed;
            public nuint PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern nint CreateJobObjectW(nint lpJobAttributes, string? lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(
            nint hJob,
            int infoType,
            ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION lpJobObjectInfo,
            uint cbJobObjectInfoLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(nint hJob, nint hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(nint hObject);
    }
}
