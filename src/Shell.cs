using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32;

namespace MyPWAs;

/// <summary>Windows integration: taskbar identity, Start menu shortcuts, start with Windows, overlay badges.</summary>
static class Shell
{
    static string Exe => Environment.ProcessPath!;
    static string StartMenu => Store.Isolated ? Path.Combine(Store.Dir, "startmenu") : Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    static string Shortcuts => Path.Combine(StartMenu, "MyPWAs");
    public static string ManagerShortcut => Path.Combine(StartMenu, "MyPWAs.lnk");
    public static string ManagerAumid => Store.Isolated ? "MyPWAs.Test" : "MyPWAs.Manager";
    static string AumidKey(PwaConfig app) => @"Software\Classes\AppUserModelId\" + app.Aumid;
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Gives the app its own name and icon in notifications, and a Start menu entry.</summary>
    public static void Register(PwaConfig app)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(AumidKey(app)))
        {
            key.SetValue("DisplayName", app.Name);
            key.SetValue("IconUri", Path.ChangeExtension(app.IconPath, ".png"));
        }
        if (Installer.OwnsShortcuts) CreateShortcut(ShortcutPath(app), Exe, $"--app {app.Id}", app.IconPath, app.Aumid);
    }

    public static void CreateShortcut(string path, string exe, string arguments, string icon, string aumid)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(exe);
        link.SetArguments(arguments);
        link.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
        link.SetIconLocation(icon, 0);
        var props = (IPropertyStore)link;
        Set(props, 5, aumid);
        props.Commit();
        ((IPersistFile)link).Save(path, true);
    }

    /// <summary>After an update or a move, everything Windows holds points at this copy.</summary>
    public static void RegisterAll()
    {
        if (!Installer.OwnsShortcuts) return;
        foreach (var app in Store.Apps) Register(app);
        SyncAutoStart();
    }

    public static void Unregister(PwaConfig app)
    {
        Registry.CurrentUser.DeleteSubKeyTree(AumidKey(app), false);
        if (Directory.Exists(Shortcuts)) File.Delete(ShortcutPath(app));
    }

    static string ShortcutPath(PwaConfig app) =>
        Path.Combine(Shortcuts, string.Concat(app.Name.Split(Path.GetInvalidFileNameChars())).Trim() + $" ({app.Id}).lnk");

    public static void SyncAutoStart()
    {
        if (Store.Isolated || !Installer.OwnsShortcuts) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (Store.Apps.Any(a => a.AutoStart)) key.SetValue("MyPWAs", $"\"{Exe}\" --autostart");
        else key.DeleteValue("MyPWAs", false);
    }

    public static void RemoveAutoStart()
    {
        if (Store.Isolated) return;
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        key.DeleteValue("MyPWAs", false);
    }

    /// <summary>Separate taskbar button per app, which also relaunches the right app once pinned.</summary>
    public static void SetWindowIdentity(IntPtr hwnd, PwaConfig app) => SetWindowIdentity(hwnd, app.Aumid, app.Name, $"\"{Exe}\" --app {app.Id}", app.IconPath);
    public static void SetManagerIdentity(IntPtr hwnd) => SetWindowIdentity(hwnd, ManagerAumid, "MyPWAs", $"\"{Exe}\"", Exe);

    static void SetWindowIdentity(IntPtr hwnd, string aumid, string name, string command, string icon)
    {
        var iid = typeof(IPropertyStore).GUID;
        if (SHGetPropertyStoreForWindow(hwnd, ref iid, out var props) != 0) return;
        Set(props, 2, command);
        Set(props, 4, name);
        Set(props, 3, icon + ",0");
        Set(props, 5, aumid);
        Marshal.ReleaseComObject(props);
    }

    public static Size FitScreen(Size wanted)
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        return new Size(Math.Min(wanted.Width, area.Width), Math.Min(wanted.Height, area.Height));
    }

    public static void SetCaption(IntPtr hwnd, Color back)
    {
        int colour = ColorTranslator.ToWin32(back);
        _ = DwmSetWindowAttribute(hwnd, 35, ref colour, 4);
        _ = DwmSetWindowAttribute(hwnd, 34, ref colour, 4); // the thin border
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    static ITaskbarList3? taskbar;
    static ITaskbarList3 Taskbar { get { if (taskbar == null) { taskbar = (ITaskbarList3)new TaskbarList(); taskbar.HrInit(); } return taskbar; } }
    public static void SetThumbButtons(IntPtr hwnd, uint count, IntPtr buttons, bool update)
    {
        if (update) Taskbar.ThumbBarUpdateButtons(hwnd, count, buttons); else Taskbar.ThumbBarAddButtons(hwnd, count, buttons);
    }
    public static void SetOverlay(IntPtr hwnd, Icon? icon, string text)
    {
        Taskbar.SetOverlayIcon(hwnd, icon?.Handle ?? IntPtr.Zero, text);
    }

    static void Set(IPropertyStore store, uint pid, string value)
    {
        var key = new PropertyKey { Fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = pid };
        var pv = new PropVariant { Vt = 31, Ptr = Marshal.StringToCoTaskMemUni(value) };
        try { store.SetValue(ref key, ref pv); }
        finally { Marshal.FreeCoTaskMem(pv.Ptr); }
    }

    [DllImport("shell32.dll")]
    static extern int SHGetPropertyStoreForWindow(IntPtr hwnd, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IPropertyStore store);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr icon);

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct PropertyKey { public Guid Fmtid; public uint Pid; }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct PropVariant { [FieldOffset(0)] public ushort Vt; [FieldOffset(8)] public IntPtr Ptr; }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink;

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath(IntPtr file, int max, IntPtr data, uint flags);
        void GetIDList(out IntPtr idl);
        void SetIDList(IntPtr idl);
        void GetDescription(IntPtr name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory(IntPtr dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments(IntPtr args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int cmd);
        void SetShowCmd(int cmd);
        void GetIconLocation(IntPtr path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("56FDF344-FD6D-11d0-958A-006097C9A090")] class TaskbarList;

    [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface ITaskbarList3
    {
        void HrInit();
        void AddTab(IntPtr h);
        void DeleteTab(IntPtr h);
        void ActivateTab(IntPtr h);
        void SetActiveAlt(IntPtr h);
        void MarkFullscreenWindow(IntPtr h, bool full);
        void SetProgressValue(IntPtr h, ulong done, ulong total);
        void SetProgressState(IntPtr h, int state);
        void RegisterTab(IntPtr tab, IntPtr h);
        void UnregisterTab(IntPtr tab);
        void SetTabOrder(IntPtr tab, IntPtr before);
        void SetTabActive(IntPtr tab, IntPtr h, uint reserved);
        void ThumbBarAddButtons(IntPtr h, uint n, IntPtr buttons);
        void ThumbBarUpdateButtons(IntPtr h, uint n, IntPtr buttons);
        void ThumbBarSetImageList(IntPtr h, IntPtr list);
        void SetOverlayIcon(IntPtr h, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string text);
    }
}
