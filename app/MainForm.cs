using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Glaze;

public sealed class MainForm : Form
{
    private const string Home = "https://www.youtube.com";

    // "Info sub player" off → the player fills everything under the top bar.
    // YouTube sizes this chain of containers from JS, so every level is forced to 100%.
    private const string FullPlayerCss = """
        ytd-watch-flexy #full-bleed-container { height: calc(100vh - 56px) !important; max-height: none !important; }
        ytd-watch-flexy #player-container-outer, ytd-watch-flexy #player-container-inner,
        ytd-watch-flexy #player-container, ytd-watch-flexy #player, ytd-watch-flexy #movie_player,
        ytd-watch-flexy .html5-video-container { height: 100% !important; max-height: none !important; padding-top: 0 !important; }
        ytd-watch-flexy video { width: 100% !important; height: 100% !important; left: 0 !important; top: 0 !important; object-fit: contain !important; }
        """;

    // Suggestions on → they leave the right-hand column for a grid under the title block (or right under the
    // player without it), sized like the home grid (--yp-card), before the comments. The containers around
    // them step aside (display: contents) so the suggestions can sit between the title and the comments.
    private const string RelatedGridCss = """
        ytd-watch-flexy #columns { flex-direction: column !important; }
        ytd-watch-flexy #primary, ytd-watch-flexy #primary-inner, ytd-watch-flexy #below { display: contents !important; }
        ytd-watch-flexy #below > :has(ytd-comments) { order: 2; }
        ytd-watch-flexy #secondary { order: 1; width: auto !important; min-width: 0 !important; max-width: none !important; padding: 0 !important; }
        #related ytd-item-section-renderer #contents {
          display: grid !important; gap: 0 16px;
          grid-template-columns: repeat(auto-fill, minmax(min(var(--yp-card, 300px), 100%), 1fr));
        }
        #related ytd-item-section-renderer #contents > :not(yt-lockup-view-model) { grid-column: 1 / -1; }
        #related yt-lockup-view-model .ytLockupViewModelHost { flex-direction: column !important; margin-bottom: 16px; }
        #related yt-lockup-view-model .ytLockupViewModelContentImage { width: 100% !important; max-width: none !important; margin: 0 0 12px !important; }
        """;

    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x0e, 0x0e, 0x12) };
    private CoreWebView2Environment? _env;
    private SettingsForm? _settings;
    private WhatsNewForm? _whatsNew;
    // The last version whose What's new was closed.
    private static string SeenFile => Path.Combine(Data.Dir, "whats-new-seen.txt");
    private string _frameJs = "", _pageJs = "", _baseCss = "";
    private (FormWindowState State, Rectangle Bounds)? _beforeFullScreen;
    // The page a start was asked to open (a youtube.com address on the command line), else YouTube's home.
    private string _startUrl;

    public MainForm(string? url)
    {
        _startUrl = url ?? Home;
        Text = "Glaze";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        Size = new Size(1280, 800);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(0x0e, 0x0e, 0x12);
        TopMost = Settings.Bool("onTop");
        Controls.Add(_web);
        // The WinForms control turns WebView2's accelerator keys into KeyDown; Handled keeps them from the page.
        _web.KeyDown += OnKey;
        Load += async (_, _) => await Start();
        Resize += (_, _) => Run($"window.__glazeFrame && window.__glazeFrame.maximized({Js(WindowState == FormWindowState.Maximized)}); " +
            $"window.__glaze && window.__glaze.shown({Js(WindowState != FormWindowState.Minimized)})");
    }

    private async Task Start()
    {
        try
        {
            _env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Data.Browser, "WebView2"),
                new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });
            await _web.EnsureCoreWebView2Async(_env);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            // Part of Windows 11, but it can be removed; without it there is nothing to show.
            Dialog.Say(this, "Glaze needs the Microsoft Edge WebView2 Runtime", "It is not installed on this PC.\n\n" +
                "Download it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and start Glaze again.");
            Close();
            return;
        }

        var core = _web.CoreWebView2;
        // Browser shortcuts (print, find, zoom, reload...) are off; the ones Glaze has are handled below.
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        // `app-region: drag` in style.css is what makes YouTube's top bar move the window.
        core.Settings.IsNonClientRegionSupportEnabled = true;
        // YouTube follows the OS theme by default → force dark. Cookie "wide=1" = theater mode.
        core.Profile.PreferredColorScheme = CoreWebView2PreferredColorScheme.Dark;
        var wide = core.CookieManager.CreateCookie("wide", "1", ".youtube.com", "/");
        wide.Expires = DateTime.UtcNow.AddYears(5);
        core.CookieManager.AddOrUpdateCookie(wide);

        await LoadExtensions(core.Profile);

        _frameJs = Resources.Text("frame.js").Replace("%ICON%",
            "data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(Resources.Web, "icon.png"))));
        _pageJs = Resources.Text("page.js");
        _baseCss = Resources.Text("style.css");

        core.AddWebResourceRequestedFilter(WallpaperHost + "*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += ServeWallpaper;
        await Register();
        // The window's state, which changes too often to go into the registered script.
        core.DOMContentLoaded += (_, _) => Run($"window.__glazeFrame && (window.__glazeFrame.maximized({Js(WindowState == FormWindowState.Maximized)}), " +
            $"window.__glazeFrame.fullscreen({Js(_beforeFullScreen != null)}))");
        core.WebMessageReceived += OnMessage;
        // Links that try to open a new window stay in this one. Anything that isn't a web page - SponsorBlock
        // opens its welcome page as a tab on first run - has no tab to go to and is dropped, as in Electron.
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (e.Uri.StartsWith("https://") || e.Uri.StartsWith("http://")) core.Navigate(e.Uri);
        };
        core.ContainsFullScreenElementChanged += (_, _) => SetFullScreen(core.ContainsFullScreenElement);
        core.DocumentTitleChanged += (_, _) => Text = core.DocumentTitle is { Length: > 0 } t ? t : "Glaze";
        core.Navigate(_startUrl);

        Updater.WaitingChanged += ShowWaiting;
        Updater.StartChecks(this);

        // Once after an update, and on the first start: this version's notes, or every one since the last
        // seen. Counted as seen when closed, not when opened, so notes that never reached the screen come back.
        var seen = File.Exists(SeenFile) ? File.ReadAllText(SeenFile).Trim() : "";
        if (seen != Updater.Current.ToString()) ShowWhatsNew(seen);
    }

    /// <summary>Every unpacked extension bundled in the exe (SponsorBlock). Installed into the profile
    /// once; after that WebView2 loads it itself from the same folder, which each update rewrites.
    /// The profile records that folder's full path. Once the data moved (2.2) the recorded folder is gone,
    /// WebView2 no longer lists the extension, and it is added again from the new one, here - measured by
    /// test\ProfileMove, which also shows the sign-in cookies surviving the move.</summary>
    internal static async Task LoadExtensions(CoreWebView2Profile profile)
    {
        if (!Directory.Exists(Resources.Extensions)) return;
        var installed = await profile.GetBrowserExtensionsAsync();
        foreach (var dir in Directory.GetDirectories(Resources.Extensions))
        {
            if (!File.Exists(Path.Combine(dir, "manifest.json"))) continue;
            var name = Path.GetFileName(dir);
            if (installed.Any(e => e.Name.Contains(name, StringComparison.OrdinalIgnoreCase))) continue;
            try { await profile.AddBrowserExtensionAsync(dir); }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                System.Diagnostics.Debug.WriteLine($"Extension {name} failed to load: {ex.Message}");
            }
        }
    }

    /// <summary>Where the image picked in Settings is kept, as background.jpg / .png / .webp.</summary>
    public static string PickedBackgroundDir => Data.Dir;
    public static readonly string[] BackgroundTypes = ["jpg", "png", "webp"];

    /// <summary>The wallpaper behind the glass: the image picked in Settings, else a background.* next to
    /// Glaze.exe (how it was chosen before Settings could), else the one Glaze ships with.</summary>
    private static string? WallpaperFile() => new[] { PickedBackgroundDir, AppContext.BaseDirectory }
        .SelectMany(dir => BackgroundTypes.Select(e => Path.Combine(dir, $"background.{e}")))
        .Append(Path.Combine(Resources.Web, "background.png")).FirstOrDefault(File.Exists);

    /// <summary>Where the page loads the wallpaper from (WebResourceRequested hands it the file), not the
    /// image itself as text: that was megabytes to pass and parse on every page load. The file's date in
    /// the address, so a newly picked one is not taken from the cache.</summary>
    private const string WallpaperHost = "https://glaze.invalid/";
    private static string? WallpaperUrl() =>
        WallpaperFile() is { } file ? $"{WallpaperHost}background?{File.GetLastWriteTimeUtc(file).Ticks}" : null;

    private void ServeWallpaper(object? sender, CoreWebView2WebResourceRequestedEventArgs e)
    {
        var file = WallpaperFile();
        e.Response = file == null
            ? _env!.CreateWebResourceResponse(null, 404, "Not Found", "")
            // Read whole, not streamed: an open file could not be replaced from Settings meanwhile.
            // Readable by YouTube only (CORS), which blurs it in a canvas (page.js).
            : _env!.CreateWebResourceResponse(new MemoryStream(File.ReadAllBytes(file)), 200, "OK",
                $"Content-Type: image/{Path.GetExtension(file)[1..].Replace("jpg", "jpeg")}\n" +
                "Access-Control-Allow-Origin: https://www.youtube.com\nCache-Control: max-age=31536000, immutable");
    }

    private static string OptionsCss() => string.Join("\n", new[]
    {
        Settings.Bool("related") ? RelatedGridCss : "#related { display: none !important; }",
        Settings.Bool("comments") ? null : "ytd-comments#comments { display: none !important; }",
        Settings.Bool("info") ? null : FullPlayerCss,
        // Without the title block: the columns under the player go too, unless suggestions or comments are
        // still wanted there (scroll down to them) - then only the title block goes.
        Settings.Bool("info") ? null : Settings.Bool("related") || Settings.Bool("comments")
            ? "ytd-watch-flexy ytd-watch-metadata { display: none !important; }"
            : "ytd-watch-flexy #columns { display: none !important; }",
        Settings.Bool("ambient") ? "#yp-ambient { display: block !important; }" : null,
        FormattableString.Invariant($"html {{ --glass-blur-scale: {Settings.Number("blur")}; --yp-card: {Settings.Number("card")}px; --bg-dim: {Settings.Number("bgDim")}; --bg-blur: {Settings.Number("bgBlur")}; }}"),
    }.Where(s => s != null));

    /// <summary>A later start of Glaze, handed over by Program: come forward, and open its page if it
    /// brought one (already checked to be on YouTube).</summary>
    public void Open(string? url)
    {
        // SW_RESTORE, not WindowState = Normal: a window minimised while maximized comes back maximized.
        if (WindowState == FormWindowState.Minimized) Native.ShowWindow(Handle, Native.SW_RESTORE);
        Activate();
        if (url == null) return;
        // Kept as well, in case Start() is still on its way to its first navigation.
        _startUrl = url;
        _web.CoreWebView2?.Navigate(url);
    }

    /// <summary>Saves the video playing to Watch later (page.js), as Dock Labs' player asks.</summary>
    public void WatchLater() => Run("window.__glaze && window.__glaze.watchLater()");

    public static bool OnYouTube(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" && u.Host == "www.youtube.com";

    /// <summary>
    /// The scripts run as each page's document is created, before YouTube's own, so its restyling is there
    /// from the first frame drawn rather than after the page has loaded. The window's buttons on every
    /// page; on anything but YouTube (Google's sign-in) a Glaze title bar too, and YouTube's restyling only
    /// on YouTube. Not in frames: YouTube's ads and embeds are pages of their own. The settings go in
    /// with it, so it is registered again when they change (the page open now is told directly).
    /// </summary>
    private string? _scriptId;
    private int _registering;
    private async Task Register()
    {
        var core = _web.CoreWebView2;
        var n = ++_registering;
        var id = await core.AddScriptToExecuteOnDocumentCreatedAsync($$"""
            if (window === window.top) {
            {{_frameJs}}
            if (location.hostname === 'www.youtube.com') {
            {{_pageJs}}
            window.__glaze.css({{Js(_baseCss)}}, {{Js(OptionsCss())}});
            window.__glaze.background({{Js(WallpaperUrl())}}, {{Js(Settings.Number("bgBlur"))}});
            window.__glaze.update({{Js(Updater.Waiting?.Version.ToString())}}, {{Js(Updater.Trouble)}});
            }
            }
            """);
        // A later change (a slider being dragged) registered after this one: that one stays.
        if (n != _registering) { core.RemoveScriptToExecuteOnDocumentCreated(id); return; }
        if (_scriptId != null) core.RemoveScriptToExecuteOnDocumentCreated(_scriptId);
        _scriptId = id;
    }

    /// <summary>A downloaded update is offered in YouTube's top bar and in Settings until it is installed.</summary>
    private void ShowWaiting()
    {
        if (_web.IsDisposed) return;
        Run($"window.__glaze && window.__glaze.update({Js(Updater.Waiting?.Version.ToString())}, {Js(Updater.Trouble)})");
        _ = Register();
        _settings?.PostWaiting();
    }

    private void Run(string script)
    {
        if (_web.CoreWebView2 != null) _ = _web.CoreWebView2.ExecuteScriptAsync(script);
    }

    private static string Js<T>(T value) => JsonSerializer.Serialize(value);

    /// <summary>Called by the settings window after it stored a change.</summary>
    public void SettingChanged(string key)
    {
        if (key == "onTop") { TopMost = Settings.Bool("onTop"); return; }
        Run($"window.__glaze && window.__glaze.css(null, {Js(OptionsCss())})");
        if (key == "bgBlur") BackgroundChanged();
        else _ = Register();
    }

    /// <summary>Called by the settings window after it picked or removed a background image.</summary>
    public void BackgroundChanged()
    {
        Run($"window.__glaze && window.__glaze.background({Js(WallpaperUrl())}, {Js(Settings.Number("bgBlur"))})");
        _ = Register();
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch (JsonException) { return; }
        switch (msg?["type"]?.GetValueKind() == JsonValueKind.String ? (string?)msg["type"] : null)
        {
            // Only youtube.com has the settings button.
            case "openSettings" when OnYouTube(e.Source):
                ShowSettings();
                break;
            // "Install version x" in the top bar: the press is the answer, nothing is asked again.
            case "showUpdate" when OnYouTube(e.Source) && Updater.Waiting is { } waiting:
                BeginInvoke(() => _ = Updater.Install(waiting));
                break;
            // Buy me a pizza, beside the settings button: the page in the user's browser.
            case "pizza" when OnYouTube(e.Source):
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("https://buymeacoffee.com/protagonistlabs") { UseShellExecute = true });
                break;
            // What plays next (page.js), for a taskbar's player to show.
            case "upNext" when OnYouTube(e.Source):
                _ = UpNext(msg!);
                break;
            // The window's own buttons are on every page (frame.js), Google's sign-in included. The most any
            // page can do with these is minimise, maximise or close the window.
            case "window":
                switch (msg!["action"]?.GetValueKind() == JsonValueKind.String ? (string?)msg["action"] : null)
                {
                    case "minimize": WindowState = FormWindowState.Minimized; break;
                    case "maximize": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
                    case "close": Close(); break;
                }
                break;
        }
    }

    /// <summary>Where the next videos are kept for a taskbar (Dock Labs) to read: what plays now and the
    /// next five. The taskbar plays one by starting Glaze with its address (the hand-off in Program).
    /// Gone while Glaze is closed.</summary>
    private static string UpNextFile => Path.Combine(Data.Dir, "upnext.json");

    /// <summary>The video's picture as large as YouTube has it, for a widget (Desk Labs) to show: the browser
    /// hands Windows' media controls one of 150 pixels. upnext.json names it once it is the current video's.</summary>
    private static string CoverFile => Path.Combine(Data.Dir, "cover.jpg");
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 8 << 20 };
    private string _coverAsked = "", _coverReady = "";
    private JsonNode? _upNext;

    /// <summary>Writes what page.js sent, and again when the video's cover has come.</summary>
    internal async Task UpNext(JsonNode msg)
    {
        var video = msg["video"]?.GetValueKind() == JsonValueKind.String ? (string)msg["video"]! : "";
        if (!System.Text.RegularExpressions.Regex.IsMatch(video, @"\A[A-Za-z0-9_-]{11}\z")) video = "";
        var another = video != _coverAsked;
        if (another) (_coverAsked, _coverReady) = (video, "");
        _upNext = msg;
        WriteUpNext(msg, _coverReady != "");
        if (!another || video == "") return;
        try
        {
            // The first two are 1280 x 720, and very old videos have neither; the last one always is.
            foreach (var size in new[] { "maxresdefault", "hq720", "mqdefault" })
            {
                using var answer = await Http.GetAsync($"https://i.ytimg.com/vi/{video}/{size}.jpg");
                if (!answer.IsSuccessStatusCode) continue;
                var picture = await answer.Content.ReadAsByteArrayAsync();
                if (video != _coverAsked || IsDisposed) return; // another video meanwhile
                File.WriteAllBytes(CoverFile + ".tmp", picture);
                File.Move(CoverFile + ".tmp", CoverFile, true);
                _coverReady = video;
                WriteUpNext(_upNext, true); // the list may have changed since
                return;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"[cover] {ex.Message}");
        }
    }

    /// <summary>What page.js sent, checked: it is a page's word, so only short strings and
    /// youtube.com addresses go into the file.</summary>
    private static void WriteUpNext(JsonNode msg, bool cover)
    {
        static string Short(JsonNode? node) =>
            node?.GetValueKind() == JsonValueKind.String ? ((string?)node ?? "")[..Math.Min(((string?)node ?? "").Length, 300)] : "";
        var items = new JsonArray();
        if (msg["items"] is JsonArray sent)
            foreach (var item in sent.Take(5))
            {
                var url = Short(item?["url"]);
                if (item is not JsonObject || !OnYouTube(url)) continue;
                items.Add(new JsonObject { ["title"] = Short(item["title"]), ["channel"] = Short(item["channel"]), ["time"] = Short(item["time"]), ["url"] = url });
            }
        var file = new JsonObject { ["current"] = Short(msg["current"]), ["items"] = items };
        if (cover) file["cover"] = Path.GetFileName(CoverFile);
        try
        {
            var temp = UpNextFile + ".tmp";
            File.WriteAllText(temp, file.ToJsonString());
            File.Move(temp, UpNextFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"[upnext] not written: {ex.Message}");
        }
    }

    /// <summary>What's new: <paramref name="since"/> null for every release (Settings), "" for this version's,
    /// a version for everything after it.</summary>
    public void ShowWhatsNew(string? since = null)
    {
        if (_env == null) return;
        if (_whatsNew != null) { _whatsNew.Activate(); return; }
        _whatsNew = new WhatsNewForm(this, _env, since);
        _whatsNew.FormClosed += (_, _) =>
        {
            if (_whatsNew == null) return; // Glaze is closing (OnFormClosing): not read
            _whatsNew = null;
            File.WriteAllText(SeenFile, Updater.Current.ToString());
        };
        _whatsNew.Show(this);
    }

    public void ShowSettings()
    {
        if (_env == null) return;
        if (_settings != null) { _settings.Activate(); return; }
        _settings = new SettingsForm(this, _env);
        _settings.FormClosed += (_, _) => _settings = null;
        _settings.Show(this);
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        if (_web.CoreWebView2 == null) return;
        Action? action = e.KeyData switch
        {
            Keys.Control | Keys.Oemcomma => ShowSettings,
            Keys.Control | Keys.T => () => { Settings.Set("onTop", JsonValue.Create(!Settings.Bool("onTop"))); SettingChanged("onTop"); },
            Keys.Alt | Keys.Left => () => { if (_web.CanGoBack) _web.GoBack(); },
            Keys.Alt | Keys.Right => () => { if (_web.CanGoForward) _web.GoForward(); },
            Keys.F5 => _web.Reload,
            Keys.F11 => () =>
            {
                // The player's own full screen is left through the page, which then tells us.
                if (_web.CoreWebView2.ContainsFullScreenElement) Run("document.exitFullscreen()");
                else SetFullScreen(_beforeFullScreen == null);
            },
            Keys.Control | Keys.Shift | Keys.I => _web.CoreWebView2.OpenDevToolsWindow,
            _ => null,
        };
        if (action == null) return;
        e.Handled = true;
        // Not run here: WebView2 waits for this handler before it goes on, and an action that talks back to
        // it (always on top, full screen, reload) would then wait on WebView2 in turn. Queued instead.
        BeginInvoke(action);
    }

    private void SetFullScreen(bool on)
    {
        if (on == (_beforeFullScreen != null)) return;
        if (on)
        {
            _beforeFullScreen = (WindowState, WindowState == FormWindowState.Normal ? Bounds : RestoreBounds);
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            Bounds = Screen.FromControl(this).Bounds;
        }
        else
        {
            var (state, bounds) = _beforeFullScreen!.Value;
            _beforeFullScreen = null;
            FormBorderStyle = FormBorderStyle.Sizable;
            Bounds = bounds;
            WindowState = state;
        }
        Run($"window.__glazeFrame && window.__glazeFrame.fullscreen({Js(on)})");
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.DarkTitleBar(Handle);
    }

    /// <summary>
    /// Google rotates its sign-in cookies while YouTube is open, and WebView2 writes cookies to disk only
    /// now and then. Left open when Windows shuts down, Glaze was killed with the fresh cookies still in
    /// memory, and the next start opened YouTube signed out. So the close waits for WebView2's browser
    /// process to exit, which is when it has saved everything.
    /// A close by the user is put off for that wait, with the window already hidden. Windows shutting down
    /// is never put off (a cancelled close there shows "this app is preventing shutdown"): the answer is
    /// yes, and the same wait is done in OnFormClosed, once Windows says the shutdown is going ahead.
    /// </summary>
    private bool _flushed;
    protected override async void OnFormClosing(FormClosingEventArgs e)
    {
        base.OnFormClosing(e);
        if (_flushed || e.Cancel || _env == null || e.CloseReason == CloseReason.WindowsShutDown) return;
        e.Cancel = true;
        Hide();
        using var browser = CloseWebViews();
        if (browser != null) await Task.WhenAny(browser.WaitForExitAsync(), Task.Delay(5000));
        _flushed = true;
        Close();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        // Windows gives a window about 5 s here before it ends the process anyway.
        if (!_flushed && _env != null && e.CloseReason == CloseReason.WindowsShutDown)
        {
            using var browser = CloseWebViews();
            browser?.WaitForExit(4000);
        }
        try { File.Delete(UpNextFile); File.Delete(CoverFile); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        base.OnFormClosed(e);
    }

    /// <summary>Closes every web view, which is what lets WebView2's browser process exit; returns that
    /// process, to wait for.</summary>
    private System.Diagnostics.Process? CloseWebViews()
    {
        System.Diagnostics.Process? browser = null;
        // Gone already (it crashed): nothing to wait for.
        try { if (_web.CoreWebView2 != null) browser = System.Diagnostics.Process.GetProcessById((int)_web.CoreWebView2.BrowserProcessId); }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or COMException) { }
        _settings?.Close();
        // Let go of first, so closing it here does not count as having read it.
        var whatsNew = _whatsNew;
        _whatsNew = null;
        whatsNew?.Close();
        _web.Dispose();
        return browser;
    }

    /// <summary>
    /// No title bar, but the rest of a normal window: the caption is cut off the top of the frame while
    /// the side and bottom borders stay, so resizing, snapping and the shadow keep working. YouTube's
    /// top bar takes the caption's place (page.js draws the buttons, style.css the drag region).
    /// </summary>
    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_NCCALCSIZE && m.WParam != 0 && FormBorderStyle == FormBorderStyle.Sizable)
        {
            var top = Marshal.ReadInt32(m.LParam, 4); // NCCALCSIZE_PARAMS.rgrc[0].top
            base.WndProc(ref m);
            // Maximized, Windows pushes the frame past the screen edge; keep the content on screen.
            var inset = WindowState == FormWindowState.Maximized
                ? Native.GetSystemMetrics(Native.SM_CYFRAME) + Native.GetSystemMetrics(Native.SM_CXPADDEDBORDER)
                : 0;
            Marshal.WriteInt32(m.LParam, 4, top + inset);
            m.Result = 0;
            return;
        }
        base.WndProc(ref m);
    }
}
