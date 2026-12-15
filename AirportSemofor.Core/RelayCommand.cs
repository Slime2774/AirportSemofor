using System;
using System.Windows.Input;

namespace AirportSemofor;

// Вспомогательный класс для привязки кнопок из XAML к методам во ViewModel
public class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    // Событие, по которому WPF сам перепроверяет, активна ли кнопка
    public event EventHandler? CanExecuteChanged
    {
        add => CommandManager.RequerySuggested += value;
        remove => CommandManager.RequerySuggested -= value;
    }

    // Проверка, можно ли сейчас нажать кнопку
    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

    // Действие при нажатии на кнопку
    public void Execute(object? parameter) => execute(parameter);
}