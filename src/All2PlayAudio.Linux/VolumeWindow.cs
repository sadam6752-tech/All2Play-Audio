using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace All2PlayAudio.Linux;

/// <summary>
/// A small window with the AirPlay volume slider (a Linux tray menu cannot hold one). It sits in the lower right
/// corner like a flyout and closes when it loses the focus.
/// </summary>
public sealed class VolumeWindow : Window
{
    private static VolumeWindow? open;
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(250) };

    private VolumeWindow(int volume, Action<int> apply)
    {
        Title = L.Volume(volume);
        // a fixed size, so the place in the corner can be worked out before the window is shown
        Width = 320;
        Height = 90;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Topmost = true;
        ShowInTaskbar = false;
        SystemDecorations = SystemDecorations.BorderOnly;

        var label = new TextBlock { Text = Label(volume), FontWeight = Avalonia.Media.FontWeight.SemiBold };
        var slider = new Slider
        {
            Minimum = 0, Maximum = 100, Value = volume, TickFrequency = 10, IsSnapToTickEnabled = false,
            SmallChange = 1, LargeChange = 10,
        };
        slider.ValueChanged += (_, e) =>
        {
            label.Text = Label((int)Math.Round(e.NewValue));
            debounce.Stop();
            debounce.Start();
        };
        debounce.Tick += (_, _) =>
        {
            debounce.Stop();
            apply((int)Math.Round(slider.Value));
        };
        Content = new StackPanel
        {
            Margin = new Thickness(16, 12),
            Spacing = 6,
            Orientation = Orientation.Vertical,
            Children = { label, slider },
        };
        // close when the user clicks elsewhere (only once it had the focus, some desktops do not give it at once)
        bool hadFocus = false;
        Activated += (_, _) => hadFocus = true;
        Deactivated += (_, _) =>
        {
            if (hadFocus)
            {
                Close();
            }
        };
        KeyDown += (_, e) =>
        {
            if (e.Key is Avalonia.Input.Key.Escape or Avalonia.Input.Key.Enter)
            {
                Close();
            }
        };
        Closed += (_, _) =>
        {
            if (debounce.IsEnabled)
            {
                debounce.Stop();
                apply((int)Math.Round(slider.Value));
            }
            open = null;
        };
        Opened += (_, _) =>
        {
            PlaceNearPanel(); // again, for window managers that placed it themselves
            slider.Focus();
        };
    }

    /// <summary>
    /// In the corner next to the panel with the tray: lower right when the panel is at the bottom (Cinnamon), upper
    /// right when it is at the top (XFCE, GNOME). Set before the window is shown, or the window manager places it.
    /// </summary>
    private void PlaceNearPanel()
    {
        if (Screens.Primary is not { } screen)
        {
            return;
        }
        var area = screen.WorkingArea;
        var full = screen.Bounds;
        double scale = screen.Scaling;
        int w = (int)(Width * scale), h = (int)(Height * scale), gap = (int)(8 * scale);
        bool panelOnTop = area.Y > full.Y;
        bool panelOnLeft = area.X > full.X && area.Width < full.Width && area.Height == full.Height;
        int x = panelOnLeft ? area.X + gap : area.Right - w - gap;
        int y = panelOnTop ? area.Y + gap : area.Bottom - h - gap;
        Position = new PixelPoint(x, y);
    }

    private static string Label(int v) => v == 0 ? L.VolumeOff : L.Volume(v);

    /// <summary>Opens the window (or brings the open one forward).</summary>
    public static void Show(int volume, Action<int> apply)
    {
        if (open != null)
        {
            open.Activate();
            return;
        }
        open = new VolumeWindow(volume, apply);
        open.PlaceNearPanel();
        open.Show();
        open.Activate();
    }
}
