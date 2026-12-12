using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Atlas.Models;
using Microsoft.VisualBasic.FileIO;
namespace Atlas.Services;
public static class SessionFiles
{
    // Atlas records MP4. Use its movie timescale because MediaElement can report a rounded duration.
    internal static double? ReadVideoDuration(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (!FindMp4Box(stream, stream.Length, "moov"u8, out long movieEnd)
                || !FindMp4Box(stream, movieEnd, "mvhd"u8, out long headerEnd)
                || headerEnd - stream.Position < 20)
                return null;

            Span<byte> header = stackalloc byte[32];
            stream.ReadExactly(header[..20]);
            uint scale;
            ulong duration;
            switch (header[0])
            {
                case 0:
                    scale = BinaryPrimitives.ReadUInt32BigEndian(header[12..]);
                    duration = BinaryPrimitives.ReadUInt32BigEndian(header[16..]);
                    if (duration == uint.MaxValue) return null;
                    break;
                case 1 when headerEnd - stream.Position >= 12:
                    stream.ReadExactly(header[20..]);
                    scale = BinaryPrimitives.ReadUInt32BigEndian(header[20..]);
                    duration = BinaryPrimitives.ReadUInt64BigEndian(header[24..]);
                    if (duration == ulong.MaxValue) return null;
                    break;
                default:
                    return null;
            }
            return scale > 0 && duration > 0 ? (double)duration / scale : null;
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    private static bool FindMp4Box(Stream stream, long limit, ReadOnlySpan<byte> type, out long end)
    {
        Span<byte> header = stackalloc byte[8];
        Span<byte> extendedSize = stackalloc byte[8];
        end = 0;
        while (limit - stream.Position >= header.Length)
        {
            long start = stream.Position;
            stream.ReadExactly(header);
            ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
            if (size == 1)
            {
                if (limit - stream.Position < extendedSize.Length) return false;
                stream.ReadExactly(extendedSize);
                size = BinaryPrimitives.ReadUInt64BigEndian(extendedSize);
                if (size < 16) return false;
            }
            else if (size == 0) size = (ulong)(limit - start);

            if (size < (ulong)(stream.Position - start) || size > (ulong)(limit - start)) return false;
            end = start + (long)size;
            if (header[4..].SequenceEqual(type)) return true;
            stream.Position = end;
        }
        return false;
    }

    public static List<Session> Discover(string root)
    {
        if (!Directory.Exists(root)) return [];
        var result = new List<Session>();
        foreach (var folder in Directory.EnumerateDirectories(root, "*", System.IO.SearchOption.AllDirectories).Prepend(root))
        {
            try
            {
                var session = Storage.ReadJson<Session>(Path.Combine(folder, "session.json"));
                if (session == null && File.Exists(Path.Combine(folder, "session_metadata.json"))) session = ReadLegacy(folder);
                if (session != null) { session.Folder = folder; result.Add(session); }
            }
            catch (Exception e) when (e is IOException or JsonException or InvalidOperationException or FormatException) { }
        }
        return result;
    }
    private static Session ReadLegacy(string folder)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "session_metadata.json")));
        var root = doc.RootElement;
        string Text(string key) => root.TryGetProperty(key, out var p) ? p.ToString() : "";
        double Number(string key) => root.TryGetProperty(key, out var p) && p.TryGetDouble(out double d) ? d : 0;
        var session = new Session { Id = Path.GetFileName(folder), Participant = Text("participant_id"), Task = Text("task_label"), Label = Text("session_label"), Folder = folder, Duration = Number("task_duration_seconds"), VideoOffset = Number("screen_first_frame_timestamp_s"), TaskStart = Number("task_start_timestamp_s"), TaskEnd = Number("task_end_timestamp_s"), Status = "Imported" };
        if (DateTime.TryParse(Text("session_start_wall_clock"), out var date)) session.Started = date;
        if (root.TryGetProperty("capture_geometry", out var geometry))
        {
            int Dimension(string key) => geometry.TryGetProperty(key, out var p) && p.TryGetInt32(out var n) ? n : 0;
            session.Left = Dimension("left"); session.Top = Dimension("top"); session.Width = Dimension("width"); session.Height = Dimension("height");
        }
        if (session.Width == 0) session.Error = "Legacy capture geometry is unavailable. Overlay coordinates may need calibration.";
        return session;
    }
    public static List<RecordedEvent> ReadEvents(Session session)
    {
        var result = new List<RecordedEvent>();
        string path = Path.Combine(session.Folder, "events.jsonl");
        if (File.Exists(path))
        {
            foreach (var line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var item = JsonSerializer.Deserialize<RecordedEvent>(line, Storage.Json);
                if (item != null && item.Time >= session.VideoOffset) result.Add(item with { Time = item.Time - session.VideoOffset, Detail = item.Kind is "key" or "key_release" ? "" : item.Detail });
            }
        }
        else if (File.Exists(Path.Combine(session.Folder, "events.csv")))
        {
            using var csv = Parser(Path.Combine(session.Folder, "events.csv")); csv.ReadFields();
            while (!csv.EndOfData)
            {
                var row = csv.ReadFields(); if (row == null || row.Length < 3) continue;
                if (!double.TryParse(row[0], CultureInfo.InvariantCulture, out double time) || time < session.VideoOffset) continue;
                using var doc = JsonDocument.Parse(row[2]); var detail = doc.RootElement;
                double Number(string key) => detail.TryGetProperty(key, out var v) && v.TryGetDouble(out double d) ? d : 0;
                if (row[1] == "mouse_click" && detail.TryGetProperty("pressed", out var pressed) && !pressed.GetBoolean()) continue;
                string kind = row[1] switch { "mouse_click" => "click", "mouse_move" => "move", "mouse_scroll" => "scroll", "key_press" => "key", _ => "" };
                string button = detail.TryGetProperty("button", out var b) ? b.ToString().Replace("Button.", "") : "";
                button = button switch { "left" => "L", "right" => "R", "middle" => "M", "x1" or "back" => "B", "x2" or "forward" => "F", _ => button };
                if (kind != "") result.Add(new(time - session.VideoOffset, kind, Number("x"), Number("y"), kind == "click" ? button : ""));
            }
        }
        foreach (var (name, kind) in new[] { ("window_switches.csv", "window"), ("web_page_visits.csv", "browser") })
        {
            string extraPath = Path.Combine(session.Folder, name);
            if (!File.Exists(extraPath)) continue;
            using var csv = Parser(extraPath); var headers = csv.ReadFields() ?? [];
            while (!csv.EndOfData)
            {
                var row = csv.ReadFields();
                if (row == null || row.Length == 0 || !double.TryParse(row[0], CultureInfo.InvariantCulture, out double time) || time < session.VideoOffset) continue;
                result.Add(new(time - session.VideoOffset, kind, Detail: JsonSerializer.Serialize(headers.Zip(row).ToDictionary(x => x.First, x => x.Second))));
            }
        }
        result.Sort((a, b) => a.Time.CompareTo(b.Time)); return result;
    }
    public static List<RecordedEvent> ReadNotes(Session session)
    {
        var saved = Storage.ReadJson<List<RecordedEvent>>(Path.Combine(session.Folder, "atlas-comments.json"));
        if (saved != null) return saved;
        string path = Path.Combine(session.Folder, "review_notes.json");
        if (!File.Exists(path)) return [];
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        return doc.RootElement.EnumerateArray().Select(n => new RecordedEvent(n.GetProperty("start").GetDouble(), "comment", Detail: n.GetProperty("text").GetString() ?? "", Duration: Math.Max(0, n.GetProperty("end").GetDouble() - n.GetProperty("start").GetDouble()))).OrderBy(x => x.Time).ToList();
    }
    private static TextFieldParser Parser(string path)
    {
        var parser = new TextFieldParser(path, Encoding.UTF8) { HasFieldsEnclosedInQuotes = true };
        parser.SetDelimiters(","); return parser;
    }
    public static List<RecordedEvent> ReadGaze(string path, Session session)
    {
        using var csv = Parser(path);
        var headers = csv.ReadFields() ?? [];
        int ti = Array.IndexOf(headers, "time_s"), xi = Array.IndexOf(headers, "x_normalized"), yi = Array.IndexOf(headers, "y_normalized");
        if (ti < 0 || xi < 0 || yi < 0) throw new FormatException("Expected CSV columns time_s,x_normalized,y_normalized. Time is seconds from video start; coordinates use a top-left origin.");
        if (session.Width <= 0 || session.Height <= 0) throw new InvalidOperationException("Capture dimensions are required for gaze import.");
        var result = new List<RecordedEvent>();
        while (!csv.EndOfData)
        {
            var row = csv.ReadFields()!;
            double t = double.Parse(row[ti], CultureInfo.InvariantCulture), x = double.Parse(row[xi], CultureInfo.InvariantCulture), y = double.Parse(row[yi], CultureInfo.InvariantCulture);
            if (!double.IsFinite(t) || !double.IsFinite(x) || !double.IsFinite(y) || t < 0 || x < 0 || x > 1 || y < 0 || y > 1) throw new FormatException("Gaze coordinates must be between 0 and 1, with finite non-negative timestamps.");
            result.Add(new(t, "gaze", session.Left + x * session.Width, session.Top + y * session.Height));
        }
        return result.OrderBy(x => x.Time).ToList();
    }
    internal const string SurfaceGazePrefix = "gaze_positions_on_surface_";

    internal static Func<double, double>? PupilTimeToVideo(Session session)
    {
        if (!double.IsFinite(session.VideoOffset)) return null;
        double videoOffset = session.VideoOffset;
        if (!Valid(session.PupilClockStart))
            return session.PupilClockOffset is double offset && double.IsFinite(offset)
                ? pupilTime => pupilTime - offset - videoOffset : null;

        var start = session.PupilClockStart!;
        double scale = 1;
        if (session.PupilClockEnd is { } end && Valid(end))
        {
            double elapsed = end.Elapsed - start.Elapsed, pupilElapsed = end.PupilTime - start.PupilTime;
            // Do not turn network jitter or a Pupil clock reset into playback drift.
            double uncertainty = (start.RoundTrip + end.RoundTrip) / 2;
            double drift = Math.Abs(elapsed - pupilElapsed);
            if (elapsed >= 5 && drift > uncertainty && drift <= elapsed * .001)
                scale = elapsed / pupilElapsed;
        }
        return pupilTime => (pupilTime - start.PupilTime) * scale + (start.Elapsed - videoOffset);

        static bool Valid(PupilClockSample? sample) => sample != null
            && double.IsFinite(sample.Elapsed) && double.IsFinite(sample.PupilTime)
            && double.IsFinite(sample.RoundTrip) && sample.RoundTrip is >= 0 and <= 0.1;
    }

    internal static string[] FindSurfaceGaze(Session session) => Directory.GetFiles(session.Folder,
        SurfaceGazePrefix + "*.csv",
        new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint });

    internal static List<RecordedEvent> ReadFixations(string gazePath, Session session, double? videoDuration)
    {
        string name = Path.GetFileName(gazePath);
        if (!name.StartsWith(SurfaceGazePrefix, StringComparison.OrdinalIgnoreCase)
            || PupilTimeToVideo(session) is not { } toVideo
            || session.Width <= 0 || session.Height <= 0 || session.CaptureAreas.Count > 1)
            return [];
        string path = Path.Combine(Path.GetDirectoryName(gazePath)!, "fixations_on_surface_" + name[SurfaceGazePrefix.Length..]);
        if (!File.Exists(path)) return [];

        using var csv = Parser(path);
        var headers = csv.ReadFields() ?? [];
        int[] columns = new[] { "fixation_id", "start_timestamp", "duration", "norm_pos_x", "norm_pos_y", "on_surf", "world_timestamp" }
            .Select(column => Array.IndexOf(headers, column)).ToArray();
        if (columns.Any(column => column < 0)) throw new FormatException("The Pupil fixation CSV is missing required columns.");
        int lastColumn = columns.Max();
        var byId = new Dictionary<string, (RecordedEvent Event, double FrameDistance)>();
        while (!csv.EndOfData)
        {
            var row = csv.ReadFields()!;
            if (row.Length <= lastColumn) throw new FormatException("Incomplete row in Pupil Surface fixation CSV.");
            if (!bool.TryParse(row[columns[5]], out bool onSurface) || !onSurface) continue;
            double start = Number(1);
            double length = Number(2) / 1000;
            double x = Number(3), y = 1 - Number(4);
            double time = toVideo(start);
            double end = Math.Min(toVideo(start + length), videoDuration ?? double.PositiveInfinity);
            double frameDistance = Math.Abs(Number(6) - (start + length / 2));
            if (!double.IsFinite(time) || !double.IsFinite(end) || !double.IsFinite(frameDistance)
                || !double.IsFinite(x) || x < 0 || x > 1 || !double.IsFinite(y) || y < 0 || y > 1)
                continue;
            time = Math.Max(0, time);
            if (end <= time) continue;

            string id = row[columns[0]];
            // Pupil repeats a fixation across world frames; use the in-surface position nearest its midpoint.
            if (!byId.TryGetValue(id, out var current) || frameDistance < current.FrameDistance)
                byId[id] = (new(time, "fixation", session.Left + x * session.Width, session.Top + y * session.Height, id, end - time), frameDistance);

            double Number(int index) => double.Parse(row[columns[index]], CultureInfo.InvariantCulture);
        }
        return byId.Values.Select(value => value.Event).OrderBy(value => value.Time).ToList();
    }

    internal static List<RecordedEvent> ReadValidationGaze(string path, Session session)
    {
        using var csv = Parser(path);
        return ReadSurfaceGaze(csv, csv.ReadFields() ?? [], session, null, minimumConfidence: .6);
    }

    private static List<RecordedEvent> ReadSurfaceGaze(TextFieldParser csv, string[] headers,
        Session session, double? videoDuration, double? minimumConfidence = null)
    {
        if (PupilTimeToVideo(session) is not { } toVideo)
            throw new InvalidOperationException("This session has no valid Pupil clock synchronization.");
        if (session.CaptureAreas.Count > 1 || session.Width <= 0 || session.Height <= 0)
            throw new InvalidOperationException("Pupil Surface import requires the dimensions of a single captured monitor.");

        int time = Array.IndexOf(headers, "gaze_timestamp");
        int x = Array.IndexOf(headers, "x_norm");
        int y = Array.IndexOf(headers, "y_norm");
        int onSurface = Array.IndexOf(headers, "on_surf");
        int confidence = Array.IndexOf(headers, "confidence");
        if (time < 0 || x < 0 || y < 0 || onSurface < 0 || minimumConfidence.HasValue && confidence < 0)
            throw new FormatException("Select a Pupil Player gaze_positions_on_surface CSV with the required gaze columns.");
        int lastColumn = Math.Max(Math.Max(time, onSurface), Math.Max(x, y));
        if (minimumConfidence.HasValue) lastColumn = Math.Max(lastColumn, confidence);

        var samples = new List<RecordedEvent>();
        while (!csv.EndOfData)
        {
            var row = csv.ReadFields()!;
            if (row.Length <= lastColumn) throw new FormatException("Incomplete row in Pupil Surface gaze CSV.");
            if (!bool.TryParse(row[onSurface], out bool on) || !on) continue;
            if (minimumConfidence is double minimum && (!double.TryParse(row[confidence], NumberStyles.Float,
                CultureInfo.InvariantCulture, out double quality) || !double.IsFinite(quality) || quality < minimum)) continue;
            double t = toVideo(double.Parse(row[time], CultureInfo.InvariantCulture));
            double nx = double.Parse(row[x], CultureInfo.InvariantCulture);
            double ny = 1 - double.Parse(row[y], CultureInfo.InvariantCulture);
            if (!double.IsFinite(t) || t < 0 || t > videoDuration
                || !double.IsFinite(nx) || nx < 0 || nx > 1 || !double.IsFinite(ny) || ny < 0 || ny > 1)
                continue;
            samples.Add(new(t, "gaze", session.Left + nx * session.Width, session.Top + ny * session.Height));
        }
        return samples.OrderBy(sample => sample.Time).ToList();
    }

    public static List<RecordedEvent> ImportGaze(string path, Session session, double? videoDuration)
    {
        if (session.Width <= 0 || session.Height <= 0)
            throw new InvalidOperationException("Capture dimensions are required for gaze import.");

        string output = Path.Combine(session.Folder, "atlas-gaze.csv");
        List<RecordedEvent> samples;
        using (var csv = Parser(path))
        {
            var headers = csv.ReadFields() ?? [];
            if (headers.Contains("gaze_timestamp") && headers.Contains("on_surf"))
            {
                samples = ReadSurfaceGaze(csv, headers, session, videoDuration);
                if (samples.Count == 0) throw new FormatException("No usable Pupil gaze samples overlap this video.");
                KeepSurfaceExport(path, session.Folder);
            }
            else
            {
                samples = ReadGaze(path, session);
                if (samples.Count == 0) throw new FormatException("The gaze CSV contains no samples.");
            }
        }

        string temporary = output + ".tmp";
        try
        {
            using (var writer = new StreamWriter(temporary))
            {
                writer.WriteLine("time_s,x_normalized,y_normalized");
                foreach (var sample in samples)
                    writer.WriteLine(FormattableString.Invariant(
                        $"{sample.Time:R},{(sample.X - session.Left) / session.Width:R},{(sample.Y - session.Top) / session.Height:R}"));
            }
            File.Move(temporary, output, true);
        }
        finally
        {
            File.Delete(temporary);
        }
        return samples;
    }

    private static void KeepSurfaceExport(string gazePath, string sessionFolder)
    {
        var relative = Path.GetRelativePath(sessionFolder, gazePath);
        if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return;

        string source = Path.GetDirectoryName(gazePath)!;
        string destination = Path.Combine(sessionFolder, "eye-tracker", $"surface-import-{Guid.NewGuid():N}");
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            string name = Path.GetFileName(file);
            if (name.Equals(Path.GetFileName(gazePath), StringComparison.OrdinalIgnoreCase)
                || name is "marker_detections.csv" or "surface_events.csv" or "surface_gaze_distribution.csv" or "surface_visibility.csv"
                || name.StartsWith("fixations_on_surface_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("surf_positions_", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("heatmap_", StringComparison.OrdinalIgnoreCase))
                File.Copy(file, Path.Combine(destination, name));
        }
    }
    private static string Quote(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
    public static void ExportCsv(string path, IEnumerable<RecordedEvent> events)
    {
        using var output = new StreamWriter(path, false, new UTF8Encoding(true)); output.WriteLine("time_s,event_type,x,y,detail");
        foreach (var item in events.OrderBy(x => x.Time)) output.WriteLine(FormattableString.Invariant($"{item.Time:F6},{Quote(item.Kind)},{item.X},{item.Y},{Quote(item.Kind is "key" or "key_release" ? "" : item.Detail)}"));
    }
    public static void ExportAnalysis(string path, IEnumerable<Session> sessions)
    {
        using var output = new StreamWriter(path, false, new UTF8Encoding(true)); output.WriteLine("session,participant,task,duration_s,clicks,keys,scrolls,mouse_distance_px,mouse_samples,browser_events,window_changes,comments,status");
        foreach (var session in sessions)
        {
            var events = ReadEvents(session).Where(x => session.TaskEnd <= session.TaskStart || (x.Time + session.VideoOffset >= session.TaskStart && x.Time + session.VideoOffset <= session.TaskEnd)).ToList();
            var analysis = Analysis.Calculate(session, events, ReadNotes(session).Count);
            output.WriteLine(FormattableString.Invariant($"{Quote(session.Id)},{Quote(session.Participant)},{Quote(session.Task)},{session.Duration:F3},{analysis.Clicks},{analysis.Keys},{analysis.Scrolls},{analysis.MouseDistance},{analysis.MouseSamples},{analysis.BrowserEvents},{analysis.WindowChanges},{analysis.Comments},{Quote(session.Status)}"));
        }
    }
}
