using System.Drawing;
using System.Windows.Forms;

internal sealed class UpdateWindow : Form
{
    public UpdateWindow(ReleaseUpdate release, Icon icon)
    {
        SuspendLayout();
        Text = "Exo One VR";
        Icon = icon;
        ShowInTaskbar = false;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(544, 383);
        BackColor = LauncherWindow.Base;
        Font = new Font("Segoe UI", 11.5f);

        Controls.Add(new Label
        {
            Text = "Update available", Font = new Font("Segoe UI Semibold", 23),
            ForeColor = LauncherWindow.Ink, Location = new Point(27, 23), Size = new Size(491, 47)
        });
        Controls.Add(new Label
        {
            Text = "Version " + release.Version + "  •  Installed " + Setup.Version,
            ForeColor = LauncherWindow.Accent, Location = new Point(29, 76), Size = new Size(486, 29)
        });
        Controls.Add(new TextBox
        {
            Text = string.IsNullOrWhiteSpace(release.Notes) ? "Release notes are unavailable." :
                release.Notes.Replace("\r\n", "\n").Replace("\n", "\r\n"),
            ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical,
            BackColor = Color.FromArgb(19, 31, 46), ForeColor = LauncherWindow.Body,
            BorderStyle = BorderStyle.FixedSingle, Location = new Point(29, 120), Size = new Size(486, 181),
            AccessibleName = "Release notes"
        });

        var later = MakeButton("Later", 259, 104, false, DialogResult.Cancel);
        var install = MakeButton("Install update", 373, 142, true, DialogResult.OK);
        Controls.Add(later);
        Controls.Add(install);
        AcceptButton = install;
        CancelButton = later;
        ActiveControl = later;
        ResumeLayout(false);
    }

    private static Button MakeButton(string text, int x, int width, bool accent, DialogResult result)
    {
        var button = new Button
        {
            Text = text, Font = new Font("Segoe UI Semibold", 11.5f),
            DialogResult = result, Location = new Point(x, 320), Size = new Size(width, 43),
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
            BackColor = accent ? LauncherWindow.Accent : Color.FromArgb(21, 34, 50),
            ForeColor = accent ? LauncherWindow.Base : LauncherWindow.Ink
        };
        button.FlatAppearance.BorderColor = accent ? LauncherWindow.Accent : Color.FromArgb(96, 123, 148);
        button.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(181, 234, 252) : Color.FromArgb(39, 60, 82);
        return button;
    }
}
