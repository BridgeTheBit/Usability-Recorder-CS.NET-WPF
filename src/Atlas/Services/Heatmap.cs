using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Atlas.Models;
namespace Atlas.Services;
public static class Heatmap
{
    public static BitmapSource Create(Session session, IEnumerable<RecordedEvent> events)
    {
        int width = Math.Max(1, session.Width), height = Math.Max(1, session.Height);
        int gw = Math.Max(1, (width + 7) / 8), gh = Math.Max(1, (height + 7) / 8);
        var field = new float[gw * gh];
        foreach (var value in events.Where(e => e.Kind == "move" && session.Contains(e.X, e.Y)))
        {
            int cx = (int)((value.X - session.Left) / 8), cy = (int)((value.Y - session.Top) / 8);
            for (int y = Math.Max(0, cy - 7); y <= Math.Min(gh - 1, cy + 7); y++)
                for (int x = Math.Max(0, cx - 7); x <= Math.Min(gw - 1, cx + 7); x++)
                    field[y * gw + x] += (float)Math.Exp(-((x-cx)*(x-cx)+(y-cy)*(y-cy))/18.0);
        }
        float max = field.Max(); var pixels = new byte[gw * gh * 4];
        if (max > 0) for (int i = 0; i < field.Length; i++)
        {
            double t = field[i] / max; if (t < .025) continue;
            // Blue, cyan, green, yellow, red, with transparent low density.
            double r = Math.Clamp(4*t-2, 0, 1), b = Math.Clamp(2-4*t, 0, 1), g = Math.Clamp(Math.Min(4*t, 4-4*t), 0, 1);
            pixels[4*i] = (byte)(255*b); pixels[4*i+1] = (byte)(255*g); pixels[4*i+2] = (byte)(255*r); pixels[4*i+3] = (byte)(Math.Min(190, 40 + 180*t));
        }
        var bitmap = BitmapSource.Create(gw, gh, 96, 96, PixelFormats.Bgra32, null, pixels, gw * 4); bitmap.Freeze(); return bitmap;
    }
    public static void SavePng(BitmapSource bitmap, string path, int width, int height)
    {
        var scaled = new TransformedBitmap(bitmap, new ScaleTransform((double)width / bitmap.PixelWidth, (double)height / bitmap.PixelHeight));
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(scaled));
        using var stream = File.Create(path); encoder.Save(stream);
    }
}
