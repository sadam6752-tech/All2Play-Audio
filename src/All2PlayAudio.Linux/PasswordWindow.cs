using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace All2PlayAudio.Linux;

/// <summary>Asks for the AirPlay password of a device.</summary>
public sealed class PasswordWindow : Window
{
    private readonly TaskCompletionSource<(string Password, bool Remember)?> answer = new();
    private (string, bool)? result;

    private PasswordWindow(string device)
    {
        Title = L.PasswordTitle;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Topmost = true;

        var box = new TextBox { PasswordChar = '•' };
        var remember = new CheckBox { Content = L.Remember, IsChecked = true };
        var ok = new Button { Content = "OK", IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = L.Cancel, IsCancel = true, MinWidth = 80 };
        ok.Click += (_, _) =>
        {
            result = (box.Text ?? "", remember.IsChecked == true);
            Close();
        };
        cancel.Click += (_, _) => Close();
        Content = new StackPanel
        {
            Margin = new Thickness(16),
            Spacing = 10,
            Children =
            {
                new TextBlock { Text = L.PasswordFor(device), TextWrapping = TextWrapping.Wrap },
                box,
                remember,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { ok, cancel },
                },
            },
        };
        Opened += (_, _) => box.Focus();
        Closed += (_, _) => answer.TrySetResult(result);
    }

    /// <summary>Shows the dialog; null when it was cancelled.</summary>
    public static Task<(string Password, bool Remember)?> Ask(string device)
    {
        var w = new PasswordWindow(device);
        w.Show();
        w.Activate();
        return w.answer.Task;
    }
}
