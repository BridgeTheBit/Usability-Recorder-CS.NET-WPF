using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Atlas.Models;
namespace Atlas.Services;
public sealed class BrowserBridge(Action<RecordedEvent> emit, Func<double> clock, Action<string>? connection = null, int port = 9877) : IAsyncDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, port);
    private readonly CancellationTokenSource cancellation = new();
    private readonly List<Task> clients = new();
    private Task? loop;
    private readonly List<WebSocket> sockets = new();
    private volatile bool recording;
    public int Connections { get { lock (sockets) return sockets.Count; } }
    public void SetRecording(bool active)
    {
        recording = active;
        _ = Broadcast(active ? "start_recording" : "idle");
    }
    private async Task Broadcast(string command)
    {
        WebSocket[] snapshot; lock (sockets) snapshot = sockets.ToArray();
        foreach (var socket in snapshot)
            try { if (socket.State == WebSocketState.Open) await socket.SendAsync(Encoding.UTF8.GetBytes("{\"cmd\":\"" + command + "\"}"), WebSocketMessageType.Text, true, cancellation.Token); } catch (Exception) { }
    }
    public void Start() { listener.Start(); loop = Run(); }
    private async Task Run()
    {
        try
        {
            while (!cancellation.IsCancellationRequested)
            {
                var client = await listener.AcceptTcpClientAsync(cancellation.Token);
                clients.Add(Handle(client));
                clients.RemoveAll(x => x.IsCompletedSuccessfully);
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (SocketException) when (cancellation.IsCancellationRequested) { }
    }
    private async Task Handle(TcpClient client)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var header = new List<byte>(); var one = new byte[1];
            while (header.Count < 16384)
            {
                if (await stream.ReadAsync(one, timeout.Token) == 0) return;
                header.Add(one[0]);
                if (header.Count >= 4 && header[^4] == 13 && header[^3] == 10 && header[^2] == 13 && header[^1] == 10) break;
            }
            string request = Encoding.ASCII.GetString(header.ToArray());
            string? key = request.Split("\r\n").FirstOrDefault(x => x.StartsWith("Sec-WebSocket-Key:", StringComparison.OrdinalIgnoreCase))?.Split(':', 2)[1].Trim();
            if (key == null || !request.StartsWith("GET ")) return;
            string accept = Convert.ToBase64String(SHA1.HashData(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"), cancellation.Token);
            using var socket = WebSocket.CreateFromStream(stream, true, null, TimeSpan.FromSeconds(20));
            lock (sockets) sockets.Add(socket);
            connection?.Invoke("connected");
            await socket.SendAsync(Encoding.UTF8.GetBytes(recording ? "{\"cmd\":\"start_recording\"}" : "{\"cmd\":\"idle\"}"), WebSocketMessageType.Text, true, cancellation.Token);
            var buffer = new byte[8192];
            while (socket.State == WebSocketState.Open && !cancellation.IsCancellationRequested)
            {
                using var message = new MemoryStream(); WebSocketReceiveResult result;
                do
                {
                    result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellation.Token);
                    if (result.MessageType == WebSocketMessageType.Close) return;
                    message.Write(buffer, 0, result.Count); if (message.Length > 262144) return;
                } while (!result.EndOfMessage);
                using var json = JsonDocument.Parse(message.ToArray());
                if (recording && json.RootElement.TryGetProperty("event", out _)) emit(new(clock(), "browser", Detail: json.RootElement.GetRawText()));
            }
        }
        catch (Exception e) when (e is OperationCanceledException or WebSocketException or IOException or JsonException) { connection?.Invoke("disconnected: " + e.Message); }
        finally { lock (sockets) sockets.RemoveAll(s => s.State != WebSocketState.Open); connection?.Invoke("connection_closed"); }
    }
    public async ValueTask DisposeAsync()
    {
        cancellation.Cancel(); listener.Stop();
        if (loop != null) await loop;
        await Task.WhenAll(clients); cancellation.Dispose();
    }
}
