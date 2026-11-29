using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using Atlas.Models;
using Atlas.Services;
using Microsoft.Win32;
namespace Atlas;
public partial class MainWindow : Window
{
    private readonly Recorder recorder = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private readonly List<Session> sessions = new();
    private List<RecordedEvent> events = new();
    private List<RecordedEvent> notes = new();
    private List<RecordedEvent> gaze = new();
    private Session? selected;
    private bool busy, recording, playing, seeking, updatingSeek, fullscreen, closing;
    private WindowState previousState;
    private Thickness previousMargin;
    private int loadGeneration;
    private string heatKey = "";
    private BitmapSource? heatBitmap;
    private string lastWindow = "";
    private double lastWindowCheck;
    private readonly double[] speeds = [0.5, 1, 1.5, 2];
    private int speedIndex = 1;
    private double? commentStart, commentEnd;
    public MainWindow()
    {
        InitializeComponent();
        try
        {
            var config = Storage.ReadJson<Settings>(System.IO.Path.Combine(Storage.Root, "settings.json")) ?? new();
            Participant.Text = config.Participant; TaskTitle.Text = config.Task; SessionTitle.Text = config.Label; FrameRate.Text = config.Fps.ToString();
            MinimizeOption.IsChecked = config.Minimize; PrivacyOption.IsChecked = config.Privacy;
            BrowserOption.IsChecked = config.Browser; PupilOption.IsChecked = config.Pupil; PupilAddress.Text = config.PupilAddress; RealtimeOption.IsChecked = config.PupilRealtime; LightTheme.IsChecked = config.Light;
        }
        catch (Exception e) { Status.Text = "Settings could not be loaded: " + e.Message; }
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
            if (!NativeInput.RegisterHotKey(handle, 1, 0x4003, 0x78)) Status.Text = "Stop shortcut unavailable. Use the Stop recording button.";
        };
        recorder.Failed += message => Dispatcher.BeginInvoke(async () => { Status.Text = message; await FinishRecording(); });
        timer.Tick += Tick; timer.Start();
        Loaded += async (_, _) => { if (Environment.GetCommandLineArgs().Contains("--smoke-test")) await SmokeTest(); else await RefreshSessions(); };
    }
    private nint WindowMessage(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == 0x312 && wparam == 1) { handled = true; _ = FinishRecording(); }
        return 0;
    }
    private Settings ReadSettings()
    {
        if (!int.TryParse(FrameRate.Text, out int fps) || fps < 5 || fps > 60) throw new ArgumentException("Frame rate must be between 5 and 60.");
        return new() { Participant = Participant.Text.Trim(), Task = TaskTitle.Text.Trim(), Label = SessionTitle.Text.Trim(), Fps = fps, Minimize = MinimizeOption.IsChecked == true, Privacy = PrivacyOption.IsChecked == true, Browser = BrowserOption.IsChecked == true, Pupil = PupilOption.IsChecked == true, PupilRealtime = RealtimeOption.IsChecked == true, PupilAddress = PupilAddress.Text.Trim(), Light = LightTheme.IsChecked == true };
    }
    private async void StartRecording(object sender, RoutedEventArgs e)
    {
        if (busy || recording) return;
        busy = true; StartButton.IsEnabled = false;
        try
        {
            var config = ReadSettings();
            if (string.IsNullOrWhiteSpace(config.Participant)) throw new ArgumentException("Enter a participant ID.");
            Storage.WriteJson(System.IO.Path.Combine(Storage.Root, "settings.json"), config);
            Status.Text = "Starting capture…";
            await recorder.Start(config);
            lastWindowCheck = 0; lastWindow = "";
            recording = true; StopButton.IsEnabled = true; Status.Text = "Recording · Ctrl + Alt + F9 to stop";
            if (config.Minimize) WindowState = WindowState.Minimized;
        }
        catch (Exception ex) { Report(ex); StartButton.IsEnabled = true; }
        finally { busy = false; }
    }
    private async void StopRecording(object sender, RoutedEventArgs e) => await FinishRecording();
    private async Task FinishRecording()
    {
        if (!recording || busy) return;
        busy = true; recording = false; StopButton.IsEnabled = false; Status.Text = "Finalizing recording…";
        try
        {
            await recorder.Stop();
            Status.Text = recorder.Current?.Error ?? "Session saved";
            await RefreshSessions();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate(); ShowPlayback(this, new());
            SessionList.SelectedItem = sessions.FirstOrDefault(s => s.Id == recorder.Current?.Id);
        }
        catch (Exception ex) { Report(ex); }
        finally { busy = false; StartButton.IsEnabled = true; RecordingClock.Text = ""; }
    }
    private void Tick(object? sender, EventArgs e)
    {
        if (recording)
        {
            RecordingClock.Text = TimeSpan.FromSeconds(Math.Max(0, recorder.Elapsed - (recorder.Current?.TaskStart ?? 0))).ToString(@"hh\:mm\:ss");
            if (recorder.Elapsed - lastWindowCheck > 0.5)
            {
                lastWindowCheck = recorder.Elapsed; string title = NativeInput.ForegroundTitle();
                if (title != lastWindow) { recorder.Emit(new(recorder.Elapsed, "window", Detail: title)); lastWindow = title; }
            }
        }
        if (selected == null) return;
        if (!seeking) { updatingSeek = true; Seek.Value = Video.Position.TotalSeconds; updatingSeek = false; }
        PositionLabel.Text = $"{Video.Position:mm\\:ss} / {TimeSpan.FromSeconds(Seek.Maximum):mm\\:ss}";
        DrawOverlay();
    }
    private void ShowRecord(object sender, RoutedEventArgs e) { RecordPage.Visibility = Visibility.Visible; PlaybackPage.Visibility = Visibility.Collapsed; PageTitle.Text = "New Record"; Video.Pause(); playing = false; PlayButton.Content = "▶"; }
    private void ShowPlayback(object sender, RoutedEventArgs e) { RecordPage.Visibility = Visibility.Collapsed; PlaybackPage.Visibility = Visibility.Visible; PageTitle.Text = "Playback"; }
    private async Task RefreshSessions(string? root = null)
    {
        root ??= System.IO.Path.Combine(Storage.Root, "sessions");
        var found = await Task.Run(() => SessionFiles.Discover(root));
        foreach (var item in found) { sessions.RemoveAll(s => s.Folder == item.Folder); sessions.Add(item); }
        sessions.Sort((a, b) => b.Started.CompareTo(a.Started)); ApplySearch();
    }
    private void SearchChanged(object sender, TextChangedEventArgs e) => ApplySearch();
    private void ApplySearch()
    {
        if (SessionList == null) return;
        string term = Search.Text.Trim();
        SessionList.ItemsSource = sessions.Where(s => (s.Id + " " + s.Participant + " " + s.Task).Contains(term, StringComparison.OrdinalIgnoreCase)).ToList();
    }
    private async void SessionSelected(object sender, SelectionChangedEventArgs e)
    {
        if (SessionList.SelectedItem is not Session session) return;
        int generation = ++loadGeneration;
        Video.Stop(); playing = false; PlayButton.Content = "▶"; selected = session; events = []; notes = []; gaze = []; commentStart = commentEnd = null; CommentRange.Text = "";
        EmptyPlayer.Visibility = Visibility.Collapsed; Status.Text = "Loading session…";
        try
        {
            var loaded = await Task.Run(() => SessionFiles.ReadEvents(session));
            if (generation != loadGeneration) return;
            events = loaded;
            notes = SessionFiles.ReadNotes(session);
            gaze = Storage.ReadJson<List<RecordedEvent>>(System.IO.Path.Combine(session.Folder, "atlas-gaze.json")) ?? [];
            Video.Source = new Uri(System.IO.Path.Combine(session.Folder, "screen_recording.mp4"));
            Video.Play(); Video.Pause(); Seek.Maximum = Math.Max(0.001, session.Duration);
            SessionId.Text = "Session  " + session.Id; UpdateMetrics(); DrawTimeline();
            Status.Text = session.Error ?? "Session ready";
        }
        catch (Exception ex) { Report(ex); }
    }
    private void UpdateMetrics()
    {
        Metrics.Text = $"{TimeSpan.FromSeconds(selected?.Duration ?? 0):mm\\:ss} duration     {events.Count(x => x.Kind == "click"):N0} clicks     {events.Count(x => x.Kind == "key"):N0} keys     {events.Count(x => x.Kind == "scroll"):N0} scrolls     {notes.Count} comments";
    }
    private void MediaOpened(object sender, RoutedEventArgs e)
    {
        if (Video.NaturalDuration.HasTimeSpan) Seek.Maximum = Video.NaturalDuration.TimeSpan.TotalSeconds;
        DrawTimeline();
    }
    private void MediaEnded(object sender, RoutedEventArgs e) { playing = false; PlayButton.Content = "▶"; Video.Pause(); }
    private void MediaFailed(object sender, ExceptionRoutedEventArgs e) => Status.Text = "Playback failed: " + e.ErrorException.Message;
    private void TogglePlay(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        playing = !playing;
        if (playing) { if (Video.Position.TotalSeconds >= Seek.Maximum - 0.05) Video.Position = TimeSpan.Zero; Video.Play(); } else Video.Pause();
        PlayButton.Content = playing ? "Ⅱ" : "▶";
    }
    private void SeekTo(double time) { Video.Position = TimeSpan.FromSeconds(Math.Clamp(time, 0, Seek.Maximum)); DrawOverlay(); }
    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!updatingSeek && selected != null) SeekTo(e.NewValue); }
    private void SeekBegin(object sender, MouseButtonEventArgs e) => seeking = true;
    private void SeekEnd(object sender, MouseButtonEventArgs e) => seeking = false;
    private void BackFive(object sender, RoutedEventArgs e) => SeekTo(Video.Position.TotalSeconds - 5);
    private void ForwardFive(object sender, RoutedEventArgs e) => SeekTo(Video.Position.TotalSeconds + 5);
    private void BackFrame(object sender, RoutedEventArgs e) { Video.Pause(); playing = false; PlayButton.Content = "▶"; SeekTo(Video.Position.TotalSeconds - 1.0 / (selected?.Fps ?? 30)); }
    private void ForwardFrame(object sender, RoutedEventArgs e) { Video.Pause(); playing = false; PlayButton.Content = "▶"; SeekTo(Video.Position.TotalSeconds + 1.0 / (selected?.Fps ?? 30)); }
    private void ChangeSpeed(object sender, RoutedEventArgs e) { speedIndex = (speedIndex + 1) % speeds.Length; Video.SpeedRatio = speeds[speedIndex]; SpeedButton.Content = speeds[speedIndex] + "×"; }
    private static Brush EventColor(string detail) => (Brush)new BrushConverter().ConvertFromString(detail switch { "L" => "#35CEF2", "R" => "#FFB94A", "M" => "#AC86FF", "B" => "#F56B98", "F" => "#53DFB5", _ => "#94A8C7" })!;
    private (double X, double Y, double Scale) VideoBounds()
    {
        double width = selected?.Width > 0 ? selected.Width : Video.NaturalVideoWidth;
        double height = selected?.Height > 0 ? selected.Height : Video.NaturalVideoHeight;
        if (width <= 0 || height <= 0) return (0, 0, 0);
        double scale = Math.Min(VideoHost.ActualWidth / width, VideoHost.ActualHeight / height);
        return ((VideoHost.ActualWidth - width * scale) / 2, (VideoHost.ActualHeight - height * scale) / 2, scale);
    }
    private void DrawOverlay()
    {
        Overlay.Children.Clear(); if (selected == null) return;
        var bounds = VideoBounds(); if (bounds.Scale <= 0) return;
        double now = Video.Position.TotalSeconds;
        Point Map(RecordedEvent value) => new(bounds.X + (value.X - selected.Left) * bounds.Scale, bounds.Y + (value.Y - selected.Top) * bounds.Scale);
        if (HeatOption.IsChecked == true || GazeOption.IsChecked == true)
        {
            string key = $"{loadGeneration}/{Math.Floor(now)}/{VideoHost.ActualWidth}/{VideoHost.ActualHeight}/{HeatOption.IsChecked}/{GazeOption.IsChecked}/{gaze.Count}";
            if (key != heatKey)
            {
                var heatCanvas = new Canvas { Width = VideoHost.ActualWidth, Height = VideoHost.ActualHeight };
                if (HeatOption.IsChecked == true) DrawHeat(heatCanvas, WindowEvents(events, 0, now).Where(x => x.Kind == "move"), Map);
                if (GazeOption.IsChecked == true) DrawHeat(heatCanvas, WindowEvents(gaze, 0, now), Map);
                heatCanvas.Measure(new Size(heatCanvas.Width, heatCanvas.Height));
                heatCanvas.Arrange(new Rect(0, 0, heatCanvas.Width, heatCanvas.Height));
                var bitmap = new RenderTargetBitmap(Math.Max(1, (int)heatCanvas.Width), Math.Max(1, (int)heatCanvas.Height), 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(heatCanvas); bitmap.Freeze(); heatBitmap = bitmap; heatKey = key;
            }
            Overlay.Children.Add(new Image { Source = heatBitmap });
        }
        if (PathOption.IsChecked == true)
        {
            var line = new Polyline { Stroke = Brushes.Turquoise, StrokeThickness = 2, Opacity = 0.8 };
            foreach (var value in WindowEvents(events, now - 3, now).Where(x => x.Kind == "move")) line.Points.Add(Map(value));
            Overlay.Children.Add(line);
        }
        if (ClicksOption.IsChecked == true)
            foreach (var value in WindowEvents(events, now - 0.7, now).Where(x => x.Kind == "click"))
            {
                var point = Map(value);
                var marker = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(value.Detail is "B" or "F" ? 5 : 16), Background = EventColor(value.Detail), Opacity = 1 - (now - value.Time) * 0.8, Child = new TextBlock { Text = value.Detail switch { "B" => "◀", "F" => "▶", _ => value.Detail }, Foreground = Brushes.Black, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } };
                Canvas.SetLeft(marker, point.X - 16); Canvas.SetTop(marker, point.Y - 16); Overlay.Children.Add(marker);
            }
        var comment = notes.LastOrDefault(x => x.Time <= now && x.Time + Math.Max(3, x.Duration) > now);
        if (comment != null)
        {
            var label = new Border { Background = new SolidColorBrush(Color.FromArgb(220, 15, 25, 40)), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), MaxWidth = Math.Max(100, Overlay.ActualWidth - 40), Child = new TextBlock { Text = comment.Detail, Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap } };
            Canvas.SetLeft(label, 20); Canvas.SetTop(label, 20); Overlay.Children.Add(label);
        }
    }
    private void DrawHeat(Canvas target, IEnumerable<RecordedEvent> source, Func<RecordedEvent, Point> map)
    {
        var bins = source.GroupBy(x => ((int)(x.X / 35), (int)(x.Y / 35))).Select(g => (Value: g.First(), Count: g.Count())).ToArray();
        int max = bins.Length == 0 ? 1 : bins.Max(x => x.Count);
        foreach (var bin in bins)
        {
            var point = map(bin.Value);
            var brush = new RadialGradientBrush(); brush.GradientStops.Add(new(Colors.Red, 0)); brush.GradientStops.Add(new(Colors.Yellow, 0.35)); brush.GradientStops.Add(new(Colors.LimeGreen, 0.6)); brush.GradientStops.Add(new(Colors.Transparent, 1));
            var dot = new Ellipse { Width = 65, Height = 65, Fill = brush, Opacity = 0.15 + 0.6 * bin.Count / max };
            Canvas.SetLeft(dot, point.X - 32.5); Canvas.SetTop(dot, point.Y - 32.5); target.Children.Add(dot);
        }
    }
    private static IEnumerable<RecordedEvent> WindowEvents(List<RecordedEvent> source, double start, double end)
    {
        int low = 0, high = source.Count;
        while (low < high)
        {
            int middle = low + (high - low) / 2;
            if (source[middle].Time < start) low = middle + 1; else high = middle;
        }
        for (int i = low; i < source.Count && source[i].Time <= end; i++) yield return source[i];
    }
    private void VideoSizeChanged(object sender, SizeChangedEventArgs e) => DrawOverlay();
    private void TimelineSizeChanged(object sender, SizeChangedEventArgs e) => DrawTimeline();
    private void DrawTimeline()
    {
        if (Timeline == null) return;
        Timeline.Children.Clear(); string[] lanes = ["click", "scroll", "key", "browser", "comment"];
        double width = Math.Max(1, Timeline.ActualWidth - 75);
        for (int i = 0; i < lanes.Length; i++)
        {
            var label = new TextBlock { Text = lanes[i].ToUpperInvariant(), FontSize = 9, Foreground = (Brush)FindResource("Muted") }; Canvas.SetTop(label, i * 16 + 2); Timeline.Children.Add(label);
            var line = new Line { X1 = 70, X2 = width + 70, Y1 = i * 16 + 9, Y2 = i * 16 + 9, Stroke = (Brush)FindResource("Line") }; Timeline.Children.Add(line);
            foreach (var value in events.Concat(notes).Where(x => x.Kind == lanes[i]).GroupBy(x => (int)(x.Time / Math.Max(0.001, Seek.Maximum) * width)).Select(group => group.First()))
            {
                var dot = new Ellipse { Width = 4, Height = 6, Fill = EventColor(value.Kind == "click" ? value.Detail : i == 1 ? "R" : i == 2 ? "M" : i == 4 ? "B" : "F") };
                Canvas.SetLeft(dot, 70 + Math.Clamp(value.Time / Math.Max(0.001, Seek.Maximum), 0, 1) * width); Canvas.SetTop(dot, i * 16 + 6); Timeline.Children.Add(dot);
            }
        }
    }
    private void TimelineSeek(object sender, MouseButtonEventArgs e) => SeekTo((e.GetPosition(Timeline).X - 70) / Math.Max(1, Timeline.ActualWidth - 75) * Seek.Maximum);
    private void AddComment(object sender, RoutedEventArgs e)
    {
        if (selected == null || string.IsNullOrWhiteSpace(CommentText.Text)) return;
        try { double start = commentStart ?? Video.Position.TotalSeconds;
            notes.Add(new(start, "comment", Detail: CommentText.Text.Trim(), Duration: Math.Max(0, (commentEnd ?? start) - start)));
            commentStart = commentEnd = null; CommentRange.Text = ""; notes.Sort((a, b) => a.Time.CompareTo(b.Time)); Storage.WriteJson(System.IO.Path.Combine(selected.Folder, "atlas-comments.json"), notes); CommentText.Clear(); DrawTimeline(); UpdateMetrics(); }
        catch (Exception ex) { Report(ex); }
    }
    private void ToggleFullscreen(object sender, RoutedEventArgs e)
    {
        fullscreen = !fullscreen;
        if (fullscreen) { previousState = WindowState; previousMargin = ((Grid)PlaybackPage.Parent).Margin; WindowState = WindowState.Normal; WindowStyle = WindowStyle.None; WindowState = WindowState.Maximized; }
        else { WindowStyle = WindowStyle.SingleBorderWindow; WindowState = previousState; }
        Navigation.Visibility = Heading.Visibility = Insights.Visibility = PlaylistPanel.Visibility = Status.Visibility = fullscreen ? Visibility.Collapsed : Visibility.Visible;
        Root.ColumnDefinitions[0].Width = new GridLength(fullscreen ? 0 : 210);
        PlaylistColumn.Width = new GridLength(fullscreen ? 0 : 260);
        ((Grid)PlaybackPage.Parent).Margin = fullscreen ? new Thickness(8) : previousMargin;
    }
    private void OnKeyDown(object sender, KeyEventArgs e) { if (e.Key == Key.Escape && fullscreen) ToggleFullscreen(this, new()); if (e.Key == Key.F11 && PlaybackPage.Visibility == Visibility.Visible) ToggleFullscreen(this, new()); }
    private void ThemeChanged(object sender, RoutedEventArgs e)
    {
        bool light = LightTheme.IsChecked == true;
        string[] names = ["Background", "Panel", "Elevated", "Text", "Muted", "Line"];
        string[] colors = light ? ["#F0F4F9", "#FFFFFF", "#E3EDF7", "#14253B", "#536780", "#CCD8E7"] : ["#0C1422", "#142034", "#1D2D44", "#EEF4FC", "#9CAEC5", "#2A3B53"];
        for (int i = 0; i < names.Length; i++) Application.Current.Resources[names[i]] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        DrawTimeline();
    }
    private async void TestPupil(object sender, RoutedEventArgs e)
    {
        string address = PupilAddress.Text.Trim();
        try { Status.Text = "Connecting to Pupil Capture…"; var response = RealtimeOption.IsChecked == true ? await PupilClient.Realtime(address, "status", false) : await Task.Run(() => PupilClient.Request(address, "t")); Status.Text = "Pupil Capture connected · clock " + response; } catch (Exception ex) { Report(ex); }
    }
    private static void OpenFolder(string path) { Directory.CreateDirectory(path); Process.Start(new ProcessStartInfo("explorer.exe", path) { UseShellExecute = true }); }
    private void OpenData(object sender, RoutedEventArgs e) => OpenFolder(Storage.Root);
    private void OpenSession(object sender, RoutedEventArgs e) { if (selected != null) OpenFolder(selected.Folder); }
    private void OpenExtension(object sender, RoutedEventArgs e) => OpenFolder(System.IO.Path.Combine(AppContext.BaseDirectory, "browser_extension"));
    private async void ImportSessions(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select a sessions folder" };
        if (dialog.ShowDialog() == true) { try { await RefreshSessions(dialog.FolderName); } catch (Exception ex) { Report(ex); } }
    }
    private void ImportGaze(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        var dialog = new OpenFileDialog { Filter = "Screen gaze CSV|*.csv", Title = "CSV columns: time_s, x_normalized, y_normalized (top-left origin)" };
        if (dialog.ShowDialog() != true) return;
        try
        {
            gaze = SessionFiles.ReadGaze(dialog.FileName, selected);
            Storage.WriteJson(System.IO.Path.Combine(selected.Folder, "atlas-gaze.json"), gaze); GazeOption.IsChecked = true; Status.Text = $"Imported {gaze.Count:N0} screen-mapped gaze samples";
        }
        catch (Exception ex) { Report(ex); }
    }
    private void ExportEvents(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        var dialog = new SaveFileDialog { FileName = selected.Id + "-events.csv", Filter = "CSV|*.csv" };
        if (dialog.ShowDialog() == true) { try { SessionFiles.ExportCsv(dialog.FileName, events.Concat(notes)); Status.Text = "Events exported"; } catch (Exception ex) { Report(ex); } }
    }
    private async void ExportAnalysis(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { FileName = "atlas-analysis.csv", Filter = "CSV|*.csv" };
        if (dialog.ShowDialog() != true) return;
        var snapshot = sessions.ToArray();
        try
        {
            await Task.Run(() => SessionFiles.ExportAnalysis(dialog.FileName, snapshot)); Status.Text = "Analysis exported";
        }
        catch (Exception ex) { Report(ex); }
    }
    private async void ExportVideo(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        var dialog = new SaveFileDialog { FileName = selected.Id + "-clicks.mp4", Filter = "MP4|*.mp4" };
        if (dialog.ShowDialog() != true) return;
        var session = selected; var snapshot = events.ToArray();
        if (System.IO.Path.GetFullPath(dialog.FileName).Equals(System.IO.Path.GetFullPath(System.IO.Path.Combine(session.Folder, "screen_recording.mp4")), StringComparison.OrdinalIgnoreCase)) { Status.Text = "Choose a separate output file."; return; }
        ((Button)sender).IsEnabled = false;
        try { Status.Text = "Exporting video…"; await VideoExport.Export(session, snapshot, dialog.FileName); Status.Text = "Video exported"; }
        catch (Exception ex) { Report(ex); }
        finally { ((Button)sender).IsEnabled = true; }
    }
    private void Report(Exception error) { Status.Text = error.Message; MessageBox.Show(this, error.Message, "Atlas", MessageBoxButton.OK, MessageBoxImage.Warning); }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        e.Cancel = true;
        if (busy) { Status.Text = "Wait for the current recording operation to finish."; return; }
        await FinishRecording();
        try { Storage.WriteJson(System.IO.Path.Combine(Storage.Root, "settings.json"), ReadSettings()); } catch (Exception) { }
        timer.Stop(); Video.Close(); NativeInput.UnregisterHotKey(new WindowInteropHelper(this).Handle, 1); closing = true; Close();
    }
}
