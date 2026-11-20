using System.Text.Json;

namespace CityConnection;

public sealed class ScoreManager
{
    public const int MaximumScores = 10;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly object _lock = new();
    private readonly string _filePath;
    private List<PlayerScore> _topScores;

    public ScoreManager(string? filePath = null)
    {
        _filePath = Path.GetFullPath(filePath ?? "scores.json");
        _topScores = LoadScores();
    }

    public void AddScore(string playerName, int score)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(playerName);
        ArgumentOutOfRangeException.ThrowIfNegative(score);

        lock (_lock)
        {
            var updatedScores = _topScores
                .Append(new PlayerScore(playerName.Trim(), score))
                .OrderByDescending(entry => entry.Score)
                .Take(MaximumScores)
                .ToList();

            var json = JsonSerializer.Serialize(updatedScores, JsonOptions);
            File.WriteAllText(_filePath, json);
            _topScores = updatedScores;
        }
    }

    public IReadOnlyList<PlayerScore> GetTopScores()
    {
        lock (_lock)
        {
            return _topScores.ToArray();
        }
    }

    private List<PlayerScore> LoadScores()
    {
        if (!File.Exists(_filePath))
        {
            return new List<PlayerScore>();
        }

        var json = File.ReadAllText(_filePath);
        var scores = JsonSerializer.Deserialize<List<PlayerScore>>(json, JsonOptions)
            ?? new List<PlayerScore>();

        return scores
            .Where(entry => entry is not null
                && !string.IsNullOrWhiteSpace(entry.PlayerName)
                && entry.Score >= 0)
            .OrderByDescending(entry => entry.Score)
            .Take(MaximumScores)
            .ToList();
    }
}

public sealed record PlayerScore(string PlayerName, int Score);
