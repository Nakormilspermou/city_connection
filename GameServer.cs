using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace CityConnection;

public sealed class GameServer : IDisposable
{
    private const string AuthLoginMessage = "AUTH_LOGIN";
    private const string GameJoinMessage = "GAME_JOIN";
    private const string LeaveRoomMessage = "LEAVE_ROOM";
    private const string SwitchFloorUpMessage = "SWITCH_FLOOR_UP";
    private const string SwitchFloorDownMessage = "SWITCH_FLOOR_DOWN";
    private const string CarInputMessage = "CAR_INPUT";
    private const string ChatSendMessage = "CHAT_SEND";

    private readonly Socket _listener;
    private readonly UdpServer _udpServer;
    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    private readonly ConcurrentDictionary<string, string> _activePlayerNames =
        new(StringComparer.OrdinalIgnoreCase);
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
        _udpServer = new UdpServer(address, port, HandleUdpMessageAsync);
    }

    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        Console.WriteLine($"Listening on {_listener.LocalEndPoint}");

        var udpTask = _udpServer.RunAsync(cancellationToken);
        while (!cancellationToken.IsCancellationRequested)
        {
            var acceptTask = _listener.AcceptAsync(cancellationToken).AsTask();
            var completedTask = await Task.WhenAny(acceptTask, udpTask).ConfigureAwait(false);
            if (completedTask == udpTask)
            {
                await udpTask.ConfigureAwait(false);
                return;
            }

            var clientSocket = await acceptTask.ConfigureAwait(false);
            var session = new ClientSession(clientSocket);
            _sessions[session.PlayerId] = session;
            Console.WriteLine($"Client connected: {session.PlayerId}");

            _ = HandleClientAsync(session, cancellationToken);
        }
    }

    private async Task HandleUdpMessageAsync(
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(message.PlayerId)
            || !_sessions.TryGetValue(message.PlayerId, out var session))
        {
            return;
        }

        await HandleMessageAsync(session, message, cancellationToken).ConfigureAwait(false);
    }

    public GameRoom CreateRoom()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var room = RoomManager.CreateRoom();
        _ = room.StartLoopAsync();
        return room;
    }
//HandleClientAsync. обработка одного клиента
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
        catch (ObjectDisposedException exception)
        {
            Console.Error.WriteLine($"Connection closed for {session.PlayerId}: {exception.Message}");
        }
        finally
        {
            await RemovePlayerFromRoomAsync(session).ConfigureAwait(false);
            RemoveActivePlayerName(session);
            _sessions.TryRemove(session.PlayerId, out _);
            session.Disconnect();
            session.Dispose();
            Console.WriteLine($"Client disconnected: {session.PlayerId}");
        }
    }
//andleMessageAsync. маршрутизация сообщений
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
            case MessageType.SpectateJoin:
                await HandleSpectateJoinAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            case LeaveRoomMessage:
                await HandleLeaveRoomAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            case SwitchFloorUpMessage:
                await HandleSwitchFloorAsync(session, message, 1, cancellationToken).ConfigureAwait(false);
                break;
            case SwitchFloorDownMessage:
                await HandleSwitchFloorAsync(session, message, -1, cancellationToken).ConfigureAwait(false);
                break;
            case CarInputMessage:
                await HandleCarInputAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            case ChatSendMessage:
                await HandleChatSendAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            case MessageType.GetScores:
                await HandleGetScoresAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            case MessageType.GameListRequest:
                await HandleGameListRequestAsync(session, message, cancellationToken).ConfigureAwait(false);
                break;
            default:
                await SendErrorAsync(session, message, "Unknown message type.", cancellationToken)
                    .ConfigureAwait(false);
                break;
        }
    }
