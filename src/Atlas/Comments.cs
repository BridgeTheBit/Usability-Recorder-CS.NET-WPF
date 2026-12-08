using System.IO;
using System.Windows;
using System.Windows.Controls;
using Atlas.Models;
namespace Atlas;
public partial class MainWindow
{
    private void MarkCommentStart(object sender, RoutedEventArgs e) { commentStart = PlaybackPosition; commentEnd = null; CommentRange.Text = $"From {TimeSpan.FromSeconds(commentStart.Value):mm\\:ss}"; }
    private void MarkCommentEnd(object sender, RoutedEventArgs e) { commentEnd = PlaybackPosition; commentStart ??= commentEnd; if (commentEnd < commentStart) (commentStart, commentEnd) = (commentEnd, commentStart); CommentRange.Text = $"{TimeSpan.FromSeconds(commentStart.Value):mm\\:ss} – {TimeSpan.FromSeconds(commentEnd.Value):mm\\:ss}"; }
    private void ManageComments(object sender, RoutedEventArgs e)
    {
        if (selected == null) return;
        var session = selected;
        var dialog = new Window { Title = "Session comments", Owner = this, Width = 650, Height = 450, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new DockPanel { Margin = new Thickness(20) };
        var editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 80 };
        DockPanel.SetDock(editor, Dock.Bottom); panel.Children.Add(editor);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        DockPanel.SetDock(buttons, Dock.Bottom); panel.Children.Add(buttons);
        var list = new ListBox(); panel.Children.Add(list);
        void Refresh() => list.ItemsSource = notes.Select(x => $"{TimeSpan.FromSeconds(x.Time):mm\\:ss}   {x.Detail}").ToList();
        void Save() { Storage.WriteJson(Path.Combine(session.Folder, "atlas-comments.json"), notes); Refresh(); DrawTimeline(); UpdateMetrics(); }
        list.SelectionChanged += (_, _) => { if (list.SelectedIndex >= 0) { editor.Text = notes[list.SelectedIndex].Detail; SeekTo(notes[list.SelectedIndex].Time); } };
        var update = new Button { Content = "Save changes" }; buttons.Children.Add(update);
        update.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0 || string.IsNullOrWhiteSpace(editor.Text)) return;
            try { notes[list.SelectedIndex] = notes[list.SelectedIndex] with { Detail = editor.Text.Trim() }; Save(); } catch (Exception ex) { MessageBox.Show(dialog, ex.Message); }
        };
        var delete = new Button { Content = "Delete comment" }; buttons.Children.Add(delete);
        delete.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            try { notes.RemoveAt(list.SelectedIndex); editor.Clear(); Save(); } catch (Exception ex) { MessageBox.Show(dialog, ex.Message); }
        };
        Refresh(); dialog.Content = panel; dialog.ShowDialog();
    }
}
