using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace AirportSemofor;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private bool _isClosingAfterStop;

    public MainWindow()
    {
        LoadPixelFont();
        InitializeComponent();
        DataContext = _viewModel;
    }

    // Считывает шрифт напрямую из ресурса Fonts, игнорируя расхождения во внутреннем имени
    private void LoadPixelFont()
    {
        string[] uris =
        [
            "pack://application:,,,/Fonts/",
            "pack://application:,,,/AirportSemofor.Core;component/Fonts/"
        ];

        foreach (var uri in uris)
        {
            try
            {
                var font = Fonts.GetFontFamilies(new Uri(uri)).FirstOrDefault();
                if (font != null)
                {
                    Application.Current.Resources["PixelFont"] = font;
                    FontFamily = font;
                    return;
                }
            }
            catch
            {
                // Пробуем следующий вариант пути
            }
        }

        // Резервный поиск, если шрифт скопирован в выходную папку рядом с .exe
        string localFontsDir = Path.Combine(AppContext.BaseDirectory, "Fonts");
        if (Directory.Exists(localFontsDir))
        {
            var font = Fonts.GetFontFamilies(new Uri(localFontsDir + Path.DirectorySeparatorChar)).FirstOrDefault();
            if (font != null)
            {
                Application.Current.Resources["PixelFont"] = font;
                FontFamily = font;
            }
        }
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
            ToggleMaximize();
        else if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        => ToggleMaximize();

    private void ToggleMaximize()
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private async void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isClosingAfterStop) return;
        _isClosingAfterStop = true;

        await _viewModel.StopSimulationAsync();
        Close();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        if (_viewModel.IsRunning && !_isClosingAfterStop)
        {
            e.Cancel = true;
            _isClosingAfterStop = true;
            await _viewModel.StopSimulationAsync();
            Close();
            return;
        }

        base.OnClosing(e);
    }

    private void SettingsPanel_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.FocusedElement is UIElement element)
        {
            element.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
        }
    }
}