namespace SICOTAM.KeyDerivation;

public interface IItdlKeyDerivationService
{
    const int DefaultKeyLength = 32; // 256 bits para AES-256-GCM

    string AlgorithmName { get; }

    // Contrato agnóstico
    byte[] DeriveKey(string secret, string salt, int keyLength = DefaultKeyLength);
}