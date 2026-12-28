using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MyPWAs;

/// <summary>The little window an extension opens from its button. Closes when it loses the focus.</summary>
sealed class ExtensionPopup : Form
{
    // To the extension, the popup is a window like any other, and so "the active tab" would be
    // the popup itself. In a browser it is the page behind, which is what it means to act on.
    const string Shim = """
        (() => {
          if (!globalThis.chrome?.tabs?.query) return;
          const real = chrome.tabs.query.bind(chrome.tabs), origin = %ORIGIN%;
          const query = async (q) => {
            if (!q?.active) return real(q ?? {});
            const pages = (await real({})).filter((t) => !t.url?.startsWith('chrome-extension:'));
            const page = pages.find((t) => t.url?.startsWith(origin)) ?? pages[0];
            return page ? [page] : [];
          };
          chrome.tabs.query = (q, done) => (done ? void query(q).then(done) : query(q));
        })();
        """;

    readonly WebView2 web = new() { Dock = DockStyle.Fill };

    public ExtensionPopup(AppWindow owner, PwaConfig app, ExtensionInfo extension, Point topRight)
    {
        Text = extension.Name;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = owner.TopMost;
        var area = Screen.FromControl(owner).WorkingArea;
        var scale = owner.DeviceDpi / 96f;
        Size = new Size(Math.Min((int)(400 * scale), area.Width), Math.Min((int)(600 * scale), area.Height));
        Location = new Point(Math.Clamp(topRight.X - Width, area.Left, area.Right - Width), Math.Clamp(topRight.Y, area.Top, area.Bottom - Height));
        Controls.Add(web);
        Load += async (_, _) => await Start(app, extension);
    }

    async Task Start(PwaConfig app, ExtensionInfo extension)
    {
        try
        {
            var env = await Browser.Get();
            if (IsDisposed) return;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = app.Id;
            await web.EnsureCoreWebView2Async(env, options);
            var core = web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Shim.Replace("%ORIGIN%", JsonSerializer.Serialize(new Uri(app.Url).GetLeftPart(UriPartial.Authority) + "/")));
            core.WindowCloseRequested += (_, _) => Close();
            core.NewWindowRequested += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return; // its own pages: a window
                e.Handled = true;
                if (e.IsUserInitiated) Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            };
            core.Navigate($"chrome-extension://{extension.BrowserId}/{extension.Popup}");
            web.Focus();
        }
        catch (ObjectDisposedException) { }
        catch (Exception e) { Log.Write($"[{app.Id}] extensão {extension.Key}: {e.Message}"); if (!IsDisposed) Close(); }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2;
        _ = DwmSetWindowAttribute(Handle, 33, ref round, 4);
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (!Disposing && !IsDisposed) BeginInvoke(Close); }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
