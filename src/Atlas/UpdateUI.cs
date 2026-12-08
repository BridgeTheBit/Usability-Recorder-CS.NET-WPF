using System.Windows;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private AvailableRelease? availableUpdate;
    private async Task RefreshAvailableUpdate()
    {
        availableUpdate = await AppUpdater.Latest();
        VersionLabel.Text = availableUpdate is { } release
            ? $"Version {AppUpdater.InstalledVersion} · {release.Version} available"
            : $"Version {AppUpdater.InstalledVersion} · up to date";
        UpdateButton.Content = availableUpdate == null ? "Check updates" : "Download and update";
    }
    private async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (recording || busy) { Status.Text = "Finish the recording before updating."; return; }
        UpdateButton.IsEnabled = false;
        try
        {
            if (availableUpdate == null)
            {
                UpdateButton.Content = "Checking…";
                await RefreshAvailableUpdate();
                return;
            }
            busy = true; UpdateProgress.Value = 0; UpdateProgress.Visibility = Visibility.Visible;
            UpdateButton.Content = "Downloading…";
            string archive = await AppUpdater.Download(availableUpdate, new Progress<int>(percent => UpdateProgress.Value = percent));
            UpdateButton.Content = "Installing…";
            AppUpdater.Apply(archive);
            closing = true; Application.Current.Shutdown();
        }
        catch (Exception ex) { Status.Text = "Update failed · " + ex.Message; UpdateButton.Content = "Retry update"; }
        finally { busy = false; UpdateButton.IsEnabled = true; }
    }
}
