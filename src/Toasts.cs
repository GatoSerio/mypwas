using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace MyPWAs;

static class Toasts
{
    // Windows only raises Activated on objects that are still referenced.
    static readonly LinkedList<ToastNotification> Alive = [];

    public static void Show(PwaConfig app, string title, string body, string tag, Action clicked, bool silent = false)
    {
        Log.Write($"[{app.Id}] notificação");
        try
        {
            var xml = new XmlDocument();
            xml.LoadXml("<toast><visual><binding template='ToastGeneric'><text/><text/></binding></visual></toast>");
            if (silent) { var audio = xml.CreateElement("audio"); audio.SetAttribute("silent", "true"); xml.DocumentElement.AppendChild(audio); }
            var text = xml.GetElementsByTagName("text");
            text[0].AppendChild(xml.CreateTextNode(title));
            text[1].AppendChild(xml.CreateTextNode(body));
            var toast = new ToastNotification(xml);
            if (tag != "") toast.Tag = tag.Length > 64 ? tag[..64] : tag;
            toast.Activated += (_, _) => clicked();
            toast.Failed += (_, e) => Log.Write($"[{app.Id}] notificação falhou: {e.ErrorCode.Message}");
            Alive.AddLast(toast);
            if (Alive.Count > 50) Alive.RemoveFirst();
            ToastNotificationManager.CreateToastNotifier(app.Aumid).Show(toast);
        }
        catch (Exception e) { Log.Write($"[{app.Id}] notificação falhou: {e.Message}"); }
    }
}
