using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MyPWAs;

/// <summary>
/// A window that is all page. Its title bar floats over the top edge, only while the mouse is there. The bar is drawn here, but Windows is told which part
/// is caption and which is a button, so dragging, snapping and snap layouts are its own.
/// </summary>
class ChromeForm : Form
{
    const int NcCalcSize = 0x83, NcHitTest = 0x84, NcMouseMove = 0xA0, NcLeftDown = 0xA1, NcLeftUp = 0xA2, NcLeftDouble = 0xA3, NcMouseLeave = 0x2A2, SysCommand = 0x112;
    const int Client = 1, Caption = 2, Min = 8, Max = 9, TopEdge = 12, TopLeft = 13, TopRight = 14, CloseHit = 20, Extra = 19;
    static bool IsButton(int hit) => hit is Min or Max or CloseHit or Extra;

    readonly BarControl strip;
    readonly System.Windows.Forms.Timer watch = new() { Interval = 60 };
    int hot, pressed, near;
    long hideAt;
    bool active = true, kept;
    Color bar = Color.FromArgb(0x3D, 0x48, 0x55);
    string name = "", detail = "";

    public ChromeForm()
    {
        AutoScaleMode = AutoScaleMode.None;
        DoubleBuffered = true;
        BackColor = bar;
        strip = new BarControl(this) { Visible = false };
        strip.Paint += PaintBar;
        Controls.Add(strip);
        watch.Tick += (_, _) => Watch();
        Store.SettingsChanged += OnSettings;
    }

    /// <summary>A button of the window's own, left of the usual three.</summary>
    protected virtual string? ExtraGlyph => null;
    protected virtual void OnExtra() { }
    protected Point ExtraCorner { get { var r = ButtonBounds(Extra); return PointToScreen(new Point(r.Right, r.Bottom)); } }
    /// <summary>Always shown, whatever the setting.</summary>
    protected void KeepBar(bool keep) { if (keep == kept) return; kept = keep; if (keep) FullScreen(false); PlaceBar(); ShowBar(2000); }
    bool Fixed => before == null && (kept || Store.Settings.BarAlways);

    (bool Maximized, Rectangle Bounds)? before; // how the window was, while the page fills the screen
    protected bool WasMaximized => before?.Maximized ?? WindowState == FormWindowState.Maximized;
    protected Rectangle NormalBounds => before?.Bounds ?? (WindowState == FormWindowState.Normal ? Bounds : RestoreBounds);

    /// <summary>Gives the page the whole screen, as a video asks, or puts the window back. Never while the bar has to name another site.</summary>
    protected void FullScreen(bool on)
    {
        if (on == (before != null) || on && kept) return;
        if (on)
        {
            var screen = Screen.FromControl(this).Bounds;
            before = (WasMaximized, NormalBounds);
            strip.Visible = false;
            hot = pressed = 0;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            Bounds = screen;
        }
        else
        {
            var (maximized, bounds) = before!.Value;
            before = null;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = bounds;
            if (maximized) WindowState = FormWindowState.Maximized;
        }
        PlaceBar();
    }

    protected void RefreshBar() => strip.Invalidate();

    int BarHeight => LogicalToDeviceUnits(38);
    int ButtonWidth => LogicalToDeviceUnits(46);
    Rectangle BarBounds => new(0, 0, ClientSize.Width, BarHeight);

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public Color BarColor
    {
        get => bar;
        set { bar = value; BackColor = value; if (IsHandleCreated) Shell.SetCaption(Handle, bar); strip.Invalidate(); }
    }

