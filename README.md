# Glaze

A desktop player for YouTube on Windows. It opens youtube.com in its own window and restyles it: frosted glass over a wallpaper, a player that fills the window with the rest of the page out of the way, and SponsorBlock built in.

![Glaze playing a video, with its settings window open](https://protagonistlabs.app/glaze/img/watch-settings.png)

**Page:** [protagonistlabs.app/glaze](https://protagonistlabs.app/glaze/) · **Download:** [latest release](https://github.com/limburatorul/glaze/releases/latest)

Glaze is not affiliated with, endorsed by or sponsored by YouTube or Google. It shows the real youtube.com, signed in or not, and changes only how it looks on your screen.

## What it does

- **The player fills the window.** Suggestions, comments and the title block are hidden by default, so a video gets everything under the top bar. Each one comes back with a switch in Settings.
- **Blurred video in the margins.** When the window is wider than the video, a blurred copy of the picture fills the sides instead of black bars.
- **Glass.** The top bar, side menu, menus and the player's own controls are frosted glass over a wallpaper, with a strength slider from off to 200%.
- **YouTube's top bar is the title bar.** Drag the window by it; minimise, maximise and close sit at its right end.
- **SponsorBlock** ([ajayyy/SponsorBlock](https://github.com/ajayyy/SponsorBlock), 6.1.7) skips the sponsor segments, intros and reminders its users have marked inside videos.
- **Less clutter.** Shorts shelves, promo banners, ad cards in the feed and the voice search button are hidden. It is not an ad blocker: the ads YouTube plays in videos still play. Dark theme and theater mode are on from the start.
- **Video grid you can size.** A card width slider (180–600 px); the number of columns follows.
- **Always on top**, from Settings or `Ctrl+T`.
- **Signing in to Google works.** Glaze runs on Microsoft's WebView2 (the Edge engine built into Windows 11), which Google accepts for sign-in. Glaze 1.x ran on Electron, where Google refused it as "not a secure browser".
- **Updates itself**, installed or portable: it checks this repo's releases shortly after it starts and every hour (or when you press Check for updates in Settings), downloads a new version by itself and installs it only when you press Install, in YouTube's top bar or in Settings (nothing pops up). The download is checked against the size and SHA-256 GitHub publishes for it, then Glaze restarts on the new version.

## Shortcuts

| Keys | Does |
| --- | --- |
| `Ctrl+P` | Picture-in-picture |
| `Ctrl+,` | Settings |
| `Ctrl+T` | Always on top |
| `Alt+←` / `Alt+→` | Back / forward |
| `F5` | Reload |
| `F11` | Full screen |

## Your own wallpaper

Glaze comes with a wallpaper. Put a `background.jpg`, `.png` or `.webp` next to `Glaze.exe` and it uses that instead.

## Install

From the [latest release](https://github.com/limburatorul/glaze/releases/latest), Windows 11, x64 (the settings window uses Windows 11's acrylic):

- `Glaze-Setup-<version>.exe` installs Glaze for everyone on the PC and adds it to the Start menu. Installed over an older Glaze installed for your user only, it moves your data and removes that copy. Installed over Glaze 1.x, it removes the old version first; your settings stay, but you sign in again once.
- `Glaze-<version>-portable.exe` runs without installing anything.

Both update themselves. The installer puts Glaze in `C:\Program Files\ProtagonistLabs\Glaze` (Windows asks for permission to install and to update). Everything Glaze keeps is in `%APPDATA%\ProtagonistLabs\Glaze`: the settings and background there, the sign-in and the page files in its `Browser` folder. Before 2.2 they were in `%APPDATA%\Glaze` and `%LOCALAPPDATA%\Glaze`; 2.2 moves them on its own.

Tests: `test\installer-move.ps1` (the installer's data move) and `dotnet run --project test\ProfileMove` (the move at start, a WebView2 profile keeping its cookies and SponsorBlock, What's new).

Glaze needs the Microsoft Edge WebView2 Runtime, which Windows 11 already has; if it is missing, Glaze says so and links to it.

It is digitally signed (publisher: Bogdan Tucu), but the certificate is new, so SmartScreen can still show *"Windows protected your PC"* the first time, with the run button behind **More info → Run anyway**.

## Build from source

.NET 10 SDK and [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```
dotnet run --project app                        # run it
powershell -File installer\build.ps1            # dist\Glaze-Setup-<version>.exe and Glaze-<version>-portable.exe
```

The version is `<Version>` in `app/Glaze.csproj`, and nowhere else. A release is `gh release create v<version>` with the three files from `dist\`: installed copies update from the `Glaze-Setup-` installer, portable ones from the `-portable.exe`, and copies of Glaze 1.x from `latest.yml`.

C#, WinForms and WebView2. `style.css`, `settings.html` and `app/page.js` are what Glaze puts into YouTube and its settings window; `app/frame.js` draws the window's buttons on every page, and a Glaze title bar on pages that aren't YouTube, such as Google's sign-in; they and every unpacked extension in `extensions\<name>\` (with its `manifest.json`) are built into the exe.

## Licence

GPL-3.0, because it ships SponsorBlock, which is GPL-3.0. SponsorBlock's source for the bundled version is at [github.com/ajayyy/SponsorBlock/tree/6.1.7](https://github.com/ajayyy/SponsorBlock/tree/6.1.7); the third-party notices it carries are in `extensions/SponsorBlock/oss-attribution`.

Made by [Protagonist Labs](https://protagonistlabs.app/).

## More from Protagonist Labs

- [Cursor Selector](https://protagonistlabs.app/cursorselector/?utm_source=github&utm_medium=readme&utm_campaign=glaze): previews and applies cursor schemes, free.
- [All apps](https://protagonistlabs.app/?utm_source=github&utm_medium=readme&utm_campaign=glaze): Windows apps that each do one job properly.
