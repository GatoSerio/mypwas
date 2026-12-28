using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace MyPWAs;

/// <summary>New versions are releases of the public repository, so no account is needed.</summary>
static class Updater
{
    public const string Page = "https://github.com/GatoSerio/mypwas";
    const string Api = "https://api.github.com/repos/GatoSerio/mypwas/releases/", Package = "MyPWAs.zip";
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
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
            Latest = doc.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v');
            Set(Version.Parse(Latest) > Version.Parse(Installer.Version) ? "available" : "current");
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
            var files = Path.Combine(Temp, "files");
            Directory.CreateDirectory(files);
            using var release = JsonDocument.Parse(await Http.GetStringAsync(Api + "tags/v" + Latest));
            var asset = release.RootElement.GetProperty("assets").EnumerateArray().First(a => a.GetProperty("name").GetString() == Package);
            var bytes = await Http.GetByteArrayAsync(asset.GetProperty("browser_download_url").GetString());
            if ("sha256:" + Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() != asset.GetProperty("digest").GetString())
                throw new UserException(L.T("O ficheiro da atualização chegou alterado e foi recusado.", "The update file arrived altered and was refused."));
            await File.WriteAllBytesAsync(Path.Combine(Temp, Package), bytes);
            await ZipFile.ExtractToDirectoryAsync(Path.Combine(Temp, Package), files);
            Process.Start(new ProcessStartInfo(Path.Combine(files, "MyPWAs.exe"), Store.Isolated ? ["--data", Store.Dir, "--install"] : ["--install"]) { WorkingDirectory = files });
        }
        catch (Exception e)
        {
            Log.Write("atualizar: " + e.Message);
            Set("available", e is UserException ? e.Message : L.T("A atualização falhou. Tenta outra vez.", "The update failed. Try again."));
        }
    }

    public static void CleanUp()
    {
        try { if (Directory.Exists(Temp)) Directory.Delete(Temp, true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the installer is still ending: next time
    }
}
