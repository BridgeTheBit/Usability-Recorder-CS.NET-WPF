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
    private List<RecordedEvent> fixations = new();
    private static readonly Brush FixationColor = Brushes.SeaGreen;
    private Line? playhead;
    private Session? selected;
    private bool busy, recording, playing, seeking, updatingSeek, fullscreen, closing;
    private WindowState previousState;
    private Thickness previousMargin;
    private int loadGeneration;
    private double? videoFileDuration;
    private string heatKey = "";
    private BitmapSource? heatBitmap;
    private string lastWindow = "";
    private double lastWindowCheck;
    private readonly double[] speeds = [0.5, 1, 1.5, 2];
    private int speedIndex = 1;
    private double? commentStart, commentEnd;
    private string projectRoot = Storage.Root;
    private RecordingIndicator? indicator;
    private BrowserBridge? extensionBridge;
    private int connectedExtensionClients;
    private readonly List<Display> displays = new();
    private int browserPort = 9877;
    private DateTime nextDisplayPreview = DateTime.MinValue;
    public MainWindow()
    {
        InitializeComponent();
        VersionLabel.Text = $"Version {AppUpdater.InstalledVersion}";
        try
        {
            var config = Storage.ReadJson<Settings>(System.IO.Path.Combine(Storage.Root, "settings.json")) ?? new();
            projectRoot = string.IsNullOrWhiteSpace(config.ProjectRoot) ? Storage.Root : config.ProjectRoot;
            Participant.Text = config.Participant; TaskTitle.Text = config.Task; SessionTitle.Text = config.Label; FrameRate.Text = config.Fps.ToString();
            MinimizeOption.IsChecked = config.Minimize; PrivacyOption.IsChecked = config.Privacy;
            browserPort = config.BrowserPort; BrowserPortInput.Text = browserPort.ToString(); BrowserOption.IsChecked = config.Browser; PupilOption.IsChecked = config.Pupil; PupilAddress.Text = config.PupilAddress; RealtimeOption.IsChecked = config.PupilRealtime; LightTheme.IsChecked = config.Light;
        }
        catch (Exception e) { Status.Text = "Settings could not be loaded: " + e.Message; }
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(WindowMessage);
            if (!NativeInput.RegisterHotKey(handle, 1, 0x4003, 0x78)) Status.Text = "Stop shortcut unavailable. Use the Stop recording button.";
        };
        recorder.Failed += message => Dispatcher.BeginInvoke(async () => { Status.Text = message; await FinishRecording(); });
        selectedDisplay = Storage.ReadJson<Settings>(System.IO.Path.Combine(Storage.Root, "settings.json"))?.DisplaySelection ?? 0;
        RefreshDisplays();
        StartExtensionListener();
        CompositionTarget.Rendering += RenderGaze;
        timer.Tick += Tick; timer.Start();
        Loaded += async (_, _) => { if (Environment.GetCommandLineArgs().Contains("--smoke-test")) await SmokeTest(); else { await RefreshSessions(); _ = CheckForUpdates(); } };
    }
    private async Task CheckForUpdates()
    {
        UpdateButton.IsEnabled = false;
        try
        {
            await RefreshAvailableUpdate();
        }
        catch (Exception) { VersionLabel.Text = $"Version {AppUpdater.InstalledVersion}"; }
        finally { UpdateButton.IsEnabled = true; }
    }
    private nint WindowMessage(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == 0x312 && wparam == 1) { handled = true; _ = FinishRecording(); }
        return 0;
    }
    private Settings ReadSettings()
    {
        if (!int.TryParse(FrameRate.Text, out int fps) || fps < 5 || fps > 60) throw new ArgumentException("Frame rate must be between 5 and 60.");
        return new() { Participant = Participant.Text.Trim(), Task = TaskTitle.Text.Trim(), Label = SessionTitle.Text.Trim(), Fps = fps, Minimize = MinimizeOption.IsChecked == true, Privacy = PrivacyOption.IsChecked == true, Browser = BrowserOption.IsChecked == true, Pupil = PupilOption.IsChecked == true, PupilRealtime = RealtimeOption.IsChecked == true, PupilAddress = PupilAddress.Text.Trim(), Light = LightTheme.IsChecked == true, DisplaySelection = selectedDisplay, BrowserPort = browserPort, ProjectRoot = projectRoot };
    }
    private async void StartRecording(object sender, RoutedEventArgs e)
    {
        if (busy || recording) return;
        busy = true; StartButton.IsEnabled = false;
        try
        {
            if (!int.TryParse(BrowserPortInput.Text, out int requestedPort) || requestedPort < 1024 || requestedPort > 65535) throw new ArgumentException("Extension port must be 1024–65535.");
            if (requestedPort != browserPort && extensionBridge != null) { await extensionBridge.DisposeAsync(); extensionBridge = null; }
            browserPort = requestedPort;
            if (extensionBridge == null) StartExtensionListener();
            var config = ReadSettings();
            if (string.IsNullOrWhiteSpace(config.Participant)) throw new ArgumentException("Enter a participant ID.");
            Storage.WriteJson(System.IO.Path.Combine(Storage.Root, "settings.json"), config);
            Status.Text = "Starting capture…";
            await recorder.Start(config);
            lastWindowCheck = 0; lastWindow = "";
            recording = true; StopButton.IsEnabled = true; Status.Text = "Recording · Ctrl + Alt + F9 to stop";
            indicator = new RecordingIndicator(() => _ = FinishRecording()); indicator.Show();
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
            await recorder.Stop(); indicator?.Close(); indicator = null;
            Participant.Clear(); SessionTitle.Clear(); TaskTitle.Clear();
            try { Storage.WriteJson(System.IO.Path.Combine(Storage.Root, "settings.json"), ReadSettings()); } catch (Exception) { }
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
        if (!recording && RecordPage.Visibility == Visibility.Visible && DateTime.UtcNow >= nextDisplayPreview)
        {
            nextDisplayPreview = DateTime.UtcNow.AddSeconds(2); DrawDisplays();
        }
        if (recording)
        {
            RecordingClock.Text = TimeSpan.FromSeconds(Math.Max(0, recorder.Elapsed - (recorder.Current?.TaskStart ?? 0))).ToString(@"hh\:mm\:ss");
            indicator?.SetTime(RecordingClock.Text);
            if (recorder.Elapsed - lastWindowCheck > 0.5)
            {
                lastWindowCheck = recorder.Elapsed; string title = NativeInput.ForegroundTitle();
                if (title != lastWindow) { recorder.Emit(new(recorder.Elapsed, "window", Detail: title)); recorder.Log("window", "focus_changed", new { title }); lastWindow = title; }
            }
        }
        if (selected == null) return;
        double position = PlaybackPosition;
        if (!seeking) { updatingSeek = true; Seek.Value = position; updatingSeek = false; }
        PositionLabel.Text = $"{TimeSpan.FromSeconds(position):mm\\:ss\\.fff} / {TimeSpan.FromSeconds(Seek.Maximum):mm\\:ss}";
        int totalFrames = (int)Math.Round(Seek.Maximum * Math.Max(1, selected.Fps));
        int frame = (int)(position * selected.Fps) + 1;
        if (frameTimes is { IsCompletedSuccessfully: true })
        {
            var times = frameTimes.Result;
            totalFrames = times.Length;
            int index = Array.BinarySearch(times, position);
            frame = index >= 0 ? index + 1 : ~index;
        }
        FrameLabel.Text = $"Frame {Math.Clamp(frame, 1, Math.Max(1, totalFrames))} / {totalFrames}";
        if (PlaybackPage.Visibility == Visibility.Visible) { DrawOverlay(); UpdatePlayhead(); }
    }
    private void ShowRecord(object sender, RoutedEventArgs e) { if (!recording) Status.Text = ""; RefreshDisplays(); RecordPage.Visibility = Visibility.Visible; PlaybackPage.Visibility = Visibility.Collapsed; AnalysisPage.Visibility = Visibility.Collapsed; PageTitle.Text = "New Record"; Video.Pause(); playing = false; PlayButton.Content = "▶"; }
    private void ShowPlayback(object sender, RoutedEventArgs e) { if (!recording) Status.Text = ""; RecordPage.Visibility = Visibility.Collapsed; AnalysisPage.Visibility = Visibility.Collapsed; PlaybackPage.Visibility = Visibility.Visible; PageTitle.Text = "Playback"; }
    private async void OpenGazeValidation(object sender, RoutedEventArgs e)
    {
        if (recording || busy) return;
        if (playing) TogglePlay(this, new());
        busy = true;
        try
        {
            var dialog = new GazeValidationWindow(ReadSettings()) { Owner = this };
            dialog.ShowDialog();
            if (dialog.RecordedTest) await RefreshSessions();
        }
        catch (Exception ex) { Report(ex); }
        finally { busy = false; }
    }
    private async Task RefreshSessions(string? root = null)
    {
        root ??= System.IO.Path.Combine(projectRoot, "sessions");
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
        if (SessionList.SelectedItem is not Session session) { if (!recording && PlaybackPage.Visibility == Visibility.Visible) ClearPlayback(); return; }
        int generation = ++loadGeneration;
        ResetPausedFrame(); frameTimes = null;
        Video.Stop(); playing = false; PlayButton.Content = "▶"; selected = session; events = []; notes = []; gaze = []; fixations = []; videoFileDuration = null; commentStart = commentEnd = null; CommentRange.Text = "";
        EmptyPlayer.Visibility = Visibility.Collapsed; Status.Text = "Loading session…";
        try
        {
            string videoPath = System.IO.Path.Combine(session.Folder, "screen_recording.mp4");
            var loaded = await Task.Run(() => (Events: SessionFiles.ReadEvents(session), Duration: SessionFiles.ReadVideoDuration(videoPath)));
            if (generation != loadGeneration) return;
            events = loaded.Events;
            videoFileDuration = loaded.Duration;
            notes = SessionFiles.ReadNotes(session);
            gaze = Storage.ReadJson<List<RecordedEvent>>(System.IO.Path.Combine(session.Folder, "atlas-gaze.json")) ?? [];
            string? fixationWarning = null;
            try
            {
                var loadedFixations = await Task.Run(() =>
                {
                    var saved = Storage.ReadJson<List<RecordedEvent>>(System.IO.Path.Combine(session.Folder, "atlas-fixations.json"));
                    if (saved != null) return saved;
                    var exports = SessionFiles.FindSurfaceGaze(session);
                    return exports.Length == 1 ? SessionFiles.ReadFixations(exports[0], session, loaded.Duration) : [];
                });
                if (generation != loadGeneration) return;
                fixations = loadedFixations;
            }
            catch (Exception ex) when (ex is FormatException or IOException or JsonException)
            {
                fixationWarning = $"Fixations unavailable · {ex.Message}";
            }
            if (generation != loadGeneration) return;
            Video.Source = new Uri(videoPath);
            Video.Play(); Seek.Maximum = Math.Max(0.001, videoFileDuration ?? session.Duration);
            SessionId.Text = "Session  " + session.Id; UpdateMetrics(); DrawTimeline();
            Status.Text = session.Error ?? fixationWarning ?? "Session ready";
        }
        catch (Exception ex) { Report(ex); }
    }
    private void UpdateMetrics()
    {
        var analysis = selected == null ? null : Analysis.Calculate(selected, events, notes.Count);
        Metrics.Text = $"{TimeSpan.FromSeconds(selected?.Duration ?? 0):mm\\:ss} duration     {analysis?.Clicks ?? 0:N0} clicks     {analysis?.Keys ?? 0:N0} keys     {analysis?.Scrolls ?? 0:N0} scrolls     Mouse distance (px): {analysis?.MouseDistance ?? 0:N0}     {notes.Count} comments";
    }
    private void MediaOpened(object sender, RoutedEventArgs e)
    {
        if (!playing) { Video.Pause(); Video.Position = TimeSpan.Zero; }
        if (videoFileDuration is double duration) Seek.Maximum = duration;
        else if (Video.NaturalDuration.HasTimeSpan) Seek.Maximum = Video.NaturalDuration.TimeSpan.TotalSeconds;
        if (Video.Source is { IsFile: true } source && frameTimes == null)
            _ = (frameTimes = ReadFrameTimes(source.LocalPath)).ContinueWith(task => { _ = task.Exception; },
                TaskContinuationOptions.OnlyOnFaulted);
        DrawTimeline();
    }
    private void MediaEnded(object sender, RoutedEventArgs e) { playing = false; PlayButton.Content = "▶"; Video.Pause(); }
    private void MediaFailed(object sender, ExceptionRoutedEventArgs e) => Status.Text = "Playback failed: " + e.ErrorException.Message;
    private void TogglePlay(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        if (playing)
        {
            Video.Pause();
            playing = false;
        }
        else
        {
            double position = NavigationPosition;
            ResetPausedFrame();
            Video.Position = TimeSpan.FromSeconds(position >= Seek.Maximum - 0.05 ? 0 : position);
            Video.Play();
            playing = true;
        }
        PlayButton.Content = playing ? "Ⅱ" : "▶";
    }
    private void SeekTo(double time)
    {
        double position = Math.Clamp(time, 0, Seek.Maximum);
        if (playing) Video.Position = TimeSpan.FromSeconds(position);
        else ShowPausedFrame(position);
        DrawOverlay();
        UpdatePlayhead();
    }
    private void SeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e) { if (!updatingSeek && selected != null) SeekTo(e.NewValue); }
    private void SeekBegin(object sender, MouseButtonEventArgs e) => seeking = true;
    private void SeekEnd(object sender, MouseButtonEventArgs e) => seeking = false;
    private void BackFive(object sender, RoutedEventArgs e) => SeekTo(NavigationPosition - 5);
    private void ForwardFive(object sender, RoutedEventArgs e) => SeekTo(NavigationPosition + 5);
    private void BackFrame(object sender, RoutedEventArgs e) => StepFrame(-1);
    private void ForwardFrame(object sender, RoutedEventArgs e) => StepFrame(1);
    private void StepFrame(int direction)
    {
        if (selected == null) return;
        Video.Pause();
        playing = false;
        PlayButton.Content = "▶";
        ShowPausedFrame(NavigationPosition, direction);
    }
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
        Overlay.Children.Clear();
        DrawGazeOverlay();
        if (selected == null) return;
        var bounds = VideoBounds(); if (bounds.Scale <= 0) return;
        double now = PlaybackPosition;
        Point Map(RecordedEvent value) => new(bounds.X + (value.X - selected.Left) * bounds.Scale, bounds.Y + (value.Y - selected.Top) * bounds.Scale);
        if (HeatOption.IsChecked == true || GazeOption.IsChecked == true)
        {
            string key = $"{loadGeneration}/{VideoHost.ActualWidth}/{VideoHost.ActualHeight}/{HeatOption.IsChecked}/{GazeOption.IsChecked}/{gaze.Count}";
            if (key != heatKey)
            {
                var heatCanvas = new Canvas { Width = VideoHost.ActualWidth, Height = VideoHost.ActualHeight };
                if (HeatOption.IsChecked == true) { var heat = Heatmap.Create(selected, events); var image = new Image { Source = heat, Width = selected.Width * bounds.Scale, Height = selected.Height * bounds.Scale, Stretch = Stretch.Fill }; Canvas.SetLeft(image, bounds.X); Canvas.SetTop(image, bounds.Y); heatCanvas.Children.Add(image); }
                if (GazeOption.IsChecked == true) DrawHeat(heatCanvas, gaze, Map);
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
            var label = new Border { Background = new SolidColorBrush(Color.FromArgb(190, 10, 18, 30)), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), MaxWidth = Math.Max(100, Overlay.ActualWidth - 40), Child = new TextBlock { Text = comment.Detail, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.Yellow, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center } };
            label.Measure(new Size(Overlay.ActualWidth - 40, 200));
            Canvas.SetLeft(label, (Overlay.ActualWidth - label.DesiredSize.Width) / 2); Canvas.SetTop(label, Math.Max(0, Overlay.ActualHeight - label.DesiredSize.Height - 24)); Overlay.Children.Add(label);
        }
    }
    private void RenderGaze(object? sender, EventArgs e)
    {
        if (playing && PlaybackPage.Visibility == Visibility.Visible) DrawGazeOverlay();
    }

    private void DrawGazeOverlay()
    {
        if (GazeDot == null || FixationRing == null) return;
        var bounds = VideoBounds();
        if (selected is not { } session || bounds.Scale <= 0)
        {
            GazeDot.Visibility = FixationRing.Visibility = Visibility.Collapsed;
            return;
        }
        double time = PlaybackPosition;
        // The playback clock advances between frames. Keep gaze on the same
        // frame timestamp until the next recorded picture becomes due.
        if (playing && frameTimes is { IsCompletedSuccessfully: true })
        {
            var times = frameTimes.Result;
            int index = Array.BinarySearch(times, time);
            if (index < 0) index = ~index - 1;
            if (index >= 0) time = times[index];
        }
        double gazeTime = time - session.GazeDelayMs / 1000.0;
        var fixation = FixationOption.IsChecked == true
            ? fixations.LastOrDefault(f => f.Time <= gazeTime && f.Time + f.Duration > gazeTime) : null;
        var sample = GazePointOption.IsChecked == true && gaze.Count > 0 && gazeTime <= gaze[^1].Time
            ? WindowEvents(gaze, gazeTime - 0.05, gazeTime).LastOrDefault() : null;
        Place(FixationRing, fixation);
        Place(GazeDot, sample);

        void Place(Ellipse marker, RecordedEvent? point)
        {
            if (point == null) { marker.Visibility = Visibility.Collapsed; return; }
            Canvas.SetLeft(marker, bounds.X + (point.X - session.Left) * bounds.Scale - marker.Width / 2);
            Canvas.SetTop(marker, bounds.Y + (point.Y - session.Top) * bounds.Scale - marker.Height / 2);
            marker.Visibility = Visibility.Visible;
        }
    }
    private void DrawHeat(Canvas target, IEnumerable<RecordedEvent> source, Func<RecordedEvent, Point> map)
    {
        int width = Math.Max(1, (int)target.Width), height = Math.Max(1, (int)target.Height);
        int gridWidth = Math.Max(1, width / 8), gridHeight = Math.Max(1, height / 8);
        var field = new float[gridWidth * gridHeight];
        foreach (var sample in source)
        {
            var point = map(sample);
            int cx = (int)(point.X / 8), cy = (int)(point.Y / 8);
            for (int y = Math.Max(0, cy - 7); y <= Math.Min(gridHeight - 1, cy + 7); y++)
                for (int x = Math.Max(0, cx - 7); x <= Math.Min(gridWidth - 1, cx + 7); x++)
                {
                    double distance = ((x - cx) * (x - cx) + (y - cy) * (y - cy)) / 18.0;
                    field[y * gridWidth + x] += (float)Math.Exp(-distance);
                }
        }
        float max = field.Max(); if (max <= 0) return;
        var pixels = new byte[gridWidth * gridHeight * 4];
        for (int i = 0; i < field.Length; i++)
        {
            double intensity = Math.Clamp(field[i] / max, 0, 1);
            if (intensity < .04) continue;
            pixels[i * 4] = (byte)(40 * (1 - intensity));
            pixels[i * 4 + 1] = (byte)(220 * (1 - intensity));
            pixels[i * 4 + 2] = (byte)(255 * intensity);
            pixels[i * 4 + 3] = (byte)(175 * intensity);
        }
        var image = BitmapSource.Create(gridWidth, gridHeight, 96, 96, PixelFormats.Bgra32, null, pixels, gridWidth * 4);
        target.Children.Add(new Image { Width = width, Height = height, Source = image, Stretch = Stretch.Fill });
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
    private const double LaneStart = 88;
    private double TimelineWidth => Math.Max(1, Timeline.ActualWidth - LaneStart - 12);
    private double TimelineX(double time) => LaneStart + Math.Clamp(time / Math.Max(.001, Seek.Maximum), 0, 1) * TimelineWidth;
    private void DrawTimeline()
    {
        if (Timeline == null) return;
        Timeline.Children.Clear(); string[] lanes = ["click", "scroll", "key", "browser", "comment", "fixation"];
        for (int i = 0; i < lanes.Length; i++)
        {
            double y = 7 + i * 16;
            var label = new TextBlock { Text = lanes[i].ToUpperInvariant(), FontSize = 9, Foreground = (Brush)FindResource("Muted") };
            Canvas.SetTop(label, y - 5); Timeline.Children.Add(label);
            Timeline.Children.Add(new Line { X1 = LaneStart, X2 = LaneStart + TimelineWidth, Y1 = y, Y2 = y, Stroke = (Brush)FindResource("Line") });
            var laneEvents = lanes[i] == "fixation" ? fixations
                : events.Concat(notes).Where(x => x.Kind == lanes[i]).GroupBy(x => (int)TimelineX(x.Time)).Select(x => x.First());
            foreach (var value in laneEvents)
            {
                if (value.Kind == "fixation" && selected is { } session)
                {
                    double start = value.Time + session.GazeDelayMs / 1000.0;
                    double end = start + value.Duration;
                    if (end <= 0 || start >= Seek.Maximum) continue;
                    Timeline.Children.Add(new Line
                    {
                        X1 = TimelineX(start), X2 = Math.Max(TimelineX(start) + 1, TimelineX(end)), Y1 = y, Y2 = y,
                        Stroke = FixationColor, StrokeThickness = 5,
                        ToolTip = $"Fixation {value.Detail} · {value.Duration * 1000:F0} ms"
                    });
                }
                else if (value.Kind == "comment" && value.Duration > 0)
                    Timeline.Children.Add(new Line { X1 = TimelineX(value.Time), X2 = TimelineX(value.Time + value.Duration), Y1 = y, Y2 = y, Stroke = Brushes.DeepPink, StrokeThickness = 5 });
                else
                {
                    var marker = new Ellipse { Width = 6, Height = 6, Fill = EventColor(value.Kind == "click" ? value.Detail : i == 1 ? "R" : i == 2 ? "M" : i == 4 ? "B" : "F") };
                    Canvas.SetLeft(marker, TimelineX(value.Time) - 3); Canvas.SetTop(marker, y - 3); Timeline.Children.Add(marker);
                }
            }
        }
        playhead = new Line { Y1 = 0, Y2 = 7 + (lanes.Length - 1) * 16 + 7, Stroke = Brushes.DarkOrange, StrokeThickness = 2, IsHitTestVisible = false };
        UpdatePlayhead();
        Timeline.Children.Add(playhead);
    }
    private void UpdatePlayhead()
    {
        if (playhead != null) playhead.X1 = playhead.X2 = TimelineX(PlaybackPosition);
    }
    private void TimelineSeek(object sender, MouseButtonEventArgs e) => SeekTo((e.GetPosition(Timeline).X - LaneStart) / TimelineWidth * Seek.Maximum);
    private void AddComment(object sender, RoutedEventArgs e)
    {
        if (selected == null || string.IsNullOrWhiteSpace(CommentText.Text)) return;
        try { double start = commentStart ?? PlaybackPosition;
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
        PlaylistColumn.Width = new GridLength(fullscreen ? 0 : 225);
        ((Grid)PlaybackPage.Parent).Margin = fullscreen ? new Thickness(8) : previousMargin;
    }
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && fullscreen) { ToggleFullscreen(this, new()); e.Handled = true; return; }
        if (PlaybackPage.Visibility != Visibility.Visible || Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.F11) ToggleFullscreen(this, new());
        else if (e.Key == Key.Space) TogglePlay(this, new());
        else if (e.Key == Key.Left && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) PreviousSession(this, new());
        else if (e.Key == Key.Right && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) NextSession(this, new());
        else if (e.Key == Key.Left) BackFrame(this, new());
        else if (e.Key == Key.Right) ForwardFrame(this, new());
        else return;
        e.Handled = true;
    }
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
    private async void OpenProject(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Open Atlas project", InitialDirectory = projectRoot };
        if (dialog.ShowDialog() != true) return;
        projectRoot = dialog.FolderName; sessions.Clear(); ClearPlayback();
        Storage.WriteJson(System.IO.Path.Combine(Storage.Root, "settings.json"), ReadSettings());
        await RefreshSessions(projectRoot); Status.Text = $"Project opened · {sessions.Count} sessions";
    }
    private void OpenSession(object sender, RoutedEventArgs e) { if (selected != null) OpenFolder(selected.Folder); }
    private void InstallExtension(object sender, RoutedEventArgs e)
    {
        OpenFolder(System.IO.Path.Combine(AppContext.BaseDirectory, "browser_extension"));
        Process.Start(new ProcessStartInfo("https://support.google.com/chrome_webstore/answer/2664769") { UseShellExecute = true });
        MessageBox.Show(this, "In Chrome open chrome://extensions, enable Developer mode, select Load unpacked, and choose the browser_extension folder just opened. Chrome requires this approval before an extension can run.", "Install browser extension");
    }
    private async void ImportSessions(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "Select a sessions folder" };
        if (dialog.ShowDialog() == true) { try { await RefreshSessions(dialog.FolderName); } catch (Exception ex) { Report(ex); } }
    }
    private async void ImportGaze(object sender, RoutedEventArgs e)
    {
        if (selected is not { } session || sender is not Button button || !button.IsEnabled) return;
        button.IsEnabled = false;
        try
        {
            double? videoDuration = videoFileDuration;
            var exports = await Task.Run(() => SessionFiles.FindSurfaceGaze(session));
            if (selected != session) return;

            string path;
            if (exports.Length == 1) path = exports[0];
            else
            {
                var dialog = new OpenFileDialog
                {
                    Filter = "Gaze CSV|*.csv",
                    Title = exports.Length > 1 ? "Choose a Pupil Surface gaze export" : "Choose a Pupil Surface or screen-mapped gaze CSV",
                    InitialDirectory = exports.Length > 0 ? System.IO.Path.GetDirectoryName(exports[0]) : session.Folder
                };
                if (dialog.ShowDialog() != true) return;
                path = dialog.FileName;
            }

            var imported = await Task.Run(() =>
            {
                var fixationData = SessionFiles.ReadFixations(path, session, videoDuration);
                var samples = SessionFiles.ImportGaze(path, session, videoDuration);
                Storage.WriteJson(System.IO.Path.Combine(session.Folder, "atlas-gaze.json"), samples);
                Storage.WriteJson(System.IO.Path.Combine(session.Folder, "atlas-fixations.json"), fixationData);
                return (Samples: samples, Fixations: fixationData);
            });
            if (selected != session) return;
            gaze = imported.Samples;
            fixations = imported.Fixations;
            heatKey = "";
            GazePointOption.IsChecked = true;
            DrawOverlay();
            DrawTimeline();
            Status.Text = $"Imported {gaze.Count:N0} gaze samples and {fixations.Count:N0} fixations · atlas-gaze.csv";
        }
        catch (Exception ex) { Report(ex); }
        finally { button.IsEnabled = true; }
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
        if (selected == null || !ExportVideoButton.IsEnabled) return;
        var session = selected; var snapshot = events.ToArray(); var comments = notes.ToArray();
        string folder = System.IO.Path.Combine(session.Folder, "Export");
        ExportVideoButton.IsEnabled = false; VideoExportProgress.Visibility = Visibility.Visible;
        VideoExportProgressBar.Value = 0; VideoExportProgressText.Text = "Preparing session export · 0%";
        try
        {
            Directory.CreateDirectory(folder);
            await Task.Run(() => SessionFiles.ExportCsv(System.IO.Path.Combine(folder, "events.csv"), snapshot.Concat(comments)));
            Storage.WriteJson(System.IO.Path.Combine(folder, "browser-events.json"), snapshot.Where(x => x.Kind == "browser").ToArray());
            string heatPath = System.IO.Path.Combine(folder, "mouse-heatmap.png");
            Heatmap.SavePng(Heatmap.Create(session, snapshot), heatPath, session.Width, session.Height);
            var first = new Progress<double>(v => { VideoExportProgressBar.Value = v / 2; VideoExportProgressText.Text = $"Video with clicks · {v / 2:0}%"; });
            await VideoExport.Export(session, snapshot, System.IO.Path.Combine(folder, "video-clicks.mp4"), first);
            var second = new Progress<double>(v => { VideoExportProgressBar.Value = 50 + v / 2; VideoExportProgressText.Text = $"Video with heatmap and clicks · {50 + v / 2:0}%"; });
            await VideoExport.Export(session, snapshot, System.IO.Path.Combine(folder, "video-heatmap-clicks.mp4"), second, heatPath);
            VideoExportProgressBar.Value = 100; VideoExportProgressText.Text = "Session export complete · 100%";
            Status.Text = "Session exported to " + folder;
            OpenFolder(folder);
        }
        catch (Exception ex) { Report(ex); }
        finally { ExportVideoButton.IsEnabled = true; _ = HideExportProgressLater(); }
    }
    private async Task HideExportProgressLater()
    {
        await Task.Delay(4000);
        VideoExportProgress.Visibility = Visibility.Collapsed;
    }
    private void Report(Exception error) { Status.Text = error.Message; MessageBox.Show(this, error.Message, "Atlas", MessageBoxButton.OK, MessageBoxImage.Warning); }
    private async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (closing) return;
        e.Cancel = true;
        if (busy) { Status.Text = "Wait for the current recording operation to finish."; return; }
        await FinishRecording();
        try { Storage.WriteJson(System.IO.Path.Combine(Storage.Root, "settings.json"), ReadSettings()); } catch (Exception) { }
        timer.Stop(); CompositionTarget.Rendering -= RenderGaze; ResetPausedFrame(); if (extensionBridge != null) await extensionBridge.DisposeAsync(); Video.Close(); NativeInput.UnregisterHotKey(new WindowInteropHelper(this).Handle, 1); closing = true; Close();
    }
}
