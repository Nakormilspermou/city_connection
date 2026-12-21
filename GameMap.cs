namespace CityConnection;

public sealed class GameMap
{
    public const int DefaultWidth = 40;
    public const int DefaultHeight = 40;

    private readonly object _paintedCellsLock = new();
    private readonly HashSet<GridCell> _paintedCells = new();
//Конструктор и свойства
    public GameMap(int width = DefaultWidth, int height = DefaultHeight)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        Width = width;
        Height = height;
    }

    public int Width { get; }
    public int Height { get; }

    public int PaintedCellCount
    {
        get
        {
            lock (_paintedCellsLock)
            {
                return _paintedCells.Count;
            }
        }
    }

    public IReadOnlySet<GridCell> PaintedCells
    {
        get
        {
            lock (_paintedCellsLock)
            {
                return new HashSet<GridCell>(_paintedCells);
            }
        }
    }
//Проверка границ
    public bool IsInsideBounds(int x, int y)
    {
        return x >= 0 && x < Width && y >= 0 && y < Height;
    }
//Проверка, закрашена ли клетка
    public bool PaintCell(int x, int y, int floor)
    {
        if (!IsInsideBounds(x, y))
        {
            throw new ArgumentOutOfRangeException(
                nameof(x),
                $"Cell ({x}, {y}) is outside the {Width}x{Height} map.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(floor);

        lock (_paintedCellsLock)
        {
            return _paintedCells.Add(new GridCell(x, y, floor));
        }
    }
//GridCell. структура клетки
    public bool IsPainted(int x, int y, int floor)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(floor);

        lock (_paintedCellsLock)
        {
            return _paintedCells.Contains(new GridCell(x, y, floor));
        }
    }
}

public readonly record struct GridCell(int X, int Y, int Floor);
