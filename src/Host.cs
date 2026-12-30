using System.IO.Pipes;

namespace MyPWAs;

/// <summary>The single process behind every app.</summary>
sealed class Host : ApplicationContext
{
    readonly Dictionary<string, AppWindow> windows = [];
    readonly NotifyIcon tray;
    readonly Control ui = new();
    readonly System.Windows.Forms.Timer updates = new() { Interval = 20_000 };
    readonly System.Windows.Forms.Timer clock = new() { Interval = 30_000 };
    long clocked = Environment.TickCount64;
    int ticks;
    ManagerForm? manager;

    public Icon OwnIcon { get; }
    /// <summary>The list of apps, or the state of one, is different.</summary>
    public event Action? Changed;

    public Host(string command)
    {
        _ = ui.Handle;
        using (var ico = typeof(Host).Assembly.GetManifestResourceStream("app.ico")!) OwnIcon = new Icon(ico);
        Extensions.ApplyPending();
        Shell.RegisterAll();
        Updater.CleanUp();
        Toasts.CleanUp();
        Updater.Changed += () => { Changed?.Invoke(); AnnounceUpdate(); };
        if (Store.Settings.Announced == Installer.Version) Toasts.Remove(Shell.ManagerAumid, "update", "update"); // done
        updates.Tick += (_, _) => { updates.Interval = 12 * 60 * 60 * 1000; if (Store.Settings.AutoUpdate) { _ = Updater.Check(true); _ = UpdateExtensions(); } };
        Store.SettingsChanged += () => Changed?.Invoke();
        updates.Enabled = !Store.Isolated;
        Lifetimes.Load();
        clock.Tick += (_, _) => Clock();
        clock.Start();

        var menu = new ContextMenuStrip();
        menu.Opening += (_, e) => { FillMenu(menu); e.Cancel = false; };
        tray = new NotifyIcon { Text = "MyPWAs", Icon = new Icon(OwnIcon, SystemInformation.SmallIconSize), ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) Manage(); };

