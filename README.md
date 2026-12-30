<p align="center"><img src="docs/icon.gif" width="128" alt="MyPWAs icon: a yellow app peeking out from behind the taskbar"></p>
<h1 align="center">MyPWAs</h1>
<p align="center">One control panel for all your PWAs on Windows 11.<br>Made in Portugal 🇵🇹</p>
<p align="center"><img src="docs/manager.png" width="820" alt="The MyPWAs control panel, with the options of one app and a shelf with all of them"></p>

## 💡 Why we built this

We use a lot of PWAs. Installed from the browser, each one is on its own, with few options: close the window and the app is gone, there is no tray icon, and there is nowhere to see and manage them all.

We wanted more options for each app, and one place to control them all. So we built it.

## ✨ What it does

| | |
|---|---|
| 📌 **Stays in the tray** | Closing a window can keep the app running, put it to sleep to save memory, or quit it. You choose for each app. |
| 🔔 **Notifies** | Notifications carry the app's own name and icon, with their pictures and buttons, and badges on the taskbar and in the tray. |
| ↗️ **Shortcuts** | Right-click an app on the taskbar or in the tray to go straight to one of its pages, for apps that offer shortcuts. |
| 🎵 **Music** | Previous, play or pause, and next on the taskbar preview, for apps that tell Windows what they play. It can also tell you when the song changes. |
| 🎛️ **Control panel** | Every app on one shelf, with its state and its options. Drag them into the order you like. |
| 📊 **Pisco's page** | Press the yellow face to see the memory, processor, disk and running time of each app, live. Pisco balances them on his head and tells you which one could sleep. |
| 🚀 **Starts with Windows** | Only the apps you pick. |
| 🪟 **Its own window** | A title bar in the app's colour that hides until the mouse reaches the top. Videos fill the whole screen. Zoom and always on top, too. |
| 🔒 **Separate sign-ins** | Each app has its own profile, or joins a shared space with one set of sign-ins and extensions. Clear its cache, or delete all its data, without touching the others. |
| 💾 **Backup** | Save your apps, order, icons, options and settings to a file, and restore them here or on another computer. Sign-ins stay out: Windows locks them to each computer. |
| 🧩 **Extensions** | Install Bitwarden in one click, or other Chrome and Edge extensions from a file, and turn them on app by app. |
| 🌍 **Portuguese and English** | With light and dark themes. Choose in the installer, or later in Settings. |

<p align="center"><img src="docs/pisco.png" width="820" alt="Pisco's page: running apps stacked on his head by memory, next to a table with memory, processor and running time"></p>

The pictures show made-up apps.

## 📦 Install

