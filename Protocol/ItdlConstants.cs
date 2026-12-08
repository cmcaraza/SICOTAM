
namespace SICOTAM.Protocol
{

    public static class ItdlConstants 
    {
        public static ReadOnlySpan<byte> HeaderSync => "JRC"u8;
        public static ReadOnlySpan<byte> FooterSync => "PZT"u8;

        public const int HeaderSize = 3;
        public const int TypeSize = 1;
        public const int LengthSize = 4;
        public const int AadHeaderSize = HeaderSize + TypeSize + LengthSize; // 8 bytes (JRC + TPO_MSJE + LEN)
        public const int IvSize = 12;
        public const int TagSize = 16;
        public const int FooterSize = 3;
        public const int KeySizeBytes = 32;

        public const int MinFrameSize =
            AadHeaderSize + IvSize + TagSize + FooterSize; // 39 bytes

    }

}
