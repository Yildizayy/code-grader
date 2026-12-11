namespace ProgLab.Models;

/// <summary>
/// Zaman / yer karmaşıklığı sınıflarının ORTAK yazımı.
/// Eğitmen beklenen karmaşıklığı bu listeden seçer; değerlendirme motoru da sonucunu
/// aynı yazımla (örn. "O(n^2)") üretmelidir. Puanlama iki metni karşılaştırdığı için
/// farklı yazımlar ("O(n²)", "O(nlogn)") eşleşmez. Gerekirse <see cref="Normalize"/> kullanın.
/// </summary>
public static class ComplexityClasses
{
    public const string NotMeasured = "?";

    public static readonly string[] All =
    {
        "O(1)",
        "O(log n)",
        "O(n)",
        "O(n log n)",
        "O(n^2)",
        "O(n^3)",
        "O(2^n)"
    };

    /// <summary>Farklı yazımları ortak biçime çevirir: "O(n²)" → "O(n^2)", "O(nlogn)" → "O(n log n)".</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var compact = value.Trim()
            .Replace("²", "^2").Replace("³", "^3")
            .Replace(" ", "")
            .Replace("*", "")
            .ToLowerInvariant();

        foreach (var c in All)
        {
            if (string.Equals(c.Replace(" ", "").ToLowerInvariant(), compact, StringComparison.Ordinal))
                return c;
        }
        return value.Trim();
    }

    /// <summary>
    /// Ölçülen değer beklenenle aynı mı? Ölçüm yoksa null döner.
    /// ScoringService ile tutarlı olması için metinler birebir (boşluklar kırpılarak) karşılaştırılır.
    /// </summary>
    public static bool? Matches(string? measured, string? expected)
    {
        if (!IsMeasured(measured)) return null;
        if (string.IsNullOrWhiteSpace(expected)) return null;
        return measured!.Trim() == expected.Trim();
    }

    public static bool IsMeasured(string? value)
        => !string.IsNullOrWhiteSpace(value) && value.Trim() != NotMeasured;
}
