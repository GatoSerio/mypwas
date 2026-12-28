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
        Updater.Changed += () => Changed?.Invoke();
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
            case "add" when Uri.TryCreate(parts[1], UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https": _ = AddAndOpen(uri); break;
            case "extension": _ = AddExtension(parts[1]); break;
            case "autostart": AutoStart(); break;
            case "installed": AutoStart(); Manage(); break;
            case "quit": Exit(); break;
            default: Manage(); break;
        }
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
        app.Extensions.Remove(key);
        if (use && Store.Extensions.Any(e => e.Key == key)) app.Extensions.Add(key);
        Store.Save();
        Changed?.Invoke();
        if (windows.TryGetValue(app.Id, out var w)) await w.SyncExtensions();
    }

    public async Task RemoveExtension(ExtensionInfo e)
    {
        foreach (var app in Store.Apps.Where(a => a.Extensions.Contains(e.Key)).ToList())
        {
            app.Extensions.Remove(e.Key);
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
