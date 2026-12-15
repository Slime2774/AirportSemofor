using System;
using System.Globalization;
using System.Windows.Data;

namespace AirportSemofor;

// Переводит прогресс посадки (от 0.0 до 1.0) в координату X на полосе с учётом её ширины
public class ProgressToLeftConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values.Length >= 2 &&
            values[0] is double progress &&
            values[1] is double runwayWidth &&
            runwayWidth > 0)
        {
            const double planeWidth = 48.0; // Ширина спрайта самолёта
            const double padding = 14.0;    // Отступ от краёв полосы

            // Максимальная дистанция пробега самолёта по асфальту
            double maxDistance = Math.Max(0, runwayWidth - planeWidth - padding * 2);
            return padding + Math.Clamp(progress, 0.0, 1.0) * maxDistance;
        }

        return 14.0;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}