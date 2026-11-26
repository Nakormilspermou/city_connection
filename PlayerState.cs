namespace CityConnection;

public enum Direction
{
    None,
    Up,
    Down,
    Left,
    Right
}

public sealed class PlayerState
{
    public PlayerState(string id, string name)
    {
        Id = string.IsNullOrWhiteSpace(id)
            ? throw new ArgumentException("Player ID cannot be empty.", nameof(id))
            : id;
        Name = string.IsNullOrWhiteSpace(name)
            ? throw new ArgumentException("Player name cannot be empty.", nameof(name))
            : name;
        X = 10;
        Y = 10;
    }

    public string Id { get; }
    public string Name { get; set; }
    public int X { get; set; }
    public int Y { get; set; }
    public int Floor { get; set; }
    public Direction Direction { get; set; } = Direction.None;
    public bool IsFinished { get; set; }
    public bool IsDead { get; set; }
    public string Color { get; set; } = "#FFFFFF";
    public int Score { get; set; }
}
