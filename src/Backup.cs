using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MyPWAs;

/// <summary>
/// The list of apps and the settings, in one file. Sign-ins are not in it: Windows locks them to this
/// computer. A file can come from anywhere, so reading one trusts nothing it says.
/// </summary>
static partial class Backup
{
    const string Kind = "mypwas-backup";
    const int Newest = 1;
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Converters = { new JsonStringEnumConverter(allowIntegerValues: false) } };

    sealed record Contents(string? Format, int Version, DateTime Made, Preferences? Settings, List<Entry?>? Apps, List<Extra?>? Extensions, List<string?>? Shared);
    sealed record Preferences(string? Language, Theme Theme, bool BarAlways, bool Quiet);
    /// <param name="Icon">A PNG in base64.</param>
    sealed record Entry(string? Id, string? Name, string? Url, CloseAction OnClose, bool AutoStart, bool Notifications, bool Songs, bool OnTop, int Zoom, List<string?>? Extensions, string? Icon, bool Shared);
    sealed record Extra(string? Key, string? Name);

    /// <summary>A file read and checked, ready to use.</summary>
    /// <param name="Apps">Each app in the file, with its icon and the app it already is here, if any.</param>
    /// <param name="Shared">Extensions of the shared profile that are installed here.</param>
    /// <param name="Missing">Names of extensions its apps use and this computer lacks.</param>
    public sealed record Plan(DateTime Made, List<(PwaConfig App, Bitmap? Icon, PwaConfig? Here)> Apps, Action<Settings> Settings, List<string> Missing, List<string> Shared) : IDisposable
    {
        public List<PwaConfig> Gone => Store.Apps.Where(a => Apps.All(x => x.Here != a)).ToList();
        public void Dispose() { foreach (var (_, icon, _) in Apps) icon?.Dispose(); }
    }

    public static string Before => Path.Combine(Store.Dir, "before-restore.json");
    public static string Name => $"MyPWAs {DateTime.Now:yyyy-MM-dd}.json";

    public static void Write(string path)
    {
        var s = Store.Settings;
        var contents = new Contents(Kind, Newest, DateTime.UtcNow, new(s.Language, s.Theme, s.BarAlways, s.Quiet),
            [.. Store.Apps.Select(a => new Entry(a.Id, a.Name, a.Url, a.OnClose, a.AutoStart, a.Notifications, a.Songs, a.OnTop, a.Zoom, [.. a.Extensions], Icon(a), a.Shared))],
            [.. Store.Extensions.Select(e => new Extra(e.Key, e.Name))],
            [.. s.SharedExtensions]);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(contents, Json));
        File.Move(temp, path, true); // never half a file over a good one
    }

    static string? Icon(PwaConfig app)
    {
        try { return Convert.ToBase64String(File.ReadAllBytes(Path.ChangeExtension(app.IconPath, ".png"))); } catch (IOException) { return null; }
    }

    public static Plan Read(string path)
    {
        Contents? c;
        try
        {
            if (new FileInfo(path).Length > 50_000_000) throw new JsonException("too big");
            c = JsonSerializer.Deserialize<Contents>(File.ReadAllText(path), Json);
        }
        catch (JsonException e) { Log.Write("backup: " + e.Message); throw Wrong(); }
        if (c?.Format != Kind || c.Version < 1 || c.Apps == null) throw Wrong();
        if (c.Version > Newest) throw new UserException(L.T("Este backup é de uma versão mais recente do MyPWAs. Atualiza primeiro.", "This backup is from a newer MyPWAs. Update first."));

        var apps = new List<(PwaConfig App, Bitmap? Icon, PwaConfig? Here)>();
        foreach (var e in c.Apps.Take(200))
        {
            if (e == null || !Uri.TryCreate(e.Url, UriKind.Absolute, out var url) || url.Scheme is not ("http" or "https")) continue;
            var name = Manifest.Clean(e.Name ?? "") is { Length: > 0 } n ? n : url.Host;
            var app = new PwaConfig
            {
                Name = name, Url = url.AbsoluteUri, OnClose = e.OnClose, AutoStart = e.AutoStart, Notifications = e.Notifications, Songs = e.Songs, OnTop = e.OnTop,
                Zoom = Math.Clamp(e.Zoom, 50, 200),
                Shared = e.Shared, Extensions = Installed(e.Extensions),
            };
            if (apps.Any(x => x.App.Url == app.Url && x.App.Name == app.Name)) continue;
            // The same app: the same address, or the same id still on the same site.
            var free = Store.Apps.Where(a => apps.All(x => x.Here != a)).ToList();
            var here = free.Find(a => a.Url == app.Url && a.Id == e.Id) ?? free.Find(a => a.Url == app.Url) ?? free.Find(a => a.Id == e.Id && a.SameOrigin(app.Url));
            // Its old id brings back the sign-in, if this computer still has it. An id names folders, so only plain ones pass.
            bool Taken(string id) => Store.Apps.Any(a => a.Id == id) || apps.Any(x => x.App.Id == id);
            app.Id = here?.Id ?? (e.Id != null && PlainId().IsMatch(e.Id) && !Taken(e.Id) ? e.Id : Store.NewId(name, Taken));
            Bitmap? icon = null;
            if (here == null && e.Icon is { Length: < 4_000_000 }) try { icon = Manifest.Decode(Convert.FromBase64String(e.Icon)); } catch (FormatException) { }
            apps.Add((app, icon, here));
        }
        if (apps.Count == 0) throw new UserException(L.T("Este backup não tem apps.", "This backup has no apps."));

        var used = c.Apps.OfType<Entry>().SelectMany(e => e.Extensions ?? []).Concat(c.Shared ?? []).OfType<string>().ToHashSet();
        var missing = (c.Extensions ?? []).OfType<Extra>().Where(x => x.Key != null && used.Contains(x.Key) && Store.Extensions.All(e => e.Key != x.Key)).Select(x => Manifest.Clean(x.Name ?? x.Key!)).Distinct().Take(20).ToList();
        return new Plan(c.Made, apps, s =>
        {
            if (c.Settings is not { } p) return;
            s.Language = p.Language is "pt" or "en" ? p.Language : "auto";
            (s.Theme, s.BarAlways, s.Quiet) = (p.Theme, p.BarAlways, p.Quiet);
        }, missing, Installed(c.Shared));
    }

    static List<string> Installed(List<string?>? keys) => [.. (keys ?? []).OfType<string>().Distinct().Where(k => Store.Extensions.Any(x => x.Key == k))];

    static UserException Wrong() => new(L.T("Este ficheiro não é um backup do MyPWAs, ou está estragado.", "This file is not a MyPWAs backup, or it is damaged."));
    [GeneratedRegex("^[a-z0-9]{1,40}$")] private static partial Regex PlainId();
}
