using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
namespace Atlas;
public sealed class RecordingIndicator : Window
{
    private readonly TextBlock clock = new() { Text = "00:00:00", FontWeight = FontWeights.Bold, FontSize = 17, Foreground = Brushes.Red, VerticalAlignment = VerticalAlignment.Center };
    public RecordingIndicator(Action stop)
    {
        Width = 196; Height = 58; AllowsTransparency = true; Background = Brushes.Transparent;
        WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; Topmost = true;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Background = new SolidColorBrush(Color.FromArgb(225, 17, 25, 40)), Margin = new Thickness(2) };
        panel.Children.Add(new Ellipse { Width = 13, Height = 13, Fill = Brushes.Red, Margin = new Thickness(14, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(clock);
        var button = new Button { Content = "■", FontSize = 12, Background = new SolidColorBrush(Color.FromRgb(170, 32, 48)), Foreground = Brushes.White, Padding = new Thickness(8, 4, 8, 4), Margin = new Thickness(12, 10, 4, 10) };
        button.Click += (_, _) => stop(); panel.Children.Add(button); Content = panel;
        Loaded += (_, _) => { Left = SystemParameters.WorkArea.Right - Width - 18; Top = SystemParameters.WorkArea.Bottom - Height - 18; };
    }
    public void SetTime(string time) => clock.Text = time;
}
