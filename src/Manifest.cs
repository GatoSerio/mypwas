using System.Net;
using System.Text.Json;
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
                    if (Text(root, "start_url") is { } start && Uri.TryCreate(at, start, out var su) && su.Authority == page.Authority) url = su.AbsoluteUri;
                    if (root.TryGetProperty("icons", out var list) && list.ValueKind == JsonValueKind.Array)
                        icons.AddRange(list.EnumerateArray()
                            .Where(i => Text(i, "src") != null)
                            .OrderBy(i => (Text(i, "purpose") ?? "any").Contains("any") ? 0 : 1)
                            .ThenBy(i => Math.Abs(Size(i) - 256))
                            .Select(i => new Uri(at, Text(i, "src")!)));
                }
                catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or UriFormatException) { Log.Write($"manifest {at}: {e.Message}"); }
            }
            icons.AddRange(links.Where(l => l.Rel is "apple-touch-icon" or "icon" or "shortcut icon" && l.Href != "").OrderBy(l => l.Rel == "apple-touch-icon" ? 0 : 1).Select(l => new Uri(address, l.Href)));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or UriFormatException) { Log.Write($"{page}: {e.Message}"); }
        icons.Add(new Uri(page, "/favicon.ico"));

        foreach (var icon in icons.Where(i => i.Scheme is "http" or "https").Take(8))
        {
            try
            {
                using var ms = new MemoryStream(await Http.GetByteArrayAsync(icon));
                using var image = Image.FromStream(ms);
                return (name, url, new Bitmap(image));
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or ArgumentException or System.Runtime.InteropServices.ExternalException) { } // svg, webp or missing: try the next
        }
        return (name, url, null);
    }

    static string? Text(JsonElement e, string key) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;

    static int Size(JsonElement icon) => int.TryParse((Text(icon, "sizes") ?? "").Split(' ')[^1].Split('x')[0], out var n) ? n : 0;

    static string Attr(string tag, string name)
    {
        var m = Regex.Match(tag, $@"\s{name}\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase);
        return WebUtility.HtmlDecode(m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value).Trim();
    }

    [GeneratedRegex(@"<title[^>]*>([^<]*)</title>", RegexOptions.IgnoreCase)] private static partial Regex TitleTag();
    [GeneratedRegex(@"<link\s[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex LinkTag();
}
