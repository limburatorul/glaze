using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Glaze;

// Glaze's own message box, in the look of Settings and What's new, where Windows drew it
// before. Plain WinForms, so it works even without the WebView2 Runtime.

internal static class Look
{
    public static readonly Color Back = Color.FromArgb(0x16, 0x16, 0x1c), Line = Color.FromArgb(0x35, 0x2f, 0x48);
    public static readonly Color Text = Color.FromArgb(0xf2, 0xf2, 0xf5), Muted = Color.FromArgb(0xa9, 0xa9, 0xb2);
    public static readonly Color Accent = Color.FromArgb(0x8b, 0x5c, 0xf6), Quiet = Color.FromArgb(0x2e, 0x2e, 0x36);

    public static Font Font(float size, bool bold = false) => new("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular);

    public static Label Label(string text, float size, Color color, bool bold = false, int width = 380) => new()
    {
        Text = text, Font = Font(size, bold), ForeColor = color, AutoSize = true, UseMnemonic = false,
        MaximumSize = new Size(width, 0), Margin = new Padding(0, 0, 0, 8),
    };

    public static GraphicsPath Round(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        var d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Where a window of that size may be put inside <paramref name="area"/>.</summary>
    public static Point Inside(Point at, Size size, Rectangle area) => new(
        Math.Max(area.Left, Math.Min(at.X, area.Right - size.Width)), Math.Max(area.Top, Math.Min(at.Y, area.Bottom - size.Height)));

    /// <summary>The window is dragged by <paramref name="handle"/> and stays on the screen.</summary>
    public static void Drag(Form window, Control handle)
    {
        Point from = default, at = default;
        handle.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) (from, at) = (Cursor.Position, window.Location); };
        handle.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            var by = new Size(Cursor.Position.X - from.X, Cursor.Position.Y - from.Y);
            window.Location = Inside(at + by, window.Size, Screen.FromPoint(Cursor.Position).WorkingArea);
        };
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    /// <summary>Windows 11's rounded corners and a border in the app's violet, on a window with no title bar.</summary>
    public static void Frame(IntPtr hwnd)
    {
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int));
        var line = ColorTranslator.ToWin32(Line);
        DwmSetWindowAttribute(hwnd, 34, ref line, sizeof(int));
    }
}

/// <summary>A button with the app's rounded corners: violet for the main answer, grey for the other.</summary>
internal sealed class FlatButton : Button
{
    private readonly bool _primary;
    private bool _over;

    public FlatButton(string text, bool primary)
    {
        _primary = primary;
        Text = text;
        Font = Look.Font(9.75f, true);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12, 4, 12, 4);
        Margin = new Padding(0, 0, 8, 0);
        MinimumSize = new Size(88, 34);
        Cursor = Cursors.Hand;
        UseMnemonic = false;
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _over = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Look.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var fill = _primary ? Look.Accent : Look.Quiet;
        using var path = Look.Round(new Rectangle(0, 0, Width - 1, Height - 1), 8 * DeviceDpi / 96);
        using var brush = new SolidBrush(_over ? ControlPaint.Light(fill, 0.2f) : fill);
        g.FillPath(brush, path);
        if (Focused)
        {
            using var ring = new Pen(Color.White, 2);
            using var inner = Look.Round(new Rectangle(2, 2, Width - 5, Height - 5), 6 * DeviceDpi / 96);
            g.DrawPath(ring, inner);
        }
        TextRenderer.DrawText(g, Text, Font, ClientRectangle, Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

/// <summary>A heading, a text and one or two buttons. Enter is the first button, Esc
/// the last one.</summary>
internal class Dialog : Form
{
    private readonly FlowLayoutPanel _stack = new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
        Padding = new Padding(24, 20, 24, 20), MinimumSize = new Size(428, 0),
    };

    public Dialog()
    {
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Glaze"; // never drawn: the name a screen reader finds the window by
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Look.Back;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        KeyPreview = true;
        Controls.Add(_stack);
        Look.Drag(this, this); // no title bar: the background and the texts drag the window
        Look.Drag(this, _stack);
    }

    /// <summary>For the tests: nothing of theirs may appear on the screen.</summary>
    internal static bool Offscreen = false;

    public static Dialog Say(IWin32Window owner, string heading, string text)
    {
        var box = new Dialog();
        box.Set(heading, text, ("OK", box.Close));
        box.ShowDialog(owner);
        box.Dispose();
        return box;
    }

    /// <summary>Fills the window.</summary>
    public void Set(string heading, string text, params (string Text, Action Click)[] buttons)
    {
        SuspendLayout();
        _stack.SuspendLayout();
        var scale = DeviceDpi / 96f;
        var width = IsHandleCreated ? (int)(380 * scale) : 380;
        _stack.Controls.Add(Look.Label(heading, 13, Look.Text, true, width));
        if (text.Length > 0) _stack.Controls.Add(Look.Label(text, 9.75f, Look.Muted, false, width));
        foreach (Control label in _stack.Controls) Look.Drag(this, label);
        var row = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 8, 0, 0), MinimumSize = new Size(width, 0), FlowDirection = FlowDirection.RightToLeft };
        // Laid out right to left, so added last first: the main answer is the leftmost and takes the focus.
        var made = buttons.Select((b, i) =>
        {
            var button = new FlatButton(b.Text, i == 0) { TabIndex = i };
            button.Click += (_, _) => b.Click();
            return button;
        }).ToArray();
        row.Controls.AddRange(made.Reverse().ToArray<Control>());
        _stack.Controls.Add(row);
        AcceptButton = made[0];
        CancelButton = made[^1];
        _stack.ResumeLayout(true);
        ResumeLayout(true);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Look.Frame(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        (AcceptButton as Control)?.Select();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        if (Offscreen) Location = new Point(-20000, -20000);
    }
}
