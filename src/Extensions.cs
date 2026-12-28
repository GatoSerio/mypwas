using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace MyPWAs;

sealed class ExtensionInfo
{
    /// <summary>Folder name. It never changes, because the browser derives the extension's identity,
    /// and so its stored data, from the folder's path.</summary>
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Popup { get; set; } = "";
    /// <summary>The browser's id, known once it has been loaded.</summary>
    public string BrowserId { get; set; } = "";
}

/// <summary>Browser extensions: one library, and each app chooses which it uses.</summary>
static class Extensions
{
    public const string Bitwarden = "bitwarden";
    static readonly HttpClient Http = CreateHttp();
    static string Root => Path.Combine(Store.Dir, "extensions");
    static string Pending => Path.Combine(Root, ".pending");
    public static string Folder(ExtensionInfo e) => Path.Combine(Root, e.Key);

    static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 200_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MyPWAs");
        return http;
    }

    /// <summary>Puts downloaded updates in place. Only at the start, before any page has the files open.</summary>
    public static void ApplyPending()
    {
        if (!Directory.Exists(Pending)) return;
        foreach (var fresh in Directory.GetDirectories(Pending))
        {
            try
            {
                if (Store.Extensions.Find(e => e.Key == Path.GetFileName(fresh)) is not { } known) { Directory.Delete(fresh, true); continue; }
                var read = Read(fresh);
                Swap(fresh, Folder(known));
                (known.Name, known.Version, known.Popup) = (read.Name, read.Version, read.Popup);
                Log.Write($"extensão {known.Key} atualizada para {known.Version}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or UserException or JsonException) { Log.Write("extensões: " + e.Message); }
        }
        Store.SaveExtensions();
    }

    /// <summary>Adds a .zip or .crx file.</summary>
    public static async Task<ExtensionInfo> AddFile(string file, string? key = null)
    {
        var temp = Path.Combine(Root, ".new");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        try
        {
            var folder = await Unpack(file, temp);
            var info = Read(folder);
            info.Key = key ?? Store.NewId(info.Name, k => Store.Extensions.Any(e => e.Key == k) || Directory.Exists(Path.Combine(Root, k)));
            Swap(folder, Folder(info));
            Store.Extensions.Add(info);
            Store.SaveExtensions();
            Log.Write($"extensão {info.Key} {info.Version} instalada");
            return info;
        }
        finally { if (Directory.Exists(temp)) Directory.Delete(temp, true); }
    }

    /// <summary>
    /// Installs Bitwarden from its makers' releases, or fetches a newer version for the next start.
    /// Returns false when there is nothing newer.
    /// </summary>
    public static async Task<bool> GetBitwarden()
    {
        using var releases = JsonDocument.Parse(await Http.GetStringAsync("https://api.github.com/repos/bitwarden/clients/releases?per_page=60"));
        var release = releases.RootElement.EnumerateArray().FirstOrDefault(r => r.GetProperty("tag_name").GetString()!.StartsWith("browser-v") && !r.GetProperty("prerelease").GetBoolean() && !r.GetProperty("draft").GetBoolean());
        if (release.ValueKind != JsonValueKind.Object) throw new UserException(L.T("Não encontrei a versão atual do Bitwarden.", "Could not find the current version of Bitwarden."));
        var version = release.GetProperty("tag_name").GetString()!["browser-v".Length..];
        var known = Store.Extensions.Find(e => e.Key == Bitwarden);
        if (known != null && (!Version.TryParse(version, out var latest) || !Version.TryParse(known.Version, out var current) || latest <= current)) return false;

        var asset = release.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == $"bit-dist-edge-{version}.zip");
        var digest = asset.ValueKind == JsonValueKind.Object && asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
        if (digest?.StartsWith("sha256:") != true) throw new UserException(L.T("A versão atual do Bitwarden não traz o ficheiro esperado.", "The current version of Bitwarden lacks the expected file."));
        var bytes = await Http.GetByteArrayAsync(asset.GetProperty("browser_download_url").GetString());
        if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(digest[7..], StringComparison.OrdinalIgnoreCase)) throw new UserException(L.T("O ficheiro do Bitwarden chegou alterado e foi recusado.", "The Bitwarden file arrived altered and was refused."));

        Directory.CreateDirectory(Root);
        var file = Path.Combine(Root, ".download.zip");
        await File.WriteAllBytesAsync(file, bytes);
        try
        {
            if (known == null) { await AddFile(file, Bitwarden); return true; }
            var fresh = Path.Combine(Pending, Bitwarden);
            if (Directory.Exists(fresh)) Directory.Delete(fresh, true);
            Directory.CreateDirectory(fresh);
            await Unpack(file, fresh);
            return true;
        }
        finally { File.Delete(file); }
    }

    public static void Remove(ExtensionInfo e)
    {
        Store.Extensions.Remove(e);
        Store.SaveExtensions();
        Store.Save();
        try { if (Directory.Exists(Folder(e))) Directory.Delete(Folder(e), true); }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { Log.Write("extensões: " + x.Message); }
    }

    static readonly SemaphoreSlim Gate = new(1); // apps that share a profile may start together

    /// <summary>Makes a profile's extensions match what its app chose. Turned off, one keeps its data.</summary>
    public static async Task Sync(PwaConfig app, CoreWebView2Profile profile)
    {
        if (Store.Extensions.Count == 0) return;
        await Gate.WaitAsync();
        try { await Match(app, profile); } finally { Gate.Release(); }
    }

    static async Task Match(PwaConfig app, CoreWebView2Profile profile)
    {
        var loaded = await profile.GetBrowserExtensionsAsync();
        foreach (var e in Store.Extensions.ToList())
        {
            try
            {
                var wanted = app.Uses.Contains(e.Key);
                var there = loaded.FirstOrDefault(x => x.Id == e.BrowserId);
                if (there != null) { if (there.IsEnabled != wanted) await there.EnableAsync(wanted); }
                else if (wanted)
                {
                    var id = (await profile.AddBrowserExtensionAsync(Folder(e))).Id;
                    if (id != e.BrowserId) { e.BrowserId = id; Store.SaveExtensions(); }
                }
            }
            catch (Exception x) { Log.Write($"[{app.Id}] extensão {e.Key}: {x.Message}"); }
        }
    }

    public static async Task Unload(ExtensionInfo e, CoreWebView2Profile profile)
    {
        foreach (var x in await profile.GetBrowserExtensionsAsync()) if (x.Id == e.BrowserId) await x.RemoveAsync();
    }

    /// <summary>Unpacks and returns the folder that holds the manifest.</summary>
    static async Task<string> Unpack(string file, string to)
    {
        try
        {
            await using var stream = File.OpenRead(file);
            var head = new byte[12];
            if (await stream.ReadAtLeastAsync(head, 12, false) == 12 && head.AsSpan(0, 4).SequenceEqual("Cr24"u8))
                stream.Position = 12 + BitConverter.ToUInt32(head, 8); // a .crx is a zip after a signed header
            else stream.Position = 0;
            using var rest = new MemoryStream();
            await stream.CopyToAsync(rest);
            rest.Position = 0;
            await ZipFile.ExtractToDirectoryAsync(rest, to);
        }
        catch (InvalidDataException) { throw new UserException(L.T("Esse ficheiro não é uma extensão (.zip ou .crx).", "That file is not an extension (.zip or .crx).")); }
        if (File.Exists(Path.Combine(to, "manifest.json"))) return to;
        return Directory.GetDirectories(to).FirstOrDefault(d => File.Exists(Path.Combine(d, "manifest.json")))
            ?? throw new UserException(L.T("Esse ficheiro não é uma extensão para Chrome ou Edge.", "That file is not a Chrome or Edge extension."));
    }

    static ExtensionInfo Read(string folder)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "manifest.json")), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var m = doc.RootElement;
        string Text(JsonElement e, string key) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        var name = Text(m, "name");
        if (name.StartsWith("__MSG_"))
        {
            var messages = Path.Combine(folder, "_locales", Path.GetFileName(Text(m, "default_locale")), "messages.json");
            if (File.Exists(messages))
            {
                using var words = JsonDocument.Parse(File.ReadAllText(messages), new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var word = words.RootElement.EnumerateObject().FirstOrDefault(p => p.Name.Equals(name[6..^2], StringComparison.OrdinalIgnoreCase));
                if (word.Value.ValueKind == JsonValueKind.Object) name = Text(word.Value, "message");
            }
        }
        if (name == "") throw new UserException(L.T("A extensão não tem nome.", "The extension has no name."));
        var action = m.TryGetProperty("action", out var a) || m.TryGetProperty("browser_action", out a) ? a : default;
        return new() { Name = name, Version = Text(m, "version"), Popup = Text(action, "default_popup").TrimStart('/') };
    }

    static void Swap(string fresh, string to)
    {
        var old = to + ".old";
        if (Directory.Exists(old)) Directory.Delete(old, true);
        if (Directory.Exists(to)) Directory.Move(to, old);
        try { Directory.Move(fresh, to); }
        catch { if (Directory.Exists(old)) Directory.Move(old, to); throw; }
        if (Directory.Exists(old)) Directory.Delete(old, true);
    }
}

/// <summary>A failure whose message is written for the person.</summary>
sealed class UserException(string message) : Exception(message);
