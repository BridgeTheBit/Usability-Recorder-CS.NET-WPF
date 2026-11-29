using System.IO;
using System.Text.Json;
namespace Atlas.Models;
public record RecordedEvent(double Time, string Kind, double X = 0, double Y = 0, string Detail = "", double Duration = 0);
public sealed class Session
{
    public string Id { get; set; } = "";
    public string Participant { get; set; } = "";
    public string Task { get; set; } = "";
    public string Label { get; set; } = "";
    public DateTime Started { get; set; } = DateTime.Now;
    public double Duration { get; set; }
    public double TaskStart { get; set; }
    public double TaskEnd { get; set; }
    public double VideoOffset { get; set; }
    public int Left { get; set; }
    public int Top { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public int Fps { get; set; } = 30;
    public int DisplaySelection { get; set; } = 0;
    public string Status { get; set; } = "Starting";
    public string? Error { get; set; }
    public double? PupilClockOffset { get; set; }
    public string Folder { get; set; } = "";
    public string DisplayTitle => !string.IsNullOrWhiteSpace(Label) ? Label : string.IsNullOrWhiteSpace(Task) ? Id : Task;
    public string Subtitle => $"{Participant}  ·  {Started:MMM dd, yyyy}  ·  {TimeSpan.FromSeconds(Duration):mm\\:ss}";
    public void Save() => Storage.WriteJson(Path.Combine(Folder, "session.json"), this);
}
public sealed class Settings
{
    public string Participant { get; set; } = "";
    public string Task { get; set; } = "";
    public string Label { get; set; } = "";
    public bool Minimize { get; set; } = true;
    public int DisplaySelection { get; set; } = 0;
    public string ProjectRoot { get; set; } = "";
    public bool Privacy { get; set; } = true;
    public bool Light { get; set; }
    public bool Browser { get; set; }
    public bool Pupil { get; set; }
    public bool PupilRealtime { get; set; }
    public string PupilAddress { get; set; } = "127.0.0.1:50020";
    public int Fps { get; set; } = 30;
}
public static class Storage
{
    public static readonly string Root = Path.Combine(AppContext.BaseDirectory, "data");
    public static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    public static void WriteJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value, Json));
        File.Move(temporary, path, true);
    }
    public static T? ReadJson<T>(string path) => File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) : default;
}
