using System.IO;
using System.Net.Http;
using System.Globalization;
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
        using var socket = new RequestSocket();
        socket.Options.Linger = TimeSpan.Zero;
        socket.Connect("tcp://" + address);
        if (!socket.TrySendFrame(TimeSpan.FromSeconds(3), command) || !socket.TryReceiveFrameString(TimeSpan.FromSeconds(3), out var reply))
            throw new TimeoutException("Pupil Capture did not respond. Enable Pupil Remote and check the address.");
        return reply;
    }
    public static async Task<double> Start(string address, Func<double> clock, string? recordingFolder)
    {
        return await Task.Run(() =>
        {
            double before = clock();
            double pupilTime = double.Parse(Request(address, "t"), CultureInfo.InvariantCulture);
            double after = clock();
            var reply = Request(address, recordingFolder == null ? "R" : $"R {recordingFolder}");
            if (!reply.Contains("OK", StringComparison.OrdinalIgnoreCase)) throw new IOException("Pupil start failed: " + reply);
            return pupilTime - (before + after) / 2;
        });
    }
    public static Task Stop(string address) => Task.Run(() =>
    {
        var reply = Request(address, "r");
        if (!reply.Contains("OK", StringComparison.OrdinalIgnoreCase)) throw new IOException("Pupil stop failed: " + reply);
    });
}
