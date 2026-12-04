using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using CityConnection;

namespace CityConnection.Client;

public sealed class NetworkClient : IDisposable
{
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _disconnectCancellation = new();
    private Socket? _socket;
    private bool _disposed;

    public event Action<NetworkMessage>? OnMessageReceived;

    public bool IsConnected => Volatile.Read(ref _socket) is not null;

    public async Task ConnectAsync(
        IPAddress address,
        int port,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(address);
        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        if (IsConnected)
        {
            throw new InvalidOperationException("The client is already connected.");
        }

        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), cancellationToken);
            ObjectDisposedException.ThrowIf(_disposed, this);
            Volatile.Write(ref _socket, socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async Task SendAsync(NetworkMessage message, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var socket = Volatile.Read(ref _socket)
            ?? throw new InvalidOperationException("The client is not connected.");
        var frame = MessageSerializer.Serialize(message);

        await _sendLock.WaitAsync(cancellationToken);
        try
        {
            var sent = 0;
            while (sent < frame.Length)
            {
                var count = await socket.SendAsync(
                    frame.AsMemory(sent),
                    SocketFlags.None,
                    cancellationToken);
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

    public async Task ReceiveLoopAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var socket = Volatile.Read(ref _socket)
            ?? throw new InvalidOperationException("The client is not connected.");
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(
            cancellationToken,
            _disconnectCancellation.Token);
        var token = linkedCancellation.Token;
        var header = new byte[MessageSerializer.HeaderSize];

        try
        {
            while (!token.IsCancellationRequested)
            {
                if (!await ReceiveExactlyAsync(socket, header, token))
                {
                    return;
                }

                var payloadLength = BinaryPrimitives.ReadInt32BigEndian(header);
                if (payloadLength <= 0 || payloadLength > MessageSerializer.MaxMessageSize)
                {
                    throw new InvalidDataException($"Invalid message length: {payloadLength}.");
                }

                var frame = new byte[MessageSerializer.HeaderSize + payloadLength];
                header.CopyTo(frame, 0);
                if (!await ReceiveExactlyAsync(
                    socket,
                    frame.AsMemory(MessageSerializer.HeaderSize, payloadLength),
                    token))
                {
                    throw new EndOfStreamException("Server disconnected in the middle of a message.");
                }

                OnMessageReceived?.Invoke(MessageSerializer.Deserialize(frame));
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (ObjectDisposedException) when (token.IsCancellationRequested)
        {
        }
        catch (SocketException) when (token.IsCancellationRequested)
        {
        }
    }

    private static async Task<bool> ReceiveExactlyAsync(
        Socket socket,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        var received = 0;
        while (received < destination.Length)
        {
            var count = await socket.ReceiveAsync(
                destination[received..],
                SocketFlags.None,
                cancellationToken);
            if (count == 0)
            {
                if (received == 0)
                {
                    return false;
                }

                throw new EndOfStreamException("Server disconnected in the middle of a message.");
            }

            received += count;
        }

        return true;
    }

    public void Disconnect()
    {
        _disconnectCancellation.Cancel();
        var socket = Interlocked.Exchange(ref _socket, null);
        if (socket is null)
        {
            return;
        }

        try
        {
            socket.Shutdown(SocketShutdown.Both);
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            socket.Dispose();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Disconnect();
        _disconnectCancellation.Dispose();
    }
}
