using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace AirportSemofor;

// Модель одной взлётно-посадочной полосы (ВПП)
public class Runway(int number) : INotifyPropertyChanged
{
    private bool _isOccupied;
    private string _currentAirplane = "СВОБОДНА";
    private double _landingProgress;

    // Порядковый номер полосы (1, 2, 3...)
    public int Number { get; } = number;

    // Занята ли полоса сейчас (переключает цвет индикатора и показывает самолёт)
    public bool IsOccupied
    {
        get => _isOccupied;
        set { _isOccupied = value; OnPropertyChanged(); }
    }

    // Бортовой номер самолёта на полосе или надпись "СВОБОДНА"
    public string CurrentAirplane
    {
        get => _currentAirplane;
        set { _currentAirplane = value; OnPropertyChanged(); }
    }

    // Прогресс пробега самолёта по полосе (от 0.0 до 1.0)
    public double LandingProgress
    {
        get => _landingProgress;
        set { _landingProgress = value; OnPropertyChanged(); }
    }

    // Уведомление интерфейса об изменении свойств
    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged([CallerMemberName] string? prop = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}