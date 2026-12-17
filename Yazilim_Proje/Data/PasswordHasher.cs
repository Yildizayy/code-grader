using System.Security.Cryptography;

namespace ProgLab.Data;

/// <summary>
/// Şifre hash'leme: salt'lı PBKDF2 (Rfc2898DeriveBytes, SHA-256).
/// Hash ve salt Base64 metin olarak Users tablosunda saklanır.
/// </summary>
public static class PasswordHasher
{
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int Iterations = 100_000;

    public static (string Hash, string Salt) Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Derive(password, salt);
        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    public static bool Verify(string password, string hashBase64, string saltBase64)
    {
        // Ağdan şifresiz aktarılmış hesapla giriş yapılamaz
        if (string.IsNullOrEmpty(hashBase64) || string.IsNullOrEmpty(saltBase64)) return false;

        var expected = Convert.FromBase64String(hashBase64);
        var actual = Derive(password, Convert.FromBase64String(saltBase64));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    /// <summary>Verilen tuzla şifre özetini üretir (ağ üzerinden girişte şifrenin kendisi gönderilmesin diye).</summary>
    public static string HashWithSalt(string password, string saltBase64)
        => Convert.ToBase64String(Derive(password, Convert.FromBase64String(saltBase64)));

    private static byte[] Derive(string password, byte[] salt)
        => Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);
}
