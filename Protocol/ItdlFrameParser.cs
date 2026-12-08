using System.Buffers.Binary;

namespace SICOTAM.Protocol;

public sealed class ItdlFrameParser : IItdlFrameParser
{
    private readonly IItdlCryptoService _cryptoService;

    public ItdlFrameParser(IItdlCryptoService cryptoService)
    {
        _cryptoService = cryptoService ?? throw new ArgumentNullException(nameof(cryptoService));
    }

    public ItdlParseResult Parse(ReadOnlySpan<byte> rawDatagram, ReadOnlySpan<byte> missionKey)
    {
        // 1. Tamaño mínimo absoluto (39 bytes)
        if (rawDatagram.Length < ItdlConstants.MinFrameSize)
            return new ItdlParseResult(false, default, []);

        // 2. Validación de firmas JRC y PZT (aduana sintáctica rápida)
        if (!rawDatagram[..ItdlConstants.HeaderSize].SequenceEqual(ItdlConstants.HeaderSync))
            return new ItdlParseResult(false, default, []);

        if (!rawDatagram[^ItdlConstants.FooterSize..].SequenceEqual(ItdlConstants.FooterSync))
            return new ItdlParseResult(false, default, []);

        int offset = ItdlConstants.HeaderSize;

        // 3. Tipo de mensaje
        byte rawType = rawDatagram[offset];
        if (!Enum.IsDefined((ItdlMessageType)rawType))
            return new ItdlParseResult(false, default, []);

        var messageType = (ItdlMessageType)rawType;
        offset += ItdlConstants.TypeSize;

        // 4. Longitud esperada en Big Endian
        uint expectedPayloadLen = BinaryPrimitives.ReadUInt32BigEndian(
            rawDatagram.Slice(offset, ItdlConstants.LengthSize));
        offset += ItdlConstants.LengthSize;

        long expectedTotalSize = ItdlConstants.MinFrameSize + (long)expectedPayloadLen;
        if (expectedPayloadLen == 0 || rawDatagram.Length != expectedTotalSize)
            return new ItdlParseResult(false, default, []);

        // Cabecera en claro de 8 bytes (JRC + TPO_MSJE + LEN) para autenticar como AAD
        ReadOnlySpan<byte> aadHeader = rawDatagram[..ItdlConstants.AadHeaderSize];
        int payloadLen = (int)expectedPayloadLen;

        // 5. Extracción de IV, CipherText y TAG
        var iv = rawDatagram.Slice(offset, ItdlConstants.IvSize);
        offset += ItdlConstants.IvSize;

        var cipherText = rawDatagram.Slice(offset, payloadLen);
        offset += payloadLen;

        var tag = rawDatagram.Slice(offset, ItdlConstants.TagSize);

        // 6. Descifrado y autenticación AES-256-GCM con AAD obligatorio
        var cryptoResult = _cryptoService.Decrypt(cipherText, missionKey, iv, tag, aadHeader);
        if (!cryptoResult.Success)
            return new ItdlParseResult(false, default, []);

        return new ItdlParseResult(true, messageType, cryptoResult.PlainText);
    }
}