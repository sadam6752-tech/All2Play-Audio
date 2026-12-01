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
        Width = 320;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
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
            // lower right corner of the screen, above the panel
            if (Screens.Primary is { } screen)
            {
                var area = screen.WorkingArea;
                double scale = screen.Scaling;
                Position = new PixelPoint(
                    area.Right - (int)(Bounds.Width * scale) - 12,
                    area.Bottom - (int)(Bounds.Height * scale) - 12);
            }
            slider.Focus();
        };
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
        open.Show();
        open.Activate();
    }
}
