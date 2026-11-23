using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;

namespace CityConnection;

public sealed class GameRoom : IDisposable
{
    public const int MapWidth = 40;
    public const int MapHeight = 40;
    public const int MaximumPlayers = 4;

    private readonly CancellationTokenSource _loopCancellation = new();
    private readonly object _loopLock = new();
    private readonly object _playersLock = new();
    private readonly object _scoreLock = new();
    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    private readonly ScoreManager _scoreManager;
    private readonly HashSet<string> _scoredPlayerIds = new();
    private long _tick;
    private Task? _loopTask;
    private int _gameEnded;
    private bool _disposed;

    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public GameRoom(string id, ScoreManager? scoreManager = null)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Room ID cannot be empty.", nameof(id))
            : id;
        _scoreManager = scoreManager ?? new ScoreManager();
    }

    public string Id { get; }
    public ConcurrentDictionary<string, PlayerState> Players { get; } = new();
    public HashSet<GridCell> PaintedCells { get; } = new();
    public int PlayerCount => Players.Count;

    public PlayerState AddPlayer(ClientSession session, string name)
    {
        if (!TryAddPlayer(session, name))
        {
            throw new InvalidOperationException($"Room '{Id}' is full.");
        }

        return Players[session.PlayerId];
    }

    public bool TryAddPlayer(ClientSession session, string name)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectDisposedException.ThrowIf(_disposed, this);

        lock (_playersLock)
        {
            if (Players.Count >= MaximumPlayers)
            {
                return false;
            }

            var player = new PlayerState(session.PlayerId, name);
            if (!Players.TryAdd(player.Id, player))
            {
                throw new InvalidOperationException($"Player '{player.Id}' is already in room '{Id}'.");
            }

            if (!_sessions.TryAdd(player.Id, session))
            {
                Players.TryRemove(player.Id, out _);
                throw new InvalidOperationException($"Session for player '{player.Id}' is already in room '{Id}'.");
            }

            return true;
        }
    }

    public bool RemovePlayer(string playerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);

        lock (_playersLock)
        {
            _sessions.TryRemove(playerId, out _);
            return Players.TryRemove(playerId, out _);
        }
    }

    public Task StartLoopAsync()
    {
        lock (_loopLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _loopTask ??= RunLoopAsync(_loopCancellation.Token);
        }
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
                Console.WriteLine($"Game Room [{Id}]: tick");
                await UpdateGameStateAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task UpdateGameStateAsync(CancellationToken cancellationToken)
    {
        foreach (var player in Players.Values)
        {
            PaintedCells.Add(new GridCell(player.X, player.Y));
        }

        foreach (var player in Players.Values)
        {
            var wasFinished = player.IsFinished;
            MovePlayer(player);
            if (!wasFinished && player.IsFinished)
            {
                SaveScore(player);
            }
        }

        foreach (var player in Players.Values)
        {
            PaintedCells.Add(new GridCell(player.X, player.Y));
        }

        CheckWinCondition();

        var statePayload = new GameStatePayload
        {
            Tick = Interlocked.Increment(ref _tick),
            Players = Players.Values.Select(player => new PlayerStatePayload
            {
                Id = player.Id,
                X = player.X,
                Y = player.Y,
                Color = player.Color,
                Direction = player.Direction.ToString(),
                IsDead = player.IsDead
            }).ToArray(),
            // A future delta protocol could send only cells added since the previous tick.
            PaintedCells = PaintedCells.Select(cell => new PaintedCellPayload
            {
                X = cell.X,
                Y = cell.Y
            }).ToArray()
        };

        var stateMessage = new NetworkMessage
        {
            Type = "GAME_STATE",
            GameId = Id,
            Payload = JsonSerializer.SerializeToElement(statePayload, PayloadJsonOptions)
        };

        await BroadcastToRoom(stateMessage, cancellationToken).ConfigureAwait(false);
    }

    public bool CheckWinCondition()
    {
        if (Players.Count < 2 || Volatile.Read(ref _gameEnded) != 0)
        {
            return false;
        }

        var survivingPlayers = Players.Values
            .Where(player => !player.IsDead && !player.IsFinished)
            .Take(2)
            .ToArray();
        if (survivingPlayers.Length != 1
            || Interlocked.CompareExchange(ref _gameEnded, 1, 0) != 0)
        {
            return false;
        }

        var winner = survivingPlayers[0];
        winner.Score = PaintedCells.Count;
        winner.Direction = Direction.None;
        winner.IsFinished = true;
        SaveScore(winner);
        return true;
    }

    private void SaveScore(PlayerState player)
    {
        lock (_scoreLock)
        {
            if (_scoredPlayerIds.Contains(player.Id))
            {
                return;
            }

            try
            {
                _scoreManager.AddScore(player.Name, player.Score);
                _scoredPlayerIds.Add(player.Id);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                _scoredPlayerIds.Add(player.Id);
                Console.Error.WriteLine(
                    $"Could not save score for player '{player.Id}': {exception.Message}");
            }
        }
    }

    private async Task BroadcastToRoom(
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        var sendTasks = _sessions.Values
            .Select(session => SendStateAsync(session, message, cancellationToken));
        await Task.WhenAll(sendTasks).ConfigureAwait(false);
    }

    private void MovePlayer(PlayerState player)
    {
        if (player.IsFinished || player.IsDead)
        {
            return;
        }

        var nextX = player.X;
        var nextY = player.Y;
        var isMoving = true;

        switch (player.Direction)
        {
            case Direction.Up:
                nextY--;
                break;
            case Direction.Down:
                nextY++;
                break;
            case Direction.Left:
                nextX--;
                break;
            case Direction.Right:
                nextX++;
                break;
            case Direction.None:
                isMoving = false;
                break;
            default:
                player.Direction = Direction.None;
                return;
        }

        if (nextX < 0 || nextX >= MapWidth || nextY < 0 || nextY >= MapHeight)
        {
            MarkPlayerDead(player);
            return;
        }

        if ((nextX != player.X || nextY != player.Y)
            && PaintedCells.Contains(new GridCell(nextX, nextY)))
        {
            MarkPlayerDead(player);
            return;
        }

        player.X = nextX;
        player.Y = nextY;
        if (isMoving)
        {
            player.Score++;
        }
    }

    private static void MarkPlayerDead(PlayerState player)
    {
        player.Direction = Direction.None;
        player.IsFinished = true;
        player.IsDead = true;
        player.Color = "#808080";
    }

    private async Task SendStateAsync(
        ClientSession session,
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(() => session.SendAsync(message, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or ObjectDisposedException)
        {
            Console.Error.WriteLine(
                $"Could not send game state for room '{Id}' to {session.PlayerId}: {exception.Message}");
        }
    }

    public void Dispose()
    {
        lock (_loopLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _loopCancellation.Cancel();
        }
    }

    public readonly record struct GridCell(int X, int Y);
}

public sealed class GameStatePayload
{
    public long Tick { get; init; }
    public IReadOnlyList<PlayerStatePayload> Players { get; init; } = Array.Empty<PlayerStatePayload>();
    public IReadOnlyList<PaintedCellPayload> PaintedCells { get; init; } = Array.Empty<PaintedCellPayload>();
}

public sealed class PlayerStatePayload
{
    public string Id { get; init; } = string.Empty;
    public int X { get; init; }
    public int Y { get; init; }
    public string Color { get; init; } = string.Empty;
    public string Direction { get; init; } = string.Empty;
    public bool IsDead { get; init; }
}

public sealed class PaintedCellPayload
{
    public int X { get; init; }
    public int Y { get; init; }
}
