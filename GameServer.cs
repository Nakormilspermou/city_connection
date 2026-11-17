using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace CityConnection;

public sealed class GameServer : IDisposable
{
    private const string AuthLoginMessage = "AUTH_LOGIN";
    private const string GameJoinMessage = "GAME_JOIN";
    private const string CarInputMessage = "CAR_INPUT";

    private readonly Socket _listener;
    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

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
            RemovePlayerFromRoom(session);
            _sessions.TryRemove(session.PlayerId, out _);
            session.Dispose();
            Console.WriteLine($"Client disconnected: {session.PlayerId}");
        }
    }

    private async ValueTask HandleMessageAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        Console.WriteLine($"Received {message.Type} from {session.PlayerId}");

        switch (message.Type.ToUpperInvariant())
        {
            case AuthLoginMessage:
                await HandleAuthLoginAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            case GameJoinMessage:
                await HandleGameJoinAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            case CarInputMessage:
                await HandleCarInputAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            default:
                await SendErrorAsync(session, message, "Unknown message type.", cancellationToken)
                    .ConfigureAwait(false);
                break;
        }
    }

    private async Task HandleAuthLoginAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        var payload = DeserializePayload<AuthLoginPayload>(message);
        var nickname = payload?.Nickname?.Trim();
        if (string.IsNullOrWhiteSpace(nickname))
        {
            await SendErrorAsync(session, message, "AUTH_LOGIN requires a non-empty nickname.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        session.Nickname = nickname;
        await SendMessageAsync(
            session,
            new NetworkMessage
            {
                Type = "AUTH_LOGIN_SUCCESS",
                RequestId = message.RequestId,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new { playerId = session.PlayerId, nickname })
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleGameJoinAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(session.Nickname))
        {
            await SendErrorAsync(session, message, "Authenticate with AUTH_LOGIN before joining a room.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var room = RoomManager.GetOrCreateRoom(message.GameId);
        _ = room.StartLoopAsync();

        if (session.RoomId == room.Id && room.Players.ContainsKey(session.PlayerId))
        {
            await SendJoinedAsync(session, room, message, cancellationToken).ConfigureAwait(false);
            return;
        }

        RemovePlayerFromRoom(session);
        room.AddPlayer(session, session.Nickname);
        session.RoomId = room.Id;

        await SendJoinedAsync(session, room, message, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleCarInputAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(session.RoomId)
            || RoomManager.GetRoom(session.RoomId) is not { } room
            || !room.Players.TryGetValue(session.PlayerId, out var player))
        {
            await SendErrorAsync(session, message, "Join a room before sending CAR_INPUT.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var payload = DeserializePayload<CarInputPayload>(message);
        if (!Enum.TryParse(payload?.Direction, ignoreCase: true, out Direction direction)
            || !Enum.IsDefined(typeof(Direction), direction))
        {
            await SendErrorAsync(session, message, "CAR_INPUT requires a valid direction.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        player.Direction = direction;
    }

    private async Task SendJoinedAsync(
        ClientSession session,
        GameRoom room,
        NetworkMessage request,
        CancellationToken cancellationToken)
    {
        await SendMessageAsync(
            session,
            new NetworkMessage
            {
                Type = "GAME_JOINED",
                RequestId = request.RequestId,
                GameId = room.Id,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new
                {
                    roomId = room.Id,
                    playerId = session.PlayerId,
                    nickname = session.Nickname
                })
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static T? DeserializePayload<T>(NetworkMessage message)
    {
        if (message.Payload.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        return message.Payload.Deserialize<T>(PayloadJsonOptions);
    }

    private static Task SendErrorAsync(
        ClientSession session,
        NetworkMessage request,
        string error,
        CancellationToken cancellationToken)
    {
        return SendMessageAsync(
            session,
            new NetworkMessage
            {
                Type = "ERROR",
                RequestId = request.RequestId,
                GameId = session.RoomId,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new { error })
            },
            cancellationToken);
    }

    private static Task SendMessageAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => session.SendAsync(message, cancellationToken), cancellationToken);
    }

    private void RemovePlayerFromRoom(ClientSession session)
    {
        var roomId = session.RoomId;
        session.RoomId = null;
        if (!string.IsNullOrWhiteSpace(roomId))
        {
            RoomManager.GetRoom(roomId)?.Players.TryRemove(session.PlayerId, out _);
        }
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

    private sealed class AuthLoginPayload
    {
        public string? Nickname { get; set; }
    }

    private sealed class CarInputPayload
    {
        public string? Direction { get; set; }
    }
}
