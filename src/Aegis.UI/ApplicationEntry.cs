using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Aegis.UI;

public sealed class ApplicationEntry : INotifyPropertyChanged
{
    private bool _isSelected;

    public ApplicationEntry(string name, string executablePath, bool isSelected = false)
    {
        Name = name;
        ExecutablePath = executablePath;
        _isSelected = isSelected;
    }

    public string Name { get; }
    public string ExecutablePath { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
