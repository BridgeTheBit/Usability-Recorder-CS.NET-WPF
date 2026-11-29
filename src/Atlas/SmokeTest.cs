using System.IO;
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
            Participant.Text = "CI"; TaskTitle.Text = "Windows capture verification";
            var config = new Settings { Participant = "CI", Task = TaskTitle.Text, Fps = 10, Privacy = true, Minimize = false };
            await recorder.Start(config);
            await Task.Delay(1200);
            var session = recorder.Current!;
            recorder.Emit(new(recorder.Elapsed, "click", session.Left + session.Width / 2.0, session.Top + session.Height / 2.0, "B"));
            await Task.Delay(1200); await recorder.Stop();
            if (session.Status != "Complete") throw new InvalidOperationException(session.Error);
            if (session.Duration < 2 || session.Duration > 10) throw new InvalidOperationException("Recorded duration outside expected bounds.");
            var data = SessionFiles.ReadEvents(session);
            if (!data.Any(x => x.Kind == "click" && x.Detail == "B" && x.Time > 0)) throw new InvalidOperationException("Aligned mouse event missing.");
            if (new FileInfo(Path.Combine(session.Folder, "screen_recording.mp4")).Length < 1000) throw new InvalidOperationException("Capture output is empty.");
            await RefreshSessions(); ShowPlayback(this, new()); SessionList.SelectedItem = sessions.First(x => x.Id == session.Id);
            await Task.Delay(2000);
            if (Video.NaturalVideoWidth == 0) throw new InvalidOperationException("WPF MediaElement could not decode captured video.");
            SeekTo(1.5); DrawOverlay(); CaptureScreenshot("smoke-dark.png");
            LightTheme.IsChecked = true; await Task.Delay(100); CaptureScreenshot("smoke-light.png");
            ToggleFullscreen(this, new());
            if (Insights.Visibility != Visibility.Collapsed || PlaylistPanel.Visibility != Visibility.Collapsed || MediaArea.Visibility != Visibility.Visible) throw new InvalidOperationException("Fullscreen layout regression.");
            await Task.Delay(100); CaptureScreenshot("smoke-fullscreen.png"); ToggleFullscreen(this, new());
            await VideoExport.Export(session, data.ToArray(), Path.Combine(session.Folder, "clicks.mp4"));
            SessionFiles.ExportCsv(Path.Combine(session.Folder, "export.csv"), data);
            Storage.WriteJson(Path.Combine(root, "smoke-result.json"), new { Success = true, session.Duration, session.VideoOffset, Events = data.Count, VideoWidth = Video.NaturalVideoWidth, Checks = new[] { "WPF startup", "desktop capture", "first-frame timestamp", "input persistence", "video decode", "dark and light themes", "media-only fullscreen", "click video export", "CSV export" } });
            closing = true; Application.Current.Shutdown(0);
        }
        catch (Exception e)
        {
            Storage.WriteJson(Path.Combine(root, "smoke-error.json"), new { Error = e.ToString() });
            closing = true; Application.Current.Shutdown(1);
        }
    }
    private void CaptureScreenshot(string name)
    {
        UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32); bitmap.Render(this);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(Path.Combine(AppContext.BaseDirectory, name)); encoder.Save(output);
    }
}
