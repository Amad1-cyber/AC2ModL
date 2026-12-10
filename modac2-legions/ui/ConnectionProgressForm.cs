using System.Drawing;
using System.Windows.Forms;

namespace MODAC2.UI;

/// <summary>
/// The connection's progress, inside the main window (0.4.44, your "the connections of the GUI should not be a separate
/// window, it should be in the main GUI"): the launcher shows it where its artwork is, the Player over its play page. Each
/// bar follows a completed check or connection milestone; when all are done it hides itself after a moment (the host shows
/// its own content again), and a failure stays with its reason, the step it stopped at marked, until Close or the next attempt.
/// </summary>
internal sealed class ConnectionProgressView : Panel
{
    private sealed record Row(Bar Bar, Label Percent, Label Detail);
    private const int RowHeight = 56;
    private static readonly Color Gold = Palette.Gold, Silver = Palette.Silver, Problem = Palette.Ember;
    private readonly Dictionary<string, Row> _rows = new();
    private readonly Panel _list = new() { Dock = DockStyle.Fill, Padding = new(18, 0, 18, 0), AutoScroll = true };
    private readonly Label _state = new() { Dock = DockStyle.Bottom, Height = 42, Padding = new(18, 6, 18, 4), ForeColor = Silver, UseMnemonic = false };
    private readonly Label _title = new() { Text = Heading, Dock = DockStyle.Top, Height = 34, Padding = new(18, 10, 0, 0), ForeColor = Gold, UseMnemonic = false };
    private readonly LinkLabel _closeLink = new() { Text = "Close", AutoSize = true, LinkColor = Gold, ActiveLinkColor = Color.White,
        Anchor = AnchorStyles.Top | AnchorStyles.Right };
    private readonly System.Windows.Forms.Timer _close = new() { Interval = 1600 };
    private const string Heading = "AUTHENTICATION & CONNECTION";

    // A question the sign-in needs answered (a password), asked here in the main window (0.4.48).
    private readonly Panel _ask = new() { Dock = DockStyle.Bottom, Height = 112, Padding = new(18, 6, 18, 6), Visible = false };
    private readonly Label _askLabel = new() { Dock = DockStyle.Top, Height = 54, ForeColor = Gold, UseMnemonic = false };
    private readonly TextBox _askBox = new() { UseSystemPasswordChar = true, MaxLength = 64, Width = 250, BackColor = Palette.Field, ForeColor = Color.WhiteSmoke };
    private readonly Button _askOk = new() { Text = "Sign in", AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Gold };
    private readonly Button _askCancel = new() { Text = "Cancel", AutoSize = true, FlatStyle = FlatStyle.Flat, ForeColor = Silver };
    private TaskCompletionSource<string?>? _asking;
    private int _askMinimum;

    internal ConnectionProgressView()
    {
        Visible = false;
        BackColor = Palette.Black; ForeColor = Color.WhiteSmoke; Font = new("Segoe UI", 10);
#if HAS_MAKERS && !OPEN_EDITION
        // The makers' line (src\Makers.cs, Mod-AC2 edition only; the public source carries no personal details).
        var credit = new Label { Text = MODAC2.Makers.Credit + "\nwww.mod-ac2.net", Dock = DockStyle.Top, Height = 38,
            Padding = new(18, 0, 0, 0), ForeColor = Palette.GoldDark, Font = new("Segoe UI", 9), UseMnemonic = false };
#endif
        var askRow = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, BackColor = Color.Transparent };
        askRow.Controls.AddRange([_askBox, _askOk, _askCancel]);
        _ask.Controls.Add(askRow); _ask.Controls.Add(_askLabel);
        _askOk.Click += (_, _) => Answer();
        _askCancel.Click += (_, _) => { _ask.Visible = false; _asking?.TrySetResult(null); };
        _askBox.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Answer(); } };
        Controls.Add(_list); Controls.Add(_ask); Controls.Add(_state);
#if HAS_MAKERS && !OPEN_EDITION
        Controls.Add(credit);
