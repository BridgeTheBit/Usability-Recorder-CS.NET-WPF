using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Atlas.Models;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private void StartExtensionListener()
    {
        try
        {
            extensionBridge = new BrowserBridge(recorder.Emit, () => recorder.Elapsed, state => Dispatcher.BeginInvoke(() =>
            {
                connectedExtensionClients = extensionBridge?.Connections ?? 0;
                ExtensionStatus.Text = connectedExtensionClients == 0 ? $"Extension listening on 127.0.0.1:{browserPort} · waiting for Chrome" : $"Extension connected · {connectedExtensionClients} client(s)";
                recorder.Log("browser", state);
            }), browserPort);
            extensionBridge.Start(); recorder.AttachBrowser(extensionBridge);
            ExtensionStatus.Text = $"Extension listening on 127.0.0.1:{browserPort} · waiting for Chrome";
        }
        catch (Exception e) { extensionBridge = null; ExtensionStatus.Text = "Extension unavailable · " + e.Message; }
    }
    private async void ChangeBrowserPort(object sender, RoutedEventArgs e)
    {
        if (recording || busy) { Status.Text = "Stop recording before changing the extension port."; return; }
        if (!int.TryParse(BrowserPortInput.Text, out int port) || port is < 1024 or > 65535) { Status.Text = "Enter a port from 1024 to 65535."; return; }
        if (port == browserPort && extensionBridge != null) return;
        if (extensionBridge != null) await extensionBridge.DisposeAsync();
        extensionBridge = null; browserPort = port; StartExtensionListener();
        Status.Text = $"Configure the same port ({port}) in the Chrome extension popup.";
    }
    private void ClearPlayback()
    {
        ++loadGeneration; Video.Stop(); Video.Close(); Video.Source = null;
        selected = null; events.Clear(); notes.Clear(); gaze.Clear();
        heatKey = ""; heatBitmap = null; playing = false; PlayButton.Content = "▶";
        Overlay.Children.Clear(); Timeline.Children.Clear();
        PositionLabel.Text = FrameLabel.Text = Metrics.Text = SessionId.Text = CommentRange.Text = "";
        Seek.Maximum = 1; EmptyPlayer.Visibility = Visibility.Visible;
    }
    private void PreviousSession(object sender, RoutedEventArgs e) => SelectRelativeSession(-1);
    private void NextSession(object sender, RoutedEventArgs e) => SelectRelativeSession(1);
    private void SelectRelativeSession(int direction)
    {
        int index = SessionList.SelectedIndex + direction;
        if (index >= 0 && index < SessionList.Items.Count)
        {
            SessionList.SelectedIndex = index;
            SessionList.ScrollIntoView(SessionList.SelectedItem);
        }
    }
    private async void ShowAnalysis(object sender, RoutedEventArgs e)
    {
        RecordPage.Visibility = PlaybackPage.Visibility = Visibility.Collapsed;
        AnalysisPage.Visibility = Visibility.Visible; PageTitle.Text = "Full Analysis";
        var snapshot = sessions.ToArray();
        try
        {
            var rows = await Task.Run(() => snapshot.Select(s => Analysis.Calculate(s, SessionFiles.ReadEvents(s), SessionFiles.ReadNotes(s).Count)).ToArray());
            AnalysisTable.ItemsSource = rows;
        }
        catch (Exception ex) { Report(ex); }
    }
}
