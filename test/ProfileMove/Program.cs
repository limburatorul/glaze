using Microsoft.Web.WebView2.Core;

namespace Glaze;

/// <summary>
/// What 2.2's data move does to a WebView2 profile, on throwaway folders in %TEMP% (never the real ones):
///  1. a profile laid out as 2.1 left it (%LOCALAPPDATA%\Glaze: WebView2\ and SponsorBlock added from app\ext),
///     with a youtube.com cookie standing in for the sign-in;
///  2. Data.Move, Resources.Extract and MainForm.LoadExtensions, the code Glaze runs at start;
///  3. the profile, opened from Browser\ under ProtagonistLabs\Glaze, still has the cookie, and SponsorBlock is
///     there once, recorded under its new folder; a second start leaves it alone.
/// Prints ok lines and exits 0, or the failure and exits 1.
/// </summary>
internal static class Test
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // "updates [picture folder]": the self-update and Glaze's own dialog and notice instead (Updates.cs).
        if (args.FirstOrDefault() == "updates") return Updates.Run(args.ElementAtOrDefault(1));
        if (args.FirstOrDefault() == "cover") return Cover();
        var root = Path.Combine(Path.GetTempPath(), "glaze-profile-" + Guid.NewGuid().ToString("N")[..8]);
        var exit = 1;
        var form = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0), Size = new Size(400, 300) };
        form.Load += async (_, _) =>
        {
            try
            {
                await Run(form, root);
                Console.WriteLine("all passed");
                exit = 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"FAILED: {ex.Message}");
            }
            form.Close();
        };
        Application.Run(form);
        try { Directory.Delete(root, true); } catch (IOException) { }
        return exit;
    }

    /// <summary>"cover": Glaze itself on a throwaway profile, muted, plays two videos, the second too old to have a large picture; upnext.json has to name each one
    /// and its picture, large, within a few seconds.</summary>
    private static int Cover()
    {
        var root = Path.Combine(Path.GetTempPath(), "glaze-cover-" + Guid.NewGuid().ToString("N")[..8]);
        Data.Move(Path.Combine(root, "Roaming"), Path.Combine(root, "Local"));
        Directory.CreateDirectory(Data.Dir);
        File.WriteAllText(Path.Combine(Data.Dir, "whats-new-seen.txt"), Updater.Current.ToString());
        Resources.Extract();
        string next = Path.Combine(Data.Dir, "upnext.json"), cover = Path.Combine(Data.Dir, "cover.jpg");
        var exit = 1;
        var form = new MainForm("https://www.youtube.com/watch?v=aqz-KE-bpKQ") { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0) };
        form.Shown += async (_, _) =>
        {
            try
            {
                var web = form.Controls.OfType<Microsoft.Web.WebView2.WinForms.WebView2>().Single();
                web.CoreWebView2InitializationCompleted += (_, _) => web.CoreWebView2.IsMuted = true;
                foreach (var (title, url) in new[] { ("Big Buck Bunny", ""), ("Sintel", "https://www.youtube.com/watch?v=eRsGyueVLvQ") })
                {
                    if (url != "") web.CoreWebView2.Navigate(url);
                    var said = "";
                    for (var i = 0; i < 80 && !(said.Contains(title) && said.Contains("\"cover\":\"cover.jpg\"")); i++)
                    {
                        await Task.Delay(250);
                        said = File.Exists(next) ? File.ReadAllText(next) : "";
                    }
                    Check(said.Contains(title) && said.Contains("\"cover\":\"cover.jpg\""), $"{title}: named, with its cover");
                    using var picture = Image.FromStream(new MemoryStream(File.ReadAllBytes(cover)));
                    Check(title == "Sintel" ? picture.Width == 320 : picture.Width > 1200, $"{title}: the cover is {picture.Width} x {picture.Height}");
                }
                exit = 0;
            }
            catch (Exception ex) { Console.WriteLine($"FAILED: {ex.Message}"); }
            form.Close();
        };
        Application.Run(form);
        if (exit == 0) Console.WriteLine(File.Exists(cover) || File.Exists(next) ? "FAILED: left behind after closing" : "ok - both files are gone after closing");
        try { Directory.Delete(root, true); } catch (IOException) { }
        return exit;
    }

    private static void Check(bool ok, string what)
    {
        if (!ok) throw new Exception(what);
        Console.WriteLine($"ok - {what}");
    }

    /// <summary>Opens the profile in a controller, runs <paramref name="work"/>, and closes it so it is written.</summary>
    private static async Task WithProfile(Form form, string folder, Func<CoreWebView2, Task> work)
    {
        var env = await CoreWebView2Environment.CreateAsync(null, folder, new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });
        var exited = new TaskCompletionSource();
        env.BrowserProcessExited += (_, _) => exited.TrySetResult();
        var controller = await env.CreateCoreWebView2ControllerAsync(form.Handle);
        await work(controller.CoreWebView2);
        controller.Close();
        if (await Task.WhenAny(exited.Task, Task.Delay(10000)) != exited.Task) Console.WriteLine("   (browser process still running after 10 s)");
    }

    private static async Task Run(Form form, string root)
    {
        var roaming = Path.Combine(root, "Roaming");
        var oldLocal = Path.Combine(root, "Local", "Glaze");
        var oldExt = Path.Combine(oldLocal, "app", "ext", "SponsorBlock");
        var repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        CopyDir(Path.Combine(repo, "extensions", "SponsorBlock"), oldExt);
        Directory.CreateDirectory(Path.Combine(roaming, "Glaze"));
        File.WriteAllText(Path.Combine(roaming, "Glaze", "settings.json"), """{"onTop":true}""");

        // 1. As 2.1 left it.
        await WithProfile(form, Path.Combine(oldLocal, "WebView2"), async core =>
        {
            await core.Profile.AddBrowserExtensionAsync(oldExt);
            var cookie = core.CookieManager.CreateCookie("glaze_test", "signed-in", ".youtube.com", "/");
            cookie.Expires = DateTime.UtcNow.AddYears(1);
            core.CookieManager.AddOrUpdateCookie(cookie);
            // AddOrUpdateCookie doesn't wait for the cookie store; reading back does, so it is in before the close.
            Check((await core.CookieManager.GetCookiesAsync("https://www.youtube.com")).Any(c => c.Name == "glaze_test"), "2.1 layout: the cookie is set");
        });
        Check(Preferences(Path.Combine(oldLocal, "WebView2")).Contains(Json(oldExt)), "2.1 layout: SponsorBlock recorded under %LOCALAPPDATA%\\Glaze\\app\\ext");
        // Read back before the move, so a cookie that was never written isn't blamed on the move.
        await WithProfile(form, Path.Combine(oldLocal, "WebView2"), async core =>
        {
            var cookies = await core.CookieManager.GetCookiesAsync("https://www.youtube.com");
            Check(cookies.Any(c => c.Name == "glaze_test" && c.Value == "signed-in"), $"2.1 layout: the cookie is saved ({cookies.Count} cookies)");
        });

        // 2. Glaze 2.2 starting.
        Data.Move(roaming, Path.Combine(root, "Local"));
        Check(Data.Dir == Path.Combine(roaming, "ProtagonistLabs", "Glaze") && Data.Browser == Path.Combine(Data.Dir, "Browser"), "Data.Move: both folders moved");
        Check(File.ReadAllText(Path.Combine(Data.Dir, "settings.json")).Contains("onTop") && !Directory.Exists(oldLocal), "settings and profile are in the new folder, nothing left behind");
        Resources.Extract();

        for (var start = 1; start <= 2; start++)
        {
            await WithProfile(form, Path.Combine(Data.Browser, "WebView2"), async core =>
            {
                var before = (await core.Profile.GetBrowserExtensionsAsync()).Count(e => e.Name.Contains("SponsorBlock", StringComparison.OrdinalIgnoreCase));
                Console.WriteLine($"   start {start}: SponsorBlock listed before LoadExtensions: {before}");
                await MainForm.LoadExtensions(core.Profile);
                var cookies = await core.CookieManager.GetCookiesAsync("https://www.youtube.com");
                Check(cookies.Any(c => c.Name == "glaze_test" && c.Value == "signed-in"), $"start {start}: the cookie survived the move");
                var sponsorBlock = (await core.Profile.GetBrowserExtensionsAsync()).Where(e => e.Name.Contains("SponsorBlock", StringComparison.OrdinalIgnoreCase)).ToList();
                Check(sponsorBlock.Count == 1 && sponsorBlock[0].IsEnabled, $"start {start}: SponsorBlock installed once, enabled ({sponsorBlock.Count} found)");
            });
            var prefs = Preferences(Path.Combine(Data.Browser, "WebView2"));
            var paths = string.Join(", ", System.Text.RegularExpressions.Regex.Matches(prefs, "\"path\":\"([^\"]*SponsorBlock)\"").Select(m => m.Groups[1].Value).Distinct());
            // The old record stays in the preferences (WebView2 no longer lists an extension whose folder is gone,
            // so there is nothing to remove it with); Chromium skips it at every start.
            Check(prefs.Contains(Json(Path.Combine(Resources.Extensions, "SponsorBlock"))), $"start {start}: recorded under the new folder ({paths})");
        }

        // What's new, from the unpacked page files, as after an update from 2.0.5; its Close button closes it.
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(Data.Browser, "WebView2"), new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = true });
        var whatsNew = new WhatsNewForm(form, env, "2.0.5") { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, 0) };
        var closed = new TaskCompletionSource();
        whatsNew.FormClosed += (_, _) => closed.TrySetResult();
        whatsNew.Show(form);
        var web = whatsNew.Controls.OfType<Microsoft.Web.WebView2.WinForms.WebView2>().Single();
        string state = "";
        for (var i = 0; i < 40 && !state.Contains("1920"); i++)
        {
            await Task.Delay(250);
            if (web.CoreWebView2 != null) state = await web.CoreWebView2.ExecuteScriptAsync("document.getElementById('title').textContent + ' | ' + document.querySelectorAll('nav button').length + ' | ' + document.querySelector('.banner img')?.getAttribute('src') + ' ' + document.querySelector('.banner img')?.naturalWidth");
        }
        Check(state == "\"What's new in Glaze 2.2.15 | 2 | whats-new/2.2.jpg 1920\"", $"What's new after an update from 2.0.5, under 2.2's own picture: {state}");
        await using (var png = File.Create(Path.Combine(Path.GetTempPath(), "glaze-whatsnew-test.png")))
            await web.CoreWebView2!.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, png);
        await web.CoreWebView2!.ExecuteScriptAsync("document.getElementById('close').click()");
        Check(await Task.WhenAny(closed.Task, Task.Delay(5000)) == closed.Task, "its Close button closes the window");
    }

    private static string Json(string path) => path.Replace("\\", "\\\\");

    /// <summary>Where Chromium records extension folders.</summary>
    private static string Preferences(string folder)
    {
        var dir = Path.Combine(folder, "EBWebView", "Default");
        return string.Concat(new[] { "Preferences", "Secure Preferences" }.Select(f => Path.Combine(dir, f)).Where(File.Exists).Select(File.ReadAllText));
    }

    private static void CopyDir(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
