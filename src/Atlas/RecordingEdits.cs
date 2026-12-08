using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Atlas.Models;
using Microsoft.VisualBasic.FileIO;

namespace Atlas;

public partial class MainWindow
{
    private void EditRecording(object sender, RoutedEventArgs e)
    {
        if (selected is not { } session || recording || busy) return;
        var dialog = new Window
        {
            Owner = this, Title = "Edit recording", Width = 430, ResizeMode = ResizeMode.NoResize,
            SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        dialog.SetResourceReference(BackgroundProperty, "Panel");
        dialog.SetResourceReference(ForegroundProperty, "Text");
        var fields = new StackPanel { Margin = new Thickness(20) };
        dialog.Content = fields;
        var title = Field("Session title", session.Label, 200);
        var participant = Field("Participant ID", session.Participant, 80);
        var task = Field("Task", session.Task, 200);
        var delay = Field("Gaze delay (ms)", session.GazeDelayMs.ToString(CultureInfo.CurrentCulture), 6);
        fields.Children.Add(new TextBlock { Text = "Positive values move gaze and fixations later. Use 0 for the recorded timing.", TextWrapping = TextWrapping.Wrap });
        var error = new TextBlock { Foreground = System.Windows.Media.Brushes.IndianRed, TextWrapping = TextWrapping.Wrap };
        fields.Children.Add(error);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var save = new Button { Content = "Save", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        fields.Children.Add(actions);
        save.Click += (_, _) =>
        {
            if (!int.TryParse(delay.Text, out int delayMs) || delayMs is < -5000 or > 5000)
            {
                error.Text = "Enter a delay between −5000 and 5000 ms.";
                return;
            }
            var old = (session.Label, session.Participant, session.Task, session.GazeDelayMs);
            (session.Label, session.Participant, session.Task, session.GazeDelayMs) =
                (title.Text.Trim(), participant.Text.Trim(), task.Text.Trim(), delayMs);
            try { session.Save(); }
            catch (Exception ex)
            {
                (session.Label, session.Participant, session.Task, session.GazeDelayMs) = old;
                error.Text = ex.Message;
                return;
            }
            dialog.DialogResult = true;
        };
        dialog.Loaded += (_, _) => { title.Focus(); title.SelectAll(); };
        if (dialog.ShowDialog() == true)
        {
            session.NotifyEdited();
            DrawOverlay();
            DrawTimeline();
            Status.Text = "Recording details saved.";
        }

        TextBox Field(string label, string value, int maxLength)
        {
            fields.Children.Add(new TextBlock { Text = label });
            var input = new TextBox { Text = value, MaxLength = maxLength, Margin = new Thickness(0, 2, 0, 10) };
            fields.Children.Add(input);
            return input;
        }
    }

    private async void DeleteRecording(object sender, RoutedEventArgs e)
    {
        if (selected is not { } session || recording || busy) return;
        if (!ImportGazeButton.IsEnabled || !ExportVideoButton.IsEnabled)
        {
            Status.Text = "Wait for the current import or export before deleting a recording.";
            return;
        }
        string folder = Path.GetFullPath(session.Folder);
        if (sessions.Any(other => other != session && Path.GetFullPath(other.Folder)
            .StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
        {
            Status.Text = "This folder contains another recording. Move that recording before deleting this one.";
            return;
        }
        if (MessageBox.Show(this, $"Move “{session.DisplayTitle}” and its recording files to the Recycle Bin?",
            "Delete recording", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        busy = true;
        SessionList.IsEnabled = false;
        SessionList.SelectedItem = null;
        ClearPlayback();
        try
        {
            await Task.Run(() => FileSystem.DeleteDirectory(folder, UIOption.AllDialogs, RecycleOption.SendToRecycleBin, UICancelOption.ThrowException));
            sessions.Remove(session);
            ApplySearch();
            Status.Text = "Recording moved to the Recycle Bin.";
        }
        catch (OperationCanceledException) { Status.Text = "Delete canceled."; }
        catch (Exception ex) { Report(ex); }
        finally { SessionList.IsEnabled = true; busy = false; }
    }
}
