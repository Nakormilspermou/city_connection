using System.Collections.ObjectModel;
using System.Text.Json;
using CityConnection;

namespace CityConnection.Client;

public sealed class AchievementManager
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private readonly string _filePath;

    public AchievementManager(string? filePath = null)
    {
        _filePath = filePath is null
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CityConnection",
                "achievements.json")
            : Path.GetFullPath(filePath);

        Achievements = new ObservableCollection<Achievement>(CreateCatalog());
    }

    public ObservableCollection<Achievement> Achievements { get; }

    public bool TryUnlock(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var achievement = Achievements.FirstOrDefault(item =>
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException($"Unknown achievement: {name}.", nameof(name));
        if (achievement.IsUnlocked)
        {
            return false;
        }

        achievement.IsUnlocked = true;
        try
        {
            Save();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or JsonException)
        {
            achievement.IsUnlocked = false;
            throw;
        }

        return true;
    }

    public void Load()
    {
        if (!File.Exists(_filePath))
        {
            Save();
            return;
        }

        var storedData = File.ReadAllText(_filePath);
        var isEncrypted = SimpleCipher.IsEncrypted(storedData);
        var json = isEncrypted ? SimpleCipher.Decrypt(storedData) : storedData;
        var savedAchievements = JsonSerializer.Deserialize<List<Achievement>>(json, JsonOptions)
            ?? throw new JsonException("Achievement data was empty.");
        if (savedAchievements.Any(achievement =>
            achievement is null || string.IsNullOrWhiteSpace(achievement.Name)))
        {
            throw new JsonException("Achievement data contained an invalid entry.");
        }

        if (savedAchievements
            .GroupBy(achievement => achievement.Name, StringComparer.OrdinalIgnoreCase)
            .Any(group => group.Count() > 1))
        {
            throw new JsonException("Achievement data contained duplicate entries.");
        }

        var unlockedByName = savedAchievements.ToDictionary(
            achievement => achievement.Name,
            achievement => achievement.IsUnlocked,
            StringComparer.OrdinalIgnoreCase);

        foreach (var achievement in Achievements)
        {
            achievement.IsUnlocked = unlockedByName.TryGetValue(achievement.Name, out var isUnlocked)
                && isUnlocked;
        }

        if (!isEncrypted)
        {
            File.WriteAllText(_filePath, SimpleCipher.Encrypt(json));
        }
    }

    public void Save()
    {
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("Achievement file path has no parent directory.");
        Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(Achievements, JsonOptions);
        File.WriteAllText(_filePath, SimpleCipher.Encrypt(json));
    }

    private static List<Achievement> CreateCatalog()
    {
        return
        [
            new Achievement
            {
                Name = "Первая победа",
                Description = "Одержите первую победу."
            },
            new Achievement
            {
                Name = "Художник",
                Description = "Закрасьте 50 клеток за матч."
            },
            new Achievement
            {
                Name = "Новичок",
                Description = "Впервые войдите в игровую комнату."
            }
        ];
    }
}
