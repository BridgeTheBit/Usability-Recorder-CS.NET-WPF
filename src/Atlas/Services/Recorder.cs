using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Atlas.Models;
namespace Atlas.Services;
public sealed class Recorder
{
    public static string FFmpeg => Path.Combine(AppContext.BaseDirectory, "ffmpeg", "ffmpeg.exe");
    private readonly Stopwatch clock = new();
    private Process? process;
    private NativeInput? input;
    private Channel<RecordedEvent>? queue;
    private Task? writer;
    private Settings settings = new();
    private volatile bool accepting;
    private bool pupilStarted;
    private bool processStarted;
    private readonly List<string> errors = new();
    private BrowserBridge? browser;
    public Session? Current { get; private set; }
    public double Elapsed => clock.Elapsed.TotalSeconds;
    public event Action<string>? Failed;
    public async Task Start(Settings config)
    {
        if (process != null) throw new InvalidOperationException("A recording is already active.");
        if (!File.Exists(FFmpeg)) throw new FileNotFoundException("Bundled FFmpeg is missing. Reinstall Atlas.");
        settings = config; errors.Clear(); pupilStarted = false;
        var bounds = NativeInput.Desktop();
        var safe = Regex.Replace(config.Participant.Trim(), "[^a-zA-Z0-9_-]", "_");
        string id = $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        Current = new Session { Id = id, Participant = config.Participant, Task = config.Task, Label = config.Label, Folder = Path.Combine(Storage.Root, "sessions", id), Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height, Fps = config.Fps };
        Directory.CreateDirectory(Current.Folder); Current.Save();
        queue = Channel.CreateUnbounded<RecordedEvent>(new UnboundedChannelOptions { SingleReader = true });
        string eventsFile = Path.Combine(Current.Folder, "events.jsonl");
        writer = Task.Run(async () =>
        {
            await using var stream = new StreamWriter(eventsFile) { AutoFlush = true };
            await foreach (var value in queue.Reader.ReadAllAsync()) await stream.WriteLineAsync(JsonSerializer.Serialize(value));
        });
        clock.Restart();
        double epoch = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0 - Elapsed;
        var ready = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new ProcessStartInfo(FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true };
        string[] args = ["-y", "-hide_banner", "-copyts", "-f", "gdigrab", "-framerate", config.Fps.ToString(), "-draw_mouse", "1", "-i", "desktop", "-vf", "showinfo,setpts=PTS-STARTPTS,pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "20", "-pix_fmt", "yuv420p", "-fps_mode", "vfr", "-movflags", "+faststart", Path.Combine(Current.Folder, "screen_recording.mp4")];
        foreach (var arg in args) start.ArgumentList.Add(arg);
        process = new Process { StartInfo = start, EnableRaisingEvents = true };
        var log = new StreamWriter(Path.Combine(Current.Folder, "capture.log")) { AutoFlush = true };
        captureLog = log;
        double timeBase = 0;
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (!ready.Task.IsCompleted || !e.Data.Contains("Parsed_showinfo")) { lock (log) log.WriteLine(e.Data); }
            var baseMatch = Regex.Match(e.Data, @"config in time_base: (\d+)/(\d+)");
            if (baseMatch.Success) timeBase = double.Parse(baseMatch.Groups[1].Value, CultureInfo.InvariantCulture) / double.Parse(baseMatch.Groups[2].Value, CultureInfo.InvariantCulture);
            if (!ready.Task.IsCompleted && e.Data.Contains("pts_time:"))
            {
                var match = Regex.Match(e.Data, @"\bpts:\s*(-?\d+)");
                if (timeBase > 0 && match.Success && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var pts))
                    ready.TrySetResult(pts * timeBase - epoch);
            }
        };
        process.Exited += (_, _) =>
        {
            ready.TrySetException(new IOException("Screen capture stopped before producing a frame. See capture.log."));
            if (accepting) Failed?.Invoke("Screen capture stopped unexpectedly. The session will be finalized.");
        };
        try
        {
            processStarted = process.Start();
            if (!processStarted) throw new IOException("Cannot start screen capture.");
            process.BeginErrorReadLine();
            double offset = await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (offset < -1 || offset > Elapsed + 1) throw new IOException("Screen capture returned an invalid timestamp.");
            Current.VideoOffset = offset;
            accepting = true;
            input = new NativeInput(() => Elapsed, Emit, config.Privacy);
            if (config.Browser) { browser = new BrowserBridge(Emit, () => Elapsed); browser.Start(); }
            if (config.Pupil)
            {
                if (config.PupilRealtime) await PupilClient.Realtime(config.PupilAddress, "recording:start");
                else Current.PupilClockOffset = await PupilClient.Start(config.PupilAddress, () => Elapsed);
                pupilStarted = true;
            }
            if (process.HasExited) throw new IOException("Screen capture stopped during initialization.");
            Current.TaskStart = Elapsed;
            Current.Status = "Recording"; Current.Save();
        }
        catch
        {
            await Stop();
            Current.Status = "Failed"; Current.Save();
            throw;
        }
    }
    private StreamWriter? captureLog;
    public void Emit(RecordedEvent value) { if (accepting) queue?.Writer.TryWrite(value); }
    public async Task Stop()
    {
        if (Current == null) return;
        double stop = Elapsed;
        accepting = false;
        input?.Dispose(); input = null;
        if (browser != null) { try { await browser.DisposeAsync(); } catch (Exception e) { errors.Add(e.Message); } browser = null; }
        if (pupilStarted)
        {
            try { if (settings.PupilRealtime) await PupilClient.Realtime(settings.PupilAddress, "recording:stop_and_save"); else await PupilClient.Stop(settings.PupilAddress); } catch (Exception e) { errors.Add(e.Message); }
            pupilStarted = false;
        }
        if (process != null)
        {
            try
            {
                if (processStarted && !process.HasExited)
                {
                    await process.StandardInput.WriteLineAsync("q"); await process.StandardInput.FlushAsync();
                    await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(20));
                }
                if (processStarted) process.WaitForExit();
                if (processStarted && process.ExitCode != 0) errors.Add("FFmpeg exit code " + process.ExitCode);
            }
            catch (Exception e) { errors.Add(e.Message); if (processStarted && !process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
            finally { process.Dispose(); process = null; processStarted = false; captureLog?.Dispose(); captureLog = null; }
        }
        queue?.Writer.TryComplete();
        if (writer != null) { try { await writer; } catch (Exception e) { errors.Add(e.Message); } writer = null; }
        Current.TaskEnd = stop;
        Current.Duration = Math.Max(0, stop - Current.TaskStart);
        Current.Status = errors.Count == 0 ? "Complete" : "Incomplete";
        Current.Error = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        Current.Save(); clock.Stop();
    }
}
