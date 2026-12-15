using SQLite;

namespace SICOTAM.Persistence.Entities;

[Table("chat_messages")]
public sealed class ChatMessageEntity
{
    [PrimaryKey]
    [Column("id_mensaje_hex")]
    public string IdMensajeHex { get; set; } = string.Empty;

    [Column("id_mensaje")]
    public byte[] IdMensaje { get; set; } = [];

    [Column("id_tactico")]
    public byte[] IdTactico { get; set; } = [];

    [Indexed]
    [Column("timestamp_ms")]
    public long TimestampMs { get; set; }

    [Column("mensaje")]
    public string Mensaje { get; set; } = string.Empty;

    [Column("sender_name")]
    public string SenderName { get; set; } = string.Empty;

    [Column("is_outgoing")]
    public bool IsOutgoing { get; set; }
}