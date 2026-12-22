using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace CityConnection.Client;

public sealed class Achievement : INotifyPropertyChanged
{
    private bool _isUnlocked;

    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;

    public bool IsUnlocked
    {
        get => _isUnlocked;
        set
        {
            if (_isUnlocked == value)
            {
                return;
            }

            _isUnlocked = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
