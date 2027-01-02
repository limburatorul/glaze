using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace Glaze;

// Self-update, the way Sysoptimizer and File Labs do it (vault: File Labs/Release si update.md):
//   • check 3 s after launch and every 60 minutes — the app stays open for a while, and a release
//     published in the morning would otherwise be invisible until a restart; Settings has a manual check;
//   • a check that fails (offline, timeout, GitHub rate limit or 5xx, an unreadable answer) throws,
//     so it is never mistaken for "nothing newer": the manual check says it couldn't check, the
//     automatic one stays quiet and tries again next hour;
//   • a newer version downloads by itself, in the background, into %TEMP%\ProtagonistLabs\Glaze, and is
//     checked against the size and SHA-256 GitHub published for it; then a button in YouTube's top bar and
//     in Settings ("Install version x") offers it until it is installed. Nothing ever floats or pops up about
//     an update. A failed download says nothing and is tried again at the next check;
//   • nothing is installed by itself. Pressing that button installs, with no second question: the file is checked again, then: the installed copy runs
//     the installer silently and waits for it (still being here afterwards means it did not install); the
//     portable one puts the new exe beside its own, and a one-shot .cmd swaps them once Glaze has quit;
//   • a release with no checksum, or a copy run from source, is not downloaded until the button is pressed.
// Two kinds of copy, two assets: the installed one has an uninstaller next to it, the portable one doesn't.
// Since 2.2 the installer is per machine. Inno's setup.exe runs as the user and asks Windows for admin
// (the UAC prompt) on its own; it stops Glaze itself and starts the new one ([Run] in installer\Glaze.iss).
public static class Updater
{
    public const string Repo = "limburatorul/glaze";

    public record Release(Version Version, string Tag, string Notes, string AssetUrl, long AssetSize, string? Sha256);

    public static Version Current => typeof(Updater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, v.Build) : new Version(0, 0, 0);

