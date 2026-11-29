using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Atlas.Models;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private async void AnalysisRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        DependencyObject? element = e.OriginalSource as DependencyObject;
        while (element != null && element is not DataGridRow) element = VisualTreeHelper.GetParent(element);
        if (element is not DataGridRow row || row.Item is not SessionAnalysis item || !analysisSessions.TryGetValue(item, out var session)) return;
        try
        {
            Status.Text = "Loading session details…";
            var data = await Task.Run(() => (Events: SessionFiles.ReadEvents(session), Notes: SessionFiles.ReadNotes(session)));
            var dialog = new SessionDetailsWindow(session, data.Events, data.Notes) { Owner = this };
            Status.Text = "Session details ready";
            dialog.ShowDialog();
        }
        catch (Exception ex) { Report(ex); }
    }
}
public sealed class SessionDetailsWindow : Window
{
    private static Brush Resource(string name) => (Brush)Application.Current.FindResource(name);
    private static TextBlock Text(string value, double size = 13, bool bold = false, bool muted = false) => new() { Text = value, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Foreground = Resource(muted ? "Muted" : "Text"), TextWrapping = TextWrapping.Wrap };
    private static Border Card(UIElement child) => new() { Background = Resource("Panel"), CornerRadius = new CornerRadius(10), Padding = new Thickness(16), Margin = new Thickness(0, 0, 0, 12), Child = child };
    private static string EventTime(double seconds) => TimeSpan.FromSeconds(Math.Max(0, seconds)).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
    private static string Field(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var value)) return "";
        return value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString();
    }
    public SessionDetailsWindow(Session session, List<RecordedEvent> events, List<RecordedEvent> comments)
    {
        Title = "Session details — Atlas"; Width = 1060; Height = 780; MinWidth = 720; MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Resource("Background"); Foreground = Resource("Text");
        var outer = new Grid { Margin = new Thickness(24) };
        outer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); outer.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 16) };
        var close = new Button { Content = "Close", Padding = new Thickness(14, 7, 14, 7), HorizontalAlignment = HorizontalAlignment.Right }; close.Click += (_, _) => Close(); DockPanel.SetDock(close, Dock.Right); head.Children.Add(close);
        var heading = new StackPanel(); heading.Children.Add(Text("Session details", 24, true)); heading.Children.Add(Text(session.DisplayTitle + "  ·  " + session.Started.ToString("dd MMM yyyy, HH:mm"), 12, muted: true)); head.Children.Add(heading); outer.Children.Add(head);
        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroll, 1); outer.Children.Add(scroll);
        var body = new StackPanel(); scroll.Content = body;
        var info = new StackPanel(); info.Children.Add(Text("SESSION OVERVIEW", 11, true, true));
        info.Children.Add(Text($"Participant: {session.Participant}     Task: {session.Task}     Title: {session.Label}", 14, true));
        info.Children.Add(Text($"ID: {session.Id}\nDuration: {TimeSpan.FromSeconds(session.Duration):hh\\:mm\\:ss\\.fff}    ·    Status: {session.Status}\nCapture: {session.Width} × {session.Height} px    ·    Configured: {session.Fps} fps    ·    Video offset: {session.VideoOffset:F3} s", 12));
        if (!string.IsNullOrWhiteSpace(session.Error)) info.Children.Add(Text("Session warning: " + session.Error, 12));
        body.Children.Add(Card(info));
        int Count(string kind) => events.Count(x => x.Kind == kind);
        int Click(string button) => events.Count(x => x.Kind == "click" && x.Detail == button);
        var summary = Analysis.Calculate(session, events, comments.Count);
        var mouse = new StackPanel(); mouse.Children.Add(Text("INTERACTION SUMMARY", 11, true, true));
        mouse.Children.Add(Text($"Left: {Click("L"):N0}     Right: {Click("R"):N0}     Middle: {Click("M"):N0}     Back: {Click("B"):N0}     Forward: {Click("F"):N0}", 15, true));
        mouse.Children.Add(Text($"Total clicks: {Count("click"):N0}     Scroll events: {Count("scroll"):N0}     Key presses: {Count("key"):N0}     Mouse samples: {summary.MouseSamples:N0}", 13));
        mouse.Children.Add(Text($"Mouse distance: {summary.MouseDistance:N0} px     Window changes: {Count("window"):N0}     Comments: {comments.Count:N0}", 13));
        body.Children.Add(Card(mouse));
        var browser = events.Where(x => x.Kind == "browser").OrderBy(x => x.Time).ToList();
        var browserHeader = new StackPanel(); browserHeader.Children.Add(Text($"BROWSER ACTIVITY  ·  {browser.Count:N0} events", 15, true));
        browserHeader.Children.Add(Text("Events are shown in video time. Page titles, element names and URLs may contain sensitive information.", 12, muted: true));
        body.Children.Add(Card(browserHeader));
        if (browser.Count == 0) body.Children.Add(Card(Text("No browser events were recorded for this session.", 13, muted: true)));
        foreach (var entry in browser)
        {
            var card = new StackPanel();
            try
            {
                using var json = JsonDocument.Parse(entry.Detail); var root = json.RootElement;
                string action = Field(root, "event");
                if (string.IsNullOrWhiteSpace(action)) action = "Browser event";
                string title = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(action.Replace('_', ' '));
                card.Children.Add(Text($"{EventTime(entry.Time)}   {title}", 14, true));
                string desc = Field(root, "element_description"); string text = Field(root, "element_text");
                string tag = Field(root, "element_tag"); string category = Field(root, "element_category");
                string page = Field(root, "page_title"); if (string.IsNullOrEmpty(page)) page = Field(root, "title");
                string url = Field(root, "url"); string href = Field(root, "element_href");
                if (!string.IsNullOrWhiteSpace(desc)) card.Children.Add(Text("Action: " + desc));
                if (!string.IsNullOrWhiteSpace(text) && text != desc) card.Children.Add(Text("Element: " + text));
                if (!string.IsNullOrWhiteSpace(category) || !string.IsNullOrWhiteSpace(tag)) card.Children.Add(Text($"Type: {category}  {tag}", 12, muted: true));
                if (!string.IsNullOrWhiteSpace(page)) card.Children.Add(Text("Page: " + page, 12));
                if (!string.IsNullOrWhiteSpace(url)) card.Children.Add(Text("URL: " + url, 12, muted: true));
                if (!string.IsNullOrWhiteSpace(href)) card.Children.Add(Text("Link: " + href, 12, muted: true));
            }
            catch (JsonException) { card.Children.Add(Text($"{EventTime(entry.Time)}   Browser event (details unavailable)", 13)); }
            body.Children.Add(Card(card));
        }
        Content = outer;
    }
}
