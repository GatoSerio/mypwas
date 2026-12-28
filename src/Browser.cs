using Microsoft.Web.WebView2.Core;

namespace MyPWAs;

/// <summary>The browser engine shared by every window; each gets its own profile.</summary>
static class Browser
{
    static Task<CoreWebView2Environment>? environment;

    public static Task<CoreWebView2Environment> Get() =>
        environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.Dir, "webview"), new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = true,
            // Without this a hidden page's timers fall to one a minute, and its reminders come late.
            AdditionalBrowserArguments = "--disable-features=IntensiveWakeUpThrottling",
        });

    public static CoreWebView2PreferredColorScheme Scheme => Store.Settings.Theme switch
    {
        Theme.Light => CoreWebView2PreferredColorScheme.Light,
        Theme.Dark => CoreWebView2PreferredColorScheme.Dark,
        _ => CoreWebView2PreferredColorScheme.Auto,
    };

    /// <summary>
    /// Clears an app's stored files, or everything it stores. Works whether or not the app is open:
    /// the profile is reached through a page of its own that nobody sees.
    /// </summary>
    public static async Task Clear(PwaConfig app, bool everything, IntPtr window)
    {
        var env = await Get();
        var options = env.CreateCoreWebView2ControllerOptions();
        options.ProfileName = app.Id;
        var controller = await env.CreateCoreWebView2ControllerAsync(window, options);
        try
        {
            controller.IsVisible = false;
            var profile = controller.CoreWebView2.Profile;
            if (everything)
            {
                // Clearing leaves extensions' own data, such as a signed-in vault. Removing them takes it.
                foreach (var e in Store.Extensions) await Extensions.Unload(e, profile);
                await profile.ClearBrowsingDataAsync();
                await Extensions.Sync(app, profile);
            }
            else await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache | CoreWebView2BrowsingDataKinds.CacheStorage | CoreWebView2BrowsingDataKinds.ServiceWorkers);
            Log.Write($"[{app.Id}] {(everything ? "dados apagados" : "cache limpa")}");
        }
        finally { controller.Close(); }
    }

    /// <summary>After a failure, the next window starts the engine again.</summary>
    public static void Reset() => environment = null;
}
