using System.IO;
using System.Text.Json;
namespace Atlas.Services;
public sealed class SessionLog : IDisposable
{
    private readonly StreamWriter writer;
    private readonly object gate = new();
    public SessionLog(string folder)
    {
        writer = new StreamWriter(Path.Combine(folder, "session.log.jsonl"), true) { AutoFlush = true };
    }
    public void Write(string module, string action, object? details = null)
    {
        lock (gate) writer.WriteLine(JsonSerializer.Serialize(new { utc = DateTimeOffset.UtcNow.ToString("O"), module, action, details }));
    }
    public void Dispose() { lock (gate) writer.Dispose(); }
}
