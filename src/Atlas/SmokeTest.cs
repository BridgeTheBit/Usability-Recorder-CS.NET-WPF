using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Atlas.Models;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private async Task SmokeTest()
    {
        string root = AppContext.BaseDirectory;
        try
        {
            VerifyPupilClockMapping();
            VerifyGazeValidation();
            Participant.Text = "CI"; TaskTitle.Text = "Windows capture verification";
            var config = new Settings { Participant = "CI", Task = TaskTitle.Text, Fps = 10, Privacy = true, Minimize = false, Browser = true };
            await recorder.Start(config);
            using var browser = new ClientWebSocket();
            await browser.ConnectAsync(new Uri("ws://127.0.0.1:9877/"), CancellationToken.None);
            var message = new byte[1024];
            var response = await browser.ReceiveAsync(new ArraySegment<byte>(message), CancellationToken.None);
            if (!Encoding.UTF8.GetString(message, 0, response.Count).Contains("start_recording")) throw new InvalidOperationException("Browser recording command missing.");
            await Task.Delay(100);
            if (ExtensionBadge.Text != "Extension: connected") throw new InvalidOperationException("Extension connection indicator was not updated.");
            await browser.SendAsync(Encoding.UTF8.GetBytes("{\"event\":\"page_visit\",\"url\":\"https://example.com\"}"), WebSocketMessageType.Text, true, CancellationToken.None);
            await Task.Delay(1200);
            var session = recorder.Current!;
            recorder.Emit(new(recorder.Elapsed, "move", session.Left + 100, session.Top + 100));
            recorder.Emit(new(recorder.Elapsed, "click", session.Left + session.Width / 2.0, session.Top + session.Height / 2.0, "B"));
            await Task.Delay(1200); await recorder.Stop();
            if (session.Status != "Complete") throw new InvalidOperationException(session.Error);
            if (session.Duration < 2 || session.Duration > 10) throw new InvalidOperationException("Recorded duration outside expected bounds.");
            var data = SessionFiles.ReadEvents(session);
            if (!data.Any(x => x.Kind == "click" && x.Detail == "B" && x.Time > 0)) throw new InvalidOperationException("Aligned mouse event missing.");
            if (new FileInfo(Path.Combine(session.Folder, "screen_recording.mp4")).Length < 1000) throw new InvalidOperationException("Capture output is empty.");
            await RefreshSessions(); ShowPlayback(this, new()); SessionList.SelectedItem = sessions.First(x => x.Id == session.Id);
            for (int i = 0; i < 40 && Video.NaturalVideoWidth == 0; i++) await Task.Delay(250);
            if (Video.NaturalVideoWidth == 0) throw new InvalidOperationException("WPF MediaElement could not decode captured video.");
            HeatOption.IsChecked = true; PathOption.IsChecked = true;
            SeekTo(1.5);
            for (int i = 0; i < 60 && pausedFrameRequest != null; i++) await Task.Delay(100);
            if (PausedFrame.Source == null || PlaybackPosition < 1.2) throw new InvalidOperationException("Paused seek did not render the requested frame.");
            double beforeStep = PlaybackPosition;
            BackFrame(this, new());
            for (int i = 0; i < 60 && pausedFrameRequest != null; i++) await Task.Delay(100);
            if (PausedFrame.Source == null || PlaybackPosition >= beforeStep) throw new InvalidOperationException("Stepping back did not render an earlier frame.");
            CaptureScreenshot("smoke-dark.png");
            LightTheme.IsChecked = true; await Task.Delay(100); CaptureScreenshot("smoke-light.png");
            ToggleFullscreen(this, new());
            if (Insights.Visibility != Visibility.Collapsed || PlaylistPanel.Visibility != Visibility.Collapsed || MediaArea.Visibility != Visibility.Visible) throw new InvalidOperationException("Fullscreen layout regression.");
            await Task.Delay(100); CaptureScreenshot("smoke-fullscreen.png"); ToggleFullscreen(this, new());
            double exportProgress = 0;
            await VideoExport.Export(session, data.ToArray(), Path.Combine(session.Folder, "clicks.mp4"),
                new Progress<double>(value => exportProgress = Math.Max(exportProgress, value)));
            await Task.Delay(100);
            if (exportProgress < 99) throw new InvalidOperationException("Video export progress was not reported.");
            string heatFile = Path.Combine(session.Folder, "heatmap.png");
            Heatmap.SavePng(Heatmap.Create(session, data), heatFile, session.Width, session.Height);
            await VideoExport.Export(session, data.ToArray(), Path.Combine(session.Folder, "heatmap-clicks.mp4"), null, heatFile);
            if (new FileInfo(Path.Combine(session.Folder, "heatmap-clicks.mp4")).Length < 1000) throw new InvalidOperationException("Heatmap video export is empty.");
            SessionFiles.ExportCsv(Path.Combine(session.Folder, "export.csv"), data);
            ShowAnalysis(this, new());
            for (int i = 0; i < 40 && AnalysisTable.ItemsSource == null; i++) await Task.Delay(100);
            if (AnalysisPage.Visibility != Visibility.Visible || AnalysisTable.ItemsSource is not SessionAnalysis[] rows || rows.Length == 0)
                throw new InvalidOperationException("Full Analysis table did not populate.");
            CaptureScreenshot("smoke-analysis.png");
            var details = new SessionDetailsWindow(session, data, SessionFiles.ReadNotes(session)) { Owner = this };
            details.Show(); await Task.Delay(200); details.UpdateLayout();
            if (!details.IsVisible || !details.Title.Contains("Session details")) throw new InvalidOperationException("Session details window did not open.");
            details.Close();
            ShowPlayback(this, new());
            if (Status.Text == "Video exported") throw new InvalidOperationException("Export status leaked to another page.");
            Storage.WriteJson(Path.Combine(root, "smoke-result.json"), new { Success = true, session.Duration, session.VideoOffset, Events = data.Count, VideoWidth = Video.NaturalVideoWidth, Checks = new[] { "WPF startup", "desktop capture", "first-frame timestamp", "input persistence", "video decode", "paused seeking and frame stepping", "dark and light themes", "media-only fullscreen", "click video export with progress", "CSV export", "browser WebSocket protocol and connection indicator", "mouse heatmap and path rendering", "Full Analysis table" } });
            closing = true; Application.Current.Shutdown(0);
        }
        catch (Exception e)
        {
            Storage.WriteJson(Path.Combine(root, "smoke-error.json"), new { Error = e.ToString() });
            closing = true; Application.Current.Shutdown(1);
        }
    }
    private void VerifyGazeValidation()
    {
        var session = new Session { VideoOffset = .25 };
        var clicks = new[] { new TargetClick(1, 1, 10.25, 100, 200), new TargetClick(2, 1, 20.25, 100, 200) };
        var rows = GazeValidation.Compare(session, clicks,
            [new(9.4, "gaze", 0, 0), new(9.6, "gaze", 103, 204), new(9.8, "gaze", 103, 204), new(9.9, "gaze", 300, 400)]);
        if (rows.Length != 9 || rows[0].ValidTrials != 1 || rows[0].Samples != 3
            || rows[0].DeltaX != 3 || rows[0].DeltaY != 4 || rows[0].Distance != 5
            || rows[1].Distance != null)
            throw new InvalidOperationException("Nine-point gaze validation report mismatch.");
        new GazeValidationWindow(new Settings()) { Owner = this }.Close();
    }

    private static void VerifyPupilClockMapping()
    {
        var session = new Session { VideoOffset = .1, PupilClockOffset = 4999.8 };
        void ExpectTime(double pupilTime, double expected)
        {
            if (SessionFiles.PupilTimeToVideo(session) is not { } map || Math.Abs(map(pupilTime) - expected) > 1e-8)
                throw new InvalidOperationException("Pupil clock alignment produced an incorrect video timestamp.");
        }
        ExpectTime(5030, 30.1);
        session.PupilClockStart = new(.2, 5000, .001);
        session.PupilClockEnd = new(60.2, 5060.012, .001);
        ExpectTime(5030.006, 30.1);
        session.PupilClockEnd = new(60.2, 5060.0002, .001);
        ExpectTime(5030, 30.1);
        session.PupilClockEnd = new(60.2, 5070, .001);
        ExpectTime(5030, 30.1);
    }
    private void CaptureScreenshot(string name)
    {
        UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(this);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(AppContext.BaseDirectory, name)); encoder.Save(output);
    }
}
