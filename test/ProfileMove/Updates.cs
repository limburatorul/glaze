using System.Drawing.Imaging;
using System.Net;
using System.Security.Cryptography;
using Microsoft.Web.WebView2.WinForms;

namespace Glaze;

/// <summary>
/// The self-update against a server on 127.0.0.1, a scratch folder and stand-ins: nothing is installed, started or
/// read from the real data. With a folder as the second argument it also saves pictures of the dialogs, What's new,
/// the Settings button and the top bar button.
///   dotnet run --project test\ProfileMove -- updates [folder]
/// </summary>
internal static class Updates
{
    private static readonly byte[] Setup = RandomNumberGenerator.GetBytes(3 * 1024 * 1024);
    private static string _mode = "good"; // good, down, wrong, slow, limited
    private static int _downloads;
    private static readonly List<string> Ran = [];

    public static int Run(string? pictures)
    {
        var root = Path.Combine(Path.GetTempPath(), "glaze-update-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        var port = 20000 + Environment.ProcessId % 20000;
        var url = $"http://127.0.0.1:{port}/";
        using var server = new HttpListener();
        server.Prefixes.Add(url);
        server.Start();
        _ = Serve(server, url);

        Updater.Feed = url + "latest";
        Updater.Page = url + "page/latest";
        Updater.Folder = Path.Combine(root, "downloads");
        Updater.Exe = Path.Combine(root, "Glaze.exe");
        Dialog.Offscreen = true;
        Updater.Published = true;
        Updater.Portable = false;
        Updater.RunSetup = path => { Ran.Add(path); return Task.FromResult(1); };
        Updater.Swap = next => Ran.Add(next);

        var exit = 1;
        var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), Size = new Size(400, 300) };
        owner.Load += async (_, _) =>
        {
            try
            {
                await Checks(owner);
                if (pictures != null) await Pictures(owner, pictures, root);
                Console.WriteLine("all passed");
                exit = 0;
            }
            catch (Exception ex) { Console.WriteLine($"FAILED: {ex.Message}\n{ex.StackTrace}"); }
            owner.Close();
        };
        Application.Run(owner);
        server.Stop();
        try { Directory.Delete(root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return exit;
    }

    private static async Task Serve(HttpListener server, string url)
    {
        while (server.IsListening)
        {
            HttpListenerContext context;
            try { context = await server.GetContextAsync(); }
            catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException) { return; }
            _ = Answer(context, url);
        }
    }

