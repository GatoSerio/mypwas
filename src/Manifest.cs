using System.Net;
using System.Text.Json;
using System.Globalization;
using System.Text.RegularExpressions;

namespace MyPWAs;

/// <summary>Reads name, start page and icon from the PWA's web manifest. Every part is optional.</summary>
static partial class Manifest
{
    static readonly HttpClient Http = new(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
    { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 10_000_000 };

    public static async Task<(string Name, string Url, Bitmap? Icon)> Read(Uri page)
    {
        var name = page.Host;
        var url = page.AbsoluteUri;
        var icons = new List<Uri>();
        try
        {
            using var response = await Http.GetAsync(page);
            var address = response.RequestMessage!.RequestUri!;
            var html = await response.Content.ReadAsStringAsync();
            if (html.Length > 500_000) html = html[..500_000];
            if (TitleTag().Match(html) is { Success: true } t) name = WebUtility.HtmlDecode(t.Groups[1].Value).Trim() is { Length: > 0 } s ? s : name;
            var links = LinkTag().Matches(html).Select(m => (Rel: Attr(m.Value, "rel"), Href: Attr(m.Value, "href"))).ToList();
            if (links.FirstOrDefault(l => l.Rel == "manifest").Href is { Length: > 0 } href)
            {
                var at = new Uri(address, href);
                try
                {
                    using var doc = JsonDocument.Parse(await Http.GetStringAsync(at));
                    var root = doc.RootElement;
                    name = Text(root, "short_name") ?? Text(root, "name") ?? name;
                    if (Text(root, "start_url") is { } start && Uri.TryCreate(at, start, out var su) && su.Scheme == page.Scheme && su.Authority == page.Authority) url = su.AbsoluteUri;
                    if (root.TryGetProperty("icons", out var list) && list.ValueKind == JsonValueKind.Array)
                        icons.AddRange(list.EnumerateArray()
                            .Where(i => Text(i, "src") != null)
                            .OrderBy(i => (Text(i, "purpose") ?? "any").Contains("any") ? 0 : 1)
                            .ThenBy(i => Math.Abs(Size(i) - 256))
                            .Select(i => new Uri(at, Text(i, "src")!)));
                }
                catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or UriFormatException) { Log.Write($"manifest {at.Host}: {e.Message}"); }
            }
            icons.AddRange(links.Where(l => l.Rel is "apple-touch-icon" or "icon" or "shortcut icon" && l.Href != "").OrderBy(l => l.Rel == "apple-touch-icon" ? 0 : 1).Select(l => new Uri(address, l.Href)));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException or InvalidOperationException or RegexMatchTimeoutException) { Log.Write($"{page.Host}: {e.Message}"); }
        icons.Add(new Uri(page, "/favicon.ico"));

        foreach (var icon in icons.Where(i => i.Scheme == "https" || i.Scheme == page.Scheme).Take(8))
        {
            try
            {
                var bytes = await Http.GetByteArrayAsync(icon);
                if (Decode(bytes) is { } picture) return (Named(), url, picture);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { } // missing: try the next
        }
        return (Named(), url, null);

        string Named() => Clean(name) is { Length: > 0 } s ? s : page.Host;
    }

    /// <summary>The shortcuts in a manifest, without their icon files. Only pages of the app's own site.</summary>
    public static List<Shortcut> Shortcuts(string json, Uri at, PwaConfig app)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("shortcuts", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        var found = new List<Shortcut>();
        foreach (var s in list.EnumerateArray())
        {
            var name = Clean(Text(s, "name") ?? Text(s, "short_name") ?? "");
            if (name == "" || Text(s, "url") is not { } to || !Uri.TryCreate(at, to, out var url) || !app.SameOrigin(url.AbsoluteUri)) continue;
            var picture = !s.TryGetProperty("icons", out var icons) || icons.ValueKind != JsonValueKind.Array ? null : icons.EnumerateArray()
                .Where(i => Text(i, "src") != null && Text(i, "type") != "image/svg+xml")
                .OrderBy(i => Math.Abs(Size(i) - 96))
                .Select(i => Uri.TryCreate(at, Text(i, "src")!, out var u) ? u.AbsoluteUri : null).FirstOrDefault(u => u is { Length: < 2000 });
            found.Add(new(name, url.AbsoluteUri, picture ?? "", ""));
            if (found.Count == 10) break; // about as many as Windows shows
        }
        return found;
    }

    /// <summary>A picture from outside. Null when it is not one we open, such as svg or webp, or is too big.</summary>
    public static Bitmap? Decode(byte[] bytes)
    {
        if (!Picture(bytes)) return null;
        try
        {
            using var ms = new MemoryStream(bytes);
            using var image = Image.FromStream(ms, false, false); // its size, before unpacking it
            return image.Width > 4096 || image.Height > 4096 ? null : new Bitmap(image);
        }
        catch (Exception e) when (e is ArgumentException or System.Runtime.InteropServices.ExternalException) { return null; }
    }

    /// <summary>The usual web formats only. Windows would also open older ones, long a source of holes.</summary>
    static bool Picture(ReadOnlySpan<byte> b) =>
        b.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47]) || b.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF]) || b.StartsWith("GIF8"u8) || b.StartsWith((ReadOnlySpan<byte>)[0, 0, 1, 0]);

    /// <summary>A name goes to menus, shortcuts and notifications: one short line, with nothing invisible in it.</summary>
    public static string Clean(string name)
    {
        var s = string.Concat(name.Where(c => char.GetUnicodeCategory(c) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator))).Trim();
        return s.Length > 60 ? s[..60].TrimEnd() : s;
    }

    static string? Text(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    static int Size(JsonElement icon) => int.TryParse((Text(icon, "sizes") ?? "").Split(' ')[^1].Split('x')[0], out var n) ? n : 0;

    static string Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\s{name}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).Trim();
    }

    [GeneratedRegex(@"<title[^>]*>([^<]*)</title>", RegexOptions.IgnoreCase, 1000)] private static partial Regex TitleTag();
    [GeneratedRegex(@"<link\s[^>]*>", RegexOptions.IgnoreCase, 1000)] private static partial Regex LinkTag();
}
