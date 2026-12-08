using System.Security.Cryptography;
using System.Text;

namespace SICOTAM.KeyDerivation;

public sealed class Pbkdf2KeyDerivationService : IItdlKeyDerivationService
{
    public const int DefaultIterations = 200_000;

    private readonly int _iterations;

    public Pbkdf2KeyDerivationService(int iterations = DefaultIterations)
    {
        _iterations = iterations > 0 ? iterations : DefaultIterations;
    }

    public string AlgorithmName => "PBKDF2-HMAC-SHA256";

    public byte[] DeriveKey(
        string secret,
        string salt,
        int keyLength = IItdlKeyDerivationService.DefaultKeyLength)
    {
        if (string.IsNullOrEmpty(secret) ||
            string.IsNullOrEmpty(salt) ||
            keyLength <= 0 ||
            _iterations <= 0)
        {
            System.Diagnostics.Debug.WriteLine("[KDF PBKDF2] Parámetros inválidos. Abortando derivación.");
            return [];
        }

        byte[] secretUtf8 = Encoding.UTF8.GetBytes(secret);
        byte[] saltUtf8 = Encoding.UTF8.GetBytes(salt);

        try
        {
            return Rfc2898DeriveBytes.Pbkdf2(
                secretUtf8,
                saltUtf8,
                _iterations,
                HashAlgorithmName.SHA256,
                keyLength);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[KDF PBKDF2] Error al derivar llave: {ex.Message}");
            return [];
        }
        finally
        {
            // Limpieza segura de la contraseña en claro en RAM
            CryptographicOperations.ZeroMemory(secretUtf8);
        }
    }
}