using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MyPWAs;

/// <summary>A window the app's page opened, such as a mini player. Looks like the app's own window, without an address bar.</summary>
sealed class PageWindow : ChromeForm
{
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    readonly AppWindow owner;
    readonly PwaConfig app;
    readonly string opener;

    public PageWindow(AppWindow owner, PwaConfig app, CoreWebView2NewWindowRequestedEventArgs e)
    {
        this.owner = owner;
        this.app = app;
        opener = e.OriginalSourceFrameInfo?.Source ?? "";
        Text = app.Name;
        Icon = new Icon(app.IconPath);
        SetHeading(app.Name);
        BarColor = owner.BarColor;
        MinimumSize = LogicalToDeviceUnits(new Size(200, 100));
        Controls.Add(web);
    }

    public uint? Frame => web.CoreWebView2?.FrameId;

    /// <summary>A picture-in-picture window, which stays above the others as in a browser.</summary>
    public bool Floating { get; private set; }

    /// <param name="mini">The size a picture-in-picture window asked for, empty if it left that open.</param>
    public void Place(CoreWebView2WindowFeatures asked, Size? mini)
    {
        Floating = mini != null;
        TopMost = app.OnTop || Floating;
        var area = Screen.FromControl(owner).WorkingArea;
        var scale = owner.DeviceDpi / 96.0 * app.Zoom / 100;
        double width = 1000, height = 720;
        if (asked.HasSize) (width, height) = (asked.Width, asked.Height);
        else if (mini is { } m) (width, height) = (m.Width > 0 ? m.Width : 400, m.Height > 0 ? m.Height : 300);
        var page = new Size((int)Math.Min(width * scale, area.Width), (int)Math.Min(height * scale, area.Height));

        StartPosition = FormStartPosition.Manual;
        _ = Handle;
        Size = new Size(Width + page.Width - ClientSize.Width, Height + page.Height - ClientSize.Height); // the borders come on top
        var gap = LogicalToDeviceUnits(16);
        var at = Floating ? new Point(area.Right - Width - gap, area.Bottom - Height - gap) : new Point(area.Left + (area.Width - Width) / 2, area.Top + (area.Height - Height) / 2);
        if (asked.HasPosition)
        {
            at = new Point((int)Math.Min(asked.Left * scale, 100000), (int)Math.Min(asked.Top * scale, 100000));
            area = Screen.FromPoint(at).WorkingArea;
        }
        Location = new Point(Math.Clamp(at.X, area.Left, Math.Max(area.Left, area.Right - Width)), Math.Clamp(at.Y, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    public async Task<CoreWebView2> Start()
    {
        var env = await Browser.Get();
        var options = env.CreateCoreWebView2ControllerOptions();
        options.ProfileName = app.Profile;
        await web.EnsureCoreWebView2Async(env, options);
        var core = web.CoreWebView2;
        core.Settings.IsStatusBarEnabled = false;
        core.Settings.AreHostObjectsAllowed = false;
        web.ZoomFactor = app.Zoom / 100.0;
        core.PermissionRequested += owner.OnPermission;
        core.NewWindowRequested += owner.OnNewWindow;
        core.SourceChanged += (_, _) => Retitle();
        core.DocumentTitleChanged += (_, _) => Retitle();
        core.WindowCloseRequested += (_, _) => Close();
        core.ContainsFullScreenElementChanged += (_, _) => FullScreen(core.ContainsFullScreenElement);
        core.ProcessFailed += (_, e) => { if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited) BeginInvoke(Close); };
        return core;
    }

    void Retitle()
    {
        if (web.CoreWebView2 is not { } core) return;
        // A blank page belongs to whoever opened it. Another site is always named, as in the app's window.
        var source = core.Source.StartsWith("about:", StringComparison.OrdinalIgnoreCase) ? opener : core.Source;
        var elsewhere = Uri.TryCreate(source, UriKind.Absolute, out var at) && at.Scheme is "http" or "https" && !app.SameOrigin(at.AbsoluteUri);
        KeepBar(elsewhere);
        if (elsewhere) { Text = $"{app.Name} - {at!.IdnHost}"; SetHeading(app.Name, at.GetLeftPart(UriPartial.Scheme) + at.IdnHost); return; }
        var title = core.DocumentTitle is "" or "about:blank" ? app.Name : core.DocumentTitle;
        Text = title;
        SetHeading(title);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Shell.SetWindowIdentity(Handle, app); }
}
