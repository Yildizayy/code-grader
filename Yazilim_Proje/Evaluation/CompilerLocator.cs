using System.IO;

namespace ProgLab.Evaluation;

/// <summary>
/// Windows ortamında kurulu <c>gcc.exe</c> derleyicisini sistem PATH değişkeni,
/// MSYS2 ve MinGW varsayılan kurulum dizinlerinde arayıp önbelleğe alan yardımcı sınıf.
/// </summary>
public static class CompilerLocator
{
    private const string GccExecutableName = "gcc.exe";

    private static readonly string[] FallbackPaths =
    {
        @"C:\msys64\ucrt64\bin\gcc.exe",
        @"C:\msys64\mingw64\bin\gcc.exe",
        @"C:\MinGW\bin\gcc.exe"
    };

    private static readonly object CacheLock = new();
    private static string? _cachedGccPath;

    /// <summary>Derleyici bulunamadığında kullanıcıya gösterilecek standart kurulum/hata mesajı.</summary>
    public const string NotFoundErrorMessage =
        "Hata: Sistemde GCC C derleyicisi (gcc.exe) bulunamadı.\n" +
        "Lütfen MSYS2 (UCRT64/MinGW64) veya MinGW-w64 kurun ve 'gcc.exe' klasörünü sistem PATH değişkenine ekleyin.\n" +
        "Kontrol edilen konumlar: PATH, C:\\msys64\\ucrt64\\bin, C:\\msys64\\mingw64\\bin, C:\\MinGW\\bin.";

    /// <summary>
    /// <c>gcc.exe</c> yolunu bulmaya çalışır. Bulunan yol bellek içi önbellekte tutulur;
    /// bulunamazsa net bir Türkçe kurulum/hata mesajı döndürür.
    /// </summary>
    public static bool TryLocate(out string gccPath, out string errorMessage)
    {
        lock (CacheLock)
        {
            if (!string.IsNullOrEmpty(_cachedGccPath) && File.Exists(_cachedGccPath))
            {
                gccPath = _cachedGccPath;
                errorMessage = string.Empty;
                return true;
            }

            _cachedGccPath = null;

            string? located = SearchInSystemPath() ?? SearchInFallbackDirectories();
            if (!string.IsNullOrEmpty(located))
            {
                _cachedGccPath = located;
                gccPath = located;
                errorMessage = string.Empty;
                return true;
            }

            gccPath = string.Empty;
            errorMessage = NotFoundErrorMessage;
            return false;
        }
    }

    /// <summary>Bulunan <c>gcc.exe</c> tam yolunu döndürür; bulunamazsa <c>null</c> döner.</summary>
    public static string? FindGccPath()
        => TryLocate(out var path, out _) ? path : null;

    /// <summary>Önbellekte tutulan <c>gcc.exe</c> yolunu sıfırlar.</summary>
    public static void ResetCache()
    {
        lock (CacheLock)
        {
            _cachedGccPath = null;
        }
    }

    private static string? SearchInSystemPath()
    {
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
            return null;

        string[] entries = pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string rawEntry in entries)
        {
            string dir = rawEntry.Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
                continue;

            try
            {
                string candidate = Path.Combine(dir, GccExecutableName);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
            catch (ArgumentException)
            {
                // PATH içinde geçersiz karakter içeren bozuk girdileri yoksay
            }
        }

        return null;
    }

    private static string? SearchInFallbackDirectories()
    {
        foreach (string candidate in FallbackPaths)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        return null;
    }
}
