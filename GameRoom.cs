using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text.Json;

namespace CityConnection;

public sealed class GameRoom : IDisposable
{
    public const int MapWidth = GameMap.DefaultWidth;
    public const int MapHeight = GameMap.DefaultHeight;
    public const int MaximumPlayers = 4;

    private readonly CancellationTokenSource _loopCancellation = new();
    private readonly object _loopLock = new();
    private readonly object _playersLock = new();
    private readonly object _scoreLock = new();
    private readonly SemaphoreSlim _stateBroadcastLock = new(1, 1);
    private readonly ConcurrentDictionary<string, ClientSession> _sessions = new();
    private readonly ScoreManager _scoreManager;
    private readonly CollisionDetector _collisionDetector = new();
    private readonly GameStateBuilder _gameStateBuilder = new();
    private readonly HashSet<string> _scoredPlayerIds = new();
    private long _tick;
    private Task? _loopTask;
    private int _gameEnded;
    private bool _disposed;

    private static readonly JsonSerializerOptions PayloadJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
//Конструктор и свойства

    public GameRoom(string id, ScoreManager? scoreManager = null)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Room ID cannot be empty.", nameof(id))
            : id;
        _scoreManager = scoreManager ?? new ScoreManager();
    }

    public string Id { get; }
    public ConcurrentDictionary<string, PlayerState> Players { get; } = new();
    public ConcurrentDictionary<string, ClientSession> Spectators { get; } = new();
    public GameMap Map { get; } = new();
    public IReadOnlySet<GridCell> PaintedCells => Map.PaintedCells;
    public int PlayerCount => Players.Count;
    public int SpectatorCount => Spectators.Count;
//Добавление игрока
    public PlayerState AddPlayer(ClientSession session, string name)
    {
        if (!TryAddPlayer(session, name, out var player) || player is null)
        {
            throw new InvalidOperationException($"Room '{Id}' is full.");
        }

        return player;
    }

    public bool TryAddPlayer(ClientSession session, string name)
    {
        return TryAddPlayer(session, name, out _);
    }

    private bool TryAddPlayer(ClientSession session, string name, out PlayerState? player)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectDisposedException.ThrowIf(_disposed, this);

        player = null;
        lock (_playersLock)
        {
            if (Players.Count >= MaximumPlayers || Spectators.ContainsKey(session.PlayerId))
            {
                return false;
            }

            var newPlayer = new PlayerState(session.PlayerId, name);
            if (!Players.TryAdd(newPlayer.Id, newPlayer))
            {
                throw new InvalidOperationException($"Player '{newPlayer.Id}' is already in room '{Id}'.");
            }

            if (!_sessions.TryAdd(newPlayer.Id, session))
            {
                Players.TryRemove(newPlayer.Id, out _);
                throw new InvalidOperationException(
                    $"Session for player '{newPlayer.Id}' is already in room '{Id}'.");
            }

            player = newPlayer;
            return true;
        }
    }
//Удаление игрока
    public bool RemovePlayer(string playerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);

        lock (_playersLock)
        {
            _sessions.TryRemove(playerId, out _);
            return Players.TryRemove(playerId, out _);
        }
    }

    public async Task<bool> AddSpectatorAsync(
        ClientSession session,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _stateBroadcastLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Players.ContainsKey(session.PlayerId))
            {
                return false;
            }

            if (!Spectators.TryAdd(session.PlayerId, session)
                && !Spectators.ContainsKey(session.PlayerId))
            {
                return false;
            }

            await session.SendAsync(CreateGameStateMessage(), cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _stateBroadcastLock.Release();
        }
    }

    public async Task<bool> RemoveSpectatorAsync(
        string playerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);

        await _stateBroadcastLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return Spectators.TryRemove(playerId, out _);
        }
        finally
        {
            _stateBroadcastLock.Release();
        }
    }
//Запуск и остановка цикла
    public Task StartLoopAsync()
    {
        lock (_loopLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _loopTask ??= RunLoopAsync(_loopCancellation.Token);
        }
    }

    public void Stop()
    {
        lock (_loopLock)
        {
            _loopCancellation.Cancel();
        }
    }
//Игровой цикл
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
//UpdateGameStateAsync. один шаг игры (тик)
    private async Task UpdateGameStateAsync(CancellationToken cancellationToken)
    {
        await _stateBroadcastLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var players = Players.Values.ToList();
            foreach (var player in _collisionDetector.UpdatePositions(players, Map))
            {
                SaveScore(player);
            }

            CheckWinCondition();
            await BroadcastGameStateAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _stateBroadcastLock.Release();
        }
    }
//RemovePlayerAsync. удаление игрока с рассылкой
    public async Task<bool> RemovePlayerAsync(string playerId)
    {
        await _stateBroadcastLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!RemovePlayer(playerId))
            {
                return false;
            }

            await BroadcastGameStateAsync(CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _stateBroadcastLock.Release();
        }
    }
//ChangePlayerFloorAsync. смена яруса
    public async Task<bool> ChangePlayerFloorAsync(string playerId, int floorDelta)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerId);
        if (floorDelta is not (-1 or 1))
        {
            throw new ArgumentOutOfRangeException(nameof(floorDelta));
        }

        await _stateBroadcastLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!Players.TryGetValue(playerId, out var player)
                || player.IsDead
                || player.IsFinished
                || (floorDelta < 0 && player.Floor == 0)
                || (floorDelta > 0 && player.Floor == int.MaxValue))
            {
                return false;
            }

            player.Floor += floorDelta;
            await BroadcastGameStateAsync(CancellationToken.None).ConfigureAwait(false);
            return true;
        }
        finally
        {
            _stateBroadcastLock.Release();
        }
    }
//BroadcastGameStateAsync. сборка и рассылка GAME_STATE
    private Task BroadcastGameStateAsync(CancellationToken cancellationToken)
    {
        return BroadcastToRoom(CreateGameStateMessage(), cancellationToken);
    }

    private NetworkMessage CreateGameStateMessage()
    {
        return new NetworkMessage
        {
            Type = "GAME_STATE",
            GameId = Id,
            Payload = JsonSerializer.SerializeToElement(
                _gameStateBuilder.Build(
                    Players.Values.ToList(),
                    Map,
                    Interlocked.Increment(ref _tick)),
                PayloadJsonOptions)
        };
    }
//CheckWinCondition. проверка условия победы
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
        winner.Score = Map.PaintedCellCount;
        winner.Direction = Direction.None;
        winner.IsFinished = true;
        SaveScore(winner);
        return true;
    }
//SaveScore. сохранение очков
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
//BroadcastToRoom. рассылка состояния игрокам комнаты
    private async Task BroadcastToRoom(
        NetworkMessage message,
        CancellationToken cancellationToken)
    {
        var sendTasks = _sessions.Values
            .Concat(Spectators.Values)
            .Distinct()
            .Select(session => SendStateAsync(session, message, cancellationToken));
        await Task.WhenAll(sendTasks).ConfigureAwait(false);
    }
//SendStateAsync. безопасная отправка одному игроку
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
            Stop();
        }
    }
}
