using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace CityConnection;

public sealed class UdpServer : IDisposable
{
    private static readonly HashSet<string> AllowedMessageTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "CAR_INPUT",
            "CHAT_SEND"
        };

    private readonly Socket _socket;
    private readonly Func<NetworkMessage, CancellationToken, Task> _messageHandler;
    private bool _disposed;

    public UdpServer(
        IPAddress address,
        int port,
        Func<NetworkMessage, CancellationToken, Task> messageHandler)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(messageHandler);
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _messageHandler = messageHandler;
        _socket = new Socket(address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        _socket.Bind(new IPEndPoint(address, port));
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Console.WriteLine($"UDP listening on {_socket.LocalEndPoint}");

        var buffer = new byte[MessageSerializer.MaxMessageSize + 1];
        while (!cancellationToken.IsCancellationRequested)
        {
            var remoteEndPoint = new IPEndPoint(
                _socket.AddressFamily == AddressFamily.InterNetworkV6
                    ? IPAddress.IPv6Any
                    : IPAddress.Any,
                0);
            var receiveResult = await _socket.ReceiveFromAsync(
                buffer,
                SocketFlags.None,
                remoteEndPoint,
                cancellationToken).ConfigureAwait(false);
            var received = receiveResult.ReceivedBytes;

            if (received > MessageSerializer.MaxMessageSize)
            {
                Console.Error.WriteLine(
                    $"UDP datagram exceeded the {MessageSerializer.MaxMessageSize}-byte limit.");
                continue;
            }

            try
            {
                var message = MessageSerializer.DeserializeJson(buffer.AsSpan(0, received));
                if (!AllowedMessageTypes.Contains(message.Type))
                {
                    continue;
                }

                await _messageHandler(message, cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException exception)
            {
                Console.Error.WriteLine($"Invalid UDP datagram: {exception.Message}");
            }
            catch (JsonException exception)
            {
                Console.Error.WriteLine($"Invalid UDP JSON: {exception.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _socket.Dispose();
    }
}