//HandleAuthLoginAsync. авторизация игрока
    private async Task HandleAuthLoginAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        var payload = DeserializePayload<AuthLoginPayload>(message);
        var playerName = payload?.Nickname?.Trim();
        if (string.IsNullOrWhiteSpace(playerName))
        {
            await SendAuthResultAsync(
                session,
                message,
                success: false,
                error: "AUTH_LOGIN requires a non-empty nickname.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (session.IsAuthenticated)
        {
            var samePlayerName = string.Equals(
                session.PlayerName,
                playerName,
                StringComparison.OrdinalIgnoreCase);
            await SendAuthResultAsync(
                session,
                message,
                success: samePlayerName,
                error: samePlayerName ? null : "This session is already authenticated.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!_activePlayerNames.TryAdd(playerName, session.PlayerId))
        {
            await SendAuthResultAsync(
                session,
                message,
                success: false,
                error: "This player name is already in use.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        session.PlayerName = playerName;
        session.IsAuthenticated = true;
        await SendAuthResultAsync(
            session,
            message,
            success: true,
            error: null,
            cancellationToken).ConfigureAwait(false);
    }
//SendAuthResultAsync. ответ на авторизацию
    private static Task SendAuthResultAsync(
        ClientSession session,
        NetworkMessage request,
        bool success,
        string? error,
        CancellationToken cancellationToken)
    {
        return SendJsonAsync(
            session,
            new NetworkMessage
            {
                Type = "AUTH_RESULT",
                RequestId = request.RequestId,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new
                {
                    success,
                    playerName = success ? session.PlayerName : null,
                    error
                })
            },
            cancellationToken);
    }
//HandleGetScoresAsync. отправка таблицы рекордов
    private Task HandleGetScoresAsync(
        ClientSession session,
        NetworkMessage request,
        CancellationToken cancellationToken)
    {
        var scores = RoomManager.ScoreManager.GetTopScores()
            .Select(entry => new
            {
                playerName = entry.PlayerName,
                score = entry.Score
            })
            .ToArray();

        return SendJsonAsync(
            session,
            new NetworkMessage
            {
                Type = MessageType.ScoresList,
                RequestId = request.RequestId,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new { scores })
            },
            cancellationToken);
    }
//HandleGameListRequestAsync. список комнат
    private Task HandleGameListRequestAsync(
        ClientSession session,
        NetworkMessage request,
        CancellationToken cancellationToken)
    {
        return SendJsonAsync(
            session,
            new NetworkMessage
            {
                Type = MessageType.GameListResponse,
                RequestId = request.RequestId,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new
                {
                    rooms = RoomManager.GetAllRoomsInfo()
                })
            },
            cancellationToken);
    }
//HandleChatSendAsync. обработка сообщения в чат
    private async Task HandleChatSendAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (!session.IsAuthenticated)
        {
            await SendErrorAsync(session, message, "Authenticate before sending chat messages.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(session.RoomId)
            || RoomManager.GetRoom(session.RoomId) is null)
        {
            await SendErrorAsync(session, message, "Join a room before sending chat messages.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        var payload = DeserializePayload<ChatSendPayload>(message);
        var text = payload?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            await SendErrorAsync(session, message, "CHAT_SEND requires non-empty text.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await BroadcastToRoom(
            session.RoomId,
            new NetworkMessage
            {
                Type = "CHAT_MESSAGE",
                RequestId = message.RequestId,
                GameId = session.RoomId,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new
                {
                    sender = session.PlayerName,
                    text
                })
            },
            cancellationToken).ConfigureAwait(false);
    }
//BroadcastToRoom. рассылка в комнату
    private Task BroadcastToRoom(
        string roomId,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        var sendTasks = _sessions.Values
            .Where(session => session.IsAuthenticated && session.RoomId == roomId)
            .Select(session => SendToSessionAsync(session, message, cancellationToken));

        return Task.WhenAll(sendTasks);
    }
//SendToSessionAsync. безопасная отправка одному игроку
    private static async Task SendToSessionAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            await SendJsonAsync(session, message, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or ObjectDisposedException)
        {
            Console.Error.WriteLine(
                $"Could not send {message.Type} to {session.PlayerId}: {exception.Message}");
        }
    }
//RemoveActivePlayerName. освобождение никнейма
    private void RemoveActivePlayerName(ClientSession session)
    {
        if (session.IsAuthenticated
            && _activePlayerNames.TryGetValue(session.PlayerName, out var playerId)
            && playerId == session.PlayerId)
        {
            _activePlayerNames.TryRemove(session.PlayerName, out _);
        }
    }
//HandleGameJoinAsync. вход в комнату
    private async Task HandleGameJoinAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (!session.IsAuthenticated)
        {
            await SendErrorAsync(session, message, "Authenticate with AUTH_LOGIN before joining a room.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!string.IsNullOrWhiteSpace(session.RoomId)
            && RoomManager.GetRoom(session.RoomId) is { } currentRoom
            && currentRoom.Spectators.ContainsKey(session.PlayerId))
        {
            await RemovePlayerFromRoomAsync(session).ConfigureAwait(false);
        }

        var room = RoomManager.GetOrCreateRoom(message.GameId);
        _ = room.StartLoopAsync();

        if (session.RoomId == room.Id && room.Players.ContainsKey(session.PlayerId))
        {
            await SendJoinedAsync(session, room, message, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!room.TryAddPlayer(session, session.PlayerName))
        {
            await SendErrorAsync(session, message, "The room is full.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await RemovePlayerFromRoomAsync(session).ConfigureAwait(false);
        session.RoomId = room.Id;

        await SendJoinedAsync(session, room, message, cancellationToken).ConfigureAwait(false);
    }

    private async Task HandleSpectateJoinAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (!session.IsAuthenticated)
        {
            await SendErrorAsync(
                session,
                message,
                "Authenticate with AUTH_LOGIN before spectating a game.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(message.GameId)
            || RoomManager.GetRoom(message.GameId) is not { PlayerCount: > 0 } room)
        {
            await SendErrorAsync(
                session,
                message,
                "The game is not available for spectating.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (session.RoomId == room.Id && room.Players.ContainsKey(session.PlayerId))
        {
            await SendErrorAsync(
                session,
                message,
                "Leave your game before spectating it.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        if (session.RoomId != room.Id)
        {
            await RemovePlayerFromRoomAsync(session).ConfigureAwait(false);
        }

        if (!await room.AddSpectatorAsync(session, cancellationToken).ConfigureAwait(false))
        {
            await SendErrorAsync(
                session,
                message,
                "Could not join the game as a spectator.",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        session.RoomId = room.Id;
        await SendSpectatingJoinedAsync(session, room, message, cancellationToken).ConfigureAwait(false);
    }
//HandleLeaveRoomAsync. выход из комнаты
    private async Task HandleLeaveRoomAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (!session.IsAuthenticated)
        {
            await SendErrorAsync(session, message, "Authenticate before leaving a room.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(session.RoomId))
        {
            await SendErrorAsync(session, message, "Join a room before sending LEAVE_ROOM.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await RemovePlayerFromRoomAsync(session).ConfigureAwait(false);
    }
//HandleSwitchFloorAsync. смена яруса
    private async Task HandleSwitchFloorAsync(
        ClientSession session,
        NetworkMessage message,
        int floorDelta,
        CancellationToken cancellationToken)
    {
        if (!session.IsAuthenticated)
        {
            await SendErrorAsync(session, message, "Authenticate before switching floors.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(session.RoomId)
            || RoomManager.GetRoom(session.RoomId) is not { } room)
        {
            await SendErrorAsync(session, message, "Join a room before switching floors.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!await room.ChangePlayerFloorAsync(session.PlayerId, floorDelta).ConfigureAwait(false))
        {
            var error = floorDelta < 0
                ? "The player is not in the room or is already on the lowest floor."
                : "The player is not in the room or cannot switch to a higher floor.";
            await SendErrorAsync(session, message, error, cancellationToken).ConfigureAwait(false);
        }
    }
//HandleCarInputAsync. управление машиной
    private async Task HandleCarInputAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(session.RoomId)
            || RoomManager.GetRoom(session.RoomId) is not { } room)
        {
            await SendErrorAsync(session, message, "Join a room before sending CAR_INPUT.", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        if (!room.Players.TryGetValue(session.PlayerId, out var player))
        {
            var error = room.Spectators.ContainsKey(session.PlayerId)
                ? "Spectators cannot send CAR_INPUT."
                : "Join a room before sending CAR_INPUT.";
            await SendErrorAsync(session, message, error, cancellationToken).ConfigureAwait(false);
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
//SendJoinedAsync. подтверждение входа в комнату
    private async Task SendJoinedAsync(
        ClientSession session,
        GameRoom room,
        NetworkMessage request,
        CancellationToken cancellationToken)
    {
        await SendJsonAsync(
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
                    nickname = session.PlayerName
                })
            },
            cancellationToken).ConfigureAwait(false);
    }

    private static Task SendSpectatingJoinedAsync(
        ClientSession session,
        GameRoom room,
        NetworkMessage request,
        CancellationToken cancellationToken)
    {
        return SendJsonAsync(
            session,
            new NetworkMessage
            {
                Type = MessageType.SpectateJoined,
                RequestId = request.RequestId,
                GameId = room.Id,
                PlayerId = session.PlayerId,
                Payload = JsonSerializer.SerializeToElement(new
                {
                    roomId = room.Id,
                    spectatorId = session.PlayerId
                })
            },
            cancellationToken);
    }
//DeserializePayload<T>. универсальная десериализация payload
    private static T? DeserializePayload<T>(NetworkMessage message)
    {
        if (message.Payload.ValueKind != JsonValueKind.Object)
        {
            return default;
        }

        return message.Payload.Deserialize<T>(PayloadJsonOptions);
    }
//SendErrorAsync. отправка ошибки
    private static Task SendErrorAsync(
        ClientSession session,
        NetworkMessage request,
        string error,
        CancellationToken cancellationToken)
    {
        return SendJsonAsync(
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
//SendJsonAsync. отправка через Task.Run
    private static Task SendJsonAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        return Task.Run(() => session.SendAsync(message, cancellationToken), cancellationToken);
    }
//RemovePlayerFromRoomAsync. удаление игрока из комнаты
    private async Task RemovePlayerFromRoomAsync(ClientSession session)
    {
        var roomId = session.RoomId;
        session.RoomId = null;
        if (!string.IsNullOrWhiteSpace(roomId))
        {
            if (RoomManager.GetRoom(roomId) is { } room
                && room.Spectators.ContainsKey(session.PlayerId))
            {
                await RoomManager.RemoveSpectatorFromRoom(roomId, session.PlayerId)
                    .ConfigureAwait(false);
            }
            else
            {
                await RoomManager.RemovePlayerFromRoom(roomId, session.PlayerId)
                    .ConfigureAwait(false);
            }
        }
    }
//Dispose. освобождение ресурсов сервера
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _listener.Dispose();
        _udpServer.Dispose();
        RoomManager.Dispose();

        foreach (var session in _sessions.Values)
        {
            session.Dispose();
        }
    }
//Вложенные DTO-классы для payload
    private sealed class AuthLoginPayload
    {
        public string? Nickname { get; set; }
    }

    private sealed class CarInputPayload
    {
        public string? Direction { get; set; }
    }

    private sealed class ChatSendPayload
    {
        public string? Text { get; set; }
    }
}
