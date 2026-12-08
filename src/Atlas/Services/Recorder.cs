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
    public void AttachBrowser(BrowserBridge service) => browser = service;
    private SessionLog? journal;
    public Session? Current { get; private set; }
    public double Elapsed => clock.Elapsed.TotalSeconds;
    public event Action<string>? Failed;
    public async Task Start(Settings config)
    {
        if (process != null) throw new InvalidOperationException("A recording is already active.");
        if (!File.Exists(FFmpeg)) throw new FileNotFoundException("Bundled FFmpeg is missing. Reinstall Atlas.");
        settings = config; errors.Clear(); pupilStarted = false;
        var displays = Displays.Get();
        var selectedDisplays = config.DisplaySelection == 0 ? displays : displays.Where(x => x.Index == config.DisplaySelection).ToList();
        if (selectedDisplays.Count == 0) throw new InvalidOperationException("Selected monitor is disconnected. Refresh display selection.");
        var bounds = Displays.Bounds(selectedDisplays);
        var safe = Regex.Replace(config.Participant.Trim(), "[^a-zA-Z0-9_-]", "_");
        string id = $"{safe}_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        Current = new Session { Id = id, Participant = config.Participant, Task = config.Task, Label = config.Label, Folder = Path.Combine(string.IsNullOrWhiteSpace(config.ProjectRoot) ? Storage.Root : config.ProjectRoot, "sessions", id), Left = bounds.Left, Top = bounds.Top, Width = bounds.Width, Height = bounds.Height, CaptureAreas = selectedDisplays.Select(x => new CaptureArea(x.Left, x.Top, x.Width, x.Height)).ToList(), Fps = config.Fps, DisplaySelection = config.DisplaySelection };
        Directory.CreateDirectory(Current.Folder); journal = new SessionLog(Current.Folder); journal.Write("session", "created", new { Current.Id, config.Fps, config.DisplaySelection, screens = selectedDisplays }); Current.Save();
        queue = Channel.CreateUnbounded<RecordedEvent>(new UnboundedChannelOptions { SingleReader = true });
        string eventsFile = Path.Combine(Current.Folder, "events.jsonl");
        writer = Task.Run(async () =>
        {
            await using var stream = new StreamWriter(eventsFile) { AutoFlush = true };
            await foreach (var value in queue.Reader.ReadAllAsync()) await stream.WriteLineAsync(JsonSerializer.Serialize(value));
        });
        clock.Restart();
        double beforeEpoch = Elapsed;
        double utc = (DateTime.UtcNow.Ticks - DateTime.UnixEpoch.Ticks) / (double)TimeSpan.TicksPerSecond;
        double epoch = utc - (beforeEpoch + Elapsed) / 2;
        var ready = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new ProcessStartInfo(FFmpeg) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true };
        string[] args = ["-y", "-hide_banner", "-copyts", "-f", "gdigrab", "-framerate", config.Fps.ToString(), "-draw_mouse", "1", "-offset_x", bounds.Left.ToString(CultureInfo.InvariantCulture), "-offset_y", bounds.Top.ToString(CultureInfo.InvariantCulture), "-video_size", $"{bounds.Width}x{bounds.Height}", "-i", "desktop", "-vf", "showinfo,setpts=PTS-STARTPTS,pad=ceil(iw/2)*2:ceil(ih/2)*2", "-c:v", "libx264", "-preset", "ultrafast", "-crf", "20", "-pix_fmt", "yuv420p", "-fps_mode", "vfr", "-movflags", "+faststart", Path.Combine(Current.Folder, "screen_recording.mp4")];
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
            journal?.Write("ffmpeg", "starting", new { codec = "libx264", preset = "ultrafast", fps = config.Fps, bounds });
            processStarted = process.Start();
            if (!processStarted) throw new IOException("Cannot start screen capture.");
            process.BeginErrorReadLine();
            double offset = await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            if (offset < -1 || offset > Elapsed + 1) throw new IOException("Screen capture returned an invalid timestamp.");
            Current.VideoOffset = offset; journal?.Write("ffmpeg", "first_frame", new { offset });
            accepting = true;
            input = new NativeInput(() => Elapsed, Emit, config.Privacy); journal?.Write("input", "hooks_active", new { config.Privacy });
            if (config.Browser) { browser?.SetRecording(true); journal?.Write("browser", "recording_enabled", new { port = config.BrowserPort, connections = browser?.Connections }); }
            if (config.Pupil)
            {
                journal?.Write("pupil", "connecting", new { config.PupilAddress, config.PupilRealtime });
                if (config.PupilRealtime) await PupilClient.Realtime(config.PupilAddress, "recording:start");
                else
                {
                    string? pupilFolder = null;
                    if (Uri.TryCreate("tcp://" + config.PupilAddress, UriKind.Absolute, out var endpoint) && endpoint.IsLoopback)
                    {
                        pupilFolder = Path.GetFullPath(Path.Combine(Current.Folder, "eye-tracker"));
                        Directory.CreateDirectory(pupilFolder);
                    }
                    var sample = await PupilClient.Start(config.PupilAddress, () => Elapsed, pupilFolder);
                    Current.PupilClockStart = sample;
                    Current.PupilClockOffset = sample.PupilTime - sample.Elapsed;
                    journal?.Write("pupil", "clock_start", sample);
                    journal?.Write("pupil", "recording_destination", new { folder = pupilFolder });
                }
                pupilStarted = true; journal?.Write("pupil", "recording_started", new { Current.PupilClockOffset });
            }
            if (process.HasExited) throw new IOException("Screen capture stopped during initialization.");
            Current.TaskStart = Elapsed;
            Current.Status = "Recording"; Current.Save(); journal?.Write("session", "task_started", new { Current.TaskStart });
        }
        catch (Exception e)
        {
            journal?.Write("session", "startup_failed", new { error = e.ToString() });
            await Stop();
            Current.Status = "Failed"; Current.Save();
            throw;
        }
    }
    private StreamWriter? captureLog;
    public void Emit(RecordedEvent value)
    {
        if (!accepting) return;
        var session = Current;
        if (session == null) return;
        if (value.Kind is "move" or "click" or "click_release" or "scroll" && !session.Contains(value.X, value.Y)) return;
        if (value.Kind is "key" or "key_release" or "browser" or "window")
        {
            if (!NativeInput.CursorPosition(out var x, out var y) || !session.Contains(x, y)) return;
        }
        queue?.Writer.TryWrite(value);
    }
    public void Log(string module, string action, object? details = null) => journal?.Write(module, action, details);
    public async Task Stop()
    {
        if (Current == null) return;
        double stop = Elapsed;
        accepting = false; journal?.Write("session", "stop_requested", new { elapsed = stop });
        input?.Dispose(); input = null; journal?.Write("input", "hooks_stopped");
        if (browser != null) { browser.SetRecording(false); journal?.Write("browser", "recording_disabled"); }
        bool sampleEndClock = false;
        if (pupilStarted)
        {
            try
            {
                if (settings.PupilRealtime) await PupilClient.Realtime(settings.PupilAddress, "recording:stop_and_save");
                else { await PupilClient.Stop(settings.PupilAddress); sampleEndClock = true; }
            }
            catch (Exception e) { errors.Add(e.Message); }
            pupilStarted = false; journal?.Write("pupil", "stop_requested");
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
                journal?.Write("ffmpeg", "stopped", new { exitCode = processStarted ? process.ExitCode : -1 });
            }
            catch (Exception e) { errors.Add(e.Message); if (processStarted && !process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
            finally { process.Dispose(); process = null; processStarted = false; captureLog?.Dispose(); captureLog = null; }
        }
        queue?.Writer.TryComplete();
        if (writer != null) { try { await writer; } catch (Exception e) { errors.Add(e.Message); } writer = null; }
        if (sampleEndClock)
        {
            try
            {
                Current.PupilClockEnd = await PupilClient.SampleClock(settings.PupilAddress, () => Elapsed);
                journal?.Write("pupil", "clock_end", Current.PupilClockEnd);
            }
            catch (Exception e) { journal?.Write("pupil", "clock_end_unavailable", new { error = e.Message }); }
        }
        Current.TaskEnd = stop;
        Current.Duration = Math.Max(0, stop - Current.TaskStart);
        Current.Status = errors.Count == 0 ? "Complete" : "Incomplete";
        Current.Error = errors.Count == 0 ? null : string.Join(Environment.NewLine, errors);
        Current.Save(); journal?.Write("session", "finalized", new { Current.Status, Current.Duration, Current.Error }); journal?.Dispose(); journal = null; clock.Stop();
    }
}
