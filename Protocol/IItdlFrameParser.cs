
namespace SICOTAM.Protocol;

public sealed record ItdlParseResult(bool Success, ItdlMessageType MessageType, byte[] PlainProtobufPayload);

public interface IItdlFrameParser 
{

    ItdlParseResult Parse(ReadOnlySpan<byte> rawDatagram, ReadOnlySpan<byte> missionKey);

}