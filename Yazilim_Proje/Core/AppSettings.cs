using System.IO;
using System.Text.Json;

namespace ProgLab.Core;

/// <summary>
/// Uygulamanın yanındaki <c>appsettings.json</c> dosyasından okunan ayarlar. Dosya yoksa veya okunamazsa
/// varsayılanlar kullanılır (uygulama ayar dosyası yüzünden açılmaz hale gelmez).
/// </summary>
public static class AppSettings
{
    public const string FileName = "appsettings.json";

    /// <summary>Ayar dosyasının tam yolu (exe ile aynı klasör).</summary>
    public static string FilePath => Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>
    /// Öğrenci sınavdayken kilit: tam ekran + uygulama değiştirme kısayolu engeli + teslim etmeden menü/çıkış engeli.
    /// Varsayılan: açık.
    /// </summary>
    public static bool ExamLockEnabled { get; private set; } = true;

    /// <summary>Okuma sırasında bir sorun olduysa açıklaması (loglamak için); sorun yoksa boş.</summary>
    public static string LoadWarning { get; private set; } = "";

    static AppSettings() => Load();

    public static void Load()
    {
        LoadWarning = "";
        try
        {
            if (!File.Exists(FilePath))
                return;

            using var doc = JsonDocument.Parse(File.ReadAllText(FilePath), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            if (doc.RootElement.TryGetProperty("SinavKilidi", out var examLock))
            {
                if (examLock.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    ExamLockEnabled = examLock.GetBoolean();
                else
                    LoadWarning = "'SinavKilidi' true veya false olmalı; varsayılan (true) kullanıldı.";
            }
        }
        catch (Exception ex)
        {
            LoadWarning = $"{FileName} okunamadı, varsayılan ayarlar kullanıldı: {ex.Message}";
        }
    }
}
