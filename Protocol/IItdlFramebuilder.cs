namespace SICOTAM.Protocol;

public interface IItdlFrameBuilder
{
    byte[] BuildFrame(
        ItdlMessageType messageType,
        ReadOnlySpan<byte> payload,
        ReadOnlySpan<byte> missionKey);
}