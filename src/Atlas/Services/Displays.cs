using System.Runtime.InteropServices;
namespace Atlas.Services;
public record Display(int Index, int Left, int Top, int Width, int Height, string Name);
public static class Displays
{
    private delegate bool MonitorCallback(nint monitor, nint dc, ref Rect rect, nint data);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct MonitorInfo
    {
        public int Size; public Rect Monitor, Work; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    public static List<Display> Get()
    {
        var found = new List<Display>();
        MonitorCallback callback = (nint monitor, nint dc, ref Rect rect, nint data) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (GetMonitorInfo(monitor, ref info)) found.Add(new(0, info.Monitor.Left, info.Monitor.Top, info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top, info.Device));
            return true;
        };
        EnumDisplayMonitors(0, 0, callback, 0);
        return found.OrderByDescending(x => x.Left == 0 && x.Top == 0).ThenBy(x => x.Left).Select((x, i) => x with { Index = i + 1 }).ToList();
    }
    public static (int Left, int Top, int Width, int Height) Bounds(IEnumerable<Display> screens)
    {
        var selected = screens.ToList();
        int left = selected.Min(x => x.Left), top = selected.Min(x => x.Top);
        return (left, top, selected.Max(x => x.Left + x.Width) - left, selected.Max(x => x.Top + x.Height) - top);
    }
}
