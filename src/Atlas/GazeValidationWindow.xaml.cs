using System.ComponentModel;
using System.IO;
using System.Windows;
using Atlas.Models;
using Atlas.Services;
using Microsoft.Win32;

namespace Atlas;

public partial class GazeValidationWindow : Window
{
    private sealed record MonitorItem(Display Display, string Label);
    private readonly Settings settings;
    private Session? session;
    private List<TargetClick> clicks = [];
    private PointError[]? report;
    private bool working;
    internal bool RecordedTest { get; private set; }

    public GazeValidationWindow(Settings settings)
    {
        this.settings = settings;
        InitializeComponent();
        var monitors = Displays.Get();
        MonitorChoice.ItemsSource = monitors.Select(d => new MonitorItem(d, $"Monitor {d.Index} · {d.Width} × {d.Height}")).ToList();
        int preferredMonitor = monitors.FindIndex(d => d.Index == settings.DisplaySelection);
        if (monitors.Count > 0) MonitorChoice.SelectedIndex = Math.Max(0, preferredMonitor);
        RemoteAddress.Text = settings.PupilRealtime || string.IsNullOrWhiteSpace(settings.PupilAddress)
            ? "127.0.0.1:50020" : settings.PupilAddress;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (working) e.Cancel = true;
    }

    private async void StartTest(object sender, RoutedEventArgs e)
    {
        if (working || MonitorChoice.SelectedItem is not MonitorItem monitor) return;
        string address = RemoteAddress.Text.Trim();
        if (!Uri.TryCreate("tcp://" + address, UriKind.Absolute, out var endpoint)
            || endpoint.Port is <= 0 or > 65535 || endpoint.AbsolutePath is not ("" or "/")
            || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
        {
            ResultStatus.Text = "Enter a Pupil Core Remote host and port, for example 127.0.0.1:50020.";
            return;
        }

        SetWorking(true);
        ResultStatus.Text = "Starting screen and Pupil Core recording…";
        var recorder = new Recorder();
        GazeTargetsWindow? targets = null;
        bool complete = false;
        try
        {
            var display = Displays.Get().FirstOrDefault(d => d.Name == monitor.Display.Name)
                ?? throw new InvalidOperationException("The selected monitor is no longer connected.");
            await recorder.Start(new Settings
            {
                Participant = string.IsNullOrWhiteSpace(settings.Participant) ? "Gaze validation" : settings.Participant,
                Label = "9-point gaze test", Task = "Gaze validation", ProjectRoot = settings.ProjectRoot,
                DisplaySelection = display.Index, Fps = settings.Fps, Pupil = true, PupilAddress = address
            });
            var recording = recorder.Current!;
            RecordedTest = true;
            try
            {
                targets = new GazeTargetsWindow(new Display(display.Index, recording.Left, recording.Top,
                    recording.Width, recording.Height, display.Name), () => recorder.Elapsed) { Owner = this };
                bool recordingFailed = false;
                recorder.Failed += _ => Dispatcher.BeginInvoke(() =>
                {
                    recordingFailed = true;
                    if (targets.IsVisible) targets.Close();
                });
                complete = targets.ShowDialog() == true && !recordingFailed;
            }
            finally
            {
                try { Storage.WriteJson(Path.Combine(recording.Folder, GazeValidation.ClickFile), targets?.Clicks ?? []); }
                finally { await recorder.Stop(); }
            }

            SelectTest(recording, targets.Clicks);
            ResultStatus.Text = complete
                ? "Test saved. Define the monitor Surface in Pupil Player, then compare its gaze CSV here."
                : "Partial test saved. You can compare the clicks already collected.";
            if (recording.Error != null) ResultStatus.Text += " " + recording.Error;
        }
        catch (Exception ex) { ResultStatus.Text = ex.Message; }
        finally { SetWorking(false); }
    }

    private void OpenSavedTest(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog
        {
            Title = "Open an Atlas 9-point test folder",
            InitialDirectory = Path.Combine(string.IsNullOrWhiteSpace(settings.ProjectRoot) ? Storage.Root : settings.ProjectRoot, "sessions")
        };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            var saved = Storage.ReadJson<Session>(Path.Combine(picker.FolderName, "session.json"));
            var savedClicks = Storage.ReadJson<List<TargetClick>>(Path.Combine(picker.FolderName, GazeValidation.ClickFile));
            if (saved == null || savedClicks == null)
                throw new InvalidDataException("Select the Atlas session folder created by the 9-point gaze test.");
            saved.Folder = picker.FolderName;
            SelectTest(saved, savedClicks);
            ResultStatus.Text = savedClicks.Count == 0 ? "This test has no recorded target clicks." : "Choose the Surface CSV for this recording.";
        }
        catch (Exception ex) { ResultStatus.Text = ex.Message; }
    }

