namespace SICOTAM.Protocol;

public sealed record CryptoEncryptResult(bool Success, byte[] Iv, byte[] CipherText, byte[] Tag);

public sealed record CryptoDecryptResult(bool Success, byte[] PlainText);

public interface IItdlCryptoService
{
    CryptoEncryptResult Encrypt(
        ReadOnlySpan<byte> plainText,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> aad);

    CryptoDecryptResult Decrypt(
        ReadOnlySpan<byte> cipherText,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> iv,
        ReadOnlySpan<byte> tag,
        ReadOnlySpan<byte> aad);
}