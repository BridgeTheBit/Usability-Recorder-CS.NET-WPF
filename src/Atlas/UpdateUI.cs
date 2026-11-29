using System.Windows;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private AvailableRelease? availableUpdate;
    private async void CheckUpdates(object sender, RoutedEventArgs e)
    {
        if (recording || busy) { Status.Text = "Finish the recording before updating."; return; }
        UpdateButton.IsEnabled = false;
        try
        {
            if (availableUpdate == null)
            {
                UpdateButton.Content = "Checking…";
                availableUpdate = await AppUpdater.Latest();
                if (availableUpdate == null) { VersionLabel.Text = "Version 1.2.4 · up to date"; UpdateButton.Content = "Check updates"; return; }
                VersionLabel.Text = $"Version 1.2.4 · {availableUpdate.Version} available";
                UpdateButton.Content = "Download and update";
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