    private void SelectTest(Session selected, List<TargetClick> targetClicks)
    {
        session = selected;
        clicks = targetClicks;
        report = null;
        Results.ItemsSource = null;
        SurfaceLabel.Text = "";
        TestLabel.Text = $"{selected.Id} · {clicks.Count}/{GazeValidation.PointCount * GazeValidation.Rounds} clicks";
        SetWorking(working);
    }

    private void OpenRecordingFolder(object sender, RoutedEventArgs e)
    {
        if (session == null) return;
        string pupilFolder = Path.Combine(session.Folder, "eye-tracker");
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe")
            {
                UseShellExecute = true, ArgumentList = { Directory.Exists(pupilFolder) ? pupilFolder : session.Folder }
            });
        }
        catch (Exception ex) { ResultStatus.Text = ex.Message; }
    }

    private async void CompareSurface(object sender, RoutedEventArgs e)
    {
        if (working || session is not { } selected || clicks.Count == 0) return;
        var picker = new OpenFileDialog
        {
            Title = "Select gaze_positions_on_surface from this Pupil recording",
            Filter = "Pupil Surface gaze|gaze_positions_on_surface_*.csv|CSV|*.csv",
            InitialDirectory = selected.Folder
        };
        if (picker.ShowDialog(this) != true) return;
        SetWorking(true);
        ResultStatus.Text = "Comparing gaze and target clicks…";
        try
        {
            report = await Task.Run(() =>
                GazeValidation.Compare(selected, clicks, SessionFiles.ReadValidationGaze(picker.FileName, selected)));
            Results.ItemsSource = report;
            SurfaceLabel.Text = "Surface export · " + picker.FileName;
            int valid = report.Sum(row => row.ValidTrials);
            ResultStatus.Text = valid == 0
                ? "No click windows contained enough valid gaze. Check that the CSV belongs to this recording and covers the test."
                : $"{valid}/{clicks.Count} trials matched · {report.Count(row => row.ValidTrials > 0)}/9 points with usable data";
        }
        catch (Exception ex) { ResultStatus.Text = ex.Message; }
        finally { SetWorking(false); }
    }

    private void SaveReport(object sender, RoutedEventArgs e)
    {
        if (report == null || session == null) return;
        var picker = new SaveFileDialog { Filter = "CSV|*.csv", FileName = session.Id + "-gaze-validation.csv", InitialDirectory = session.Folder };
        if (picker.ShowDialog(this) != true) return;
        try { GazeValidation.Export(picker.FileName, report); ResultStatus.Text = "Report saved."; }
        catch (Exception ex) { ResultStatus.Text = ex.Message; }
    }

    private void SetWorking(bool value)
    {
        working = value;
        CaptureControls.IsEnabled = ReportControls.IsEnabled = !value;
        OpenRecordingButton.IsEnabled = session != null;
        CompareButton.IsEnabled = clicks.Count > 0;
        SaveReportButton.IsEnabled = report != null;
    }
}
