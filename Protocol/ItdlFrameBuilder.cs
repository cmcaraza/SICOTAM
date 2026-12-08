using System.Buffers.Binary;

namespace SICOTAM.Protocol;

public sealed class ItdlFrameBuilder : IItdlFrameBuilder
{
    private readonly IItdlCryptoService _cryptoService;

    public ItdlFrameBuilder(IItdlCryptoService cryptoService)
    {
        _cryptoService = cryptoService ?? throw new ArgumentNullException(nameof(cryptoService));
    }

    public byte[] BuildFrame(
        ItdlMessageType messageType,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> missionKey)
    {
        if (!Enum.IsDefined(messageType) ||
            payload.IsEmpty ||
            missionKey.Length != ItdlConstants.KeySizeBytes)
        {
            return [];
        }

        var frame = new byte[ItdlConstants.MinFrameSize + payload.Length];
        var span = frame.AsSpan();
        int offset = 0;

        // 1. Cabecera en claro de 8 bytes (AAD): JRC (3) + TPO_MSJE (1) + LEN BE (4)
        ItdlConstants.HeaderSync.CopyTo(span.Slice(offset, ItdlConstants.HeaderSize));
        offset += ItdlConstants.HeaderSize;

        span[offset] = (byte)messageType;
        offset += ItdlConstants.TypeSize;

        BinaryPrimitives.WriteUInt32BigEndian(
            span.Slice(offset, ItdlConstants.LengthSize),
            (uint)payload.Length);
        offset += ItdlConstants.LengthSize;

        ReadOnlySpan<byte> aadHeader = span[..ItdlConstants.AadHeaderSize];

        // 2. Cifrar payload y autenticar cabecera AAD (obligatorio)
        var crypto = _cryptoService.Encrypt(payload, missionKey, aadHeader);
        if (!crypto.Success || crypto.CipherText.Length != payload.Length)
            return [];

        // 3. IV / NONCE (12 bytes)
        crypto.Iv.CopyTo(span.Slice(offset, ItdlConstants.IvSize));
        offset += ItdlConstants.IvSize;

        // 4. CIPHERTEXT (N bytes)
        crypto.CipherText.CopyTo(span.Slice(offset, crypto.CipherText.Length));
        offset += crypto.CipherText.Length;

        // 5. TAG (16 bytes)
        crypto.Tag.CopyTo(span.Slice(offset, ItdlConstants.TagSize));
        offset += ItdlConstants.TagSize;

        // 6. FOOTER_SYNC ("PZT")
        ItdlConstants.FooterSync.CopyTo(span.Slice(offset, ItdlConstants.FooterSize));

        return frame;
    }
}