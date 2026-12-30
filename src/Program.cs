using System.IO.Pipes;
using System.Runtime.InteropServices;

// Windows' own libraries come from Windows, never from a file left beside the program.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace MyPWAs;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        string? Value(string flag) => Array.IndexOf(args, flag) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        Store.Init(Value("--data"));
        Store.Load();
        var command = Value("--app") is { } id ? (Value("--shortcut") is { } n ? $"shortcut {n} {id}" : "open " + id)
            : Value("--add") is { } url ? "add " + url
            : Value("--backup") is { } save ? "backup " + Path.GetFullPath(save)
            : Value("--restore") is { } from ? "restore " + Path.GetFullPath(from)
            : Value("--extension") is { } file ? "extension " + Path.GetFullPath(file)
            : args.Contains("--autostart") ? "autostart"
            : args.Contains("--quit") ? "quit"
            : args.Contains("--installed") ? "installed" : "manage";

        if (args.Contains("--install") || args.Contains("--uninstall"))
        {
            ApplicationConfiguration.Initialize();
            try { if (args.Contains("--install")) { Store.FirstLanguage(Value("--language")); Installer.Install(); } else Installer.Uninstall(); }
            catch (Exception e)
            {
                Environment.ExitCode = 1;
                Log.Write("instalador: " + e);
                if (!Store.Isolated) MessageBox.Show(L.T("Não foi possível concluir.", "That did not work.") + "\n\n" + e.Message, "MyPWAs");
            }
            return;
        }

        using var mutex = new Mutex(true, MutexName, out var first);
        if (!first) { Send(command); return; }
        if (command == "quit") return;

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException); // first: refused once any control exists
        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Write("erro: " + e.Exception);
        Application.SetColorMode(Store.Settings.Theme switch { Theme.Light => SystemColorMode.Classic, Theme.Dark => SystemColorMode.Dark, _ => SystemColorMode.System });
        Application.Run(new Host(command));
    }

    public static string MutexName => "MyPWAs-" + Store.InstanceKey;

    public static void Send(string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".", "MyPWAs-" + Store.InstanceKey, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            pipe.Connect(5000);
            Shell.AllowSetForegroundWindow(-1); // lets the running instance come to the front
            using var w = new StreamWriter(pipe);
            w.WriteLine(command);
        }
        catch (Exception e) when (e is IOException or TimeoutException) { Log.Write("instância não respondeu: " + e.Message); }
    }
}
