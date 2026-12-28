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
    // Apps may share a profile, and then every page of theirs is a tab here: a password must never
    // go to another app, so a page that cannot be told apart is no page at all.
    const string Shim = """
        (() => {
          if (!globalThis.chrome?.tabs?.query) return;
          const real = chrome.tabs.query.bind(chrome.tabs), behind = %BEHIND%, mark = %MARK%, shared = %SHARED%;
          const site = (u) => { try { return new URL(u).origin; } catch { return null; } };
          // Found once, while the page behind carries the mark. Two apps can be on the very same sign-in page.
          const only = (tabs) => (tabs.length === 1 || !shared ? tabs[0] : undefined);
          const look = async () => {
            for (let tries = 0; ; tries++) {
              const pages = (await real({})).filter((t) => !t.url?.startsWith('chrome-extension:'));
              const marked = pages.find((t) => t.title?.endsWith(mark));
              if (marked) return marked.id;
              // The mark may take a moment to arrive. Without the right to read titles it never does.
              if (shared && tries < 10 && pages.some((t) => t.title)) { await new Promise((r) => setTimeout(r, 50)); continue; }
              const same = pages.filter((t) => t.url === behind);
              const near = same.length ? same : pages.filter((t) => t.url && site(t.url) === site(behind));
              return (only(near) ?? (shared ? undefined : pages[0]))?.id;
            }
          };
          const found = look();
          void found.finally(() => globalThis.chrome.webview?.postMessage('found'));
          const query = async (q) => {
            if (!q?.active) return real(q ?? {});
            const id = await found;
            return id === undefined ? [] : (await real({})).filter((t) => t.id === id);
          };
          chrome.tabs.query = (q, done) => (done ? void query(q).then(done) : query(q));
        })();
        """;

    /// <summary>Ends the title of the page behind while the extension's window looks for it.</summary>
    public const string Mark = "\u2060mypwas:";
    readonly string mark = Mark + Guid.NewGuid().ToString("N");
    CoreWebView2? marked;

    readonly WebView2 web = new() { Dock = DockStyle.Fill };

    public ExtensionPopup(AppWindow owner, PwaConfig app, ExtensionInfo extension, Point topRight, CoreWebView2 behind)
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
        Load += async (_, _) => await Start(app, extension, behind);
    }

    async Task Start(PwaConfig app, ExtensionInfo extension, CoreWebView2 behind)
    {
        try
        {
            var env = await Browser.Get();
            if (IsDisposed) return;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = app.Profile;
            await web.EnsureCoreWebView2Async(env, options);
            var core = web.CoreWebView2;
            core.Settings.IsStatusBarEnabled = false;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Shim.Replace("%SHARED%", app.Shared ? "true" : "false").Replace("%BEHIND%", JsonSerializer.Serialize(behind.Source)).Replace("%MARK%", JsonSerializer.Serialize(mark)));
            core.WindowCloseRequested += (_, _) => Close();
            core.NewWindowRequested += (_, e) =>
            {
                if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return; // its own pages: a window
                e.Handled = true;
                if (e.IsUserInitiated) Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            };
            core.WebMessageReceived += (_, _) => Unmark();
            if (app.Shared)
            {
                marked = behind;
                await Task.WhenAny(behind.ExecuteScriptAsync($"document.title += {JsonSerializer.Serialize(mark)}"), Task.Delay(1000)); // a page that hangs must not hold it
                if (IsDisposed) { Unmark(); return; }
            }
            core.Navigate($"chrome-extension://{extension.BrowserId}/{extension.Popup}");
            web.Focus();
        }
        catch (ObjectDisposedException) { }
        catch (Exception e) { Log.Write($"[{app.Id}] extensão {extension.Key}: {e.Message}"); if (!IsDisposed) Close(); }
    }

    void Unmark()
    {
        if (marked is not { } page) return;
        marked = null;
        try { _ = page.ExecuteScriptAsync($"if (document.title.endsWith({JsonSerializer.Serialize(mark)})) document.title = document.title.slice(0, -{mark.Length})"); }
        catch (Exception e) when (e is COMException or InvalidOperationException or ObjectDisposedException) { } // the app closed meanwhile
    }

    protected override void OnFormClosed(FormClosedEventArgs e) { Unmark(); base.OnFormClosed(e); }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2;
        _ = DwmSetWindowAttribute(Handle, 33, ref round, 4);
    }

    protected override void OnDeactivate(EventArgs e) { base.OnDeactivate(e); if (!Disposing && !IsDisposed) BeginInvoke(Close); }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
