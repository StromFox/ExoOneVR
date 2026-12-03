using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Media;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class LauncherWindow : Form
{
    private const string SupportUrl = "https://ko-fi.com/stromfox";
    private const string SupportText = "Support me";
    internal static readonly Color Base = Color.FromArgb(11, 17, 27);
    internal static readonly Color Ink = Color.FromArgb(243, 248, 253);
    internal static readonly Color Body = Color.FromArgb(209, 222, 234);
    internal static readonly Color Accent = Color.FromArgb(147, 218, 242);
    private readonly Setup setup;
    private readonly bool createShortcuts;
    private readonly bool applyingUpdate;
    private readonly Bitmap planet;
    private readonly Icon appIcon;
    private readonly Button primary;
    private readonly Button browse;
    private readonly Label heading;
    private readonly Label details;
    private readonly Label locationCaption;
    private readonly Label location;
    private readonly Label phase;
    private readonly Label percent;
    private readonly InstallMeter meter;
    private readonly LinkLabel files;
    private readonly LinkLabel log;
    private readonly LinkLabel updates;
    private readonly Button sound;
    private readonly Button uninstall;
    private readonly Button support;
    private readonly ToolTip tooltips = new ToolTip();
    private Bitmap background;
    private Bitmap supportIcon;
    private string source;
    private bool busy;
    private bool setupFailed;
    private bool checkingUpdates;
    private ReleaseUpdate availableUpdate;
    private bool musicMuted;
    private bool closeAfterMusic;
    private CancellationTokenSource musicLoading;
    private SoundPlayer musicPlayer;
    private MemoryStream musicWave;

    public LauncherWindow(Setup setup, string source, bool createShortcuts, bool applyingUpdate)
    {
        this.setup = setup;
        this.source = source;
        this.createShortcuts = createShortcuts;
        this.applyingUpdate = applyingUpdate;
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("IntroBackdrop.png"))
        using (var bitmap = new Bitmap(resource))
            planet = new Bitmap(bitmap);
        appIcon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location);

        SuspendLayout();
        Text = "Exo One VR Launcher " + Setup.Version;
        Icon = appIcon;
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        ClientSize = new Size(768, 466);
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = Base;
        Font = new Font("Segoe UI", 11.5f);
        DoubleBuffered = true;

        AddLabel("StromFox Presents", "Segoe UI Semibold", 11, Accent, 34, 31, 395, 24);
        AddLabel("Exo One VR", "Segoe UI Semibold", 34, Ink, 31, 55, 410, 68);
        heading = AddLabel("", "Segoe UI Semibold", 17, Ink, 34, 143, 424, 35);
        details = AddLabel("", "Segoe UI", 11.5f, Body, 35, 185, 415, 56);
        AddLabel("A legitimate Steam copy of Exo One is required.", "Segoe UI Semibold", 11.5f, Ink, 35, 249, 421, 28);
        locationCaption = AddLabel("Steam game folder", "Segoe UI Semibold", 10, Accent, 35, 296, 415, 19);
        location = AddLabel("", "Segoe UI", 10.5f, Body, 35, 318, 415, 22);
        location.AutoEllipsis = true;

        meter = new InstallMeter { Location = new Point(36, 320), Size = new Size(410, 12), AccessibleName = "Installation progress" };
        Controls.Add(meter);
        phase = AddLabel("", "Segoe UI", 11, Body, 35, 341, 352, 26);
        percent = AddLabel("", "Segoe UI Semibold", 11, Accent, 397, 341, 49, 26);
        percent.TextAlign = ContentAlignment.MiddleRight;

        primary = AddButton("Launch VR", 36, 358, 155, true);
        browse = AddButton("Browse for Exo One", 204, 358, 177, false);
        files = AddLink("Open VR files", 35, 421);
        log = AddLink("Setup log", 228, 421);
        updates = AddLink("Check for updates", 350, 421);
        updates.DisabledLinkColor = Body;
        uninstall = AddButton("Uninstall", 204, 358, 155, false);
        support = AddButton("", 595, 411, 138, false);
        support.Height = 40;
        support.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        support.Cursor = Cursors.Hand;
        support.AccessibleName = "Support me on Ko-fi";
        support.AccessibleDescription = "Opens StromFox's Ko-fi page in your browser.";
        support.HandleCreated += (sender, args) => UpdateSupportIcon();
        support.DpiChangedAfterParent += (sender, args) => UpdateSupportIcon();
        support.Paint += PaintSupportContent;
        tooltips.SetToolTip(support, "Support StromFox on Ko-fi");

        const int soundSize = 36;
        sound = new Button
        {
            Location = new Point(support.Right - soundSize, 35), Size = new Size(soundSize, soundSize),
            Anchor = AnchorStyles.Top | AnchorStyles.Right, Cursor = Cursors.Hand,
            FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false, BackColor = Color.Transparent,
            ImageAlign = ContentAlignment.MiddleCenter
        };
        sound.FlatAppearance.BorderSize = 0;
        sound.FlatAppearance.MouseOverBackColor = Color.Transparent;
        sound.FlatAppearance.MouseDownBackColor = Color.Transparent;
        sound.HandleCreated += (sender, args) => UpdateSoundIcon();
        sound.DpiChangedAfterParent += (sender, args) => UpdateSoundIcon();
        sound.Click += ToggleIntroMusic;
        Controls.Add(sound);
        primary.Click += PrimaryClicked;
        browse.Click += async (sender, args) => await BrowseAsync();
        files.LinkClicked += (sender, args) => OpenPath(setup.VrFolder);
        log.LinkClicked += (sender, args) => OpenPath(setup.Log);
        updates.LinkClicked += async (sender, args) => await CheckForUpdateAsync(true);
        uninstall.Click += (sender, args) => Uninstall();
        support.Click += OpenSupport;
        AcceptButton = primary;
        Shown += async (sender, args) =>
        {
            if (applyingUpdate && setup.Current)
            {
                FinishUpdate();
                return;
            }
            if (source != null && !setup.Current && !setup.UninstallPending)
                await InstallAsync();
            else
                StartIntroMusic();
            if (!applyingUpdate && setup.Current)
                await CheckForUpdateAsync(false);
        };
        ResumeLayout(false);
        RefreshState();
    }

    protected override void OnPaintBackground(PaintEventArgs args)
    {
        if (ClientSize.Width <= 0 || ClientSize.Height <= 0 || planet == null)
        {
            base.OnPaintBackground(args);
            return;
        }
        if (background == null || background.Size != ClientSize)
        {
            if (background != null) background.Dispose();
            background = new Bitmap(ClientSize.Width, ClientSize.Height);
            using (var art = Graphics.FromImage(background))
            {
                int width = ClientSize.Width;
                int height = ClientSize.Height;
                art.Clear(Base);
                art.InterpolationMode = InterpolationMode.HighQualityBicubic;
                int imageWidth = (int)Math.Round(planet.Width * height / (double)planet.Height);
                art.DrawImage(planet, new Rectangle((int)(width * 1.20) - imageWidth, 0, imageWidth, height));
                var shade = new Rectangle(0, 0, width, height);
                using (var gradient = new LinearGradientBrush(shade, Base, Color.FromArgb(12, Base), LinearGradientMode.Horizontal))
                {
                    gradient.InterpolationColors = new ColorBlend
                    {
                        Colors = new[] { Base, Base, Color.FromArgb(228, Base), Color.FromArgb(38, Base), Color.FromArgb(22, Base) },
                        Positions = new[] { 0f, .32f, .52f, .76f, 1f }
                    };
                    art.FillRectangle(gradient, shade);
                }
            }
        }
        args.Graphics.DrawImageUnscaled(background, 0, 0);
    }

    private Label AddLabel(string text, string family, float size, Color color, int x, int y, int width, int height)
    {
        var label = new Label
        {
            Text = text, Font = new Font(family, size), ForeColor = color, BackColor = Color.Transparent,
            UseMnemonic = false, Location = new Point(x, y), Size = new Size(width, height)
        };
        Controls.Add(label);
        return label;
    }

    private Button AddButton(string text, int x, int y, int width, bool prominent)
    {
        var button = new Button
        {
            Text = text, Font = new Font("Segoe UI Semibold", 11.5f), Location = new Point(x, y),
            Size = new Size(width, 46), FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
            BackColor = prominent ? Accent : Color.FromArgb(21, 34, 50), ForeColor = prominent ? Base : Ink
        };
        button.FlatAppearance.BorderColor = prominent ? Accent : Color.FromArgb(96, 123, 148);
        button.FlatAppearance.MouseOverBackColor = prominent ? Color.FromArgb(181, 234, 252) : Color.FromArgb(39, 60, 82);
        Controls.Add(button);
        return button;
    }

    private LinkLabel AddLink(string text, int x, int y)
    {
        var link = new LinkLabel
        {
            Text = text, Location = new Point(x, y), AutoSize = true, BackColor = Color.Transparent,
            LinkColor = Accent, ActiveLinkColor = Color.White, VisitedLinkColor = Accent,
            LinkBehavior = LinkBehavior.AlwaysUnderline
        };
        Controls.Add(link);
        return link;
    }

    private void UpdateSupportIcon()
    {
        int size = (int)Math.Round(24 * support.DeviceDpi / 96f);
        var image = new Bitmap(size, size);
        using (var graphics = Graphics.FromImage(image))
        using (var pen = new Pen(Accent, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        using (var cup = new GraphicsPath())
        using (var heart = new GraphicsPath())
        using (var fill = new SolidBrush(Accent))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 20f, size / 20f);
            cup.AddLine(2.5f, 6.5f, 13.5f, 6.5f);
            cup.AddBezier(13.5f, 6.5f, 13.5f, 12.5f, 12f, 14.5f, 8f, 14.5f);
            cup.AddBezier(8f, 14.5f, 4f, 14.5f, 2.5f, 12.5f, 2.5f, 6.5f);
            cup.CloseFigure();
            graphics.DrawPath(pen, cup);
            graphics.DrawArc(pen, 10f, 7f, 7.5f, 5f, -65f, 145f);
            graphics.DrawLine(pen, 2f, 17f, 14f, 17f);
            graphics.DrawLine(pen, 6f, 2f, 6f, 3.5f);
            graphics.DrawLine(pen, 10f, 2f, 10f, 3.5f);

            heart.AddBezier(8f, 12.3f, 3f, 9.2f, 6f, 7.2f, 8f, 9.3f);
            heart.AddBezier(8f, 9.3f, 10f, 7.2f, 13f, 9.2f, 8f, 12.3f);
            heart.CloseFigure();
            graphics.FillPath(fill, heart);
        }
        var previous = supportIcon;
        supportIcon = image;
        if (previous != null) previous.Dispose();
        support.Invalidate();
    }

    private void PaintSupportContent(object sender, PaintEventArgs args)
    {
        if (supportIcon == null) return;
        const TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        var label = TextRenderer.MeasureText(args.Graphics, SupportText, support.Font, Size.Empty, flags);
        int gap = (int)Math.Round(4 * support.DeviceDpi / 96f);
        int width = supportIcon.Width + gap + label.Width;
        int left = (support.ClientSize.Width - width) / 2;
        int middle = support.ClientSize.Height / 2;
        args.Graphics.DrawImageUnscaled(supportIcon, left, middle - supportIcon.Height / 2);
        TextRenderer.DrawText(args.Graphics, SupportText, support.Font,
            new Point(left + supportIcon.Width + gap, middle - label.Height / 2), support.ForeColor, flags);
    }

    private void OpenSupport(object sender, EventArgs args)
    {
        try
        {
            Process.Start(new ProcessStartInfo(SupportUrl) { UseShellExecute = true });
        }
        catch (Win32Exception)
        {
            MessageBox.Show(this, "Windows could not open the Ko-fi page in your browser.",
                "Support StromFox", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    private void UpdateSoundIcon()
    {
        int size = (int)Math.Round(24 * sound.DeviceDpi / 96f);
        var image = new Bitmap(size, size);
        using (var graphics = Graphics.FromImage(image))
        using (var pen = new Pen(Accent, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.ScaleTransform(size / 20f, size / 20f);
            graphics.DrawPolygon(pen, new[]
            {
                new PointF(2f, 7.5f), new PointF(5.5f, 7.5f), new PointF(10.5f, 3.5f),
                new PointF(10.5f, 16.5f), new PointF(5.5f, 12.5f), new PointF(2f, 12.5f)
            });
            if (musicMuted)
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                using (var gap = new Pen(Color.Transparent, 4f))
                    graphics.DrawLine(gap, 2.5f, 2.5f, 17.5f, 17.5f);
                graphics.CompositingMode = CompositingMode.SourceOver;
                graphics.DrawLine(pen, 2.5f, 2.5f, 17.5f, 17.5f);
            }
            else
            {
                graphics.DrawArc(pen, 7f, 6.25f, 8f, 7.5f, -50f, 100f);
                graphics.DrawArc(pen, 7f, 3.75f, 12f, 12.5f, -54f, 108f);
            }
        }
        var previous = sound.Image;
        sound.Image = image;
        if (previous != null) previous.Dispose();
        sound.AccessibleName = musicMuted ? "Unmute intro music" : "Mute intro music";
        tooltips.SetToolTip(sound, sound.AccessibleName);
    }

    private void ToggleIntroMusic(object sender, EventArgs args)
    {
        musicMuted = !musicMuted;
        UpdateSoundIcon();
        if (musicMuted) StopIntroMusic();
        else StartIntroMusic();
    }

    private async void StartIntroMusic()
    {
        if (musicMuted || busy || closeAfterMusic || Disposing || IsDisposed ||
            musicLoading != null || musicPlayer != null || !setup.Current) return;
        var request = new CancellationTokenSource();
        musicLoading = request;
        try
        {
            var gameFolder = setup.InstalledGameFolder;
            musicWave = await Task.Run(() => IntroMusic.Load(gameFolder, setup.VrFolder, request.Token));
            request.Token.ThrowIfCancellationRequested();
            musicPlayer = new SoundPlayer(musicWave);
            musicPlayer.Load();
            musicPlayer.PlayLooping();
        }
        catch (OperationCanceledException)
        {
            StopIntroMusic();
        }
        catch (Exception error)
        {
            bool cancelled = request.IsCancellationRequested;
            StopIntroMusic();
            if (!cancelled && !closeAfterMusic)
            {
                Trace.WriteLine(error);
                musicMuted = true;
                UpdateSoundIcon();
                tooltips.SetToolTip(sound, "Intro music unavailable. Click to retry.");
            }
        }
        finally
        {
            bool restart = request.IsCancellationRequested && !musicMuted;
            musicLoading = null;
            request.Dispose();
            if (closeAfterMusic && !IsDisposed) Close();
            else if (restart) StartIntroMusic();
        }
    }

    private void StopIntroMusic()
    {
        if (musicLoading != null) musicLoading.Cancel();
        if (musicPlayer != null)
        {
            musicPlayer.Stop();
            musicPlayer.Dispose();
            musicPlayer = null;
        }
        if (musicWave != null)
        {
            musicWave.Dispose();
            musicWave = null;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        if (busy) args.Cancel = true;
        else
        {
            if (musicLoading != null)
            {
                closeAfterMusic = true;
                args.Cancel = true;
            }
            StopIntroMusic();
        }
        base.OnFormClosing(args);
    }

    private void RefreshState()
    {
        bool installed = setup.Installed;
        bool current = setup.Current;
        bool pending = setup.UninstallPending;
        primary.Text = current ? "Launch VR" : "Retry setup";
        bool showPrimary = !busy && (current || (setupFailed && !pending));
        bool showBrowse = !busy && !current && !pending;
        int gap = Font.Height / 2;
        primary.Visible = showPrimary;
        browse.Visible = showBrowse;
        browse.Left = showPrimary ? primary.Right + gap : primary.Left;
        uninstall.Left = showBrowse ? browse.Right + gap : showPrimary ? primary.Right + gap : primary.Left;
        uninstall.Visible = !busy && setup.CanUninstall;
        heading.Text = busy ? "Installing Exo One VR" : current ? "Ready to launch" : pending
            ? "Finish uninstalling" : installed ? "Update Exo One VR" : "Install VR support";
        details.Text = busy ? "Keep this window open while setup adds VR support." : current
            ? "Start Steam and connect your headset to your OpenXR runtime."
            : pending ? "Use Uninstall to finish removing Exo One VR."
            : source == null ? "Choose your installed game folder to continue." : "Setup adds VR support to your Steam installation.";
        locationCaption.Visible = !current || busy;
        locationCaption.Text = busy ? "Installation progress" : "Steam game folder";
        location.Visible = !busy && !current;
        location.Text = source ?? "Game folder not selected";
        tooltips.SetToolTip(location, source);
        meter.Visible = phase.Visible = percent.Visible = busy;
        LayoutLinks(current);
    }

    private void LayoutLinks(bool current)
    {
        bool showLog = File.Exists(setup.Log);
        int gap = Font.Height;
        files.Visible = current;
        log.Left = current ? files.Right + gap : files.Left;
        log.Visible = showLog;
        updates.Left = (showLog ? log.Right : files.Right) + gap;
        updates.Visible = current && !busy && !applyingUpdate;
        updates.Enabled = !checkingUpdates;
        updates.Text = checkingUpdates ? "Checking for updates…" : availableUpdate != null ? "Update now" : "Check for updates";
        support.Top = log.Top + (log.Height - support.Height) / 2;
    }

    private void UpdateProgress(InstallProgress update)
    {
        if (!busy || update.Percent < meter.Value) return;
        meter.Value = update.Percent;
        phase.Text = update.Message;
        percent.Text = update.Percent + "%";
        LayoutLinks(false);
    }

    private async void PrimaryClicked(object sender, EventArgs args)
    {
        if (!setup.Current)
        {
            await InstallAsync();
            return;
        }
        try
        {
            StopIntroMusic();
            setup.Launch(new string[0]);
            Close();
        }
        catch (Exception error)
        {
            heading.Text = "Launch needs attention";
            details.Text = error.Message;
            StartIntroMusic();
        }
    }

    private async Task InstallAsync()
    {
        if (busy || source == null || setup.UninstallPending) return;
        try
        {
            busy = true;
            setupFailed = false;
            meter.Value = 0;
            RefreshState();
            UpdateProgress(new InstallProgress(0, "Starting setup"));
            var progress = new Progress<InstallProgress>(UpdateProgress);
            await Task.Run(() => setup.Install(source, createShortcuts, progress));
            busy = false;
            if (applyingUpdate)
            {
                FinishUpdate();
                return;
            }
            RefreshState();
            StartIntroMusic();
        }
        catch (Exception error)
        {
            busy = false;
            setupFailed = true;
            RefreshState();
            heading.Text = "Setup needs attention";
            details.Text = error.Message;
        }
    }

    private void FinishUpdate()
    {
        try
        {
            setup.OpenUpdatedLauncher(createShortcuts);
            Close();
        }
        catch (Exception error)
        {
            RefreshState();
            heading.Text = "Update installed";
            details.Text = error.Message;
        }
    }

    private async Task CheckForUpdateAsync(bool manual)
    {
        if (busy || checkingUpdates || applyingUpdate || !setup.Current)
            return;
        if (availableUpdate == null)
        {
            checkingUpdates = true;
            LayoutLinks(true);
            try { availableUpdate = await Task.Run(() => ReleaseUpdate.Check(Setup.Version)); }
            catch (Exception error)
            {
                Trace.WriteLine(error);
                if (manual && !IsDisposed && !busy)
                    details.Text = "The update check is unavailable. Try again later.";
                return;
            }
            finally
            {
                checkingUpdates = false;
                if (!IsDisposed) LayoutLinks(setup.Current);
            }
        }
        if (IsDisposed || Disposing || closeAfterMusic || busy || !setup.Current) return;
        if (availableUpdate == null)
        {
            if (manual) details.Text = "You’re using the latest available launcher.";
            return;
        }
        using (var dialog = new UpdateWindow(availableUpdate, appIcon))
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
        await DownloadUpdateAsync();
    }

    private async Task DownloadUpdateAsync()
    {
        var staged = Path.Combine(setup.VrFolder, "Update-" + Guid.NewGuid().ToString("N") + ".exe");
        var release = availableUpdate;
        bool started = false;
        string failure = null;
        try
        {
            busy = true;
            meter.Value = 0;
            RefreshState();
            heading.Text = "Downloading update";
            details.Text = "Preparing Exo One VR " + release.Version + ".";
            UpdateProgress(new InstallProgress(0, "Connecting to GitHub"));
            var progress = new Progress<InstallProgress>(UpdateProgress);
            await Task.Run(() =>
            {
                Setup.RejectLinks(staged);
                release.Download(staged, progress);
            });
            setup.StartUpdate(staged, createShortcuts);
            started = true;
        }
        catch (Exception error)
        {
            Trace.WriteLine(error);
            failure = error is System.Net.WebException ? "GitHub could not be reached. Try the update again later." : error.Message;
        }
        finally
        {
            busy = false;
            if (!started)
            {
                try { Setup.RejectLinks(staged); File.Delete(staged); }
                catch (Exception error) { Trace.WriteLine(error); }
                RefreshState();
                heading.Text = "Update needs attention";
                details.Text = failure;
            }
        }
        if (started) Close();
    }

    private async Task BrowseAsync()
    {
        using (var picker = new FolderBrowserDialog { Description = "Select your Steam folder containing EXO ONE.exe", ShowNewFolderButton = false })
            if (picker.ShowDialog(this) == DialogResult.OK)
            {
                source = picker.SelectedPath;
                await InstallAsync();
            }
    }

    private void OpenPath(string path)
    {
        if (Directory.Exists(path) || File.Exists(path)) Process.Start(path);
    }

    private void Uninstall()
    {
        var answer = MessageBox.Show(this, "Remove Exo One VR and its shortcuts? VR settings and captures will be moved to the Saved folder.",
            "Uninstall Exo One VR", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) return;
        try
        {
            StopIntroMusic();
            setup.BeginUninstall();
            Close();
        }
        catch (Exception error)
        {
            heading.Text = "Uninstall needs attention";
            details.Text = error.Message;
            StartIntroMusic();
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closeAfterMusic = true;
            StopIntroMusic();
            if (background != null) background.Dispose();
            if (planet != null) planet.Dispose();
            if (appIcon != null) appIcon.Dispose();
            if (supportIcon != null) supportIcon.Dispose();
            if (sound != null && sound.Image != null) sound.Image.Dispose();
            tooltips.Dispose();
        }
        base.Dispose(disposing);
    }

    private sealed class InstallMeter : Control
    {
        private int value;
        public int Value
        {
            get { return value; }
            set
            {
                this.value = value;
                AccessibleDescription = value + "% complete";
                Invalidate();
            }
        }

        public InstallMeter()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            AccessibleRole = AccessibleRole.ProgressBar;
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            using (var track = new SolidBrush(Color.FromArgb(44, 66, 88)))
            using (var fill = new SolidBrush(Accent))
            {
                args.Graphics.FillRectangle(track, ClientRectangle);
                args.Graphics.FillRectangle(fill, 0, 0, Width * value / 100, Height);
            }
        }
    }
}
