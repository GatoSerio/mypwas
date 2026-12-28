using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace MyPWAs.Setup;

/// <summary>
/// A window around the program's own --install: unpacks the release it carries, makes sure .NET is
/// there, and lets MyPWAs.exe do the rest.
/// </summary>
static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // This runs from the Downloads folder, where any site may have left a file named like one of Windows' own.
        SetDefaultDllDirectories(0x800);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupForm(args));
    }

    [DllImport("kernel32.dll")] static extern bool SetDefaultDllDirectories(int flags);
}

sealed class SetupForm : Form
{
    static readonly Color Blue = Color.FromArgb(0x28, 0x36, 0x8C), Deep = Color.FromArgb(0x1B, 0x24, 0x52), Yellow = Color.FromArgb(0xFF, 0xC8, 0x3D), Soft = Color.FromArgb(0xCF, 0xD6, 0xF5);
    readonly string[] data;
    readonly Label line, status;
    readonly Button go;
    readonly LinkLabel language;
    readonly Panel track, fill;
    bool portuguese = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pt", busy;

    string T(string pt, string en) => portuguese ? pt : en;
    static readonly float Scale_ = ScreenScale();
    static int Px(int n) => (int)(n * Scale_);
    static float ScreenScale() { using var g = Graphics.FromHwnd(IntPtr.Zero); return g.DpiX / 96; } // DeviceDpi always says 96 here

