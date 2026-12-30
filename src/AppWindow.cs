using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MyPWAs;

/// <summary>One PWA: its window, its tray icon and its browser profile.</summary>
sealed partial class AppWindow : ChromeForm
{
    static readonly string Notifications = ReadScript("notifications.js"), Bridge = ReadScript("bridge.js") + Notifications;

    readonly PwaConfig app;
    readonly NotifyIcon tray;
    WebView2 web = null!;
    bool exiting, muted, badgeFromPage, everShown, suspended;
    int badge;
    DateTime lastReload;

    public AppWindow(PwaConfig app)
    {
        this.app = app;
        Text = app.Name;
        Icon = new Icon(app.IconPath);
        SetHeading(app.Name);
        BarColor = Icons.Colour(app);
        MinimumSize = LogicalToDeviceUnits(new Size(320, 300));
        PlaceWindow();

        var menu = new ContextMenuStrip();
        menu.Opening += (_, e) => { FillMenu(menu); e.Cancel = false; };
        TopMost = app.OnTop;
        Store.SettingsChanged += OnSettings;
        tray = new NotifyIcon { Text = Short(app.Name), Icon = Icons.Tray(app, 0), ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            if (Visible && WindowState != FormWindowState.Minimized && ActiveForm == this) Close(); else Reveal();
        };
        songTimer.Tick += (_, _) => AnnounceSong();
        CreateWebView();
    }