    /// <summary>The name in bold, then what the page says it is showing.</summary>
    protected void SetHeading(string name, string detail = "") { this.name = name; this.detail = detail; strip.Invalidate(); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PlaceBar();
        Shell.SetCaption(Handle, bar);
        SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x37); // frame changed: ask for the client area again
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        PlaceBar();
    }

    protected override void OnActivated(EventArgs e) { base.OnActivated(e); active = true; strip.Invalidate(); }
    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); active = false; strip.Invalidate(); }
    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PlaceBar(); }

    void PlaceBar()
    {
        Padding = new Padding(0, Fixed ? BarHeight : 0, 0, 0);
        strip.Bounds = BarBounds;
        strip.Invalidate();
    }

    void OnSettings()
    {
        PlaceBar();
        if (Visible) ShowBar(2000);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        watch.Enabled = Visible;
        if (Visible) ShowBar(2000); // a glimpse on opening, so it is known to be there
    }

    void ShowBar(int milliseconds)
    {
        if (before != null) return;
        hideAt = Environment.TickCount64 + milliseconds;
        if (strip.Visible) return;
        strip.Visible = true;
        strip.BringToFront(); // over the page
    }

    /// <summary>The page takes every mouse message, so where the mouse is has to be asked.</summary>
    void Watch()
    {
        if (before != null || WindowState == FormWindowState.Minimized || Fixed && strip.Visible) return;
        var at = Cursor.Position;
        var ours = GetAncestor(WindowFromPoint(at), 2) == Handle;
        if (Store.Isolated && File.Exists(Path.Combine(Store.Dir, "cursor.txt"))) // tests, without taking the real mouse
        {
            var xy = File.ReadAllText(Path.Combine(Store.Dir, "cursor.txt")).Split(',');
            if (xy.Length < 2 || !int.TryParse(xy[0], out var cx) || !int.TryParse(xy[1], out var cy)) return;
            (at, ours) = (PointToScreen(new Point(cx, cy)), true);
        }
        var p = PointToClient(at);
        var inside = p.X >= 0 && p.X < ClientSize.Width && p.Y >= -LogicalToDeviceUnits(8);
        if (!strip.Visible)
        {
            // A short pause near the top, so crossing it on the way elsewhere does nothing. Below the very
            // edge the page may have buttons of its own, so there the pause is longer.
            near = ours && inside && p.Y < LogicalToDeviceUnits(20) && MouseButtons == MouseButtons.None ? near + 1 : 0;
            if (near >= (p.Y < LogicalToDeviceUnits(8) ? 2 : 4)) ShowBar(400);
            return;
        }
        near = 0;
        var overOther = !ours && inside && p.Y < ClientSize.Height && hot == Max; // the snap layouts menu
        if (ours && inside && p.Y < BarHeight + LogicalToDeviceUnits(6) || overOther || MouseButtons != MouseButtons.None && Capture) ShowBar(400);
        else if (Environment.TickCount64 > hideAt) { strip.Visible = false; hot = pressed = 0; }
    }

    protected override void Dispose(bool disposing) { if (disposing) { watch.Dispose(); Store.SettingsChanged -= OnSettings; } base.Dispose(disposing); }

    void PaintBar(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        var ink = Light(bar) ? Color.Black : Color.White;
        var text = active ? ink : Mix(ink, bar, .45f);
        using (var back = new SolidBrush(bar)) g.FillRectangle(back, BarBounds);

        int pad = LogicalToDeviceUnits(12), size = LogicalToDeviceUnits(18);
        if (Icon != null)
        {
            using var small = new Icon(Icon, size, size);
            g.DrawIcon(small, new Rectangle(pad, (BarHeight - size) / 2, size, size));
        }
        using var bold = new Font("Bahnschrift", LogicalToDeviceUnits(14), FontStyle.Bold, GraphicsUnit.Pixel);
        using var plain = new Font("Segoe UI", LogicalToDeviceUnits(13), GraphicsUnit.Pixel);
        const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        int x = pad + size + LogicalToDeviceUnits(9), end = ClientSize.Width - (ExtraGlyph == null ? 3 : 4) * ButtonWidth - pad;
        TextRenderer.DrawText(g, name, bold, Rectangle.FromLTRB(x, 0, Math.Max(x, end), BarHeight), text, flags);
        x += TextRenderer.MeasureText(g, name, bold, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width + LogicalToDeviceUnits(10);
        if (detail != "" && x < end) TextRenderer.DrawText(g, detail, plain, Rectangle.FromLTRB(x, 0, end, BarHeight), Mix(text, bar, .3f), flags);

        using var glyphs = new Font("Segoe Fluent Icons", LogicalToDeviceUnits(10), GraphicsUnit.Pixel);
        using var larger = new Font("Segoe Fluent Icons", LogicalToDeviceUnits(15), GraphicsUnit.Pixel);
        if (ExtraGlyph is { } extra) Button(Extra, extra);
        Button(Min, "\uE921");
        Button(Max, WindowState == FormWindowState.Maximized ? "\uE923" : "\uE922");
        Button(CloseHit, "\uE8BB");

        void Button(int hit, string glyph)
        {
            var r = ButtonBounds(hit);
            var on = hot == hit;
            var fill = !on ? bar : hit == CloseHit ? Color.FromArgb(0xC4, 0x2B, 0x1C) : Mix(bar, ink, pressed == hit ? .22f : .14f);
            if (on) { using var b = new SolidBrush(fill); g.FillRectangle(b, r); }
            TextRenderer.DrawText(g, glyph, hit == Extra ? larger : glyphs, r, on && hit == CloseHit ? Color.White : text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    Rectangle ButtonBounds(int hit) => new(ClientSize.Width - ButtonWidth * (hit == CloseHit ? 1 : hit == Max ? 2 : hit == Min ? 3 : 4), 0, ButtonWidth, BarHeight);

    int Hit(Point p)
    {
        if (!strip.Visible || p.Y < 0 || p.Y >= BarHeight) return Client;
        if (WindowState != FormWindowState.Maximized)
        {
            var edge = LogicalToDeviceUnits(5);
            if (p.Y < edge) return p.X < edge ? TopLeft : p.X >= ClientSize.Width - edge ? TopRight : TopEdge;
        }
        foreach (var b in new[] { CloseHit, Max, Min, Extra }) if ((b != Extra || ExtraGlyph != null) &&  ButtonBounds(b).Contains(p)) return b;
        return Caption;
    }

    void Hot(int hit) { if (hot == hit) return; hot = hit; strip.Invalidate(); }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case NcCalcSize when m.WParam != 0:
                // Keep the side and bottom borders Windows wants; take the title bar back.
                var top = Marshal.ReadInt32(m.LParam, 4);
                base.WndProc(ref m);
                if (IsZoomed(Handle)) top += GetSystemMetricsForDpi(33, (uint)DeviceDpi) + GetSystemMetricsForDpi(92, (uint)DeviceDpi);
                Marshal.WriteInt32(m.LParam, 4, top);
                m.Result = 0;
                return;
            case NcHitTest:
                base.WndProc(ref m);
                if (m.Result == Client || m.Result == Caption)
                    m.Result = Hit(PointToClient(new Point((short)(long)m.LParam, (short)((long)m.LParam >> 16))));
                return;
            case NcMouseMove:
                Hot(IsButton((int)m.WParam) ? (int)m.WParam : 0);
                var track = new TrackInfo { Size = Marshal.SizeOf<TrackInfo>(), Flags = 0x12, Window = strip.Handle };
                TrackMouseEvent(ref track);
                break;
            case NcMouseLeave:
                pressed = 0;
                Hot(0);
                break;
            case NcLeftDown or NcLeftDouble when IsButton((int)m.WParam):
                pressed = (int)m.WParam;
                strip.Invalidate();
                return; // Windows would draw its own old buttons
            case NcLeftUp when IsButton((int)m.WParam):
                var clicked = pressed == (int)m.WParam;
                pressed = 0;
                Hot(0);
                if (clicked && (int)m.WParam == Extra) BeginInvoke(OnExtra);
                else if (clicked) PostMessage(Handle, SysCommand, (int)m.WParam == CloseHit ? 0xF060 : (int)m.WParam == Min ? 0xF020 : WindowState == FormWindowState.Maximized ? 0xF120 : 0xF030, 0);
                return;
        }
        base.WndProc(ref m);
    }

    static bool Light(Color c) => (.299 * c.R + .587 * c.G + .114 * c.B) > 150;
    static Color Mix(Color a, Color b, float t) => Color.FromArgb((int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));

    /// <summary>
    /// Takes the mouse for the bar and hands it to the window. Letting it fall through
    /// (HTTRANSPARENT) would not do: the page lies between the two and would get it.
    /// </summary>
    sealed class BarControl : Control
    {
        readonly ChromeForm form;
        public BarControl(ChromeForm form) { this.form = form; SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true); TabStop = false; }
        protected override void WndProc(ref Message m) 
        {
            if (m.Msg == NcHitTest) m.Result = form.Hit(form.PointToClient(new Point((short)(long)m.LParam, (short)((long)m.LParam >> 16))));
            else if (m.Msg is (>= NcMouseMove and <= 0xA9) or NcMouseLeave) m.Result = SendMessage(form.Handle, m.Msg, m.WParam, m.LParam);
            else base.WndProc(ref m);
        }
    }

    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [StructLayout(LayoutKind.Sequential)] struct TrackInfo { public int Size; public uint Flags; public IntPtr Window; public uint Hover; }
    [DllImport("user32.dll")] static extern bool TrackMouseEvent(ref TrackInfo info);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
}
