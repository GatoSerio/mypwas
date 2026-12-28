using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace MyPWAs;

/// <summary>
/// New versions are releases of the public repository. GitHub only delivers them: each must be signed
/// with a private key that is kept off GitHub, so whoever controls the repository cannot forge one.
/// </summary>
static class Updater
{
    public const string Page = "https://github.com/GatoSerio/mypwas";
    const string Api = "https://api.github.com/repos/GatoSerio/mypwas/releases/", Package = "MyPWAs.zip";
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5), MaxResponseContentBufferSize = 200_000_000 };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("MyPWAs");
        return http;
    }

    static string Temp => Path.Combine(Path.GetTempPath(), "MyPWAs-update");

    /// <summary>idle, checking, current, available, downloading or error.</summary>
    public static string State { get; private set; } = "idle";
    public static string Latest { get; private set; } = "";
    public static string Error { get; private set; } = "";
    public static event Action? Changed;

    static void Set(string state, string error = "") { State = state; Error = error; Changed?.Invoke(); }

    public static async Task Check(bool quiet)
    {
        if (State is "checking" or "downloading") return;
        var before = State;
        if (!quiet) Set("checking");
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(Api + "latest"));
            var latest = Version.Parse(doc.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v'));
            Latest = latest.ToString(3);
            Set(latest > Version.Parse(Installer.Version) ? "available" : "current");
        }
        catch (Exception e)
        {
            Log.Write("atualizações: " + e.Message);
            if (quiet) Set(before); else Set("error", e is UserException ? e.Message : L.T("Não foi possível procurar atualizações. Confirma a ligação à internet.", "Could not look for updates. Check the internet connection."));
        }
    }

    /// <summary>Downloads the new version and lets it install itself, which closes this one.</summary>
    public static async Task Update()
    {
        if (State != "available") return;
        Set("downloading");
        try
        {
            CleanUp();
            using var release = JsonDocument.Parse(await Http.GetStringAsync(Api + "tags/v" + Latest));
            string? Link(string name) => release.RootElement.GetProperty("assets").EnumerateArray().Where(a => a.GetProperty("name").GetString() == name).Select(a => a.GetProperty("browser_download_url").GetString()).FirstOrDefault();
            var bytes = await Http.GetByteArrayAsync(Link(Package));
            var signature = Link(Package + ".sig") is { } link ? await Http.GetStringAsync(link) : "";
            if (!Signed(Latest, bytes, signature))
                throw new UserException(L.T("Esta atualização não tem a assinatura do MyPWAs e foi recusada. Nada foi instalado.", "This update is not signed by MyPWAs and was refused. Nothing was installed."));
            var files = Path.Combine(Temp, Guid.NewGuid().ToString("N")); // a new folder, so nothing can be waiting in it
            Directory.CreateDirectory(files);
            await ZipFile.ExtractToDirectoryAsync(new MemoryStream(bytes), files); // the bytes that were checked
            Process.Start(new ProcessStartInfo(Path.Combine(files, "MyPWAs.exe"), Store.Isolated ? ["--data", Store.Dir, "--install"] : ["--install"]) { WorkingDirectory = files });
        }
        catch (Exception e)
        {
            Log.Write("atualizar: " + e.Message);
            Set("available", e is UserException ? e.Message : L.T("A atualização falhou. Tenta outra vez.", "The update failed. Try again."));
        }
    }

    /// <summary>The signature covers the version too, so an old release cannot be passed off as a new one.</summary>
    static bool Signed(string version, byte[] package, string signature)
    {
        using var stream = typeof(Updater).Assembly.GetManifestResourceStream("signing-key.pub");
        if (stream == null) return false;
        using var reader = new StreamReader(stream);
        using var key = ECDsa.Create();
        key.ImportFromPem(reader.ReadToEnd());
        var text = $"MyPWAs {version}\n{Convert.ToHexString(SHA256.HashData(package)).ToLowerInvariant()}";
        try { return key.VerifyData(System.Text.Encoding.UTF8.GetBytes(text), Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256); }
        catch (Exception e) when (e is FormatException or CryptographicException) { return false; }
    }

    public static void CleanUp()
    {
        try { if (Directory.Exists(Temp)) Directory.Delete(Temp, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the installer is still ending: next time
    }
}