        _ = Listen();
        ui.BeginInvoke(() => Run(command));
    }

    void Run(string command)
    {
        var parts = command.Split(' ', 2);
        switch (parts[0])
        {
            case "open" when Store.Apps.Find(a => a.Id == parts[1]) is { } app: Open(app); break;
            case "shortcut" when parts[1].Split(' ') is [var n, var id] && int.TryParse(n, out var at) && Store.Apps.Find(a => a.Id == id) is { } app:
                if (at >= 0 && at < app.Shortcuts.Count) Window(app).Go(app.Shortcuts[at].Url); else Open(app);
                break;
            case "add" when Uri.TryCreate(parts[1], UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https": _ = AddAndOpen(uri); break;
            case "backup": try { Backup.Write(parts[1]); Log.Write("backup guardado"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("backup: " + e.Message); } break;
            case "restore": Manage(); manager!.Restore(parts[1]); break; // shows what is in it and asks
            case "extension": _ = AddExtension(parts[1]); break;
            case "autostart": AutoStart(); break;
            case "installed": AutoStart(); Manage(); break;
            case "quit": Exit(); break;
            default: Manage(); break;
        }
    }

    /// <summary>Tells once about each new version, unless the panel is in front, which shows it.</summary>
    void AnnounceUpdate()
    {
        if (Updater.State != "available" || Updater.Latest == Store.Settings.Announced || Store.Settings.Quiet) return;
        Store.Announce(Updater.Latest);
        if (manager is { IsDisposed: false } && Form.ActiveForm == manager) return;
        var notice = new Notice($"MyPWAs {Updater.Latest}", L.T("Há uma versão nova. As apps abertas fecham durante a atualização.", "There is a new version. Open apps close during the update."), "update")
        {
            Actions = [("update", L.T("Atualizar", "Update")), ("later", L.T("Agora não", "Not now"))],
        };
        Toasts.Show(Shell.ManagerAumid, "MyPWAs", notice, "update", action => ui.BeginInvoke(async () =>
        {
            if (action == "later") return;
            if (action == "update") await Updater.Update();
            if (action == "" || Updater.Error != "") Manage(); // the panel says what is new, or what went wrong
        }));
    }

    async Task AddExtension(string file)
    {
        try { await Extensions.AddFile(file); Changed?.Invoke(); } catch (Exception e) { Log.Write("extensões: " + e.Message); }
    }

    /// <summary>Adds the time gone by to each app that is running.</summary>
    public void Clock()
    {
        var passed = Environment.TickCount64 - clocked;
        clocked += passed;
        if (passed < 90_000) // more means the computer slept
            foreach (var (id, w) in windows)
                Lifetimes.Count(id, l => { l.On += passed / 1000.0; if (w.Visible) l.Seen += passed / 1000.0; });
        if (++ticks % 10 == 0) Lifetimes.Save();
    }

    public AppWindow? Running(PwaConfig app) => windows.GetValueOrDefault(app.Id);

    void AutoStart() { foreach (var a in Store.Apps.Where(a => a.AutoStart)) Window(a).StartHidden(); }

    async Task AddAndOpen(Uri uri)
    {
        try { Open(await Add(uri)); } catch (Exception e) { Log.Write("adicionar: " + e); }
    }

    void FillMenu(ContextMenuStrip menu)
    {
        menu.Items.Clear();
        foreach (var app in Store.Apps) menu.Items.Add(app.Name.Replace("&", "&&"), null, (_, _) => Open(app));
        if (Store.Apps.Count > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(L.T("Gerir apps…", "Manage apps…"), null, (_, _) => Manage());
        menu.Items.Add(L.T("Sair de tudo", "Quit everything"), null, (_, _) => Exit());
    }

    public void Open(PwaConfig app) => Window(app).Reveal();

    AppWindow Window(PwaConfig app)
    {
        if (windows.TryGetValue(app.Id, out var w)) return w;
        w = new AppWindow(app);
        w.Changed += () => Changed?.Invoke();
        w.FormClosed += (_, _) => { windows.Remove(app.Id); Changed?.Invoke(); };
        windows[app.Id] = w;
        Lifetimes.Count(app.Id, l => l.Opens++);
        Changed?.Invoke();
        return w;
    }

    public async Task<PwaConfig> Add(Uri uri)
    {
        var (name, url, icon) = await Manifest.Read(uri);
        var app = new PwaConfig { Id = Store.NewId(name), Name = name, Url = url };
        using (var picture = icon ?? Icons.Letter(name)) Icons.Save(app, picture);
        Store.Apps.Add(app);
        Store.Save();
        Shell.Register(app);
        Changed?.Invoke();
        return app;
    }

    /// <summary>Brings back a backup: only the apps missing here, or everything as it was.</summary>
    public int Restore(Backup.Plan plan, bool replace)
    {
        if (replace || !Store.Apps.Any(a => a.Shared)) Share(plan.Shared);
        if (replace) foreach (var gone in plan.Gone) Remove(gone); // their sign-ins stay on disk
        var count = 0;
        foreach (var (app, icon, here) in plan.Apps)
        {
            if (here != null)
            {
                if (!replace) continue;
                Rename(here, app.Name);
                (here.Url, here.OnClose, here.AutoStart, here.Notifications, here.Songs, here.OnTop, here.Zoom) = (app.Url, app.OnClose, app.AutoStart, app.Notifications, app.Songs, app.OnTop, app.Zoom);
                Move(here, app.Shared);
                if (!here.Extensions.ToHashSet().SetEquals(app.Extensions))
                {
                    here.Extensions = app.Extensions;
                    if (windows.TryGetValue(here.Id, out var w)) _ = w.SyncExtensions();
                }
                Apply(here);
            }
            else
            {
                try { using var picture = icon ?? Icons.Letter(app.Name); Icons.Save(app, picture); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"restaurar {app.Id}: {e.Message}"); continue; }
                Store.Apps.Add(app);
                Shell.Register(app);
            }
            count++;
        }
        if (replace) Store.Reorder([.. plan.Apps.Select(x => x.App.Id)]); else Store.Save();
        if (replace) Store.Change(plan.Settings);
        Shell.SyncAutoStart();
        Changed?.Invoke();
        return count;
    }

    public (string State, int Badge) StateOf(PwaConfig app) => windows.TryGetValue(app.Id, out var w) ? (w.State, w.Badge) : ("off", 0);

    public void Apply(PwaConfig app) { if (windows.TryGetValue(app.Id, out var w)) w.Apply(); }

    static async Task UpdateExtensions()
    {
        if (!Store.Extensions.Any(e => e.Key == Extensions.Bitwarden)) return;
        try { await Extensions.GetBitwarden(); } catch (Exception e) { Log.Write("extensões: " + e.Message); }
    }

    public void ExtensionsChanged() => Changed?.Invoke();

    public async Task UseExtension(PwaConfig app, string key, bool use)
    {
        var keys = app.Uses.Where(k => k != key).ToList();
        if (use && Store.Extensions.Any(e => e.Key == key)) keys.Add(key);
        if (app.Shared) { Share(keys); Changed?.Invoke(); return; }
        app.Extensions = keys;
        Store.Save();
        Changed?.Invoke();
        if (windows.TryGetValue(app.Id, out var w)) await w.SyncExtensions();
    }

    /// <summary>Chooses the extensions of the shared profile, for every app in it.</summary>
    void Share(List<string> keys)
    {
        if (Store.Settings.SharedExtensions.ToHashSet().SetEquals(keys)) return;
        Store.Change(s => s.SharedExtensions = keys);
        foreach (var app in Store.Apps.Where(a => a.Shared)) if (windows.TryGetValue(app.Id, out var w)) _ = w.SyncExtensions();
    }

    /// <summary>Takes an app to the shared profile or back to its own. What it kept in the other stays there.</summary>
    public void Move(PwaConfig app, bool shared)
    {
        if (app.Shared == shared) return;
        // The first one in brings its extensions, which is most of the reason to go.
        if (shared && Store.Settings.SharedExtensions.Count == 0 && !Store.Apps.Any(a => a.Shared)) Store.Change(s => s.SharedExtensions = [.. app.Extensions]);
        windows.TryGetValue(app.Id, out var open);
        var visible = open?.Visible ?? false;
        open?.Quit(); // a window cannot change profile
        app.Shared = shared;
        Store.Save();
        if (visible) { Open(app); if (manager is { IsDisposed: false, Visible: true }) manager.Activate(); }
        else if (open != null) Window(app).StartHidden();
        Changed?.Invoke();
    }

    public async Task RemoveExtension(ExtensionInfo e)
    {
        var users = Store.Apps.Where(a => a.Uses.Contains(e.Key)).ToList();
        foreach (var app in Store.Apps) app.Extensions.Remove(e.Key); // before the windows look, or they would load it again
        if (Store.Settings.SharedExtensions.Contains(e.Key)) Store.Change(s => s.SharedExtensions.Remove(e.Key));
        foreach (var app in users)
        {
            if (windows.TryGetValue(app.Id, out var w)) await w.SyncExtensions(e);
        }
        Extensions.Remove(e);
        Changed?.Invoke();
    }

    public async Task Clear(PwaConfig app, bool everything)
    {
        await Browser.Clear(app, everything, ui.Handle);
        if (windows.TryGetValue(app.Id, out var w)) w.Reload();
    }

    public void Quit(PwaConfig app) { if (windows.TryGetValue(app.Id, out var w)) w.Quit(); }

    public void Rename(PwaConfig app, string name)
    {
        name = Manifest.Clean(name);
        if (name == "" || name == app.Name) return;
        Shell.Unregister(app); // the shortcut carries the name
        app.Name = name;
        Store.Save();
        Shell.Register(app);
        if (windows.TryGetValue(app.Id, out var w)) w.Renamed();
        Changed?.Invoke();
    }

    public void Remove(PwaConfig app)
    {
        Store.Apps.Remove(app);
        if (windows.TryGetValue(app.Id, out var w)) w.Quit();
        Store.Save();
        Lifetimes.Forget(app.Id);
        Shell.Unregister(app);
        app.DeleteIcons(app.Shortcuts);
        Shell.SyncAutoStart();
        Changed?.Invoke();
    }

    void Manage()
    {
        if (manager == null || manager.IsDisposed) manager = new ManagerForm(this);
        manager.Show();
        if (manager.WindowState == FormWindowState.Minimized) manager.WindowState = FormWindowState.Normal;
        manager.Activate();
        Shell.SetForegroundWindow(manager.Handle);
    }

    void Exit()
    {
        Clock();
        Lifetimes.Save();
        foreach (var w in windows.Values.ToList()) w.Quit();
        tray.Visible = false;
        tray.Dispose();
        ExitThread();
    }

    /// <summary>Commands from shortcuts, which start a second process that hands over and ends.</summary>
    async Task Listen()
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream("MyPWAs-" + Store.InstanceKey, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync();
                using var r = new StreamReader(pipe);
                using var limit = new CancellationTokenSource(5000); // whoever connects must speak
                if (await r.ReadLineAsync(limit.Token) is { } line) ui.BeginInvoke(() => Run(line));
            }
            catch (Exception e) when (e is IOException or OperationCanceledException) { Log.Write("pipe: " + e.Message); await Task.Delay(500); }
        }
    }
}