    public SetupForm(string[] args)
    {
        var at = Array.IndexOf(args, "--data"); // a separate copy, for tests
        data = at >= 0 && at + 1 < args.Length ? new[] { "--data", args[at + 1] } : new string[0];
        Text = "MyPWAs";
        Icon = new Icon(Resource("app.ico"));
        BackColor = Blue;
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 10);
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Px(440), Px(420));

        Controls.Add(new Face(Picture()) { Bounds = Box(156, 40, 128, 128) });
        Controls.Add(Text_("MyPWAs", 180, 46, new Font("Bahnschrift", 24, FontStyle.Bold), Color.White));
        Controls.Add(line = Text_("", 228, 28, Font, Soft));
        Controls.Add(go = new Button { Bounds = Box(120, 280, 200, 48), FlatStyle = FlatStyle.Flat, BackColor = Yellow, ForeColor = Deep, Font = new Font("Segoe UI", 12, FontStyle.Bold), Cursor = Cursors.Hand });
        go.FlatAppearance.BorderSize = 0;
        Controls.Add(track = new Panel { Bounds = Box(120, 302, 200, 4), BackColor = Deep, Visible = false });
        track.Controls.Add(fill = new Panel { BackColor = Yellow, Height = track.Height });
        Controls.Add(status = Text_("", 338, 40, new Font("Segoe UI", 9), Soft));
        Controls.Add(language = new LinkLabel { Bounds = Box(140, 384, 160, 24), TextAlign = ContentAlignment.MiddleCenter, LinkColor = Soft, ActiveLinkColor = Color.White, Font = new Font("Segoe UI", 9) });
        language.LinkClicked += (_, _) => { portuguese = !portuguese; Words(); };
        go.Click += async (_, _) => await Run();
        AcceptButton = go;
        Words();
    }

    Rectangle Box(int x, int y, int w, int h) => new(Px(x), Px(y), Px(w), Px(h));
    Label Text_(string text, int y, int height, Font font, Color colour) => new() { Text = text, Bounds = Box(20, y, 400, height), TextAlign = ContentAlignment.MiddleCenter, Font = font, ForeColor = colour, UseMnemonic = false };

    void Words()
    {
        line.Text = T("Um painel de controlo para todas as tuas PWAs.", "One control panel for all your PWAs.");
        go.Text = T("Instalar", "Install");
        status.Text = HasRuntime() ? "" : T("Também instala o .NET 10, da Microsoft.\nO Windows vai pedir autorização.", "Also installs .NET 10, from Microsoft.\nWindows will ask for permission.");
        language.Text = T("English", "Português");
    }

    async Task Run()
    {
        busy = true;
        go.Visible = language.Visible = false;
        track.Visible = true;
        var folder = Path.Combine(Path.GetTempPath(), "MyPWAs-setup-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(folder);
            if (!HasRuntime()) await GetRuntime(folder);
            Show(T("A instalar…", "Installing…"), .9);
            var files = Path.Combine(folder, "files");
            await Task.Run(() => { using var zip = new ZipArchive(Resource("package.zip")); zip.ExtractToDirectory(files); });
            var install = string.Join(" ", data.Select(d => $"\"{d}\"").Concat(new[] { "--install", "--language", T("pt", "en") }));
            if (await Start(Path.Combine(files, "MyPWAs.exe"), install) != 0) throw new Failure(T("A instalação não terminou.", "The installation did not finish."));
            Show("", 1);
            busy = false;
            Close(); // MyPWAs opens by itself
        }
        catch (Exception e)
        {
            busy = false;
            track.Visible = false;
            go.Visible = language.Visible = true;
            go.Text = T("Tentar outra vez", "Try again");
            status.Text = e is Failure ? e.Message : e is HttpRequestException or TaskCanceledException ? T("Não foi possível descarregar o .NET. Confirma a ligação à internet.", "Could not download .NET. Check the internet connection.") : T("Não foi possível instalar: ", "Could not install: ") + e.Message;
        }
        finally { try { Directory.Delete(folder, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    void Show(string text, double part) { status.Text = text; fill.Width = (int)(track.Width * part); }

    static bool HasRuntime()
    {
        var dotnet = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
        return new[] { dotnet, Path.Combine(dotnet, "x64") } // the second on ARM computers
            .Select(d => Path.Combine(d, "shared", "Microsoft.WindowsDesktop.App")).Where(Directory.Exists)
            .SelectMany(Directory.GetDirectories).Any(d => Regex.IsMatch(Path.GetFileName(d), @"^10\.\d+\.\d+$"));
    }

    async Task GetRuntime(string folder)
    {
        var file = Path.Combine(folder, "windowsdesktop-runtime.exe");
        Show(T("A descarregar o .NET 10 da Microsoft…", "Downloading .NET 10 from Microsoft…"), 0);
        using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) })
        using (var response = await http.GetAsync("https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe", HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? 60_000_000;
            using var from = await response.Content.ReadAsStreamAsync();
            using var to = File.Create(file);
            var buffer = new byte[81920];
            long done = 0;
            for (int n; (n = await from.ReadAsync(buffer, 0, buffer.Length)) > 0;)
            {
                await to.WriteAsync(buffer, 0, n);
                fill.Width = (int)(track.Width * .7 * Math.Min(1, (done += n) / (double)total));
            }
        }
        using var held = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); // nobody swaps it between the check and the run
        if (!Signature.IsMicrosoft(file)) throw new Failure(T("O .NET descarregado não vem assinado pela Microsoft e foi recusado.", "The downloaded .NET is not signed by Microsoft and was refused."));
        Show(T("A instalar o .NET 10…", "Installing .NET 10…"), .75);
        int code;
        try { code = await Start(file, "/install /quiet /norestart", true); }
        catch (System.ComponentModel.Win32Exception) { code = 1602; } // permission not given
        if (code == 1602) throw new Failure(T("O MyPWAs precisa do .NET 10, e o Windows pede a tua autorização para o instalar.", "MyPWAs needs .NET 10, and Windows asks for your permission to install it."));
        if (!HasRuntime()) throw new Failure(T($"Não foi possível instalar o .NET 10 (código {code}).", $"Could not install .NET 10 (code {code})."));
    }

    static Task<int> Start(string file, string arguments, bool shell = false) => Task.Run(() =>
    {
        using var process = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = shell, WorkingDirectory = Path.GetDirectoryName(file) })!;
        process.WaitForExit();
        return process.ExitCode;
    });

    static Stream Resource(string name) => typeof(SetupForm).Assembly.GetManifestResourceStream(name) ?? throw new Failure($"Missing {name}.");

    /// <summary>The largest picture in the icon, which is a PNG.</summary>
    static Image Picture()
    {
        using var ico = new MemoryStream();
        Resource("app.ico").CopyTo(ico);
        var b = ico.ToArray();
        var last = 6 + 16 * (BitConverter.ToInt16(b, 4) - 1);
        return Image.FromStream(new MemoryStream(b, BitConverter.ToInt32(b, last + 12), BitConverter.ToInt32(b, last + 8)));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        int blue = ColorTranslator.ToWin32(Blue), white = 0xFFFFFF;
        DwmSetWindowAttribute(Handle, 35, ref blue, 4);
        DwmSetWindowAttribute(Handle, 36, ref white, 4);
    }

    protected override void OnFormClosing(FormClosingEventArgs e) { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; base.OnFormClosing(e); }

    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}

