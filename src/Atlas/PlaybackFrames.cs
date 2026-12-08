using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using Atlas.Services;

namespace Atlas;

public partial class MainWindow
{
    private CancellationTokenSource? pausedFrameRequest;
    private Task<double[]>? frameTimes;
    private double? requestedPausePosition;
    private double? displayedPausePosition;
    private double PlaybackPosition => playing ? Video.Position.TotalSeconds : displayedPausePosition ?? Video.Position.TotalSeconds;
    private double NavigationPosition => playing ? Video.Position.TotalSeconds : requestedPausePosition ?? PlaybackPosition;

    private void ResetPausedFrame()
    {
        pausedFrameRequest?.Cancel();
        requestedPausePosition = displayedPausePosition = null;
        PausedFrame.Source = null;
    }

    private async void ShowPausedFrame(double time, int step = 0)
    {
        if (Video.Source is not { IsFile: true } source) return;
        pausedFrameRequest?.Cancel();
        using var request = new CancellationTokenSource();
        pausedFrameRequest = request;
        var token = request.Token;
        requestedPausePosition = time;
        displayedPausePosition ??= Video.Position.TotalSeconds;

        try
        {
            var times = await (frameTimes ??= ReadFrameTimes(source.LocalPath)).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            int index = Array.BinarySearch(times, time);
            if (index < 0) index = ~index - 1;
            index = Math.Clamp(index + step, 0, times.Length - 1);
            double position = times[index];
            // Fast input seeking decodes the first frame at or after the seek timestamp.
            double decodeFrom = index == 0 ? 0 : (times[index - 1] + position) / 2;
            requestedPausePosition = position;
            var image = await DecodeFrame(source.LocalPath, decodeFrom, token);
            token.ThrowIfCancellationRequested();
            PausedFrame.Source = image;
            displayedPausePosition = position;
            Video.Position = TimeSpan.FromSeconds(position);
            DrawOverlay();
            DrawTimeline();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or FormatException)
        {
            if (token.IsCancellationRequested) return;
            ResetPausedFrame();
            Video.Position = TimeSpan.FromSeconds(time);
            Status.Text = $"Frame preview unavailable · {ex.Message}";
        }
        finally
        {
            if (pausedFrameRequest == request) pausedFrameRequest = null;
        }
    }

    private static async Task<double[]> ReadFrameTimes(string path)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = StartFrameProcess("-i", path, "-map", "0:v:0", "-c", "copy", "-f", "framecrc", "-");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            var times = new List<double>();
            double unit = 0;
            while (await process.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
            {
                if (line.StartsWith("#tb 0: ", StringComparison.Ordinal))
                {
                    var ratio = line[7..].Split('/');
                    if (ratio.Length == 2 && double.TryParse(ratio[0], CultureInfo.InvariantCulture, out double numerator)
                        && double.TryParse(ratio[1], CultureInfo.InvariantCulture, out double denominator) && denominator > 0)
                        unit = numerator / denominator;
                }
                else if (unit > 0 && !line.StartsWith('#'))
                {
                    var columns = line.Split(',', 4);
                    if (columns.Length >= 3 && long.TryParse(columns[2], CultureInfo.InvariantCulture, out long pts) && pts >= 0)
                        times.Add(pts * unit);
                }
            }
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0 || times.Count == 0)
                throw new IOException("Video frame times could not be read. " + (await errors).Trim());
            return times.Distinct().Order().ToArray();
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            throw new IOException("Reading video frame times timed out.");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private static async Task<BitmapImage> DecodeFrame(string path, double time, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var process = StartFrameProcess("-ss", time.ToString("F6", CultureInfo.InvariantCulture), "-i", path,
            "-map", "0:v:0", "-frames:v", "1", "-c:v", "png", "-threads", "1", "-f", "image2pipe", "-");
        try
        {
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            using var bytes = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(bytes, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0 || bytes.Length == 0)
                throw new IOException("Video frame could not be decoded. " + (await errors).Trim());
            bytes.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = bytes;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new IOException("Decoding the video frame timed out.");
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    private static Process StartFrameProcess(params string[] args)
    {
        var start = new ProcessStartInfo(Recorder.FFmpeg)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var arg in new[] { "-nostdin", "-v", "error" }.Concat(args)) start.ArgumentList.Add(arg);
        return Process.Start(start) ?? throw new IOException("FFmpeg could not be started.");
    }
}
