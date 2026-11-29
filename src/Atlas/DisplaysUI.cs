using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private void RefreshDisplays()
    {
        int old = DisplayChoice.SelectedItem is Display previous ? previous.Index : 0;
        displays.Clear(); displays.AddRange(Displays.Get());
        DisplayChoice.Items.Clear(); DisplayChoice.Items.Add("All displays");
        foreach (var display in displays) DisplayChoice.Items.Add(display);
        DisplayChoice.DisplayMemberPath = "Name";
        DisplayChoice.SelectedItem = displays.FirstOrDefault(x => x.Index == old) ?? (object)"All displays";
        DrawDisplays();
    }
    private void DisplayChanged(object sender, SelectionChangedEventArgs e) => DrawDisplays();
    private void DrawDisplays()
    {
        if (DisplayPreview == null || displays.Count == 0) return;
        DisplayPreview.Children.Clear();
        var bounds = Displays.Bounds(displays);
        double scale = Math.Min(560.0 / bounds.Width, 78.0 / bounds.Height);
        foreach (var display in displays)
        {
            var selected = DisplayChoice.SelectedItem is not Display chosen || chosen.Index == display.Index;
            var tile = new Border { Width = display.Width * scale, Height = display.Height * scale, BorderThickness = new Thickness(2), BorderBrush = selected ? Brushes.DeepSkyBlue : Brushes.Gray, Background = selected ? new SolidColorBrush(Color.FromArgb(80, 28, 180, 218)) : Brushes.Transparent, CornerRadius = new CornerRadius(4), Child = new TextBlock { Text = $"Monitor {display.Index} · {display.Width}×{display.Height}", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, FontSize = 11 } };
            Canvas.SetLeft(tile, 12 + (display.Left - bounds.Left) * scale); Canvas.SetTop(tile, 10 + (display.Top - bounds.Top) * scale);
            tile.MouseLeftButtonDown += (_, _) => DisplayChoice.SelectedItem = display;
            DisplayPreview.Children.Add(tile);
        }
    }
}
