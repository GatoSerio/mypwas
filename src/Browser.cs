using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace MyPWAs;

/// <summary>The browser engine shared by every window; each app has its own profile or lives in the shared one.</summary>
static class Browser
{
    static Task<CoreWebView2Environment>? environment;

    public static Task<CoreWebView2Environment> Get() =>
        environment ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(Store.Dir, "webview"), new CoreWebView2EnvironmentOptions
        {
            AreBrowserExtensionsEnabled = true,
            // Without this a hidden page's timers fall to one a minute, and its reminders come late.
            // The second tells every page, in scripts and styles, that its display-mode is standalone (3), as
            // for an installed app. Otherwise it is "browser", and some offer to be installed or hide features.
            AdditionalBrowserArguments = "--disable-features=IntensiveWakeUpThrottling --blink-settings=displayModeOverride=3",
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
        options.ProfileName = app.Profile;
        var controller = await env.CreateCoreWebView2ControllerAsync(window, options);
        try
        {
            controller.IsVisible = false;
            var profile = controller.CoreWebView2.Profile;
            if (app.Shared)
            {
                if (everything) await Forget(controller.CoreWebView2, app);
                else
                {
                    await profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.DiskCache); // only files that are fetched again
                    await ClearSite(controller.CoreWebView2, app, "cache_storage,service_workers");
                }
            }
            else if (everything)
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

    static Task ClearSite(CoreWebView2 core, PwaConfig app, string what) => core.CallDevToolsProtocolMethodAsync("Storage.clearDataForOrigin",
        JsonSerializer.Serialize(new { origin = new Uri(app.Url).GetLeftPart(UriPartial.Authority), storageTypes = what }));

    /// <summary>In the shared profile only what the app's own site keeps goes. The other apps, and the extensions, stay as they are.</summary>
    static async Task Forget(CoreWebView2 core, PwaConfig app)
    {
        await ClearSite(core, app, "local_storage,indexeddb,websql,file_systems,cache_storage,service_workers,shared_storage,storage_buckets");
        var others = Store.Apps.Where(a => a.Shared && a != app).Select(a => new Uri(a.Url).Host).ToList();
        foreach (var c in await core.CookieManager.GetCookiesAsync(app.Url))
        {
            // One for a whole domain may be what keeps a sister app signed in.
            var domain = c.Domain.TrimStart('.');
            if (c.Domain.StartsWith('.') && others.Any(h => h != new Uri(app.Url).Host && (h == domain || h.EndsWith("." + domain)))) continue;
            core.CookieManager.DeleteCookie(c);
        }
        await core.CookieManager.GetCookiesAsync(app.Url); // the deletions are done by the time this answers
    }

    /// <summary>After a failure, the next window starts the engine again.</summary>
    public static void Reset() => environment = null;
}
