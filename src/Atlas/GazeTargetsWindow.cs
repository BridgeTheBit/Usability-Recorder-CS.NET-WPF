using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Atlas.Services;

namespace Atlas;

internal sealed class GazeTargetsWindow : Window
{
    private readonly Canvas stage = new();
    private readonly TextBlock progress = new() { FontSize = 20, Margin = new Thickness(24), IsHitTestVisible = false };
    private readonly Border target = new()
    {
        Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Cursor = Cursors.Cross,
        Background = Brushes.Transparent, BorderBrush = Brushes.DeepSkyBlue, BorderThickness = new Thickness(1),
        Child = new System.Windows.Shapes.Ellipse
        {
            Width = 8, Height = 8, Fill = Brushes.DeepSkyBlue, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false
        }
    };
    private readonly Func<double> clock;
    private int index;
    private double shownAt;
    private double? hoveringSince;
    internal List<TargetClick> Clicks { get; } = [];

    internal GazeTargetsWindow(Display display, Func<double> clock)
    {
        this.clock = clock;
        Title = "Atlas — 9-point gaze test";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ShowInTaskbar = false;
        Topmost = true;
        stage.SetResourceReference(Panel.BackgroundProperty, "Background");
        Content = stage;
        stage.Children.Add(progress);
        stage.Children.Add(target);
        SourceInitialized += (_, _) =>
        {
            if (!SetWindowPos(new WindowInteropHelper(this).Handle, 0, display.Left, display.Top,
                display.Width, display.Height, 0x0014))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        };
        Loaded += (_, _) => ShowTarget();
        stage.SizeChanged += (_, _) => PlaceTarget();
        target.MouseEnter += (_, _) => hoveringSince = clock();
        target.MouseLeave += (_, _) => hoveringSince = null;
        target.PreviewMouseLeftButtonDown += RecordClick;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { e.Handled = true; DialogResult = false; }
        };
    }

    private void PlaceTarget()
    {
        int point = index % GazeValidation.PointCount;
        Canvas.SetLeft(target, stage.ActualWidth * (.15 + .35 * (point % 3)) - target.Width / 2);
        Canvas.SetTop(target, stage.ActualHeight * (.15 + .35 * (point / 3)) - target.Height / 2);
    }

    private void ShowTarget()
    {
        PlaceTarget();
        shownAt = clock();
        hoveringSince = target.IsMouseOver ? shownAt : null;
        UpdateProgress("Place the cursor on the center, look at it for one second, then click. Esc cancels.");
    }

    private void UpdateProgress(string instruction)
    {
        int point = index % GazeValidation.PointCount + 1;
        int round = index / GazeValidation.PointCount + 1;
        progress.Text = $"Round {round}/{GazeValidation.Rounds} · Target {point}/{GazeValidation.PointCount}\n{instruction}";
    }

    private void RecordClick(object sender, MouseButtonEventArgs e)
    {
        double time = clock();
        e.Handled = true;
        if (time - shownAt < 1 || hoveringSince is not double entered || time - entered < .5)
        {
            UpdateProgress("Hold the cursor and your gaze on the center a little longer, then click.");
            return;
        }
        var point = stage.PointToScreen(e.GetPosition(stage));
        Clicks.Add(new(index % GazeValidation.PointCount + 1, index / GazeValidation.PointCount + 1, time, point.X, point.Y));
        if (++index == GazeValidation.PointCount * GazeValidation.Rounds)
        {
            DialogResult = true;
            return;
        }
        ShowTarget();
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int cx, int cy, uint flags);
}
