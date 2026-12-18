using System.IO;
using System.Text.Json;

namespace ProgLab.Core;

/// <summary>
/// Uygulamanın yanındaki ayar dosyalarından okunan ayarlar. Önce ekibin ortak varsayılanı olan
/// <c>appsettings.json</c>, sonra (varsa) kişiye özel <c>appsettings.local.json</c> okunur; yerel dosyadaki
/// değer ortak değerin üzerine yazar. Yerel dosya Git'e gönderilmez, böylece herkes kendi bilgisayarında
/// farklı ayar kullanırken kimsenin <c>git pull</c> işlemi bozulmaz. Dosyalar yoksa veya okunamazsa
/// varsayılanlar kullanılır (uygulama ayar dosyası yüzünden açılmaz hale gelmez).
/// </summary>
public static class AppSettings
{
    public const string FileName = "appsettings.json";
    public const string LocalFileName = "appsettings.local.json";

    /// <summary>Ortak ayar dosyasının tam yolu (exe ile aynı klasör).</summary>
    public static string FilePath => Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>Kişiye özel ayar dosyasının tam yolu (exe ile aynı klasör).</summary>
    public static string LocalFilePath => Path.Combine(AppContext.BaseDirectory, LocalFileName);

    /// <summary>
    /// Öğrenci sınavdayken kilit: tam ekran + uygulama değiştirme kısayolu engeli + teslim etmeden menü/çıkış engeli.
    /// Varsayılan: açık.
    /// </summary>
    public static bool ExamLockEnabled { get; private set; } = true;

    /// <summary>Sınav kilidi değerinin hangi dosyadan geldiği (loglamak için).</summary>
    public static string ExamLockSource { get; private set; } = "varsayılan";

    /// <summary>Okuma sırasında bir sorun olduysa açıklaması (loglamak için); sorun yoksa boş.</summary>
    public static string LoadWarning { get; private set; } = "";

    static AppSettings() => Load();

    public static void Load()
    {
        LoadWarning = "";
        ExamLockEnabled = true;
        ExamLockSource = "varsayılan";

        // Sıra önemli: yerel dosya ortak dosyanın üzerine yazar
        ReadFile(FilePath, FileName);
        ReadFile(LocalFilePath, LocalFileName);
    }

    private static void ReadFile(string path, string name)
    {
        try
        {
            if (!File.Exists(path))
                return;

            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            if (doc.RootElement.TryGetProperty("SinavKilidi", out var examLock))
            {
                if (examLock.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    ExamLockEnabled = examLock.GetBoolean();
                    ExamLockSource = name;
                }
                else
                {
                    AddWarning($"{name}: 'SinavKilidi' true veya false olmalı; bu değer yok sayıldı.");
                }
            }
        }
        catch (Exception ex)
        {
            AddWarning($"{name} okunamadı, yok sayıldı: {ex.Message}");
        }
    }

    private static void AddWarning(string message)
        => LoadWarning = LoadWarning == "" ? message : $"{LoadWarning} {message}";
}
