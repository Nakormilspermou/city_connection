using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CityConnection;

public sealed class NetworkMessage
{
    public string Type { get; set; } = string.Empty;
    public string? RequestId { get; set; }
    public string? GameId { get; set; }
    public string? PlayerId { get; set; }
    public long TimestampUtc { get; set; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    public JsonElement Payload { get; set; } = JsonSerializer.SerializeToElement(new { });
}

public static class MessageSerializer
{
    public const int HeaderSize = sizeof(int);
    public const int MaxMessageSize = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static byte[] Serialize(NetworkMessage message)
    {
        var payload = SerializeJson(message);
        var frame = new byte[HeaderSize + payload.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, HeaderSize), payload.Length);
        payload.CopyTo(frame.AsSpan(HeaderSize));
        return frame;
    }

    public static byte[] SerializeJson(NetworkMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        if (string.IsNullOrWhiteSpace(message.Type))
        {
            throw new ArgumentException("Message type cannot be empty.", nameof(message));
        }

        var payload = JsonSerializer.SerializeToUtf8Bytes(message, JsonOptions);
        if (payload.Length > MaxMessageSize)
        {
            throw new InvalidDataException($"Message exceeds the {MaxMessageSize}-byte limit.");
        }

        return payload;
    }

    public static NetworkMessage Deserialize(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < HeaderSize)
        {
            throw new InvalidDataException("Message frame is shorter than its length header.");
        }

        var payloadLength = BinaryPrimitives.ReadInt32BigEndian(frame[..HeaderSize]);
        if (payloadLength <= 0 || payloadLength > MaxMessageSize)
        {
            throw new InvalidDataException($"Invalid message length: {payloadLength}.");
        }

        if (frame.Length != HeaderSize + payloadLength)
        {
            throw new InvalidDataException("Message frame length does not match its header.");
        }

        return DeserializeJson(frame[HeaderSize..]);
    }

    public static NetworkMessage DeserializeJson(ReadOnlySpan<byte> payload)
    {
        if (payload.Length <= 0 || payload.Length > MaxMessageSize)
        {
            throw new InvalidDataException(
                $"Invalid JSON message length: {payload.Length}.");
        }

        var message = JsonSerializer.Deserialize<NetworkMessage>(payload, JsonOptions)
            ?? throw new JsonException("Message payload was empty.");

        if (string.IsNullOrWhiteSpace(message.Type))
        {
            throw new InvalidDataException("Message type cannot be empty.");
        }

        return message;
    }
}
