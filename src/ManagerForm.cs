using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MyPWAs;

/// <summary>Add, configure and remove PWAs. The page is manager.html; this is its other half.</summary>
sealed class ManagerForm : ChromeForm
{
    static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter() } };
    readonly Host host;
    readonly WebView2 web = new() { Dock = DockStyle.Fill };
    bool ready;

    public ManagerForm(Host host)
    {
        this.host = host;
        Text = "MyPWAs";
        SetHeading(Text);
        Icon = host.OwnIcon;
        MinimumSize = LogicalToDeviceUnits(new Size(380, 420));
        Size = Shell.FitScreen(LogicalToDeviceUnits(new Size(1020, 700)));
        StartPosition = FormStartPosition.CenterScreen;
        Tint(Color.FromArgb(0x3D, 0x48, 0x55));
        Controls.Add(web);
        host.Changed += Push;
        Load += (_, _) => Start();
        pulse.Tick += (_, _) => _ = Measure();
    }

    async void Start()
    {
        try
        {
            var env = await Browser.Get();
            if (IsDisposed) return;
            var options = env.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "_manager";
            await web.EnsureCoreWebView2Async(env, options);
            var core = web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Profile.PreferredColorScheme = Browser.Scheme;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            var loaded = false;
            core.NavigationStarting += (_, e) => { if (loaded) e.Cancel = true; loaded = true; }; // only ever this page
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WebMessageReceived += OnMessage;
            using var r = new StreamReader(typeof(ManagerForm).Assembly.GetManifestResourceStream("manager.html")!);
            using var icon = new StreamReader(typeof(ManagerForm).Assembly.GetManifestResourceStream("icon.svg")!);
            core.NavigateToString(r.ReadToEnd().Replace("<!--icon-->", icon.ReadToEnd()));
        }
        catch (ObjectDisposedException) { }
        catch (Exception e)
        {
            Browser.Reset();
            Log.Write("gestor: " + e);
            if (!IsDisposed) MessageBox.Show(this, L.T("Não foi possível abrir o gestor.", "Could not open the manager.") + "\n\n" + e.Message, Text);
        }
    }

    async void OnMessage(object? s, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            var m = doc.RootElement;
            var type = m.GetProperty("type").GetString();
            if (type == "ready") { ready = true; Push(); if (waiting is { } file) { waiting = null; Restore(file); } return; }
            if (type == "colour") { Tint(Color.FromArgb(m.GetProperty("r").GetByte(), m.GetProperty("g").GetByte(), m.GetProperty("b").GetByte())); return; }
            if (type == "add") { await Add(m.GetProperty("url").GetString()!); return; }

            if (type == "check") { await Updater.Check(false); return; }
            if (type == "update") { await Updater.Update(); return; }

            if (type == "repo") { Process.Start(new ProcessStartInfo(Updater.Page) { UseShellExecute = true }); return; }
            if (type == "setting") { Setting(m.GetProperty("key").GetString()!, m.GetProperty("value")); return; }
            if (type == "bitwarden") { await AddExtension(async () => await Extensions.GetBitwarden()); return; }
            if (type == "extensionFile") { PickExtension(); return; }
            if (type == "removeExtension")
            {
                if (Store.Extensions.Find(x => x.Key == m.GetProperty("key").GetString()) is { } gone) await host.RemoveExtension(gone);
                return;
            }
            if (type == "backup") { SaveBackup(); return; }
            if (type == "restore") { PickBackup(); return; }
            if (type == "restoreNow") { Restore(m.GetProperty("replace").GetBoolean()); return; }
            if (type == "restoreNot") { plan?.Dispose(); plan = null; return; }
            if (type == "restoreUndo") { Undo(); return; }
            if (type == "stats") { Watch(m.GetProperty("on").GetBoolean(), m.TryGetProperty("id", out var which) ? which.GetString() : null); return; }
            if (type == "order") { Store.Reorder([.. m.GetProperty("ids").EnumerateArray().Select(i => i.GetString() ?? "")]); Push(); return; }
            if (type == "clearAll") { await Clear(Store.Apps.ToList(), false); return; }

            var id = m.GetProperty("id").GetString();
            if (Store.Apps.Find(a => a.Id == id) is not { } app) return;
            switch (type)
            {
                case "open": host.Open(app); break;
                case "quit": host.Quit(app); break;
                case "sleep": host.Running(app)?.Sleep(); break;
                case "remove": host.Remove(app); break;
                case "extension": await host.UseExtension(app, m.GetProperty("key").GetString()!, m.GetProperty("value").GetBoolean()); break;
                case "share": host.Move(app, m.GetProperty("value").GetBoolean()); break;
                case "clear": await Clear([app], m.GetProperty("everything").GetBoolean()); break;
                case "rename": host.Rename(app, m.GetProperty("name").GetString()!); break;
                case "set":
                    var value = m.GetProperty("value");
                    switch (m.GetProperty("key").GetString())
                    {
                        case "onClose": app.OnClose = Enum.Parse<CloseAction>(value.GetString()!); break;
                        case "autoStart": app.AutoStart = value.GetBoolean(); break;
                        case "notifications": app.Notifications = value.GetBoolean(); break;
                        case "songs": app.Songs = value.GetBoolean(); break;
                        case "onTop": app.OnTop = value.GetBoolean(); break;
                        case "zoom": app.Zoom = Math.Clamp(value.GetInt32(), 50, 200); break;
                    }
                    host.Apply(app);
                    Store.Save();
                    Shell.SyncAutoStart();
                    Push();
                    break;
            }
        }
        catch (Exception x) { Log.Write("gestor: " + x); }
    }

    void Setting(string key, JsonElement value)
    {
        Store.Change(s =>
        {
            switch (key)
            {
                case "language": s.Language = value.GetString() is "pt" or "en" ? value.GetString()! : "auto"; break;
                case "theme": s.Theme = Enum.Parse<Theme>(value.GetString()!); break;
                case "barAlways": s.BarAlways = value.GetBoolean(); break;
                case "quiet": s.Quiet = value.GetBoolean(); break;
                case "autoUpdate": s.AutoUpdate = value.GetBoolean(); break;
            }
        });
        if (web.CoreWebView2 is { } core) core.Profile.PreferredColorScheme = Browser.Scheme;
    }

    Backup.Plan? plan; // read, and waiting for the answer
    string? waiting; // a file to show once the page is there

    void SaveBackup()
    {
        using var dialog = new SaveFileDialog { FileName = Backup.Name, Filter = L.T("Backup do MyPWAs", "MyPWAs backup") + " (*.json)|*.json", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Backup.Write(dialog.FileName);
            Send(new { notice = L.T($"Backup guardado com {Store.Apps.Count} apps, em {Path.GetFileName(dialog.FileName)}.", $"Backup saved with {Store.Apps.Count} apps, in {Path.GetFileName(dialog.FileName)}.") });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Send(new { notice = L.T("Não foi possível guardar: ", "Could not save: ") + e.Message }); }
    }

    void PickBackup()
    {
        using var dialog = new OpenFileDialog { Filter = L.T("Backup do MyPWAs", "MyPWAs backup") + " (*.json)|*.json", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
        if (dialog.ShowDialog(this) == DialogResult.OK) Restore(dialog.FileName);
    }

    /// <summary>Shows what a backup would change. Nothing changes until the answer.</summary>
    public void Restore(string file)
    {
        if (!ready) { waiting = file; return; }
        plan?.Dispose();
        plan = null;
        try
        {
            plan = Backup.Read(file);
            Send(new { restore = new { file = Path.GetFileName(file), made = plan.Made, apps = plan.Apps.Select(x => x.App.Name), fresh = plan.Apps.Count(x => x.Here == null), gone = plan.Gone.Select(a => a.Name), missing = plan.Missing } });
        }
        catch (Exception e) when (e is UserException or IOException or UnauthorizedAccessException) { Send(new { restore = (object?)null, notice = e.Message }); }
    }

    void Restore(bool replace)
    {
        if (plan is not { } chosen) return;
        plan = null;
        using (chosen)
        {
            try
            {
                Backup.Write(Backup.Before);
                var count = host.Restore(chosen, replace);
                Log.Write($"backup restaurado: {count} apps");
                Send(new { notice = L.T($"Feito: {count} apps restauradas. Entra de novo nas que pedirem login.", $"Done: {count} apps restored. Sign in again where asked."), undo = true });
            }
            catch (Exception e) { Log.Write("restaurar: " + e); Send(new { notice = L.T("Não foi possível restaurar: ", "Could not restore: ") + e.Message }); }
        }
    }

    void Undo()
    {
        try
        {
            using var old = Backup.Read(Backup.Before);
            host.Restore(old, true);
            Send(new { notice = L.T("Está como antes.", "Back as it was.") });
        }
        catch (Exception e) { Log.Write("desfazer: " + e.Message); Send(new { notice = L.T("Não foi possível desfazer: ", "Could not undo: ") + e.Message }); }
    }

    async void PickExtension()
    {
        using var dialog = new OpenFileDialog { Filter = L.T("Extensões", "Extensions") + " (*.zip, *.crx)|*.zip;*.crx" };
        if (dialog.ShowDialog(this) == DialogResult.OK) await AddExtension(() => Extensions.AddFile(dialog.FileName));
    }

    async Task AddExtension(Func<Task> add)
    {
        Send(new { notice = L.T("A instalar…", "Installing…"), busy = true });
        try
        {
            await add();
            host.ExtensionsChanged();
            Send(new { notice = L.T("Instalada. Liga-a na página de cada app que a deve usar.", "Installed. Turn it on in the page of each app that should use it.") });
        }
        catch (Exception e)
        {
            Log.Write("extensões: " + e);
            Send(new { notice = e is UserException ? e.Message : L.T("Não foi possível instalar. Confirma a ligação à internet.", "Could not install it. Check the internet connection.") });
        }
    }

    async Task Clear(List<PwaConfig> apps, bool everything)
    {
        try
        {
            foreach (var app in apps) await host.Clear(app, everything);
            Send(new { notice = everything ? L.T("Dados apagados.", "Data deleted.") : L.T("Cache limpa.", "Cache cleared.") });
        }
        catch (Exception e)
        {
            Log.Write("limpar: " + e);
            Send(new { notice = L.T("Não foi possível limpar: ", "Could not clear: ") + e.Message });
        }
    }

    async Task Add(string text)
    {
        if (!text.Contains("://")) text = "https://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            Send(new { error = L.T("Isso não parece um endereço. Tem de ser algo como https://app.exemplo.pt.", "That does not look like an address. It should be something like https://app.example.com.") });
            return;
        }
        try { var app = await host.Add(uri); Push(app.Id); }
        catch (Exception e) { Log.Write("adicionar: " + e); Send(new { error = L.T("Não foi possível adicionar a app: ", "Could not add the app: ") + e.Message }); }
    }

    readonly Meter meter = new();
    readonly System.Windows.Forms.Timer pulse = new() { Interval = 2000 };
    string? examined; // the app whose insides are on show
    bool measuring;

    /// <summary>Measures only while the numbers are on screen.</summary>
    void Watch(bool on, string? id)
    {
        examined = id;
        pulse.Enabled = on;
        if (on) _ = Measure();
    }

    async Task Measure()
    {
        if (measuring || !Visible || WindowState == FormWindowState.Minimized || web.CoreWebView2 is not { } core) return;
        measuring = true;
        try
        {
            host.Clock();
            var apps = Store.Apps.ToList();
            var frames = new Dictionary<uint, string> { [core.FrameId] = "" };
            foreach (var a in apps) foreach (var f in host.Running(a)?.Frames() ?? []) frames[f] = a.Id;
            if (meter.Stale) { await meter.Read(frames); await Task.Delay(500); }
            var readings = await meter.Read(frames);
            var disk = await meter.Disk([.. apps.Select(a => a.Profile).Distinct()]);
            var insides = apps.Find(a => a.Id == examined) is { } one && host.Running(one) is { } w ? await w.Insides() : null;
            var pc = new Microsoft.VisualBasic.Devices.ComputerInfo();
            Send(new
            {
                stats = new
                {
                    since = Lifetimes.Since,
                    up = (DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds,
                    ram = pc.TotalPhysicalMemory,
                    free = pc.AvailablePhysicalMemory,
                    cores = Environment.ProcessorCount,
                    engine = core.Environment.BrowserVersionString,
                    processes = readings,
                    examined,
                    common = apps.Find(a => a.Shared) is { } shared ? disk[shared.Profile] : 0,
                    insides,
                    apps = apps.Select(a =>
                    {
                        var r = host.Running(a);
                        return new { a.Id, on = r == null ? (double?)null : (DateTime.UtcNow - r.Since).TotalSeconds, canSleep = r?.CanSleep ?? false, playing = r?.Playing?.Title, disk = a.Shared ? (long?)null : disk[a.Profile], life = Lifetimes.Of(a.Id) };
                    }),
                },
            });
        }
        catch (Exception e) { Log.Write("estatísticas: " + e.Message); }
        finally { measuring = false; }
    }

    void Push() => Push(null);

    void Push(string? added) => Send(new
    {
        added,
        version = Installer.Version,
        language = L.Portuguese ? "pt" : "en",
        settings = Store.Settings,
        extensions = Store.Extensions.Select(e => new { e.Key, e.Name, e.Version }),
        update = new { state = Updater.State, version = Updater.Latest, problem = Updater.Error },
        apps = Store.Apps.Select(a =>
        {
            var (state, badge) = host.StateOf(a);
            return new { a.Id, a.Name, a.Url, a.OnClose, a.AutoStart, a.Notifications, a.Songs, a.OnTop, a.Zoom, a.Shared, extensions = a.Uses, state, badge, icon = Picture(a) };
        }),
    });

    static string Picture(PwaConfig app)
    {
        try { return "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(Path.ChangeExtension(app.IconPath, ".png"))); }
        catch (IOException) { return ""; }
    }

    void Send(object message)
    {
        if (ready && !IsDisposed) web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(message, Json));
    }

    /// <summary>The title bar takes the page's colour, so the window reads as one surface.</summary>
    void Tint(Color colour)
    {
        BarColor = colour;
        web.DefaultBackgroundColor = colour;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Shell.SetManagerIdentity(Handle); }

    protected override void OnFormClosed(FormClosedEventArgs e) { host.Changed -= Push; pulse.Dispose(); plan?.Dispose(); base.OnFormClosed(e); }
}
