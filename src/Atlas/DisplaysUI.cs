using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private int selectedDisplay;
    private void RefreshDisplays()
    {
        displays.Clear(); displays.AddRange(Displays.Get());
        selectedDisplay = displays.Any(x => x.Index == selectedDisplay) ? selectedDisplay : 0;
        DrawDisplays();
    }
    private void DrawDisplays()
    {
        if (DisplayPreview == null || displays.Count == 0) return;
        DisplayPreview.Children.Clear();
        var bounds = Displays.Bounds(displays);
        double scale = Math.Min(640.0 / bounds.Width, 105.0 / bounds.Height);
        foreach (var display in displays)
        {
            bool active = selectedDisplay == 0 || selectedDisplay == display.Index;
            var frame = new Border
            {
                Width = display.Width * scale + 8, Height = display.Height * scale + 14,
                BorderThickness = new Thickness(active ? 3 : 1),
                BorderBrush = active ? Brushes.DeepSkyBlue : Brushes.Gray,
                Background = Brushes.Black, CornerRadius = new CornerRadius(4), Padding = new Thickness(2),
                Child = new Image { Source = Preview(display), Stretch = Stretch.Fill }
            };
            Canvas.SetLeft(frame, 10 + (display.Left - bounds.Left) * scale);
            Canvas.SetTop(frame, 5 + (display.Top - bounds.Top) * scale);
            frame.MouseLeftButtonDown += (_, _) => { selectedDisplay = selectedDisplay == display.Index ? 0 : display.Index; DrawDisplays(); };
            DisplayPreview.Children.Add(frame);
            var number = new TextBlock { Text = $"{display.Index}", Background = Brushes.Black, Foreground = Brushes.White, FontWeight = FontWeights.Bold, Padding = new Thickness(4), IsHitTestVisible = false };
            Canvas.SetLeft(number, 14 + (display.Left - bounds.Left) * scale); Canvas.SetTop(number, 8 + (display.Top - bounds.Top) * scale);
            DisplayPreview.Children.Add(number);
        }
        DisplaySelectionLabel.Text = selectedDisplay == 0 ? "All displays · click a monitor to select" : $"Monitor {selectedDisplay} · click again for all displays";
    }
    private static BitmapSource? Preview(Display display)
    {
        int width = Math.Min(display.Width, 320), height = Math.Min(display.Height, 180);
        nint source = GetDC(0); if (source == 0) return null;
        nint memory = CreateCompatibleDC(source);
        nint bitmap = CreateCompatibleBitmap(source, width, height);
        nint original = SelectObject(memory, bitmap);
        try
        {
            StretchBlt(memory, 0, 0, width, height, source, display.Left, display.Top, display.Width, display.Height, 0x00CC0020);
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze(); return image;
        }
        finally { SelectObject(memory, original); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(0, source); }
    }
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool StretchBlt(nint dest, int dx, int dy, int dw, int dh, nint source, int sx, int sy, int sw, int sh, uint op);
}
