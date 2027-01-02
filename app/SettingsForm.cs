using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Glaze;

/// <summary>settings.html in a small acrylic window, the way the Electron build had it.</summary>
public sealed class SettingsForm : Form
{
    private const string Host = "glaze.settings";
    private const string Page = $"https://{Host}/settings.html";

    // What preload.js gave settings.html in the Electron build, so the page did not have to change.
    private const string Bridge = """
        window.ytPlayer = {
          getSettings: () => new Promise(resolve => {
            const reply = e => {
              if (e.data && e.data.type === 'settings') { window.chrome.webview.removeEventListener('message', reply); resolve(e.data.settings); }
            };
            window.chrome.webview.addEventListener('message', reply);
            window.chrome.webview.postMessage({ type: 'get' });
          }),
          setSetting: (key, value) => window.chrome.webview.postMessage({ type: 'set', key, value }),
        };
        """;

    // The footer links open in the user's browser / mail client, never inside this window.
    private static readonly Regex External = new(@"^(https://protagonistlabs\.app/|mailto:feedback@protagonistlabs\.app\?)");

    private readonly MainForm _main;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Transparent };

    public SettingsForm(MainForm main, CoreWebView2Environment env)
    {
        _main = main;
        Text = "Glaze settings";
        Icon = main.Icon;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(420, 820);
        // Black is what DWM treats as see-through once the frame covers the window (Native.Acrylic).
        BackColor = Color.Black;
        Controls.Add(_web);
        Load += async (_, _) => await Start(env);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Native.Acrylic(Handle);
    }

    private async Task Start(CoreWebView2Environment env)
    {
        await _web.EnsureCoreWebView2Async(env);
        var core = _web.CoreWebView2;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.SetVirtualHostNameToFolderMapping(Host, Resources.Web, CoreWebView2HostResourceAccessKind.DenyCors);
        await core.AddScriptToExecuteOnDocumentCreatedAsync(Bridge);
        core.NavigationStarting += (_, e) =>
        {
            if (e.Uri == Page) return;
            e.Cancel = true;
            if (External.IsMatch(e.Uri)) Process.Start(new ProcessStartInfo(e.Uri) { UseShellExecute = true });
        };
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.WebMessageReceived += OnMessage;
        core.Navigate(Page);
    }

    private void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (e.Source != Page) return;
        JsonNode? msg;
        try { msg = JsonNode.Parse(e.WebMessageAsJson); } catch (JsonException) { return; }
        var type = msg?["type"]?.GetValueKind() == JsonValueKind.String ? (string?)msg["type"] : null;
        if (type == "get")
        {
            _web.CoreWebView2.PostWebMessageAsJson($$"""{"type":"settings","settings":{{Settings.Json}}}""");
            _ = PostWorksWith();
            PostWaiting();
        }
        else if (type == "set" && msg!["key"]?.GetValueKind() == JsonValueKind.String)
        {
            var key = (string)msg["key"]!;
            if (Settings.Set(key, msg["value"])) _main.SettingChanged(key);
        }
        // Works with's page links: only the studio's site, in the user's browser, as the footer links.
        else if (type == "openPage" && msg!["url"]?.GetValueKind() == JsonValueKind.String && External.IsMatch((string)msg["url"]!))
            Process.Start(new ProcessStartInfo((string)msg["url"]!) { UseShellExecute = true });
        else if (type == "openSister" && msg!["id"]?.GetValueKind() == JsonValueKind.String) Ecosystem.OpenSister((string)msg["id"]!);
        else if (type == "pickBackground") PickBackground();
        else if (type == "checkUpdates") _ = CheckUpdates();
        else if (type == "installUpdate" && Updater.Waiting is { } waiting) _ = Updater.Install(waiting);
        else if (type == "whatsNew") _main.ShowWhatsNew();
        else if (type == "resetBackground")
        {
            RemovePickedBackground();
            _main.BackgroundChanged();
        }
    }

    /// <summary>Turns Check for updates into "Install version x.y.z" while one is waiting.</summary>
    public void PostWaiting()
    {
        if (!_web.IsDisposed) _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "update", version = Updater.Waiting?.Version.ToString(), trouble = Updater.Trouble }));
    }

    /// <summary>Settings → Check for updates: the answer is written under the button, which turns into
    /// "Install version x" when there is a newer one.</summary>
    private async Task CheckUpdates()
    {
        var answer = await Updater.Check(this, manual: true);
        if (!_web.IsDisposed) _web.CoreWebView2?.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "updateStatus", text = answer ?? "" }));
    }

    /// <summary>"Works with", read off the UI thread each time the page opens, so an app installed since
    /// shows up.</summary>
    private async Task PostWorksWith()
    {
        var worksWith = await Task.Run(Ecosystem.WorksWith);
        if (!_web.IsDisposed) _web.CoreWebView2?.PostWebMessageAsJson(worksWith.ToJsonString());
    }

    private void PickBackground()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose a background image",
            Filter = "Images (*.jpg;*.jpeg;*.png;*.webp)|*.jpg;*.jpeg;*.png;*.webp",
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var type = Path.GetExtension(dialog.FileName).TrimStart('.').ToLowerInvariant().Replace("jpeg", "jpg");
        if (!MainForm.BackgroundTypes.Contains(type)) return;
        try
        {
            // Made under another name first: an image that can't be read leaves the old background in place.
            var target = Path.Combine(MainForm.PickedBackgroundDir, type == "webp" ? "background.webp" : "background.jpg");
            Directory.CreateDirectory(MainForm.PickedBackgroundDir);
            if (type == "webp") File.Copy(dialog.FileName, target + ".new", true);
            else SaveScreenSized(dialog.FileName, target + ".new");
            RemovePickedBackground();
            File.Move(target + ".new", target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException)
        {
            Dialog.Say(this, "Glaze couldn't use that image", ex.Message);
            return;
        }
        _main.BackgroundChanged();
    }

    /// <summary>The wallpaper is read whole into YouTube's page on every load, and a photo straight off a camera (10 MB and
    /// more) never showed up. It is kept at the size of the largest screen, which is all it is shown at.
    /// (System.Drawing throws OutOfMemoryException for a file it can't read as an image.)</summary>
    private static void SaveScreenSized(string source, string target)
    {
        using var image = Image.FromFile(source);
        // Phones store a photo sideways plus a tag saying how to turn it; the resave would drop the tag.
        if (image.PropertyIdList.Contains(0x0112))
            image.RotateFlip(image.GetPropertyItem(0x0112)!.Value![0] switch
            {
                3 => RotateFlipType.Rotate180FlipNone, 6 => RotateFlipType.Rotate90FlipNone,
                8 => RotateFlipType.Rotate270FlipNone, _ => RotateFlipType.RotateNoneFlipNone,
            });
        var screen = Screen.AllScreens.Aggregate(Size.Empty, (s, x) => new Size(Math.Max(s.Width, x.Bounds.Width), Math.Max(s.Height, x.Bounds.Height)));
        var scale = Math.Min(1, Math.Max((double)screen.Width / image.Width, (double)screen.Height / image.Height));
        using var sized = new Bitmap(image, (int)Math.Round(image.Width * scale), (int)Math.Round(image.Height * scale));
        var jpeg = System.Drawing.Imaging.ImageCodecInfo.GetImageEncoders().First(c => c.FormatID == System.Drawing.Imaging.ImageFormat.Jpeg.Guid);
        using var quality = new System.Drawing.Imaging.EncoderParameters(1);
        quality.Param[0] = new System.Drawing.Imaging.EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 90L);
        sized.Save(target, jpeg, quality);
    }

    // A copy is kept, not the path: the picked file can be moved or deleted later.
    private static void RemovePickedBackground()
    {
        foreach (var type in MainForm.BackgroundTypes)
            File.Delete(Path.Combine(MainForm.PickedBackgroundDir, $"background.{type}"));
    }
}