/// <summary>The icon, which blinks now and then. Eye positions are those of icon.svg, 256 units wide.</summary>
sealed class Face : Control
{
    static readonly Color Skin = Color.FromArgb(0xFF, 0xC8, 0x3D), Ink = Color.FromArgb(0x1B, 0x24, 0x52);
    static readonly float[] Blink = { .5f, 0, 0, .5f, 1, 1, 1, 1, .5f, 0, 0, .5f };
    readonly Image picture;
    readonly Timer timer = new() { Interval = 45 };
    int step;

    public Face(Image picture)
    {
        this.picture = picture;
        DoubleBuffered = true;
        timer.Tick += (_, _) => { step = (step + 1) % 70; if (step <= Blink.Length) Invalidate(); };
        var moves = true;
        SystemParametersInfo(0x1042, 0, ref moves, 0); // Windows' own setting for animations
        timer.Enabled = moves;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        g.DrawImage(picture, ClientRectangle);
        var open = step >= 1 && step <= Blink.Length ? Blink[step - 1] : 1;
        if (open == 1) return;
        g.ScaleTransform(Width / 256f, Height / 256f);
        using var skin = new SolidBrush(Skin);
        using var ink = new SolidBrush(Ink);
        using var lid = new Pen(Ink, 8) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
        foreach (var x in new[] { 98, 158 })
        {
            Oval(g, skin, x, 126, 23, 27);
            if (open == 0) { g.DrawBezier(lid, x - 17, 130, x - 6, 137, x + 6, 137, x + 17, 130); continue; }
            Oval(g, Brushes.White, x, 127, 21, 25 * open);
            Oval(g, ink, x + 5, 129, 12, 15 * open);
        }
    }

    static void Oval(Graphics g, Brush b, float x, float y, float rx, float ry) => g.FillEllipse(b, x - rx, y - ry, 2 * rx, 2 * ry);
    protected override void Dispose(bool disposing) { if (disposing) timer.Dispose(); base.Dispose(disposing); }
    [DllImport("user32.dll")] static extern bool SystemParametersInfo(int action, int a, ref bool value, int b);
}

/// <summary>A failure whose message is written for the person.</summary>
sealed class Failure : Exception { public Failure(string message) : base(message) { } }

/// <summary>Whether Windows trusts a file's signature, and it is Microsoft's.</summary>
static class Signature
{
    public static bool IsMicrosoft(string file)
    {
        var info = new FileInfo_ { Size = Marshal.SizeOf(typeof(FileInfo_)), Path = file };
        var pointer = Marshal.AllocHGlobal(info.Size);
        try
        {
            Marshal.StructureToPtr(info, pointer, false);
            var trust = new TrustData { Size = Marshal.SizeOf(typeof(TrustData)), Ui = 2, Revocation = 1, Choice = 1, File = pointer };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            if (WinVerifyTrust(new IntPtr(-1), ref action, ref trust) != 0) return false;
            using var certificate = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
            return certificate.GetNameInfo(X509NameType.SimpleName, false) is "Microsoft Corporation" or ".NET" && Regex.IsMatch(certificate.Subject, @"(^|, )O=Microsoft Corporation(,|$)");
        }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
        finally { Marshal.DestroyStructure(pointer, typeof(FileInfo_)); Marshal.FreeHGlobal(pointer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct FileInfo_ { public int Size; [MarshalAs(UnmanagedType.LPWStr)] public string Path; public IntPtr Handle, Subject; }

    [StructLayout(LayoutKind.Sequential)]
    struct TrustData { public int Size; public IntPtr Policy, Sip; public int Ui, Revocation, Choice; public IntPtr File; public int State; public IntPtr StateData, Url; public int Flags, Context; public IntPtr Settings; }

    [DllImport("wintrust.dll")] static extern int WinVerifyTrust(IntPtr window, ref Guid action, ref TrustData data);
}
