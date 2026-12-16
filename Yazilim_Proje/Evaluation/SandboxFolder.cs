using System.Diagnostics;
using System.IO;

namespace ProgLab.Evaluation;

/// <summary>
/// Öğrenci kodunun çalıştığı klasörü Windows'un "düşük bütünlük" düzeyine alır. Bu klasörde üretilen exe
/// düşük bütünlükte başlar: kullanıcının dosyalarına ve ProgLab veritabanına YAZAMAZ, onları silemez.
/// (Okumayı ve ağ erişimini engellemez; tam bir sanal alan değildir.)
/// </summary>
internal static class SandboxFolder
{
    public static async Task<bool> TryRestrictAsync(string directory, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            var info = new ProcessStartInfo
            {
                FileName = Path.Combine(Environment.SystemDirectory, "icacls.exe"),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            info.ArgumentList.Add(directory);
            info.ArgumentList.Add("/setintegritylevel");
            info.ArgumentList.Add("(OI)(CI)Low");

            using var process = Process.Start(info);
            if (process == null) return false;
            Task reads = Task.WhenAll(process.StandardOutput.ReadToEndAsync(ct), process.StandardError.ReadToEndAsync(ct));
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            await reads.ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }
}