    internal static bool Portable = !File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
    /// <summary>A published single-file exe; a build run from source has Glaze.dll beside it.</summary>
    internal static bool Published = !File.Exists(Path.Combine(AppContext.BaseDirectory, "Glaze.dll"));
    // The names the Electron build used, kept because the site's download links are built from them.
    private static bool IsOurAsset(string name) => Portable
        ? name.EndsWith("-portable.exe", StringComparison.OrdinalIgnoreCase)
        : name.StartsWith("Glaze-Setup-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    private static bool _installing;
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private static readonly SemaphoreSlim Gate = new(1, 1); // never two downloads at once

    // a test points these at a local server, a scratch folder and stand-ins that start nothing
    internal static string Feed = $"https://api.github.com/repos/{Repo}/releases/latest";
    internal static string Page = $"https://github.com/{Repo}/releases/latest";
    internal static string Folder = Path.Combine(Path.GetTempPath(), "ProtagonistLabs", "Glaze");
    internal static string Exe = Environment.ProcessPath!;
    internal static Func<string, Task<int>> RunSetup = async setup =>
    {
        // Not Verb = "runas": Setup asks for admin itself, and started elevated it would bring Glaze back as administrator.
        using var process = Process.Start(new ProcessStartInfo(setup, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART") { UseShellExecute = true })!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    };
    internal static Action<string> Swap = SwapAndRestart;
    /// <summary>The newer version still to be installed, offered in Settings and YouTube's top bar.</summary>
    public static Release? Waiting { get; private set; }
    /// <summary>"Update not installed" and why, said on those same buttons until the next try.</summary>
    public static string? Trouble { get; private set; }
    public static event Action? WaitingChanged;

    public const string CheckFailed = "Couldn't check for updates — no connection or GitHub is busy. Try again later.";

    /// <summary>True for the exceptions a failed check or download throws (as opposed to a bug).</summary>
    public static bool Failed(Exception ex) =>
        ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException
            or IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception;

    /// <summary>For the test: what a restart of Glaze forgets.</summary>
    internal static void Forget() { Waiting = null; Trouble = null; }

    public static void StartChecks(Form owner)
    {
        var first = new System.Windows.Forms.Timer { Interval = 3000 };
        first.Tick += async (_, _) => { first.Dispose(); await Check(owner, manual: false); };
        first.Start();
        var every = new System.Windows.Forms.Timer { Interval = 60 * 60 * 1000 };
        every.Tick += async (_, _) => await Check(owner, manual: false);
        every.Start();
    }

    /// <summary>Looks for a newer release. Returns what to tell the user: only the manual check (Settings) gets an
    /// answer.</summary>
    public static async Task<string?> Check(Form owner, bool manual)
    {
        Release? release;
        try { release = await Latest(); }
        catch (Exception ex) when (Failed(ex))
        {
            return manual ? CheckFailed : null; // the automatic check stays quiet and tries again next hour
        }
        if (release == null || release.Version <= Current)
        {
            if (release != null) Tidy(null); // the setup that brought this version, or an older one
            SetWaiting(null);
            return manual ? $"Glaze {Current} is the latest version." : null;
        }
        // A release with no checksum, or a copy run from source, waits for the press on Install.
        if (release.Sha256 != null && Published)
        {
            if (!manual && Waiting?.Tag == release.Tag && File.Exists(PathOf(release))) return null;
            try { (await Ready(release, CancellationToken.None)).Dispose(); }
            catch (Exception ex) when (Failed(ex))
            {
                Debug.WriteLine($"Update not downloaded, tried again at the next check: {ex.Message}");
                return manual ? $"Couldn't download Glaze {release.Version}. Try again later." : null;
            }
        }
        SetWaiting(release);
        return manual ? $"Glaze {release.Version} is waiting to be installed." : null;
    }

    /// <summary>Installs, only ever on a press of Install. The file is checked again right before it runs, and held
    /// open so that nothing can write to it in between; one that is gone or changed is downloaded again first.</summary>
    public static async Task Install(Release release)
    {
        if (_installing) return;
        _installing = true;
        SetTrouble(null);
        try
        {
            using (var file = await Ready(release, CancellationToken.None))
            {
                if (Portable)
                {
                    var next = Exe + ".new";
                    await using (var copy = File.Create(next)) await file.CopyToAsync(copy);
                    Swap(next);
                    return;
                }
                await RunSetup(file.Name);
            }
            NotInstalled("Windows' permission was declined or the installer stopped.");
        }
        catch (Exception ex) when (Failed(ex))
        {
            NotInstalled(ex.Message);
        }
        finally { _installing = false; }
    }

    private static void NotInstalled(string why) => SetTrouble($"Update not installed. {why}");

    private static void SetTrouble(string? trouble)
    {
        if (Trouble == trouble) return;
        Trouble = trouble;
        WaitingChanged?.Invoke();
    }

    private static void SetWaiting(Release? release)
    {
        if (Waiting?.Tag == release?.Tag) return;
        (Waiting, Trouble) = (release, null);
        WaitingChanged?.Invoke();
    }

    /// <summary>The latest release, when it carries the asset this copy updates from (else null). Throws when
    /// GitHub couldn't be asked or its answer couldn't be read.</summary>
    public static async Task<Release?> Latest()
    {
        // The API answers an address 60 times an hour, and every Protagonist Labs app on the PC shares that.
        // github.com's page for the latest release has no such limit and redirects to the tag, which is all
        // the hourly check needs; the API is asked only when there is something newer to describe.
        using var page = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, Page), HttpCompletionOption.ResponseHeadersRead);
        page.EnsureSuccessStatusCode();
        var tag = page.RequestMessage!.RequestUri!.Segments[^1];
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) throw new JsonException($"tag {tag} is not a version");
        if (version <= Current) return new Release(version, tag, "", "", 0, null);

        using var request = new HttpRequestMessage(HttpMethod.Get, Feed);
        request.Headers.UserAgent.ParseAdd("Glaze");
        using var response = await Http.SendAsync(request);
        if (!response.IsSuccessStatusCode)
        {
            // The API refused: the release's file is still at its usual address. Without GitHub's checksum it
            // is offered, and downloaded on the press of Install, as a release with no checksum always was.
            var url = $"{Page[..^"latest".Length]}download/{tag}/{(Portable ? $"Glaze-{version}-portable.exe" : $"Glaze-Setup-{version}.exe")}";
            using var file = await Http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), HttpCompletionOption.ResponseHeadersRead);
            file.EnsureSuccessStatusCode();
            return new Release(version, tag, "", url, file.Content.Headers.ContentLength ?? throw new HttpRequestException("no size"), null);
        }
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var asset = root.GetProperty("assets").EnumerateArray()
            .FirstOrDefault(a => IsOurAsset(a.GetProperty("name").GetString() ?? ""));
        if (asset.ValueKind != JsonValueKind.Object) return null; // a release without our asset: nothing to install
        // GitHub publishes each asset's SHA-256 as "sha256:<hex>".
        var digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String ? d.GetString() : null;
        return new Release(version, tag, root.GetProperty("body").GetString() ?? "",
            asset.GetProperty("browser_download_url").GetString()!, asset.GetProperty("size").GetInt64(),
            digest?.StartsWith("sha256:") == true ? digest[7..] : null);
    }

    internal static string PathOf(Release release) =>
        Path.Combine(Folder, Portable ? $"Glaze-{release.Version}-portable.exe" : $"Glaze-Setup-{release.Version}.exe");

    /// <summary>The file, on the disk and just checked: the one downloaded earlier when it is still right, downloaded
    /// now otherwise. It comes back open for reading, so nothing can write to it while it is open.</summary>
    internal static async Task<FileStream> Ready(Release release, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try
        {
            var path = PathOf(release);
            Tidy(path);
            if (await Verified(release) is { } waiting) return waiting;
            var part = path + ".part";
            try
            {
                Directory.CreateDirectory(Folder);
                using (var response = await Http.GetAsync(release.AssetUrl, HttpCompletionOption.ResponseHeadersRead, token))
                {
                    response.EnsureSuccessStatusCode();
                    await using var source = await response.Content.ReadAsStreamAsync(token);
                    await using var file = File.Create(part);
                    await source.CopyToAsync(file, token);
                }
                // The size catches a cut-off download; the checksum catches everything else. This file is about
                // to be run, so one that differs from what was published never is.
                if (await Open(part, release) is not { } good)
                    throw new IOException("The download doesn't match what GitHub published for it.");
                good.Dispose();
                File.Move(part, path, true);
            }
            finally { File.Delete(part); }
            return await Verified(release) ?? throw new IOException("The download changed on the disk.");
        }
        finally { Gate.Release(); }
    }

    /// <summary>The downloaded file, open, when its size and SHA-256 are right; a wrong one is deleted.</summary>
    internal static Task<FileStream?> Verified(Release release) => Open(PathOf(release), release);

    private static async Task<FileStream?> Open(string path, Release release)
    {
        if (!File.Exists(path)) return null;
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length == release.AssetSize && (release.Sha256 == null
            || Convert.ToHexString(await SHA256.HashDataAsync(stream)).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)))
        {
            stream.Position = 0;
            return stream;
        }
        await stream.DisposeAsync();
        File.Delete(path);
        return null;
    }

    /// <summary>Deletes the setups of other versions.</summary>
    private static void Tidy(string? keep)
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var old in Directory.GetFiles(Folder).Where(f => !f.Equals(keep, StringComparison.OrdinalIgnoreCase)))
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // in use: next time
    }

    /// <summary>The portable copy: a detached script waits for Glaze to quit, puts the new exe in its place and
    /// starts it.</summary>
    private static void SwapAndRestart(string next)
    {
        var exe = Exe;
        var pid = Environment.ProcessId;
        var script = Path.Combine(Path.GetTempPath(), $"glaze-update-{pid}.cmd");
        // move retries: Windows can hold the exe for a moment after the process is gone.
        File.WriteAllText(script, $"""
            @echo off
            :wait
            tasklist /FI "PID eq {pid}" | find "{pid}" >nul && (timeout /t 1 /nobreak >nul & goto wait)
            :move
            move /y "{next}" "{exe}" >nul || (timeout /t 1 /nobreak >nul & goto move)
            start "" "{exe}"
            del "%~f0"
            """);
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false });
        Application.Exit();
    }
}
