using System.Security.Cryptography;

namespace SICOTAM.Protocol;

public sealed class AesGcmCryptoService : IItdlCryptoService
{
    public CryptoEncryptResult Encrypt(
        ReadOnlySpan<byte> plainText,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> aad)
    {
        if (plainText.IsEmpty || aad.IsEmpty || key.Length != ItdlConstants.KeySizeBytes)
            return new CryptoEncryptResult(false, [], [], []);

        var iv = new byte[ItdlConstants.IvSize];
        var cipherText = new byte[plainText.Length];
        var tag = new byte[ItdlConstants.TagSize];

        try
        {
            RandomNumberGenerator.Fill(iv);

            using var aesGcm = new AesGcm(key, ItdlConstants.TagSize);
            aesGcm.Encrypt(iv, plainText, cipherText, tag, aad);

            return new CryptoEncryptResult(true, iv, cipherText, tag);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Crypto Tx] Error al cifrar: {ex.Message}");
            CryptographicOperations.ZeroMemory(cipherText);
            CryptographicOperations.ZeroMemory(tag);
            return new CryptoEncryptResult(false, [], [], []);
        }
    }

    public CryptoDecryptResult Decrypt(
        ReadOnlySpan<byte> cipherText,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> iv,
        ReadOnlySpan<byte> tag,
        ReadOnlySpan<byte> aad)
    {
        if (cipherText.IsEmpty ||
            aad.IsEmpty ||
            key.Length != ItdlConstants.KeySizeBytes ||
            iv.Length != ItdlConstants.IvSize ||
            tag.Length != ItdlConstants.TagSize)
        {
            return new CryptoDecryptResult(false, []);
        }

        var plainText = new byte[cipherText.Length];

        try
        {
            using var aesGcm = new AesGcm(key, ItdlConstants.TagSize);
            aesGcm.Decrypt(iv, cipherText, tag, plainText, aad);

            return new CryptoDecryptResult(true, plainText);
        }
        catch (AuthenticationTagMismatchException)
        {
            CryptographicOperations.ZeroMemory(plainText);
            System.Diagnostics.Debug.WriteLine(
                "[Crypto Rx] ALERTA: Fallo de integridad (TAG inválido, cabecera AAD alterada o llave incorrecta).");
            return new CryptoDecryptResult(false, []);
        }
        catch (Exception ex)
        {
            CryptographicOperations.ZeroMemory(plainText);
            System.Diagnostics.Debug.WriteLine($"[Crypto Rx] Error al descifrar: {ex.Message}");
            return new CryptoDecryptResult(false, []);
        }
    }
}