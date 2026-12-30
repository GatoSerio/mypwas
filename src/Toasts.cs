using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace MyPWAs;

/// <summary>What a notification shows. The pictures are PNG in base64, or empty.</summary>
sealed record Notice(string Title, string Body, string Tag)
{
    public bool Silent { get; init; }
    /// <summary>Stays on the screen for longer.</summary>
    public bool Stay { get; init; }
    public string Icon { get; init; } = "";
    public string Image { get; init; } = "";
    public List<(string Action, string Title)> Actions { get; init; } = [];
}

static class Toasts
{
    static string Pictures => Path.Combine(Store.Dir, "toasts");

    // Windows only raises Activated on objects that are still referenced.
    static readonly LinkedList<ToastNotification> Alive = [];

    /// <param name="group">Keeps apart the tags of who asks: the page, or us.</param>
    /// <param name="clicked">Gets the button that was pressed, empty for the notification itself.</param>
    /// <param name="closed">The user sent it away without opening it.</param>
    public static void Show(PwaConfig app, Notice n, string group, Action<string> clicked, Action? closed = null) => Show(app.Aumid, app.Id, n, group, clicked, closed);

    /// <param name="aumid">Whose name and icon it carries.</param>
    public static void Show(string aumid, string id, Notice n, string group, Action<string> clicked, Action? closed = null)
    {
        Log.Write($"[{id}] notificação");
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text/><text/></binding></visual></toast>");
            var root = xml.DocumentElement;
            if (n.Stay) root.SetAttribute("duration", "long");
            if (n.Silent) { var audio = xml.CreateElement("audio"); audio.SetAttribute("silent", "true"); root.AppendChild(audio); }
            var text = xml.GetElementsByTagName("text");
            text[0].AppendChild(xml.CreateTextNode(n.Title));
            text[1].AppendChild(xml.CreateTextNode(n.Body));
            Picture(n.Icon, "appLogoOverride");
            Picture(n.Image, "");
            if (n.Actions.Count > 0)
            {
                var actions = xml.CreateElement("actions");
                foreach (var (action, title) in n.Actions.Take(5))
                {
                    var button = xml.CreateElement("action");
                    button.SetAttribute("content", title);
                    button.SetAttribute("arguments", action);
                    actions.AppendChild(button);
                }
                root.AppendChild(actions);
            }
            var toast = new ToastNotification(xml) { Group = group };
            if (n.Tag != "") toast.Tag = Short(n.Tag);
            toast.Activated += (_, e) => clicked((e as ToastActivatedEventArgs)?.Arguments ?? "");
            // Only when it is sent away. If its time runs out it goes to the notification centre, and still counts.
            toast.Dismissed += (_, e) => { if (e.Reason == ToastDismissalReason.UserCanceled) closed?.Invoke(); };
            toast.Failed += (_, e) => Log.Write($"[{id}] notificação falhou: {e.ErrorCode.Message}");
            Alive.AddLast(toast);
            if (Alive.Count > 50) Alive.RemoveFirst();
            ToastNotificationManager.CreateToastNotifier(aumid).Show(toast);

            void Picture(string data, string place)
            {
                if (Save(data) is not { } path) return;
                var image = xml.CreateElement("image");
                image.SetAttribute("src", new Uri(path).AbsoluteUri);
                if (place != "") image.SetAttribute("placement", place);
                text[0].ParentNode.AppendChild(image);
            }
        }
        catch (Exception e) { Log.Write($"[{id}] notificação falhou: {e.Message}"); }
    }

    public static void Remove(PwaConfig app, string tag, string group) => Remove(app.Aumid, tag, group);

    public static void Remove(string aumid, string tag, string group)
    {
        try { ToastNotificationManager.History.Remove(Short(tag), group, aumid); }
        catch (Exception e) { Log.Write($"retirar notificação de {aumid}: {e.Message}"); }
    }

    /// <summary>Windows keeps notifications for three days, and reads their pictures from the disk.</summary>
    public static void CleanUp()
    {
        if (!Directory.Exists(Pictures)) return;
        try { foreach (var f in new DirectoryInfo(Pictures).GetFiles()) if (f.CreationTimeUtc < DateTime.UtcNow.AddDays(-3)) f.Delete(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Write("notificações: " + e.Message); }
    }

    /// <summary>Drawn again by us, so nothing a page made reaches Windows as it came.</summary>
    static string? Save(string data)
    {
        if (data.Length is 0 or > 4_000_000) return null;
        try
        {
            using var picture = Manifest.Decode(Convert.FromBase64String(data));
            if (picture == null) return null;
            Directory.CreateDirectory(Pictures);
            var path = Path.Combine(Pictures, Guid.NewGuid().ToString("N") + ".png");
            picture.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            return path;
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException) { Log.Write("imagem da notificação: " + e.Message); return null; }
    }

    /// <summary>Windows takes 64 characters. Two long tags that start alike must stay two.</summary>
    static string Short(string tag) => tag.Length <= 64 ? tag : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(tag)));
}
