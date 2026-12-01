namespace All2PlayAudio.Ui;

/// <summary>Asks for the AirPlay password of a device.</summary>
public sealed class PasswordForm : Form
{
    private readonly TextBox box = new() { UseSystemPasswordChar = true, Dock = DockStyle.Top };

    public string Password => box.Text;
    public bool Remember => remember.Checked;
    private readonly CheckBox remember = new() { Text = L.Remember, Checked = true, Dock = DockStyle.Top };

    public PasswordForm(string device)
    {
        Text = L.PasswordTitle;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = false;
        TopMost = true;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);

        var label = new Label { Text = L.PasswordFor(device), AutoSize = true, Dock = DockStyle.Top };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Width = 90 };
        var cancel = new Button { Text = L.Cancel, DialogResult = DialogResult.Cancel, Width = 90 };
        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Top, AutoSize = true,
            Padding = new Padding(0, 8, 0, 0),
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        var layout = new TableLayoutPanel { AutoSize = true, ColumnCount = 1, Dock = DockStyle.Fill, MinimumSize = new Size(320, 0) };
        layout.Controls.Add(label);
        layout.Controls.Add(box);
        layout.Controls.Add(remember);
        layout.Controls.Add(buttons);
        box.Margin = new Padding(0, 6, 0, 6);
        Controls.Add(layout);
        AcceptButton = ok;
        CancelButton = cancel;
    }
}
