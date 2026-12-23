namespace CityConnection.Client;

public sealed class GameStatePayload
{
    public long Tick { get; set; }
    public IReadOnlyList<PlayerStatePayload> Players { get; set; } =
        Array.Empty<PlayerStatePayload>();
    public IReadOnlyList<PaintedCellPayload> PaintedCells { get; set; } =
        Array.Empty<PaintedCellPayload>();
}

public sealed class PlayerStatePayload
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Floor { get; set; }
    public string Color { get; set; } = "#FFFFFF";
    public string Direction { get; set; } = string.Empty;
    public bool IsDead { get; set; }
    public bool IsFinished { get; set; }
    public int? Score { get; set; }
}

public sealed class PaintedCellPayload
{
    public int X { get; set; }
    public int Y { get; set; }
    public int Floor { get; set; }
}
