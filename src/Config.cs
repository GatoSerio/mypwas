using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MyPWAs;

/// <summary>What closing the window does.</summary>
enum CloseAction
{
    Tray,    // keeps running, so it can still notify
    Suspend, // stays in the tray but frozen: little memory, no notifications
    Exit,
}

/// <summary>A page of the app that its manifest offers directly, such as "New message".</summary>
/// <param name="Picture">Where its icon came from.</param>
/// <param name="Icon">The file with it, in the icons folder. Empty when the app's own serves.</param>
sealed record Shortcut(string Name, string Url, string Picture, string Icon);

sealed class PwaConfig
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public CloseAction OnClose { get; set; } = CloseAction.Tray;
    public bool AutoStart { get; set; }
    public bool Notifications { get; set; } = true;
    /// <summary>Says which song starts while the window is not in front.</summary>
    public bool Songs { get; set; }
    public bool OnTop { get; set; }
    /// <summary>Per cent.</summary>
    public int Zoom { get; set; } = 100;
    /// <summary>Lives in the profile that several apps share, with one set of extensions, instead of its own.</summary>
    public bool Shared { get; set; }
    /// <summary>Keys of the extensions it uses in its own profile.</summary>
    public List<string> Extensions { get; set; } = [];
    /// <summary>Read from its manifest each time it opens.</summary>
    public List<Shortcut> Shortcuts { get; set; } = [];
    public string IconOf(Shortcut s) => s.Icon == "" ? IconPath : Path.Combine(Path.GetDirectoryName(IconPath)!, Path.GetFileName(s.Icon));
    public void DeleteIcons(List<Shortcut> of)
    {
        try { foreach (var s in of) if (s.Icon != "") File.Delete(IconOf(s)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write($"[{Id}] atalhos: {e.Message}"); }
    }
    public int[]? Bounds { get; set; }
    public bool Maximized { get; set; }

    /// <summary>The browser profile. Ids have no underscore, so none can be the shared one.</summary>
    [JsonIgnore] public string Profile => Shared ? "_common" : Id;
    /// <summary>Keys of the extensions it uses now, wherever it lives.</summary>
    [JsonIgnore] public List<string> Uses => Shared ? Store.Settings.SharedExtensions : Extensions;
    [JsonIgnore] public string IconPath => Path.Combine(Store.Dir, "icons", Id + ".ico");
    [JsonIgnore] public string Aumid => (Store.Isolated ? "MyPWAs.Test." : "MyPWAs.App.") + Id;

    public bool SameOrigin(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var a) && Uri.TryCreate(Url, UriKind.Absolute, out var b) &&
        a.GetLeftPart(UriPartial.Authority).Equals(b.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
}

enum Theme { Auto, Light, Dark }

sealed class Settings
{
    /// <summary>auto, pt or en.</summary>
    public string Language { get; set; } = "pt";
    public Theme Theme { get; set; }
    public bool BarAlways { get; set; }
    /// <summary>Do not disturb: no app notifies.</summary>
    public bool Quiet { get; set; }
    public bool AutoUpdate { get; set; } = true;
    /// <summary>The last new version there was a notification about.</summary>
    public string Announced { get; set; } = "";
    /// <summary>Keys of the extensions on in the shared profile.</summary>
    public List<string> SharedExtensions { get; set; } = [];
}

/// <summary>The interface's two languages, side by side where they are used.</summary>
static class L
{
    public static bool Portuguese => Store.Settings.Language switch
    {
        "pt" => true,
        "en" => false,
        _ => System.Globalization.CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "pt" || System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt",
    };
    public static string T(string pt, string en) => Portuguese ? pt : en;
}

static class Store
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static string Dir { get; private set; } = "";
    /// <summary>Running on another data folder (--data): no shortcuts and no start with Windows.</summary>
    public static bool Isolated { get; private set; }
    public static List<PwaConfig> Apps { get; private set; } = [];
    public static List<ExtensionInfo> Extensions { get; private set; } = [];
    public static Settings Settings { get; private set; } = new();
    public static event Action? SettingsChanged;
    public static string InstanceKey => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Dir.ToLowerInvariant())))[..16];

    static string File_ => Path.Combine(Dir, "apps.json");
    static string ExtensionsFile => Path.Combine(Dir, "extensions.json");
    static string SettingsFile => Path.Combine(Dir, "settings.json");

    public static void Init(string? dir)
    {
        Isolated = dir != null;
        Dir = Path.GetFullPath(dir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MyPWAs"));
        Directory.CreateDirectory(Path.Combine(Dir, "icons"));
    }

    public static void Load()
    {
        Apps = Read<List<PwaConfig>>(File_) ?? [];
        Settings = Read<Settings>(SettingsFile) ?? new();
        Extensions = Read<List<ExtensionInfo>>(ExtensionsFile) ?? [];
    }

    /// <summary>The installer's language, unless there is already something here to keep.</summary>
    public static void FirstLanguage(string? language)
    {
        if (language is "pt" or "en" && !File.Exists(SettingsFile) && !File.Exists(File_)) Change(s => s.Language = language);
    }

    static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json); }
        catch (JsonException e)
        {
            // Never overwrite a file that could not be read.
            File.Copy(path, path + ".bad", true);
            Log.Write($"{Path.GetFileName(path)} ilegível, copiado para .bad: {e.Message}");
            return null;
        }
    }

    /// <summary>The order on the shelf and in the tray menu. Apps not named go last, as they were.</summary>
    public static void Reorder(List<string> ids)
    {
        var sorted = Apps.OrderBy(a => ids.IndexOf(a.Id) is >= 0 and var at ? at : int.MaxValue).ToList();
        Apps.Clear();
        Apps.AddRange(sorted);
        Save();
    }

    public static void Save() => Write(File_, Apps);
    public static void SaveExtensions() => Write(ExtensionsFile, Extensions);

    public static void Change(Action<Settings> change)
    {
        change(Settings);
        Write(SettingsFile, Settings);
        SettingsChanged?.Invoke();
    }

    /// <summary>Not a choice of the user's, so nothing on the screen has to follow it.</summary>
    public static void Announce(string version) { Settings.Announced = version; Write(SettingsFile, Settings); }

    static void Write<T>(string path, T value)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, path, true);
    }

    public static string NewId(string name) => NewId(name, id => Apps.Any(a => a.Id == id));

    public static string NewId(string name, Func<string, bool> taken)
    {
        var slug = new string(name.ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(char.IsAsciiLetterOrDigit).Take(30).ToArray());
        if (slug == "") slug = "app";
        var id = slug;
        for (var i = 2; taken(id); i++) id = slug + i;
        return id;
    }
}

static class Log
{
    static readonly Lock Gate = new();
    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                var path = Path.Combine(Store.Dir, "log.txt");
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Move(path, path + ".old", true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {text}{Environment.NewLine}");
            }
        }
        catch (IOException) { }
    }
}
