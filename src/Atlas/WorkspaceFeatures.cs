using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Atlas.Models;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private readonly Dictionary<SessionAnalysis, Session> analysisSessions = new(ReferenceEqualityComparer.Instance);
    private void RefreshExtensionState(bool listening = true)
    {
        connectedExtensionClients = extensionBridge?.Connections ?? 0;
        ExtensionEndpoint.Text = $"127.0.0.1:{browserPort}";
        ExtensionBadge.Text = !listening ? "Extension: unavailable" : connectedExtensionClients > 0 ? "Extension: connected" : "Extension: waiting";
        ExtensionIndicator.Fill = !listening ? Brushes.IndianRed : connectedExtensionClients > 0 ? Brushes.MediumSeaGreen : Brushes.Orange;
        ExtensionStatus.Text = !listening ? "Extension listener unavailable" : connectedExtensionClients > 0
            ? $"Extension connected · {connectedExtensionClients} client(s)"
            : $"Listening on 127.0.0.1:{browserPort} · waiting for Chrome";
    }
    private void StartExtensionListener()
    {
        try
        {
            extensionBridge = new BrowserBridge(recorder.Emit, () => recorder.Elapsed, state => Dispatcher.BeginInvoke(() =>
            {
                RefreshExtensionState();
                recorder.Log("browser", state);
            }), browserPort);
            extensionBridge.Start(); recorder.AttachBrowser(extensionBridge);
            RefreshExtensionState();
        }
        catch (Exception e) { extensionBridge = null; RefreshExtensionState(false); ExtensionStatus.Text += " · " + e.Message; }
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
        ResetPausedFrame(); frameTimes = null; playhead = null;
        ++loadGeneration; Video.Stop(); Video.Close(); Video.Source = null;
        selected = null; events.Clear(); notes.Clear(); gaze.Clear(); fixations.Clear();
        heatKey = ""; heatBitmap = null; playing = false; PlayButton.Content = "▶";
        Overlay.Children.Clear(); Timeline.Children.Clear();
        DrawGazeOverlay();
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
        Status.Text = "";
        RecordPage.Visibility = PlaybackPage.Visibility = Visibility.Collapsed;
        AnalysisPage.Visibility = Visibility.Visible; PageTitle.Text = "Full Analysis";
        var snapshot = sessions.ToArray();
        try
        {
            var rows = await Task.Run(() => snapshot.Select(s =>
            {
                try { return Analysis.Calculate(s, SessionFiles.ReadEvents(s), SessionFiles.ReadNotes(s).Count); }
                catch (Exception) { return Analysis.Calculate(s, [], 0); }
            }).ToArray());
            if (AnalysisPage.Visibility != Visibility.Visible) return;
            analysisSessions.Clear();
            for (int i = 0; i < rows.Length; i++) analysisSessions[rows[i]] = snapshot[i];
            AnalysisTable.ItemsSource = rows;
            if (rows.Length == 0) Status.Text = "No sessions in this project. Open a project or record a session.";
        }
        catch (Exception ex) { Report(ex); }
    }
}
