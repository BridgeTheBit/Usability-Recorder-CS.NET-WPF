using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Atlas.Models;
namespace Atlas.Services;
public static class VideoExport
{
    public static async Task Export(Session session, RecordedEvent[] events, string output, IProgress<double>? progress = null, string? heatmapPath = null)
    {
        if (session.Width <= 0 || session.Height <= 0) throw new InvalidOperationException("Capture dimensions are required for click export.");
        string work = Path.Combine(Path.GetTempPath(), "atlas-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(work);
        string temporary = output + ".partial.mp4";
        try
        {
            var ass = new StringBuilder($"[Script Info]\nScriptType: v4.00+\nPlayResX: {session.Width}\nPlayResY: {session.Height}\n[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\nStyle: Default,Segoe UI,24,&H00000000,&H00000000,&H00FFFFFF,&H00000000,1,0,0,0,100,100,0,0,1,1,0,5,0,0,0,1\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n");
            foreach (var item in events.Where(x => x.Kind == "click"))
            {
                string color = item.Detail switch { "L" => "F2CE35", "R" => "4AB9FF", "M" => "FF86AC", "B" => "986BF5", "F" => "B5DF53", _ => "FFFFFF" };
                string shape = item.Detail is "B" or "F" ? "m 0 0 l 32 0 32 32 0 32" : "m 16 0 b 25 0 32 7 32 16 b 32 25 25 32 16 32 b 7 32 0 25 0 16 b 0 7 7 0 16 0";
                string pos = FormattableString.Invariant($"\\pos({item.X - session.Left},{item.Y - session.Top})");
                string shapePos = FormattableString.Invariant($"\\pos({item.X - session.Left - 16},{item.Y - session.Top - 16})");
                ass.AppendLine($"Dialogue: 0,{Time(item.Time)},{Time(item.Time + 0.7)},Default,,0,0,0,,{{{shapePos}\\an7\\bord0\\c&H{color}&\\fad(0,250)\\p1}}{shape}");
                ass.AppendLine($"Dialogue: 1,{Time(item.Time)},{Time(item.Time + 0.7)},Default,,0,0,0,,{{{pos}\\an5\\bord0\\fad(0,250)}}{item.Detail}");
            }
            await File.WriteAllTextAsync(Path.Combine(work, "clicks.ass"), ass.ToString());
            var info = new ProcessStartInfo(Recorder.FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, WorkingDirectory = work };
            foreach (string arg in new[] { "-y", "-nostats", "-progress", "pipe:2", "-i", Path.Combine(session.Folder, "screen_recording.mp4") }) info.ArgumentList.Add(arg);
            if (heatmapPath != null)
            {
                foreach (string arg in new[] { "-loop", "1", "-i", heatmapPath, "-filter_complex", $"[1:v]scale={session.Width}:{session.Height}[heat];[0:v][heat]overlay=0:0:shortest=1,ass=clicks.ass[v]", "-map", "[v]", "-map", "0:a?" }) info.ArgumentList.Add(arg);
            }
            else { info.ArgumentList.Add("-vf"); info.ArgumentList.Add("ass=clicks.ass"); }
            foreach (string arg in new[] { "-c:v", "libx264", "-preset", "fast", "-crf", "20", "-c:a", "copy", "-movflags", "+faststart", temporary }) info.ArgumentList.Add(arg);
            using var process = Process.Start(info) ?? throw new IOException("Cannot start FFmpeg.");
            var log = new StringBuilder();
            string? line;
            while ((line = await process.StandardError.ReadLineAsync()) != null)
            {
                if (line.StartsWith("out_time_us=", StringComparison.Ordinal) &&
                    long.TryParse(line.AsSpan("out_time_us=".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out long microseconds))
                    progress?.Report(Math.Clamp(100.0 * microseconds / 1_000_000 / Math.Max(.001, session.Duration), 0, 99));
                else if (line == "progress=end") progress?.Report(100);
                else if (log.Length < 16_000) log.AppendLine(line);
            }
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) throw new IOException("Video export failed: " + log.ToString()[^Math.Min(1000, log.Length)..]);
            File.Move(temporary, output, true);
            progress?.Report(100);
        }
        finally { Directory.Delete(work, true); if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static string Time(double seconds) => TimeSpan.FromSeconds(seconds).ToString(@"h\:mm\:ss\.ff", CultureInfo.InvariantCulture);
}
