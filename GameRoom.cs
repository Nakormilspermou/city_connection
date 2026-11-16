using System.Collections.Concurrent;

namespace CityConnection;

public sealed class GameRoom : IDisposable
{
    private readonly CancellationTokenSource _loopCancellation = new();
    private readonly object _loopLock = new();
    private Task? _loopTask;
    private bool _disposed;

    public GameRoom(string id)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Room ID cannot be empty.", nameof(id))
            : id;
    }

    public string Id { get; }
    public ConcurrentDictionary<string, PlayerState> Players { get; } = new();

    public PlayerState AddPlayer(ClientSession session, string name)
    {
        ArgumentNullException.ThrowIfNull(session);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var player = new PlayerState(session.PlayerId, name);
        if (!Players.TryAdd(player.Id, player))
        {
            throw new InvalidOperationException($"Player '{player.Id}' is already in room '{Id}'.");
        }

        return player;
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
                UpdateGameState();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void UpdateGameState()
    {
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
}