    void FillMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        menu.Items.Add(L.T("Abrir", "Open"), null, (_, _) => Reveal()).Font = new Font(menu.Font, FontStyle.Bold);
        foreach (var s in app.Shortcuts) menu.Items.Add(s.Name.Replace("&", "&&"), null, (_, _) => Go(s.Url));
        if (app.Shortcuts.Count > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Recarregar", "Reload"), null, (_, _) => Reload());
        menu.Items.Add(new ToolStripMenuItem(L.T("Silenciar notificações", "Mute notifications"), null, (_, _) => muted = !muted) { Checked = muted });
        foreach (var e in Popups) menu.Items.Add(e.Name.Replace("&", "&&"), null, (_, _) => { Reveal(); OpenPopup(e); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Sair", "Quit"), null, (_, _) => Quit());
    }

    /// <summary>The extensions this app uses that have a window to open.</summary>
    List<ExtensionInfo> Popups => Store.Extensions.Where(e => e.Popup != "" && app.Uses.Contains(e.Key)).ToList();
    protected override string? ExtraGlyph => Popups.Count > 0 ? "\uEA86" : null;

    protected override void OnExtra()
    {
        var popups = Popups;
        if (popups.Count == 1) { OpenPopup(popups[0]); return; }
        var menu = new ContextMenuStrip();
        foreach (var e in popups) menu.Items.Add(e.Name.Replace("&", "&&"), null, (_, _) => OpenPopup(e));
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(ExtraCorner, ToolStripDropDownDirection.BelowLeft);
    }

    void OpenPopup(ExtensionInfo e) { if (e.BrowserId != "" && web.CoreWebView2 is { } core) new ExtensionPopup(this, app, e, ExtraCorner, core).Show(this); }

    /// <summary>After the choice of extensions changes.</summary>
    public async Task SyncExtensions(ExtensionInfo? removed = null)
    {
        if (web.CoreWebView2 is not { } core) return;
        if (removed != null) await Extensions.Unload(removed, core.Profile);
        await Extensions.Sync(app, core.Profile);
        RefreshBar();
        core.Reload(); // content scripts only reach pages loaded after them
    }

    public void Reload() => web.CoreWebView2?.Reload();

    /// <summary>The options that show at once in an open window.</summary>
    public void Apply()
    {
        TopMost = app.OnTop;
        foreach (var page in pages) page.TopMost = app.OnTop || page.Floating;
        if (web.CoreWebView2 is not { } core) return;
        web.ZoomFactor = app.Zoom / 100.0;
        _ = SyncPermission(core);
    }

    /// <summary>
    /// The permission is kept in the profile, the only place where a service worker looks for it, so it has
    /// to follow the option. Apps of one site in the shared profile have one between them.
    /// </summary>
    async Task SyncPermission(CoreWebView2 core)
    {
        try
        {
            var allowed = app.Notifications || app.Shared && Store.Apps.Any(a => a.Shared && a.Notifications && a.SameOrigin(app.Url));
            var saved = (await core.Profile.GetNonDefaultPermissionSettingsAsync()).FirstOrDefault(p => p.PermissionKind == CoreWebView2PermissionKind.Notifications && app.SameOrigin(p.PermissionOrigin))?.PermissionState;
            if (allowed ? saved != CoreWebView2PermissionState.Deny : saved == CoreWebView2PermissionState.Deny) return; // not asked yet, or already right
            await core.Profile.SetPermissionStateAsync(CoreWebView2PermissionKind.Notifications, new Uri(app.Url).GetLeftPart(UriPartial.Authority), allowed ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ArgumentException) { Log.Write($"[{app.Id}] permissão: {e.Message}"); }
    }

    /// <summary>
    /// Puts our script in the app's service worker each time it starts, before its own code. The worker waits
    /// for us, so it is let go whatever happens, and not held afterwards: watched, it would never rest.
    /// </summary>
    async Task WatchWorkers(CoreWebView2 core)
    {
        core.GetDevToolsProtocolEventReceiver("Target.attachedToTarget").DevToolsProtocolEventReceived += async (_, e) =>
        {
            try
            {
                using var doc = JsonDocument.Parse(e.ParameterObjectAsJson);
                var session = doc.RootElement.GetProperty("sessionId").GetString()!;
                var ours = app.SameOrigin(doc.RootElement.GetProperty("targetInfo").GetProperty("url").GetString());
                // It only answers once let go, but it is the first thing it does then.
                var added = ours ? core.CallDevToolsProtocolMethodForSessionAsync(session, "Runtime.evaluate", JsonSerializer.Serialize(new { expression = Notifications })) : Task.FromResult("");
                try
                {
                    await core.CallDevToolsProtocolMethodForSessionAsync(session, "Runtime.runIfWaitingForDebugger", "{}");
                    if (await Task.WhenAny(added, Task.Delay(5000)) == added && (await added).Contains("exceptionDetails")) Log.Write($"[{app.Id}] service worker: {await added}");
                }
                finally { await core.CallDevToolsProtocolMethodAsync("Target.detachFromTarget", JsonSerializer.Serialize(new { sessionId = session })); }
            }
            catch (Exception x) when (x is COMException or InvalidOperationException or JsonException or KeyNotFoundException or ArgumentException) { Log.Write($"[{app.Id}] service worker: {x.Message}"); }
        };
        await core.CallDevToolsProtocolMethodAsync("Target.setAutoAttach", """{"autoAttach":true,"waitForDebuggerOnStart":true,"flatten":true,"filter":[{"type":"service_worker"}]}""");
    }

    void OnSettings() { if (web.CoreWebView2 is { } core) core.Profile.PreferredColorScheme = Browser.Scheme; }

    /// <summary>Opened, hidden, suspended, or the unread count changed.</summary>
    public event Action? Changed;
    public int Badge => badge;
    /// <summary>When it started running, and whether music plays: a playing app is never put to sleep.</summary>
    public DateTime Since { get; } = DateTime.UtcNow;
    public Media? Playing => media is { Playing: true } ? media : null;
    public bool CanSleep => !Visible && !suspended && everLoaded && pages.Count == 0 && Playing == null;
    public void Sleep() { if (CanSleep) Suspend(); }
    bool everLoaded;

    /// <summary>The top frame of the app and of each window it opened.</summary>
    public IEnumerable<uint> Frames()
    {
        if (web.CoreWebView2 is { } core) yield return core.FrameId;
        foreach (var page in pages) if (page.Frame is { } id) yield return id;
    }

    /// <summary>What the page itself is made of. Null when it is asleep or does not answer.</summary>
    public async Task<JsonElement?> Insides()
    {
        if (suspended || !everLoaded || web.CoreWebView2 is not { } core) return null;
        try
        {
            var answer = Ask(core);
            if (await Task.WhenAny(answer, Task.Delay(1000)) != answer) return null;
            using var doc = JsonDocument.Parse(await answer);
            return doc.RootElement.GetProperty("metrics").Clone();
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or JsonException or KeyNotFoundException) { return null; }

        static async Task<string> Ask(CoreWebView2 core)
        {
            await core.CallDevToolsProtocolMethodAsync("Performance.enable", "{}");
            var metrics = await core.CallDevToolsProtocolMethodAsync("Performance.getMetrics", "{}");
            await core.CallDevToolsProtocolMethodAsync("Performance.disable", "{}");
            return metrics;
        }
    }

    public string State => Visible ? "open" : suspended ? "suspended" : "tray";

    public void StartHidden() => _ = web.Handle; // creates this window's handle too, without showing it

    public void Reveal()
    {
        if (!everShown && app.Maximized) WindowState = FormWindowState.Maximized;
        everShown = true;
        suspended = false;
        Show();
        web.Visible = true;
        Changed?.Invoke();
        if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
        Activate();
        Shell.SetForegroundWindow(Handle);
    }

    string? first; // the page to open with, instead of the app's start
    bool started;

    /// <summary>Opens the window on one of the app's pages.</summary>
    public void Go(string url)
    {
        if (!started) first = url;
        Reveal();
        if (started) web.CoreWebView2?.Navigate(url);
    }

    DateTime manifestRead;

    /// <summary>Takes the app's shortcuts from its manifest. Through the page, as it may need its sign-in.</summary>
    async Task ReadShortcuts(CoreWebView2 core)
    {
        if (DateTime.UtcNow - manifestRead < TimeSpan.FromHours(6) || !app.SameOrigin(core.Source)) return;
        manifestRead = DateTime.UtcNow;
        try
        {
            using var doc = JsonDocument.Parse(await core.CallDevToolsProtocolMethodAsync("Page.getAppManifest", "{}"));
            // A page without one, such as a sign-in, says nothing about the shortcuts: the next page may.
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.GetString() is not { Length: > 0 and < 1_000_000 } json || !Uri.TryCreate(doc.RootElement.GetProperty("url").GetString(), UriKind.Absolute, out var at)) { manifestRead = default; return; }
            var found = Manifest.Shortcuts(json, at, app);
            if (found.Select(s => (s.Name, s.Url, s.Picture)).SequenceEqual(app.Shortcuts.Select(s => (s.Name, s.Url, s.Picture)))) return;
            for (var i = 0; i < found.Count; i++)
            {
                var (data64, _) = await Pictures(found[i].Picture, "");
                if (data64 == "") continue;
                using var picture = Manifest.Decode(Convert.FromBase64String(data64));
                if (picture == null) continue;
                var name = $"{app.Id}-{Guid.NewGuid():N}.ico"; // a new name each time: Windows remembers icons by theirs
                found[i] = found[i] with { Icon = name };
                Icons.SaveIco(app.IconOf(found[i]), picture);
            }
            var old = app.Shortcuts;
            if (!Store.Apps.Contains(app)) old = found; // removed meanwhile
            else { app.Shortcuts = found; Store.Save(); Shell.SetJumpList(app); }
            app.DeleteIcons(old);
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or JsonException or KeyNotFoundException or FormatException or IOException or UnauthorizedAccessException or ArgumentException or ExternalException) { Log.Write($"[{app.Id}] atalhos: {e.Message}"); }
    }

    public void Quit() { exiting = true; Close(); }

    public void Renamed() { Text = app.Name; SetHeading(app.Name); tray.Text = Short(app.Name); }

    async void CreateWebView()
    {
        // Hiding the form is not enough: the page only learns it is hidden, and can only be
        // suspended, when the control itself is not visible.
        web = new WebView2 { Dock = DockStyle.Fill, Visible = Visible };
        started = false;
        Controls.Add(web);
        var current = web;
        try
        {
            var env = await Browser.Get();
            if (IsDisposed || current.IsDisposed) return;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = app.Profile;
            _ = current.Handle;
            await current.EnsureCoreWebView2Async(env, options);
            var core = current.CoreWebView2;
            core.Settings.IsPasswordAutosaveEnabled = true;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.Profile.PreferredColorScheme = Browser.Scheme;
            current.ZoomFactor = app.Zoom / 100.0;
            await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge);
            core.PermissionRequested += OnPermission;
            core.NotificationReceived += OnNotification;
            core.WebMessageReceived += OnMessage;
            core.NewWindowRequested += OnNewWindow;
            core.SourceChanged += (_, _) => OnTitle(core.DocumentTitle);
            core.DocumentTitleChanged += (_, _) => OnTitle(core.DocumentTitle);
            core.NavigationCompleted += (_, e) => { everLoaded = true; if (e.IsSuccess) _ = ReadShortcuts(core); };
            core.NavigationCompleted += (_, e) => Log.Write($"[{app.Id}] página {(e.IsSuccess ? "carregada" : "falhou: " + e.WebErrorStatus)}");
            core.WindowCloseRequested += (_, _) => Close();
            core.ContainsFullScreenElementChanged += (_, _) => FullScreen(core.ContainsFullScreenElement);
            core.ContentLoading += (_, _) => SetMedia(null); // another page, nothing playing yet
            core.ProcessFailed += OnProcessFailed;
            await Extensions.Sync(app, core.Profile);
            await SyncPermission(core);
            try { await WatchWorkers(core); } catch (Exception e) when (e is COMException or ArgumentException) { Log.Write($"[{app.Id}] service workers: {e.Message}"); }
            if (current.IsDisposed) return;
            core.Navigate(first ?? app.Url);
            (first, started) = (null, true);
        }
        catch (ObjectDisposedException) { }
        catch (Exception e)
        {
            Browser.Reset();
            Log.Write($"[{app.Id}] WebView2: {e}");
            if (!IsDisposed) MessageBox.Show(L.T($"Não foi possível abrir {app.Name}.", $"Could not open {app.Name}.") + "\n\n" + e.Message, "MyPWAs");
        }
    }

    internal async void OnPermission(object? s, CoreWebView2PermissionRequestedEventArgs e)
    {
        if (e.PermissionKind != CoreWebView2PermissionKind.Notifications || !app.SameOrigin(e.Uri)) return; // the usual prompt
        e.State = app.Notifications ? CoreWebView2PermissionState.Allow : CoreWebView2PermissionState.Deny;
        e.SavesInProfile = true; // for the service worker; SyncPermission keeps it as the option in the manager says
        e.Handled = true;
        // Saved before the page hears the answer: its service worker may notify at once.
        using var wait = e.GetDeferral();
        try { await ((CoreWebView2)s!).Profile.SetPermissionStateAsync(e.PermissionKind, new Uri(app.Url).GetLeftPart(UriPartial.Authority), e.State); }
        catch (Exception x) when (x is COMException or InvalidOperationException or ArgumentException) { Log.Write($"[{app.Id}] permissão: {x.Message}"); }
    }

    async void OnNotification(object? s, CoreWebView2NotificationReceivedEventArgs e)
    {
        e.Handled = true;
        if (Silenced) return;
        var n = e.Notification;
        var tag = n.Tag == "" ? Guid.NewGuid().ToString("N") : n.Tag;
        var closed = false;
        n.CloseRequested += (_, _) => { closed = true; Toasts.Remove(app, tag, "script"); };
        n.ReportShown(); // the engine only passes on a close from here on, and the pictures can take a while
        var (icon, image) = await Pictures(n.IconUri, n.BodyImageUri);
        if (closed || IsDisposed) return;
        var notice = new Notice(n.Title, n.Body, tag) { Silent = n.IsSilent, Stay = n.RequiresInteraction, Icon = icon, Image = image };
        Notify(notice, "script", _ => { Reveal(); n.ReportClicked(); }, n.ReportClosed);
    }

    readonly Dictionary<string, TaskCompletionSource<(string, string)>> pictures = [];

    /// <summary>Has the page fetch the pictures of a notification, as they may need its sign-in. Empty if it cannot, or takes too long.</summary>
    async Task<(string Icon, string Image)> Pictures(string icon, string image)
    {
        if (icon == "" && image == "" || suspended || web.CoreWebView2 is not { } core || !app.SameOrigin(core.Source)) return ("", "");
        var id = Guid.NewGuid().ToString("N");
        var answer = pictures[id] = new();
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "pictures", id, icon, image }));
        var done = await Task.WhenAny(answer.Task, Task.Delay(4000)) == answer.Task;
        pictures.Remove(id);
        return done ? await answer.Task : ("", "");
    }

    void OnMessage(object? s, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!app.SameOrigin(e.Source)) return;
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            if (m.ValueKind != JsonValueKind.Object || !m.TryGetProperty("type", out var type)) return;
            string Get(string key) => m.TryGetProperty(key, out var v) ? v.GetString() ?? "" : "";
            switch (type.GetString())
            {
                case "theme": BarColor = m.GetProperty("rgb") is var c && c.ValueKind == JsonValueKind.Array ? Color.FromArgb(c[0].GetByte(), c[1].GetByte(), c[2].GetByte()) : Icons.Colour(app); foreach (var page in pages) page.BarColor = BarColor; break;
                case "mini": mini = (new Size(m.GetProperty("width").GetInt32(), m.GetProperty("height").GetInt32()), Environment.TickCount64); break;
                case "media": SetMedia(m.GetProperty("active").GetBoolean() ? new Media(Line(Get("title")), Line(Get("artist")), Get("cover"), m.GetProperty("playing").GetBoolean(), m.GetProperty("previous").GetBoolean(), m.GetProperty("next").GetBoolean()) : null); break;
                case "badge": badgeFromPage = true; SetBadge(m.GetProperty("count").GetInt32()); break;
                case "notify":
                    var (scope, tag, url) = (Get("scope"), Get("tag"), Get("url"));
                    var buttons = m.GetProperty("actions").EnumerateArray().Select(a => (a.GetProperty("action").GetString() ?? "", a.GetProperty("title").GetString() ?? "")).ToList();
                    var notice = new Notice(Get("title"), Get("body"), tag) { Silent = m.GetProperty("silent").GetBoolean(), Stay = m.GetProperty("stay").GetBoolean(), Icon = Get("icon"), Image = Get("image"), Actions = buttons };
                    Notify(notice, "worker", action => Answer("click", action), () => Answer("close", ""));
                    void Answer(string what, string action) => OnNotice(what, scope, tag, action, url);
                    break;
                case "pictures": if (pictures.TryGetValue(Get("id"), out var asked)) asked.TrySetResult((Get("icon"), Get("image"))); break;
                case "unnotify": Toasts.Remove(app, Get("tag"), "worker"); break;
                case "open" when Environment.TickCount64 - noticeClicked < 10_000: Reveal(); OpenLink(Get("url")); break; // only because the user pressed a notification
            }
        }
        catch (Exception x) when (x is JsonException or InvalidOperationException or KeyNotFoundException or FormatException) { Log.Write($"[{app.Id}] mensagem inválida: {x.Message}"); }
    }

    long noticeClicked = -10_000;

    /// <summary>Tells the page what was done to a notification, for its service worker to decide what follows.</summary>
    void OnNotice(string what, string scope, string tag, string action, string url)
    {
        if (what == "click")
        {
            noticeClicked = Environment.TickCount64;
            if (action == "" || suspended) Reveal(); // a button, such as "mark as read", may not need the window
        }
        if (suspended || web.CoreWebView2 is not { } core || !app.SameOrigin(core.Source)) return;
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "notification", @event = what, scope, tag, action, url }));
    }

    void OpenLink(string url)
    {
        if (url == "" || web.CoreWebView2 is not { } core || url == core.Source) return;
        if (app.SameOrigin(url)) core.Navigate(url);
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https") OpenOutside(uri);
    }

    bool Silenced => muted || Store.Settings.Quiet || !app.Notifications;

    void Notify(Notice notice, string group, Action<string> clicked, Action closed)
    {
        if (Silenced) return;
        Lifetimes.Count(app.Id, l => l.Notifications++);
        Toasts.Show(app, notice, group, action => Later(() => clicked(action)), () => Later(closed));

        void Later(Action answer)
        {
            if (IsDisposed) return;
            BeginInvoke(() => { try { answer(); } catch (Exception e) { Log.Write($"[{app.Id}] resposta à notificação: {e.Message}"); } });
        }
    }

    internal void OnNewWindow(object? s, CoreWebView2NewWindowRequestedEventArgs e)
    {
        if (app.SameOrigin(e.Uri) || !Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto" or "tel")) { OpenPage(e); return; }
        e.Handled = true;
        if (e.IsUserInitiated) OpenOutside(uri);
    }

    void OpenOutside(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception x) { Log.Write($"[{app.Id}] link externo: {x.Message}"); }
    }

    readonly List<PageWindow> pages = [];
    (Size Size, long At)? mini; // the picture-in-picture window the page is asking for

    /// <summary>The page's own windows get ours, instead of WebView2's with its address bar.</summary>
    async void OpenPage(CoreWebView2NewWindowRequestedEventArgs e)
    {
        using var wait = e.GetDeferral();
        PageWindow? page = null;
        try
        {
            page = new PageWindow(this, app, e);
            pages.Add(page);
            page.FormClosed += (_, _) => pages.Remove(page);
            var core = await page.Start();
            if (IsDisposed || page.IsDisposed) { e.Handled = true; return; }
            e.NewWindow = core;
            e.Handled = true;
            // Asked for only now: the page's message and this event come by different ways.
            var small = !e.WindowFeatures.HasSize && mini is { } asked && Environment.TickCount64 - asked.At < 5000 ? asked.Size : (Size?)null;
            mini = null;
            page.Place(e.WindowFeatures, small);
            page.Show();
        }
        catch (Exception x)
        {
            // Not handled: WebView2 opens its own window, so the page still gets one.
            Log.Write($"[{app.Id}] janela da página: {x.Message}");
            if (page != null) { pages.Remove(page); page.Dispose(); }
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        foreach (var page in pages.ToArray()) page.Close();
        base.OnFormClosed(e);
    }

    void OnTitle(string title)
    {
        // On another site, such as a sign-in page, say which: the window has no address bar, and
        // the page's own title could claim to be anything.
        var elsewhere = Uri.TryCreate(web.CoreWebView2?.Source, UriKind.Absolute, out var at) && at.Scheme is "http" or "https" && !app.SameOrigin(at.AbsoluteUri);
        KeepBar(elsewhere);
        if (elsewhere) { Text = $"{app.Name} - {at!.IdnHost}"; SetHeading(app.Name, at.GetLeftPart(UriPartial.Scheme) + at.IdnHost); return; }
        if (title.Contains(ExtensionPopup.Mark)) return; // ours, gone in a moment
        Text = title == "" ? app.Name : title;
        SetHeading(app.Name, title.Contains(app.Name, StringComparison.OrdinalIgnoreCase) ? "" : TitleCount().Replace(title, "").Trim());
        if (!badgeFromPage) SetBadge(TitleCount().Match(title) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : 0);
    }

    void OnProcessFailed(object? s, CoreWebView2ProcessFailedEventArgs e)
    {
        Log.Write($"[{app.Id}] processo falhou: {e.ProcessFailedKind}");
        if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.BrowserProcessExited) Lifetimes.Count(app.Id, l => l.Crashes++);
        var again = DateTime.UtcNow - lastReload > TimeSpan.FromSeconds(10); // no crash loops
        switch (e.ProcessFailedKind)
        {
            case CoreWebView2ProcessFailedKind.RenderProcessExited when again:
                lastReload = DateTime.UtcNow;
                BeginInvoke(() => web.CoreWebView2?.Reload());
                break;
            case CoreWebView2ProcessFailedKind.BrowserProcessExited when again:
                lastReload = DateTime.UtcNow;
                BeginInvoke(() => { var old = web; Controls.Remove(old); old.Dispose(); CreateWebView(); });
                break;
        }
    }

    /// <summary>0 clears it, -1 is a dot without a number.</summary>
    void SetBadge(int count)
    {
        if (count == badge) return;
        badge = count;
        var old = tray.Icon;
        tray.Icon = Icons.Tray(app, count);
        old?.Dispose();
        tray.Text = Short(count > 0 ? $"{app.Name} ({count})" : app.Name);
        ApplyOverlay();
        Changed?.Invoke();
    }

    Media? media;
    MediaButtons? mediaButtons;
    readonly System.Windows.Forms.Timer songTimer = new() { Interval = 1500 };
    string announced = "";

    void SetMedia(Media? now)
    {
        media = now;
        if (Visible) (mediaButtons ??= new MediaButtons(Handle)).Show(media);
        // Title and artist can arrive one after the other: wait until they settle.
        songTimer.Stop();
        if (media is { Playing: true } m && m.Title != "" && m.Title + "\n" + m.Artist != announced) songTimer.Start();
    }

    async void AnnounceSong()
    {
        songTimer.Stop();
        if (media is not { Playing: true } m) return;
        Lifetimes.Count(app.Id, l => l.Songs++);
        announced = m.Title + "\n" + m.Artist;
        if (!app.Songs || muted || Store.Settings.Quiet || ActiveForm == this) return;
        var (cover, _) = await Pictures(m.Cover, "");
        if (IsDisposed || media is not { } now || now.Title != m.Title || now.Artist != m.Artist) return; // already another
        Toasts.Show(app, new Notice(m.Title, m.Artist, "song") { Silent = true, Icon = cover }, "song", _ => BeginInvoke(Reveal));
    }

    static string Line(string s) => string.Concat(s.Where(c => !char.IsControl(c))) is var t && t.Length > 200 ? t[..200] : t;

    void ApplyOverlay()
    {
        if (!Visible) return;
        using var icon = badge == 0 ? null : Icons.Overlay(badge);
        try { Shell.SetOverlay(Handle, icon, badge == 0 ? "" : L.T("Por ler", "Unread")); }
        catch (System.Runtime.InteropServices.COMException e) { Log.Write("overlay: " + e.Message); }
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Shell.SetWindowIdentity(Handle, app); }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg == TaskbarButtonCreated) // the button is new each time the window is shown
        {
            ApplyOverlay();
            mediaButtons?.Reset();
            if (media != null) SetMedia(media);
        }
        else if (m.Msg == MediaButtons.Command && MediaButtons.Action(m.WParam, media) is { } action)
            web.CoreWebView2?.PostWebMessageAsJson($$"""{"type":"media","action":"{{action}}"}""");
    }
    static readonly int TaskbarButtonCreated = RegisterWindowMessage("TaskbarButtonCreated");
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int RegisterWindowMessage(string name);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        SaveBounds();
        // A bare WM_CLOSE from another program arrives as TaskManagerClosing.
        if (!exiting && e.CloseReason is (CloseReason.UserClosing or CloseReason.TaskManagerClosing) && app.OnClose != CloseAction.Exit)
        {
            e.Cancel = true;
            web.Visible = false; // before Hide(): afterwards the control does not notice
            Hide();
            Changed?.Invoke();
            if (app.OnClose == CloseAction.Suspend && pages.Count == 0) Suspend(); // a mini player needs its app awake
        }
        base.OnFormClosing(e);
    }

    async void Suspend()
    {
        try { 
            if (web.CoreWebView2 is not { } core) return;
            var done = await core.TrySuspendAsync();
            Log.Write($"[{app.Id}] suspensa: {done}");
            suspended = done && !Visible;
            Changed?.Invoke();
        }
        catch (Exception e) { Log.Write($"[{app.Id}] suspender: {e.Message}"); }
    }

    void PlaceWindow()
    {
        Size = Shell.FitScreen(LogicalToDeviceUnits(new Size(1100, 800)));
        StartPosition = FormStartPosition.CenterScreen;
        if (app.Bounds is not [var x, var y, var w, var h]) return;
        var r = new Rectangle(x, y, w, h);
        if (!Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(Rectangle.Inflate(r, -40, -40)))) return; // that monitor is gone
        StartPosition = FormStartPosition.Manual;
        Bounds = r;
    }

    void SaveBounds()
    {
        if (!everShown || !Store.Apps.Contains(app)) return;
        var r = NormalBounds;
        app.Bounds = [r.X, r.Y, r.Width, r.Height];
        app.Maximized = WasMaximized;
        Store.Save();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) { songTimer.Dispose(); mediaButtons?.Dispose(); Store.SettingsChanged -= OnSettings; tray.Visible = false; tray.Dispose(); }
        base.Dispose(disposing);
    }

    static string Short(string s) => s.Length > 120 ? s[..120] : s;
    static string ReadScript(string name) { using var r = new StreamReader(typeof(AppWindow).Assembly.GetManifestResourceStream(name)!); return r.ReadToEnd(); }
    [GeneratedRegex(@"^\s*[\(\[](\d{1,6})\+?[\)\]]")] private static partial Regex TitleCount();
}
