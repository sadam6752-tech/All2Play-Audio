using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace All2PlayAudio.Ui;

/// <summary>The AirPlay glyph (screen with a triangle), drawn at runtime: grey when idle, blue while streaming.</summary>
public static class TrayIcons
{
    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Icon Create(Color color)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var pen = new Pen(color, 3f) { LineJoin = LineJoin.Round };
            // screen: open at the bottom middle
            var points = new[]
            {
                new PointF(10, 23), new PointF(4, 23), new PointF(4, 4), new PointF(28, 4), new PointF(28, 23), new PointF(22, 23),
            };
            g.DrawLines(pen, points);
            using var brush = new SolidBrush(color);
            g.FillPolygon(brush, [new PointF(16, 17), new PointF(25, 30), new PointF(7, 30)]);
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }
}
