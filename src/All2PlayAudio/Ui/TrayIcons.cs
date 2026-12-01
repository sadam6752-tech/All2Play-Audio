using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace All2PlayAudio.Ui;

/// <summary>
/// The tray glyph (a speaker with two sound waves, as in tools\make-icon.ps1), drawn at runtime: grey when idle,
/// blue while streaming.
/// </summary>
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
            using var brush = new SolidBrush(color);
            g.FillRectangle(brush, 2, 11, 7, 10);
            g.FillPolygon(brush, [new PointF(9, 11), new PointF(17, 4), new PointF(17, 28), new PointF(9, 21)]);
            using var pen = new Pen(color, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(pen, 11, 10, 12, 12, -50, 100);
            g.DrawArc(pen, 6, 5, 22, 22, -50, 100);
        }
        IntPtr h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        DestroyIcon(h);
        return icon;
    }
}
