using System.Runtime.InteropServices;
using System.Text;
using Atlas.Models;
namespace Atlas.Services;
public sealed class NativeInput : IDisposable
{
    private delegate nint Hook(int code, nint message, nint data);
    private readonly Hook mouseCallback;
    private readonly Hook keyCallback;
    private nint mouseHook, keyHook;
    private readonly Func<double> clock;
    private readonly Action<RecordedEvent> emit;
    private readonly bool privacy;
    private double lastMove;
    public NativeInput(Func<double> clock, Action<RecordedEvent> emit, bool privacy)
    {
        this.clock = clock; this.emit = emit; this.privacy = privacy;
        mouseCallback = Mouse; keyCallback = Keyboard;
        mouseHook = SetWindowsHookEx(14, mouseCallback, GetModuleHandle(null), 0);
        keyHook = SetWindowsHookEx(13, keyCallback, GetModuleHandle(null), 0);
        if (mouseHook == 0 || keyHook == 0) { Dispose(); throw new System.ComponentModel.Win32Exception(); }
    }
    private nint Mouse(int code, nint message, nint data)
    {
        if (code >= 0)
        {
            var value = Marshal.PtrToStructure<MouseData>(data);
            double time = clock(); int msg = (int)message;
            string? kind = msg switch { 0x200 => "move", 0x201 or 0x204 or 0x207 or 0x20B => "click", 0x20A or 0x20E => "scroll", 0x202 or 0x205 or 0x208 or 0x20C => "click_release", _ => null };
            string detail = msg switch { 0x201 or 0x202 => "L", 0x204 or 0x205 => "R", 0x207 or 0x208 => "M", 0x20B or 0x20C => (value.MouseDataValue >> 16) == 1 ? "B" : "F", 0x20A or 0x20E => ((short)(value.MouseDataValue >> 16)).ToString(), _ => "" };
            if (kind != null && (kind != "move" || time - lastMove >= 1.0 / 30))
            {
                if (kind == "move") lastMove = time;
                emit(new(time, kind, value.Point.X, value.Point.Y, detail));
            }
        }
        return CallNextHookEx(mouseHook, code, message, data);
    }
    private nint Keyboard(int code, nint message, nint data)
    {
        if (code >= 0 && ((int)message is 0x100 or 0x104 or 0x101 or 0x105))
            emit(new(clock(), (int)message is 0x100 or 0x104 ? "key" : "key_release", Detail: privacy ? "" : Marshal.ReadInt32(data).ToString()));
        return CallNextHookEx(keyHook, code, message, data);
    }
    public static (int Left, int Top, int Width, int Height) Desktop() => (GetSystemMetrics(76), GetSystemMetrics(77), GetSystemMetrics(78), GetSystemMetrics(79));
    public static bool IsPointInside(int left, int top, int width, int height)
    {
        return GetCursorPos(out var point) && point.X >= left && point.X < left + width && point.Y >= top && point.Y < top + height;
    }
    public static bool CursorPosition(out int x, out int y)
    {
        bool found = GetCursorPos(out var point);
        x = point.X; y = point.Y; return found;
    }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    public static string ForegroundTitle()
    {
        var text = new StringBuilder(1024); GetWindowText(GetForegroundWindow(), text, text.Capacity); return text.ToString();
    }
    public void Dispose()
    {
        if (mouseHook != 0) UnhookWindowsHookEx(mouseHook);
        if (keyHook != 0) UnhookWindowsHookEx(keyHook);
        mouseHook = keyHook = 0;
    }
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MouseData { public Point Point; public uint MouseDataValue, Flags, Time; public nuint Extra; }
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetWindowsHookEx(int id, Hook callback, nint module, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint window, StringBuilder text, int length);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint window, int id);
}