    private static async Task Answer(HttpListenerContext context, string url)
    {
        try
        {
            var response = context.Response;
            var path = context.Request.Url!.AbsolutePath;
            if (path == "/page/latest") response.Redirect(url + "page/tag/v99.0.0");
            else if (path.StartsWith("/page/tag/")) { }
            else if (path.StartsWith("/page/download/")) response.ContentLength64 = Setup.Length; // a HEAD: the size, no body
            else if (path == "/latest" && _mode == "limited") response.StatusCode = 403;
            else if (path == "/latest")
            {
                var sha = Convert.ToHexString(SHA256.HashData(Setup)).ToLowerInvariant();
                var json = $$"""{"tag_name":"v99.0.0","body":"## Notes\n- **Faster** pages, and a fix for the wallpaper.\n- More.","assets":[{"name":"Glaze-Setup-99.0.0.exe","size":{{Setup.Length}},"digest":"sha256:{{sha}}","browser_download_url":"{{url}}setup"},{"name":"Glaze-99.0.0-portable.exe","size":{{Setup.Length}},"digest":"sha256:{{sha}}","browser_download_url":"{{url}}setup"}]}""";
                await response.OutputStream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(json));
            }
            else
            {
                _downloads++;
                if (_mode == "down") response.StatusCode = 500;
                else
                {
                    var bytes = _mode == "wrong" ? new byte[Setup.Length] : Setup;
                    response.ContentLength64 = bytes.Length;
                    await response.OutputStream.WriteAsync(bytes.AsMemory(0, bytes.Length / 2));
                    if (_mode == "slow") await Task.Delay(3000);
                    await response.OutputStream.WriteAsync(bytes.AsMemory(bytes.Length / 2));
                }
            }
            response.Close();
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException) { }
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
        Console.WriteLine($"ok - {what}");
    }

    /// <summary>Nothing of Glaze's but the window it already had.</summary>
    private static bool NothingFloats => Application.OpenForms.Count == 1;

    private static async Task Checks(Form owner)
    {
        var file = Path.Combine(Updater.Folder, "Glaze-Setup-99.0.0.exe");

        _mode = "limited";
        var offered = await Updater.Latest();
        Check(offered is { Tag: "v99.0.0", Sha256: null } && offered.AssetSize == Setup.Length && offered.AssetUrl.EndsWith("/page/download/v99.0.0/Glaze-Setup-99.0.0.exe"),
            "the API refuses (403): the release is still found, by its page and its file's address");

        _mode = "down";
        var answer = await Updater.Check(owner, manual: false);
        Check(answer == null && NothingFloats && Updater.Waiting == null && !File.Exists(file) && !File.Exists(file + ".part"), "failed download: silent, nothing kept");

        _mode = "wrong";
        await Updater.Check(owner, manual: false);
        Check(_downloads == 2 && NothingFloats && Updater.Waiting == null && Directory.GetFiles(Updater.Folder).Length == 0, "wrong checksum: deleted, nothing offered");

        _mode = "good";
        File.WriteAllText(Path.Combine(Updater.Folder, "Glaze-Setup-1.0.0.exe"), "old");
        await Updater.Check(owner, manual: false);
        Check(_downloads == 3 && File.ReadAllBytes(file).SequenceEqual(Setup), "tried again at the next check: downloaded without a question");
        Check(Directory.GetFiles(Updater.Folder).Length == 1, "the setup of another version is deleted");
        Check(NothingFloats && Updater.Waiting?.Tag == "v99.0.0", "offered by the button in the top bar and in Settings, nothing floats");
        Check(Ran.Count == 0, "nothing installed by itself");

        owner.WindowState = FormWindowState.Minimized;
        Updater.Forget();
        await Updater.Check(owner, manual: false);
        await Updater.Check(owner, manual: false);
        Check(_downloads == 3 && NothingFloats && Updater.Waiting != null, "after a restart, window minimised: the file is reused, still nothing floats");
        owner.WindowState = FormWindowState.Normal;

        answer = await Updater.Check(owner, manual: true);
        Check(answer == "Glaze 99.0.0 is waiting to be installed." && _downloads == 3 && Ran.Count == 0 && NothingFloats, "manual check: a line under the button, nothing pops up");

        await Updater.Install(Updater.Waiting!);
        Check(Ran.SequenceEqual([file]) && NothingFloats && Updater.Trouble!.StartsWith("Update not installed.") && Updater.Waiting != null,
            "one press runs the setup; Glaze still here: the button says Update not installed, nothing floats");

        Ran.Clear();
        File.WriteAllText(file, "changed by another program");
        _mode = "down";
        await Updater.Install(Updater.Waiting!);
        Check(Ran.Count == 0 && !File.Exists(file) && NothingFloats && Updater.Trouble!.StartsWith("Update not installed."),
            "file changed after the download: deleted, not run, the failed download said on the button");

        _mode = "good";
        File.WriteAllText(file, "changed by another program");
        await Updater.Install(Updater.Waiting!);
        Check(Ran.SequenceEqual([file]) && File.ReadAllBytes(file).SequenceEqual(Setup), "changed file downloaded again, only the good one runs");

        Ran.Clear();
        Updater.Portable = true;
        Updater.Forget();
        await Updater.Check(owner, manual: false);
        await Updater.Install(Updater.Waiting!);
        Check(Ran.SequenceEqual([Updater.Exe + ".new"]) && File.ReadAllBytes(Updater.Exe + ".new").SequenceEqual(Setup),
            "portable copy: the checked file is put beside the exe for the swap");
        Updater.Portable = false;

        Ran.Clear();
        var before = _downloads;
        Updater.Forget();
        Updater.Published = false;
        Directory.Delete(Updater.Folder, true);
        await Updater.Check(owner, manual: false);
        Check(_downloads == before && Updater.Waiting != null && NothingFloats, "run from source: only the button, nothing downloaded");
        await Updater.Install(Updater.Waiting!);
        Check(_downloads == before + 1 && Ran.SequenceEqual([file]), "its press downloads and installs, no question");
        Updater.Published = true;

        var area = new Rectangle(0, 0, 1920, 1040);
        var card = new Size(330, 150);
        Check(Look.Inside(new Point(-500, -500), card, area) == Point.Empty && Look.Inside(new Point(5000, 5000), card, area) == new Point(1590, 890)
            && Look.Inside(new Point(300, 200), card, area) == new Point(300, 200), "a dragged dialog stays inside the screen");
    }

    /// <summary>Lets <paramref name="with"/> at the dialog that says <paramref name="heading"/>, then closes it.</summary>
    private static void OnDialog(string heading, Action<Dialog> with)
    {
        var timer = new System.Windows.Forms.Timer { Interval = 200 };
        timer.Tick += (_, _) =>
        {
            if (Application.OpenForms.OfType<Dialog>().FirstOrDefault() is not { } box) return;
            timer.Dispose();
            Console.WriteLine($"ok - dialog: {heading}");
            with(box);
            box.Close();
        };
        timer.Start();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    private static void Save(Control window, string folder, string name)
    {
        using var picture = new Bitmap(window.Width, window.Height);
        window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
        picture.Save(Path.Combine(folder, name + ".png"), ImageFormat.Png);
    }

    private static async Task Pictures(Form owner, string folder, string root)
    {
        Directory.CreateDirectory(folder);
        OnDialog("Glaze couldn't use", box => Save(box, folder, "dialog-bad-image"));
        Dialog.Say(owner, "Glaze couldn't use that image", "Parameter is not valid.");
        OnDialog("Glaze needs", box => Save(box, folder, "dialog-webview2-missing"));
        Dialog.Say(owner, "Glaze needs the Microsoft Edge WebView2 Runtime", "It is not installed on this PC.\n\n" +
            "Download it from https://go.microsoft.com/fwlink/p/?LinkId=2124703 and start Glaze again.");

        // The Settings page and the top bar button, from the repo's own files.
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(root, "web"));
        async Task Page(string name, Size size, string html, Func<WebView2, Task> then)
        {
            using var form = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), ClientSize = size };
            var web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x16, 0x16, 0x1c) };
            form.Controls.Add(web);
            form.Show();
            await web.EnsureCoreWebView2Async(env);
            web.CoreWebView2.NavigateToString(html);
            await Task.Delay(1200);
            await then(web);
            await Task.Delay(800);
            await using var png = File.Create(Path.Combine(folder, name + ".png"));
            await web.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, png);
        }

        // What's new with its title bar, which DrawToBitmap leaves out.
        Data.Move(Path.Combine(root, "roaming"), Path.Combine(root, "local"));
        Resources.Extract();
        using (var news = new WhatsNewForm(owner, env, "") { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0) })
        {
            news.Show(owner);
            await Task.Delay(3000);
            using var picture = new Bitmap(news.Width, news.Height);
            using (var g = Graphics.FromImage(picture))
            {
                var dc = g.GetHdc();
                PrintWindow(news.Handle, dc, 2 /* PW_RENDERFULLCONTENT */);
                g.ReleaseHdc(dc);
            }
            picture.Save(Path.Combine(folder, "whats-new.png"), ImageFormat.Png);
            news.Close();
        }

        await Page("settings-install-button", new Size(420, 820), File.ReadAllText(Path.Combine(repo, "settings.html")), async web =>
        {
            web.CoreWebView2.PostWebMessageAsJson("""{"type":"update","version":"99.0.0"}""");
            await Task.Delay(200);
            await web.CoreWebView2.ExecuteScriptAsync("scrollTo(0, document.body.scrollHeight)");
        });
        await Page("topbar-button", new Size(900, 110), """
            <!doctype html><html><body style="margin:0;background:#16161c"><ytd-masthead style="display:flex;justify-content:flex-end;height:56px;align-items:center">
            <div id="end" style="display:flex;align-items:center"></div></ytd-masthead></body></html>
            """, async web =>
        {
            var script = File.ReadAllText(Path.Combine(repo, "app", "page.js"));
            var css = System.Text.Json.JsonSerializer.Serialize(File.ReadAllText(Path.Combine(repo, "style.css")));
            await web.CoreWebView2.ExecuteScriptAsync(File.ReadAllText(Path.Combine(repo, "app", "frame.js")));
            await web.CoreWebView2.ExecuteScriptAsync(script);
            await web.CoreWebView2.ExecuteScriptAsync($"document.adoptedStyleSheets[document.adoptedStyleSheets.length-3].replaceSync({css}); window.__glaze.update('99.0.0'); document.getElementById('yp-titlebar')?.remove()");
            await Task.Delay(1500);
            // hover one of Glaze's own buttons, for its own tooltip
            await web.CoreWebView2.ExecuteScriptAsync("document.getElementById('yp-update').dispatchEvent(new PointerEvent('pointerenter'))");
            await Task.Delay(700);
        });
        await Page("topbar-not-installed", new Size(900, 110), """
            <!doctype html><html><body style="margin:0;background:#16161c"><ytd-masthead style="display:flex;justify-content:flex-end;height:56px;align-items:center">
            <div id="end" style="display:flex;align-items:center"></div></ytd-masthead></body></html>
            """, async web =>
        {
            var script = File.ReadAllText(Path.Combine(repo, "app", "page.js"));
            var css = System.Text.Json.JsonSerializer.Serialize(File.ReadAllText(Path.Combine(repo, "style.css")));
            await web.CoreWebView2.ExecuteScriptAsync(File.ReadAllText(Path.Combine(repo, "app", "frame.js")));
            await web.CoreWebView2.ExecuteScriptAsync(script);
            await web.CoreWebView2.ExecuteScriptAsync($"document.adoptedStyleSheets[document.adoptedStyleSheets.length-3].replaceSync({css}); window.__glaze.update('99.0.0', 'Update not installed. The installer stopped.'); document.getElementById('yp-titlebar')?.remove()");
            await Task.Delay(1500);
            // hover one of Glaze's own buttons, for its own tooltip
            await web.CoreWebView2.ExecuteScriptAsync("document.getElementById('yp-update').dispatchEvent(new PointerEvent('pointerenter'))");
            await Task.Delay(700);
        });
    }
}
