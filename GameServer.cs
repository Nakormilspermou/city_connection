using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace CityConnection;

public sealed class GameServer : IDisposable
{
    private readonly Socket _listener;
    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    public GameRoomManager RoomManager { get; } = new();
    private bool _disposed;

    public GameServer(IPAddress address, int port)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _listener = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        _listener.Bind(new IPEndPoint(address, port));
        _listener.Listen(128);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"Listening on {_listener.LocalEndPoint}");

        while (!cancellationToken.IsCancellationRequested)
        {
            var clientSocket = await _listener.AcceptAsync(cancellationToken).ConfigureAwait(false);
            var session = new ClientSession(clientSocket);
            _sessions[session.PlayerId] = session;
            Console.WriteLine($"Client connected: {session.PlayerId}");

            _ = HandleClientAsync(session, cancellationToken);
        }
    }

    public GameRoom CreateRoom()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var room = RoomManager.CreateRoom();
        _ = room.StartLoopAsync();
        return room;
    }

    private async Task HandleClientAsync(ClientSession session, CancellationToken cancellationToken)
    {
        try
        {
            await session.ReceiveLoopAsync(HandleMessageAsync, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (SocketException exception)
        {
            Console.Error.WriteLine($"Socket error for {session.PlayerId}: {exception.Message}");
        }
        catch (InvalidDataException exception)
        {
            Console.Error.WriteLine($"Invalid data from {session.PlayerId}: {exception.Message}");
        }
        catch (JsonException exception)
        {
            Console.Error.WriteLine($"Invalid JSON from {session.PlayerId}: {exception.Message}");
        }
        catch (IOException exception)
        {
            Console.Error.WriteLine($"Connection ended for {session.PlayerId}: {exception.Message}");
        }
        finally
        {
            _sessions.TryRemove(session.PlayerId, out _);
            session.Dispose();
            Console.WriteLine($"Client disconnected: {session.PlayerId}");
        }
    }

    private static ValueTask HandleMessageAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        Console.WriteLine($"Received {message.Type} from {session.PlayerId}");
        return ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _listener.Dispose();
        RoomManager.Dispose();

        foreach (var session in _sessions.Values)
        {
            session.Dispose();
        }
    }
}
