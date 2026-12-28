using System.Diagnostics;
using Microsoft.Win32;

namespace MyPWAs;

/// <summary>
/// The program installs itself: --install copies the folder it runs from to the user's programs,
/// replacing an older version. No administrator rights. Apps, sessions and settings live elsewhere
/// (Store.Dir) and are never touched, not even by --uninstall.
/// </summary>
static class Installer
{
    static string Dir => Store.Isolated ? Path.Combine(Store.Dir, "install")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "MyPWAs");
    static string Exe => Path.Combine(Dir, "MyPWAs.exe");
    static string Key => @"Software\Microsoft\Windows\CurrentVersion\Uninstall\MyPWAs" + (Store.Isolated ? ".Test" : "");
    static string Here => Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
    /// <summary>What the program is made of. Anything else in the folder it was unpacked to is not ours to install.</summary>
    static readonly string[] Files =
    [
        "MyPWAs.exe", "MyPWAs.dll", "MyPWAs.deps.json", "MyPWAs.runtimeconfig.json", "LICENSE.md",
        "Microsoft.Web.WebView2.Core.dll", "Microsoft.Web.WebView2.WinForms.dll", "Microsoft.Windows.SDK.NET.dll", "WinRT.Runtime.dll",
        "WebView2Loader.dll", @"runtimes\win-x64\native\WebView2Loader.dll",
    ];
    static string[] DataArgs => Store.Isolated ? ["--data", Store.Dir] : [];

    public static bool IsInstalled => Here.Equals(Dir, StringComparison.OrdinalIgnoreCase);
    /// <summary>A copy run from elsewhere (a build) leaves the installed one's shortcuts alone.</summary>
    public static bool OwnsShortcuts => IsInstalled || !File.Exists(Exe);
    public static string Version => typeof(Installer).Assembly.GetName().Version!.ToString(3);

    public static void Install()
    {
        if (IsInstalled) return;
        using var mutex = StopRunning();
        string fresh = Dir + ".new", old = Dir + ".old";
        Delete(fresh);
        Delete(old);
        foreach (var file in Files.Where(f => File.Exists(Path.Combine(Here, f))).Select(f => Path.Combine(Here, f)))
        {
            var to = Path.Combine(fresh, Path.GetRelativePath(Here, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        var had = Directory.Exists(Dir);
        if (had) Retry(() => Directory.Move(Dir, old)); // the old process may take a moment to let go
        try { Retry(() => Directory.Move(fresh, Dir)); }
        catch { if (had) Directory.Move(old, Dir); throw; }
        try { Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("instalar: " + e.Message); }

        Shell.CreateShortcut(Shell.ManagerShortcut, Exe, "", Exe, Shell.ManagerAumid);
        using (var key = Registry.CurrentUser.CreateSubKey(Key))
        {
            key.SetValue("DisplayName", "MyPWAs");
            key.SetValue("DisplayVersion", Version);
            key.SetValue("DisplayIcon", Exe);
            key.SetValue("InstallLocation", Dir);
            key.SetValue("UninstallString", $"\"{Exe}\" --uninstall");
            key.SetValue("NoModify", 1);
            key.SetValue("NoRepair", 1);
        }
        Log.Write($"instalada a versão {Version}");
        mutex.ReleaseMutex();
        Process.Start(new ProcessStartInfo(Exe, [.. DataArgs, "--installed"]) { WorkingDirectory = Dir });
    }

    public static void Uninstall()
    {
        if (!IsInstalled) return;
        if (!Store.Isolated && MessageBox.Show(L.T("Desinstalar o MyPWAs?\n\nA lista de apps e os logins ficam guardados, caso voltes a instalar.", "Uninstall MyPWAs?\n\nYour list of apps and sign-ins are kept, in case you install it again."), "MyPWAs", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK) return;
        using var mutex = StopRunning();
        foreach (var app in Store.Apps) Shell.Unregister(app);
        Shell.RemoveAutoStart();
        File.Delete(Shell.ManagerShortcut);
        Registry.CurrentUser.DeleteSubKeyTree(Key, false);
        Log.Write("desinstalado");
        mutex.ReleaseMutex();
        // A program cannot delete itself while it runs.
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c \"\"{Path.Combine(Environment.SystemDirectory, "ping.exe")}\" -n 4 127.0.0.1 >nul & rmdir /s /q \"{Dir}\"\"") { WorkingDirectory = Environment.SystemDirectory, CreateNoWindow = true });
    }

    static Mutex StopRunning()
    {
        var mutex = new Mutex(true, Program.MutexName, out var first);
        if (first) return mutex;
        Program.Send("quit");
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(20))) throw new IOException(L.T("O MyPWAs que está aberto não fechou.", "The running MyPWAs did not close.")); }
        catch (AbandonedMutexException) { } // it ended without letting go: ours now
        return mutex;
    }

    static void Retry(Action action)
    {
        for (var i = 0; ; i++)
        {
            try { action(); return; }
            catch (Exception e) when (i < 40 && e is IOException or UnauthorizedAccessException && i < 40) { Thread.Sleep(250); }
        }
    }

    static void Delete(string dir) { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
}
