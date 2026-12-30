using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MyPWAs;

/// <summary>What an app's page says it is playing.</summary>
sealed record Media(string Title, string Artist, string Cover, bool Playing, bool Previous, bool Next);

/// <summary>Previous, play or pause, and next, under the window's preview on the taskbar.</summary>
sealed class MediaButtons(IntPtr window) : IDisposable
{
    public const int Command = 0x111, Clicked = 0x1800;
    const int First = 0x4D50;
    const uint HasIcon = 2, HasTip = 4, HasFlags = 8, Disabled = 1, Hidden = 8;
    static readonly string[] Glyphs = ["\uE892", "\uE768", "\uE893", "\uE769"];

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Button
    {
        public uint Mask, Id, Image;
        public IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Tip;
        public uint Flags;
    }

    Icon[] icons = [];
    bool added, light;

    /// <summary>Windows makes a new taskbar button each time the window is shown, without ours.</summary>
    public void Reset() => added = false;

    public void Show(Media? media)
    {
        if (media == null && !added) return;
        DrawIcons();
        Button[] buttons =
        [
            Make(0, icons[0], L.T("Anterior", "Previous"), media, media?.Previous == true),
            Make(1, icons[media?.Playing == true ? 3 : 1], media?.Playing == true ? L.T("Pausa", "Pause") : L.T("Tocar", "Play"), media, true),
            Make(2, icons[2], L.T("Seguinte", "Next"), media, media?.Next == true),
        ];
        var size = Marshal.SizeOf<Button>();
        var memory = Marshal.AllocHGlobal(size * buttons.Length);
        try
        {
            for (var i = 0; i < buttons.Length; i++) Marshal.StructureToPtr(buttons[i], memory + i * size, false);
            // They can be added once for each taskbar button, and from then on only changed or hidden.
            Shell.SetThumbButtons(window, (uint)buttons.Length, memory, added);
            added = true;
        }
        catch (COMException e) { Log.Write("botões de música: " + e.Message); }
        finally { Marshal.FreeHGlobal(memory); }
    }

    static Button Make(uint index, Icon icon, string tip, Media? media, bool enabled) =>
        new() { Mask = HasIcon | HasTip | HasFlags, Id = First + index, Icon = icon.Handle, Tip = tip, Flags = media == null ? Hidden : enabled ? 0 : Disabled };

    /// <summary>The page's name for the button of this WM_COMMAND, or null if it is not one of ours.</summary>
    public static string? Action(IntPtr w, Media? media)
    {
        var value = (long)w;
        if (((value >> 16) & 0xFFFF) != Clicked || media == null) return null;
        return ((value & 0xFFFF) - First) switch { 0 => "previoustrack", 1 => media.Playing ? "pause" : "play", 2 => "nexttrack", _ => null };
    }

    void DrawIcons()
    {
        var now = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0) is 1;
        if (icons.Length > 0 && now == light) return;
        light = now;
        var old = icons;
        icons = [.. Glyphs.Select(g => Icons.Glyph(g, light ? Color.Black : Color.White))];
        foreach (var i in old) i.Dispose();
    }

    public void Dispose() { foreach (var i in icons) i.Dispose(); icons = []; }
}
