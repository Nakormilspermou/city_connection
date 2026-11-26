using System.Net.Sockets;

namespace CityConnection;

public sealed class ClientSession : IDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private bool _disposed;
    private int _disconnectCalled;

    public ClientSession(Socket socket)
    {
        Socket = socket ?? throw new ArgumentNullException(nameof(socket));
        PlayerId = Guid.NewGuid().ToString("N");
    }

    public Socket Socket { get; }
    public string PlayerId { get; }
    public bool IsAuthenticated { get; internal set; }
    public string PlayerName { get; internal set; } = string.Empty;
    public string? RoomId { get; internal set; }
    public byte[] ReadBuffer { get; } = new byte[8192];

    public async Task ReceiveLoopAsync(
        Func<ClientSession, NetworkMessage, CancellationToken, ValueTask> onMessage,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onMessage);

        var header = new byte[MessageSerializer.HeaderSize];

        while (!cancellationToken.IsCancellationRequested)
        {
            var headerReceived = await ReceiveExactlyAsync(header, cancellationToken).ConfigureAwait(false);
            if (!headerReceived)
            {
                return;
            }

            var payloadLength = System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header);
            if (payloadLength <= 0 || payloadLength > MessageSerializer.MaxMessageSize)
            {
                throw new InvalidDataException($"Invalid message length: {payloadLength}.");
            }

            var frame = new byte[MessageSerializer.HeaderSize + payloadLength];
            header.CopyTo(frame, 0);

            var payloadReceived = await ReceiveExactlyAsync(
                frame.AsMemory(MessageSerializer.HeaderSize, payloadLength),
                cancellationToken).ConfigureAwait(false);
            if (!payloadReceived)
            {
                throw new EndOfStreamException("Client disconnected in the middle of a message.");
            }

            var message = MessageSerializer.Deserialize(frame);
            await onMessage(this, message, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SendAsync(NetworkMessage message, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var frame = MessageSerializer.Serialize(message);

        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var sent = 0;
            while (sent < frame.Length)
            {
                var count = await Socket.SendAsync(
                    frame.AsMemory(sent),
                    SocketFlags.None,
                    cancellationToken).ConfigureAwait(false);

                if (count == 0)
                {
                    throw new IOException("Socket closed while sending a message.");
                }

                sent += count;
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Disconnect()
    {
        if (Interlocked.Exchange(ref _disconnectCalled, 1) != 0)
        {
            return;
        }

        try
        {
            Socket.Shutdown(SocketShutdown.Both);
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            Socket.Close();
        }
    }

    private async ValueTask<bool> ReceiveExactlyAsync(
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        var received = 0;
        while (received < destination.Length)
        {
            var count = await Socket.ReceiveAsync(
                ReadBuffer.AsMemory(0, Math.Min(ReadBuffer.Length, destination.Length - received)),
                SocketFlags.None,
                cancellationToken).ConfigureAwait(false);

            if (count == 0)
            {
                if (received == 0)
                {
                    return false;
                }

                throw new EndOfStreamException("Client disconnected in the middle of a message.");
            }

            ReadBuffer.AsMemory(0, count).CopyTo(destination[received..]);
            received += count;
        }

        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();
        _sendLock.Dispose();
    }
}
