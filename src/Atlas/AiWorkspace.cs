using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Atlas.Models;
using Atlas.Services;
namespace Atlas;
public partial class MainWindow
{
    private void OpenAiWorkspace(object sender, RoutedEventArgs e)
    {
        if (sessions.Count == 0) { Status.Text = "Open a project with sessions first."; return; }
        var window = new AiWorkspace(sessions.ToArray(), selected, (session, time) =>
        {
            ShowPlayback(this, new RoutedEventArgs());
            Search.Clear();
            if (selected == session && Video.Source != null) { SeekTo(time); return; }
            RoutedEventHandler? opened = null;
            opened = (_, _) => { Video.MediaOpened -= opened; if (selected == session) SeekTo(time); };
            Video.MediaOpened += opened;
            SessionList.SelectedItem = session;
        }) { Owner = this };
        window.ShowDialog();
    }
}
public sealed class AiWorkspace : Window
{
    private readonly ComboBox sessionPicker = new();
    private readonly ComboBox provider = new();
    private const string Instruction = "Summarize this usability session in the researcher's language when possible. Distinguish recorded facts from tentative interpretations. Do not invent events or claim causality. Mention limitations and cite the provided timestamps for suggested review moments. Data:\n";
    private readonly TextBox model = new() { Text = "gpt-4.1-mini" };
    private readonly PasswordBox apiKey = new();
    private readonly TextBox preview = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Height = 130 };
    private readonly TextBox result = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, IsReadOnly = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MinHeight = 160 };
    private readonly StackPanel evidence = new();
    private readonly TextBlock status = new();
    private readonly Action<Session,double> navigate;
    private Session? session;
    private List<RecordedEvent> events = [];
    private string payload = "";
    private int generation;
    private static string Clock(double time) => TimeSpan.FromSeconds(Math.Max(0,time)).ToString(@"hh\:mm\:ss\.fff",CultureInfo.InvariantCulture);
    public AiWorkspace(Session[] sessions, Session? current, Action<Session,double> navigate)
    {
        this.navigate = navigate; Title = "AI Workspace · Preview"; Width = 1050; Height = 800; MinWidth = 760; MinHeight = 600; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("Background"); Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("Text");
        var root = new DockPanel { Margin = new Thickness(22) }; Content = root;
        var header = new StackPanel { Margin = new Thickness(0,0,0,12) }; DockPanel.SetDock(header,Dock.Top); root.Children.Add(header);
        header.Children.Add(new TextBlock { Text = "✦  AI Usability Intelligence", FontSize = 24, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock { Text = "Experimental preview · review evidence before drawing conclusions", Opacity = .7, Margin = new Thickness(0,3,0,10) });
        var scroller = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; root.Children.Add(scroller); var body = new StackPanel(); scroller.Content = body;
        body.Children.Add(new TextBlock { Text = "Session", FontWeight = FontWeights.SemiBold });
        sessionPicker.Style = (Style)Application.Current.FindResource("AiCombo"); sessionPicker.DisplayMemberPath = "DisplayTitle"; sessionPicker.ItemsSource = sessions; sessionPicker.Margin = new Thickness(0,5,0,14); sessionPicker.Padding = new Thickness(8); body.Children.Add(sessionPicker);
        body.Children.Add(new TextBlock { Text = "Potential review moments", FontSize = 17, FontWeight = FontWeights.SemiBold });
        body.Children.Add(new TextBlock { Text = "Rules highlight repeated clicks. These are observations, not confirmed usability problems. Click a timestamp to review.", TextWrapping = TextWrapping.Wrap, Opacity = .75, Margin = new Thickness(0,4,0,8) }); body.Children.Add(evidence);
        body.Children.Add(new TextBlock { Text = "Cloud summary · API", FontSize = 17, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,14,0,4) });
        body.Children.Add(new TextBlock { Text = "The full message below is sent to the selected provider after you choose Send. No video, URLs, page text, participant IDs or browser input values are included. API use may incur charges; provider retention policies apply.", TextWrapping = TextWrapping.Wrap, Opacity = .75 });
        body.Children.Add(new TextBlock { Text = "Provider", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,10,0,4) });
        provider.Style = (Style)Application.Current.FindResource("AiCombo"); provider.ItemsSource = new[] { "OpenAI", "OpenRouter" }; provider.SelectedIndex = 0; provider.Margin = new Thickness(0,0,0,6); body.Children.Add(provider);
        provider.SelectionChanged += (_,_) => { apiKey.Clear(); model.Text = provider.SelectedIndex == 1 ? "openai/gpt-4.1-mini" : "gpt-4.1-mini"; status.Text = "Provider changed · enter the corresponding API key."; };
        apiKey.Style = (Style)Application.Current.FindResource("AiPassword");
        var row = new Grid { Margin = new Thickness(0,8,0,0) }; row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition()); body.Children.Add(row);
        var left = new StackPanel(); left.Children.Add(new TextBlock { Text = "Model" }); left.Children.Add(model); row.Children.Add(left);
        var right = new StackPanel { Margin = new Thickness(12,0,0,0) }; right.Children.Add(new TextBlock { Text = "API key · kept only while this window is open" }); apiKey.Padding = new Thickness(10); right.Children.Add(apiKey); Grid.SetColumn(right,1); row.Children.Add(right);
        body.Children.Add(new TextBlock { Text = "Full message preview (instruction and data)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,6,0,4) }); body.Children.Add(preview);
        var send = new Button { Content = "Send preview for AI summary", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,10,0,6), Background = (System.Windows.Media.Brush)Application.Current.FindResource("Accent"), Foreground = System.Windows.Media.Brushes.Black }; body.Children.Add(send); body.Children.Add(status);
        body.Children.Add(new TextBlock { Text = "AI response · researcher review required", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0,10,0,4) }); body.Children.Add(result);
        sessionPicker.SelectionChanged += async (_,_) => await LoadSession(); send.Click += async (_,_) => { send.IsEnabled = false; try { await Send(); } finally { send.IsEnabled = true; } };
        sessionPicker.SelectedItem = current ?? sessions[0];
    }
    private async Task LoadSession()
    {
        if (sessionPicker.SelectedItem is not Session selected) return;
        int seq = ++generation; session = selected; evidence.Children.Clear(); result.Clear(); payload = ""; preview.Clear(); status.Text = "Loading…";
        try
        {
            var data = await Task.Run(() => SessionFiles.ReadEvents(selected)); if (seq != generation) return; events = data;
            var clicks = data.Where(x => x.Kind == "click").ToArray(); var hits = new List<object>();
            for (int i=1; i<clicks.Length; i++)
            {
                var a=clicks[i-1]; var b=clicks[i]; if (b.Time-a.Time > 2 || Math.Sqrt(Math.Pow(a.X-b.X,2)+Math.Pow(a.Y-b.Y,2))>40) continue;
                var time = b.Time; hits.Add(new { time_s = Math.Round(time,3), observation = "Two clicks within 2 seconds and 40 pixels" });
                var link = new Button { Content = $"{Clock(time)}   Repeated clicks near the same location", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0,0,0,5) };
                link.Click += (_,_) => { Close(); navigate(selected,time); }; evidence.Children.Add(link); if (hits.Count >= 100) break;
            }
            if (hits.Count == 0) evidence.Children.Add(new TextBlock { Text = "No repeated-click moments found with the current thresholds.", Opacity = .7 });
            var analysis=Analysis.Calculate(selected,data,0);
            payload=JsonSerializer.Serialize(new { duration_s=Math.Round(selected.Duration,3), clicks=analysis.Clicks, keys=analysis.Keys, scrolls=analysis.Scrolls, mouse_distance_px=analysis.MouseDistance, browser_events=analysis.BrowserEvents, repeated_clicks=hits, note="These are screening observations; they are not diagnoses of usability problems." },new JsonSerializerOptions { WriteIndented=true });
            preview.Text=Instruction+payload; status.Text="Ready · review the data above before sending.";
        }
        catch (Exception e) { status.Text="Could not load session: "+e.Message; }
    }
    private async Task Send()
    {
        if (string.IsNullOrWhiteSpace(payload) || string.IsNullOrWhiteSpace(apiKey.Password) || string.IsNullOrWhiteSpace(model.Text)) { status.Text="Select a session, model and API key."; return; }
        int seq=generation; string data=payload; string chosenModel=model.Text.Trim(); string key=apiKey.Password; bool router = provider.SelectedIndex == 1; string target = router ? "OpenRouter" : "OpenAI";
        try
        {
            status.Text=$"Sending the displayed message to {target}…"; result.Clear();
            using var client=new HttpClient { Timeout=TimeSpan.FromSeconds(90) }; client.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",key);
            string input=Instruction+data;
            string body = router
                ? JsonSerializer.Serialize(new { model=chosenModel, messages=new[] { new { role="user", content=input } }, stream=false })
                : JsonSerializer.Serialize(new { model=chosenModel, input, store=false });
            string endpoint = router ? "https://openrouter.ai/api/v1/chat/completions" : "https://api.openai.com/v1/responses";
            using var response=await client.PostAsync(endpoint,new StringContent(body,Encoding.UTF8,"application/json"));
            var content=await response.Content.ReadAsStringAsync(); if (!response.IsSuccessStatusCode) { status.Text=$"{target} error {(int)response.StatusCode}; check the provider key, model and API balance."; return; }
            using var json=JsonDocument.Parse(content); var parts=new List<string>();
            if (router && json.RootElement.TryGetProperty("choices", out var choices))
                foreach (var choice in choices.EnumerateArray()) if (choice.TryGetProperty("message", out var message) && message.TryGetProperty("content", out var text) && text.ValueKind == JsonValueKind.String) parts.Add(text.GetString() ?? "");
            if (!router && json.RootElement.TryGetProperty("output",out var output))
                foreach(var item in output.EnumerateArray()) if (item.TryGetProperty("content",out var blocks)) foreach(var block in blocks.EnumerateArray()) if (block.TryGetProperty("text",out var text) && text.ValueKind == JsonValueKind.String) parts.Add(text.GetString() ?? "");
            if (seq!=generation) return; result.Text=parts.Count>0 ? string.Join("\n\n",parts) : "No text response returned."; status.Text="Summary received · verify each observation against the recording.";
        }
        catch (Exception e) { status.Text="Connection failed: "+e.Message; }
    }
}
