using System.Collections.Concurrent;

namespace CityConnection;

public sealed class GameRoomManager : IDisposable
{
    private readonly ConcurrentDictionary<string, GameRoom> _rooms = new();
    private bool _disposed;

    public GameRoomManager(ScoreManager? scoreManager = null)
    {
        ScoreManager = scoreManager ?? new ScoreManager();
    }

    public ScoreManager ScoreManager { get; }

    public GameRoom CreateRoom()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        GameRoom room;
        do
        {
            room = new GameRoom(Guid.NewGuid().ToString("N"), ScoreManager);
        }
        while (!_rooms.TryAdd(room.Id, room));

        return room;
    }

    public GameRoom? GetRoom(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        return _rooms.TryGetValue(id, out var room) ? room : null;
    }

    public IReadOnlyList<GameRoomInfo> GetAllRoomsInfo()
    {
        return _rooms.Values
            .Select(room => new GameRoomInfo(room.Id, room.PlayerCount, GameRoom.MaximumPlayers))
            .Where(room => room.PlayerCount > 0)
            .OrderBy(room => room.RoomId, StringComparer.Ordinal)
            .ToArray();
    }

    public GameRoom GetOrCreateRoom(string? id = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(id))
        {
            var availableRoom = _rooms.Values
                .FirstOrDefault(room => room.PlayerCount < GameRoom.MaximumPlayers);
            if (availableRoom is not null)
            {
                return availableRoom;
            }

            return CreateRoom();
        }

        return _rooms.GetOrAdd(id, roomId => new GameRoom(roomId, ScoreManager));
    }

    public async Task<bool> RemovePlayerFromRoom(string roomId, string playerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roomId);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);

        if (!_rooms.TryGetValue(roomId, out var room))
        {
            return false;
        }

        var removed = await room.RemovePlayerAsync(playerId).ConfigureAwait(false);
        if (removed && room.PlayerCount == 0 && room.SpectatorCount == 0)
        {
            room.Stop();
            _rooms.TryRemove(roomId, out _);
        }

        return removed;
    }

    public async Task<bool> RemoveSpectatorFromRoom(string roomId, string playerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roomId);
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);

        if (!_rooms.TryGetValue(roomId, out var room))
        {
            return false;
        }

        var removed = await room.RemoveSpectatorAsync(playerId).ConfigureAwait(false);
        if (removed && room.PlayerCount == 0 && room.SpectatorCount == 0)
        {
            room.Stop();
            _rooms.TryRemove(roomId, out _);
        }

        return removed;
    }

    public bool RemoveRoom(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        if (!_rooms.TryRemove(id, out var room))
        {
            return false;
        }

        room.Dispose();
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        foreach (var room in _rooms.Values)
        {
            room.Dispose();
        }

        _rooms.Clear();
    }
}

public sealed record GameRoomInfo(string RoomId, int PlayerCount, int MaxPlayers);