**[⬇️ Download MyPWAs-Setup.exe](https://github.com/GatoSerio/mypwas/releases/latest/download/MyPWAs-Setup.exe)**, open it and press **Install**. It is for Windows 11 and adds Microsoft's .NET 10 if your computer does not have it.

It installs for your user only and adds **MyPWAs** to the Start menu. Windows asks for administrator permission only if .NET has to be added. The program is not code-signed, so Windows may warn you about an unknown publisher.

<details>
<summary>Or install from the zip, with PowerShell</summary>

This needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
Invoke-WebRequest https://github.com/GatoSerio/mypwas/releases/latest/download/MyPWAs.zip -OutFile "$env:TEMP\MyPWAs.zip"
Remove-Item "$env:TEMP\MyPWAs-files" -Recurse -Force -ErrorAction Ignore
Expand-Archive "$env:TEMP\MyPWAs.zip" "$env:TEMP\MyPWAs-files" -Force
& "$env:TEMP\MyPWAs-files\MyPWAs.exe" --install
```

</details>

There is no portable version: Windows ties saved sign-ins to your user on your computer, so they would not travel with it.

- 🔄 **Update:** it looks for new versions by itself, tells you once about each with a notification, and shows an **Update** button in the panel.
- 🗑️ **Uninstall:** from Installed apps in Windows Settings. Your apps and sign-ins stay in `%LOCALAPPDATA%\MyPWAs`; delete that folder to remove them too.

## 🖱️ Use

1. Open MyPWAs, paste the address of a PWA and choose **Add**. Its name, icon and start page come from the app itself.
2. Pick what happens when you close it, and the other options.
3. Bring the mouse to the top of an app's window to move or close it.

For extensions, install them in Settings and turn them on in each app that should use them. To sign in to Bitwarden once for several apps, choose **Shared space** on the page of each. They open from the puzzle piece in the title bar. An extension can read everything the app shows, so install only ones you trust.

## ⚠️ Known limits

- **Web Push does not work.** WebView2, the engine underneath, refuses the subscription. Notifications the app creates itself, in its page or its service worker, do work while it is open or awake in the tray.
- Extensions do not get everything a full browser offers. Side panels and keyboard shortcuts may not work.
- Some services, such as Google, may refuse sign-in in an embedded browser.

## 🔐 Privacy

There is no account, telemetry or server of ours. Your apps, sign-ins, settings and usage counts stay on your computer. MyPWAs itself contacts GitHub for updates, including Bitwarden's if you install it, and the sites you add.

## 🛡️ Security

- **Signed updates.** From 0.3.1, the app installs an update only if it is signed with a private key that is not kept on GitHub. Taking over the repository is not enough to send you a bad update. The signature covers the version, so an old release cannot be passed off as a new one.
- **You decide.** Nothing installs until you press **Update**.
- **Isolated apps.** Each app has its own browser profile unless you move it to the shared space, which works like one browser: sites there stay apart from each other, and its extensions reach every app in it. Pages can only ask MyPWAs for a badge, a notification, a bar colour, music buttons or the size of a mini player, and to open a link just after you press one of their notifications.
- **No disguises.** When a window leaves its app's site, the title bar stays visible and shows the address.
- **What this cannot cover.** Your first download relies on GitHub, whoever holds the signing key can sign an update, and malware already running as you can change any program you installed.

Found a problem? Report it privately from the repository's **Security** tab, if it is offered there, or open an issue without the details.

## 🛠️ Build it

Written in C# with .NET 10, WinForms and WebView2. With the .NET 10 SDK:

```powershell
dotnet publish src -c Release -o app
app\MyPWAs.exe --data C:\temp\mypwas-test
```

`--data` uses a separate data folder and leaves your installed copy alone.

| File | What it does |
|---|---|
| `Host.cs` | The single process: tray, commands and windows |
| `AppWindow.cs`, `ChromeForm.cs` | An app's window, and its title bar |
| `ManagerForm.cs`, `manager.html` | The control panel |
| `bridge.js` | Added to pages: badges, bar colour, music and mini players |
| `notifications.js`, `Toasts.cs` | Notifications, from pages and service workers to Windows and back |
| `PageWindow.cs`, `MediaButtons.cs` | Mini players and other windows an app opens, and the music buttons |
| `Stats.cs` | What Pisco's page measures and counts |
| `Backup.cs` | Saving and restoring the list of apps |
| `Extensions.cs`, `ExtensionPopup.cs` | Extensions |
| `setup\` | The one-click installer around the release |
| `Installer.cs`, `Updater.cs`, `Shell.cs` | Installing, updating and Windows integration |

The first time, `.\new-signing-key.ps1` creates the key that signs releases. To publish a version, from a clean `main`: `.\release.ps1 0.4.0 -Notes "What changed"`

## 📄 Licence

**Source available, noncommercial.** You may use, change and share MyPWAs for any noncommercial purpose, under the [PolyForm Noncommercial License 1.0.0](LICENSE.md). Commercial use is not allowed.

MyPWAs is not affiliated with Microsoft or Bitwarden.

---

<p align="center">Made in Portugal 🇵🇹 with 🤖💾🐈 by <a href="https://gatoserio.com/">Gato Sério</a></p>
