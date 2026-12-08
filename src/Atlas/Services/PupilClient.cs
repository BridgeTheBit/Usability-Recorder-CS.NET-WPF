using System.IO;
using System.Net.Http;
using System.Globalization;
using Atlas.Models;
using NetMQ;
using NetMQ.Sockets;
namespace Atlas.Services;
public static class PupilClient
{
    public static async Task<string> Realtime(string address, string endpoint, bool post = true)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
        var uri = new Uri("http://" + address.TrimEnd('/') + "/api/" + endpoint);
        using var response = post ? await client.PostAsync(uri, null) : await client.GetAsync(uri);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync();
    }

    // Each request owns its socket on one thread; NetMQ sockets are thread-affine.
    public static string Request(string address, string command)
    {
        using var socket = Connect(address);
        return Exchange(socket, command);
    }

    private static RequestSocket Connect(string address)
    {
        var socket = new RequestSocket();
        try
        {
            socket.Options.Linger = TimeSpan.Zero;
            socket.Connect("tcp://" + address);
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static string Exchange(RequestSocket socket, string command)
    {
        if (!socket.TrySendFrame(TimeSpan.FromSeconds(3), command) || !socket.TryReceiveFrameString(TimeSpan.FromSeconds(3), out var reply))
            throw new TimeoutException("Pupil Capture did not respond. Enable Pupil Remote and check the address.");
        return reply;
    }
    public static Task<PupilClockSample> Start(string address, Func<double> clock, string? recordingFolder)
    {
        return Task.Run(() =>
        {
            using var socket = Connect(address);
            var sample = SampleClock(socket, clock);
            var reply = Exchange(socket, recordingFolder == null ? "R" : $"R {recordingFolder}");
            if (!reply.Contains("OK", StringComparison.OrdinalIgnoreCase)) throw new IOException("Pupil start failed: " + reply);
            return sample;
        });
    }
    internal static Task<PupilClockSample> SampleClock(string address, Func<double> clock) => Task.Run(() =>
    {
        using var socket = Connect(address);
        return SampleClock(socket, clock);
    });

    private static PupilClockSample SampleClock(RequestSocket socket, Func<double> clock)
    {
        _ = Exchange(socket, "t"); // Keep connection setup out of the timing samples.
        PupilClockSample? best = null;
        for (int i = 0; i < 7; i++)
        {
            double before = clock();
            string reply = Exchange(socket, "t");
            double after = clock();
            if (!double.TryParse(reply, NumberStyles.Float, CultureInfo.InvariantCulture, out double pupil) || !double.IsFinite(pupil))
                throw new IOException("Pupil Capture returned an invalid clock timestamp.");
            var sample = new PupilClockSample((before + after) / 2, pupil, after - before);
            if (best == null || sample.RoundTrip < best.RoundTrip) best = sample;
        }
        return best!;
    }
    public static Task Stop(string address) => Task.Run(() =>
    {
        var reply = Request(address, "r");
        if (!reply.Contains("OK", StringComparison.OrdinalIgnoreCase)) throw new IOException("Pupil stop failed: " + reply);
    });
}
