namespace CityConnection;
//сборка состояния
public sealed class GameStateBuilder
{
    public GameStatePayload Build(IReadOnlyList<PlayerState> players, GameMap map, long tick = 0)
    {
        ArgumentNullException.ThrowIfNull(players);
        ArgumentNullException.ThrowIfNull(map);

        return new GameStatePayload
        {
            Tick = tick,
            Players = players.Select(player => new PlayerStatePayload
            {
                Id = player.Id,
                X = player.X,
                Y = player.Y,
                Floor = player.Floor,
                Color = player.Color,
                Direction = player.Direction.ToString(),
                IsDead = player.IsDead,
                IsFinished = player.IsFinished,
                Score = player.Score
            }).ToArray(),
            PaintedCells = map.PaintedCells
                .Select(cell => new PaintedCellPayload
                {
                    X = cell.X,
                    Y = cell.Y,
                    Floor = cell.Floor
                })
                .ToArray()
        };
    }
}
//корневой DTO
public sealed class GameStatePayload
{
    public long Tick { get; init; }
    public IReadOnlyList<PlayerStatePayload> Players { get; init; } = Array.Empty<PlayerStatePayload>();
    public IReadOnlyList<PaintedCellPayload> PaintedCells { get; init; } = Array.Empty<PaintedCellPayload>();
}
//DTO игрока
public sealed class PlayerStatePayload
{
    public string Id { get; init; } = string.Empty;
    public int X { get; init; }
    public int Y { get; init; }
    public int Floor { get; init; }
    public string Color { get; init; } = string.Empty;
    public string Direction { get; init; } = string.Empty;
    public bool IsDead { get; init; }
    public bool IsFinished { get; init; }
    public int Score { get; init; }
}
//DTO клетки
public sealed class PaintedCellPayload
{
    public int X { get; init; }
    public int Y { get; init; }
    public int Floor { get; init; }
}
