using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;

namespace CityConnection;

public sealed class GameRoom : IDisposable
{
    public const int MapWidth = 40;
    public const int MapHeight = 40;

    private readonly CancellationTokenSource _loopCancellation = new();
    private readonly object _loopLock = new();
    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    private readonly ScoreManager _scoreManager;
    private Task? _loopTask;
    private bool _disposed;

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

    public PlayerState AddPlayer(ClientSession session, string name)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectDisposedException.ThrowIf(_disposed, this);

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

        return player;
    }

    public bool RemovePlayer(string playerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);

        _sessions.TryRemove(playerId, out _);
        return Players.TryRemove(playerId, out _);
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
            var wasFinished = player.IsFinished;
            MovePlayer(player);
            if (!wasFinished && player.IsFinished)
            {
                try
                {
                    _scoreManager.AddScore(player.Name, player.Score);
                }
                catch (Exception exception) when (
                    exception is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine(
                        $"Could not save score for player '{player.Id}': {exception.Message}");
                }
            }

            PaintedCells.Add(new GridCell(player.X, player.Y));
        }

        var stateMessage = new NetworkMessage
        {
            Type = "GAME_STATE",
            GameId = Id,
            Payload = JsonSerializer.SerializeToElement(new
            {
                players = Players.Values.Select(player => new
                {
                    playerId = player.Id,
                    nickname = player.Name,
                    x = player.X,
                    y = player.Y,
                    direction = player.Direction.ToString(),
                    color = player.Color,
                    score = player.Score
                }).ToArray(),
                paintedCells = PaintedCells.Select(cell => new { x = cell.X, y = cell.Y }).ToArray()
            })
        };

        var sendTasks = _sessions.Values
            .Select(session => SendStateAsync(session, stateMessage, cancellationToken));
        await Task.WhenAll(sendTasks).ConfigureAwait(false);
    }

    private static void MovePlayer(PlayerState player)
    {
        if (player.IsFinished)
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
            player.Direction = Direction.None;
            player.IsFinished = true;
            return;
        }

        player.X = nextX;
        player.Y = nextY;
        if (isMoving)
        {
            player.Score++;
        }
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