#endif
        Controls.Add(_title);
        _title.Controls.Add(_closeLink);
        _title.Resize += (_, _) => _closeLink.Location = new(Math.Max(0, _title.Width - _closeLink.Width - 18), 10);
        _closeLink.LinkClicked += (_, _) => Close();
        _close.Tick += (_, _) => { _close.Stop(); Close(); };
        Disposed += (_, _) => _close.Dispose();
    }

    /// <summary>Begins a new connection: one bar per subject, all waiting, shown over the host's own content.</summary>
    internal void Start(params string[] subjects)
    {
        if (InvokeRequired) { BeginInvoke(() => Start(subjects)); return; }
        _close.Stop();
        _rows.Clear();
        _list.SuspendLayout();
        foreach (Control old in _list.Controls.Cast<Control>().ToList()) { _list.Controls.Remove(old); old.Dispose(); }
        var top = 6;
        foreach (var subject in subjects)
        {
            var label = new Label { Text = subject, Location = new(18, top), Width = 300, Height = 21, UseMnemonic = false };
            var percent = new Label { Text = "Waiting", Location = new(326, top), Width = 90, Height = 21, TextAlign = ContentAlignment.TopRight,
                ForeColor = Palette.SilverDim, UseMnemonic = false };
            var bar = new Bar { Location = new(18, top + 23), Size = new(400, 6) };
            var detail = new Label { Text = "", Location = new(18, top + 31), Width = 400, Height = 19, Font = new("Segoe UI", 8.5f),
                ForeColor = Silver, UseMnemonic = false, AutoEllipsis = true };
            _list.Controls.AddRange([label, percent, bar, detail]); _rows.Add(subject, new(bar, percent, detail)); top += RowHeight;
        }
        _list.ResumeLayout();
        FitRows();
        _title.Text = Heading;
        _state.ForeColor = Silver;
        _state.Text = "Each bar follows completed checks and connection milestones.";
        Visible = true;
        BringToFront();
    }

    protected override void OnResize(EventArgs eventargs)
    {
        base.OnResize(eventargs);
        FitRows();
    }

    /// <summary>Bars and details as wide as the space they are shown in.</summary>
    private void FitRows()
    {
        var width = Math.Max(200, _list.ClientSize.Width - 36);
        foreach (var row in _rows.Values)
        {
            row.Bar.Width = width; row.Detail.Width = width;
            row.Percent.Left = 18 + width - row.Percent.Width;
        }
    }

    internal void Set(string subject, int value, string detail = "")
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(() => Set(subject, value, detail)); return; }
        if (!_rows.TryGetValue(subject, out var row)) return;
        row.Bar.SetValue(Math.Max(row.Bar.Value, Math.Clamp(value, 1, 100)));
        row.Percent.Text = $"{row.Bar.Value}%"; row.Percent.ForeColor = row.Bar.Value == 100 ? Gold : Silver;
        if (detail.Length > 0) row.Detail.Text = detail;
        if (_rows.Values.All(r => r.Bar.Value == 100)) { _state.Text = "Completed. The game is ready to take over."; _close.Start(); }
    }

    /// <summary>The connection stopped: the reason stays, and the step it stopped at (begun, not finished) is marked.</summary>
    internal void Fail(string detail)
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(() => Fail(detail)); return; }
        _close.Stop();
        foreach (var row in _rows.Values.Where(r => r.Bar.Value is > 0 and < 100))
        { row.Bar.Stop(); row.Percent.Text = "Stopped"; row.Percent.ForeColor = Problem; }
        _state.ForeColor = Problem; _state.Text = detail; _title.Text = "CONNECTION STOPPED";
    }

    /// <summary>Hides the progress; the host's own content (artwork, play page) shows again.</summary>
    internal void Close()
    {
        if (IsDisposed || Disposing) return;
        if (InvokeRequired) { BeginInvoke(Close); return; }
        _close.Stop();
        _title.Text = Heading;
        _ask.Visible = false; _asking?.TrySetResult(null);
        Visible = false;
    }

    /// <summary>
    /// Asks for a secret (a password) inside the panel and waits for it: the text typed (at least <paramref name="minimum"/>
    /// characters), or null when it was cancelled or the panel closed.
    /// </summary>
    internal Task<string?> AskSecretAsync(string question, string hint, int minimum)
    {
        if (IsDisposed || Disposing) return Task.FromResult<string?>(null);
        if (InvokeRequired) return (Task<string?>)Invoke(() => AskSecretAsync(question, hint, minimum));
        _asking?.TrySetResult(null);
        _asking = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _askMinimum = minimum;
        _askLabel.ForeColor = Gold; _askLabel.Text = question + "\n" + hint;
        _askBox.Text = ""; _ask.Visible = true;
        _close.Stop();
        Visible = true; BringToFront();
        _askBox.Focus();
        return _asking.Task;
    }

    private void Answer()
    {
        if (_asking is null) return;
        if (_askBox.Text.Length < _askMinimum)
        { _askLabel.ForeColor = Problem; _askLabel.Text = $"At least {_askMinimum} characters, please."; _askBox.Focus(); return; }
        var answer = _askBox.Text;
        _askBox.Text = ""; _ask.Visible = false;
        _asking.TrySetResult(answer);
    }

    internal void ObserveBridge(string line)
    {
        if (line.Contains("[progress:transport]")) { Set("Encrypted connection", 100, "Encrypted world connection established"); Set("Account authentication", 1, "Waiting for the account challenge"); }
        if (line.Contains("[progress:challenge]")) Set("Account authentication", 40, "Account challenge received");
        if (line.Contains("[progress:proof]")) Set("Account authentication", 70, "Proof sent; waiting for server approval");
        if (line.Contains("[progress:authenticated]")) Set("Account authentication", 100, "World accepted the sign-in");
    }

    /// <summary>A thin bar in the app's metals, drawn by itself (the system bar ignores the theme, and pictures of the window).</summary>
    private sealed class Bar : Control
    {
        private bool _stopped;
        internal int Value { get; private set; }

        internal Bar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
        }

        internal void SetValue(int value)
        {
            value = Math.Clamp(value, 0, 100);
            if (value == Value) return;
            Value = value; Invalidate();
        }

        internal void Stop() { _stopped = true; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            using var track = new SolidBrush(Palette.Field);
            e.Graphics.FillRectangle(track, ClientRectangle);
            var filled = (int)Math.Round(ClientSize.Width * Value / 100.0);
            if (filled <= 0) return;
            using var fill = new SolidBrush(_stopped ? Problem : Value == 100 ? Gold : Palette.GoldDark);
            e.Graphics.FillRectangle(fill, 0, 0, filled, ClientSize.Height);
        }
    }
}
