namespace Glaze;

/// <summary>
/// Where Glaze keeps its data. Since 2.2 everything is in %APPDATA%\ProtagonistLabs\Glaze, beside the
/// studio's other apps (vault: Proiecte/Ecosistem-v3-foldere.md): settings.json and the picked
/// background at the top, and in Browser\ what used to be %LOCALAPPDATA%\Glaze - the WebView2 profile
/// (sign-in included) and the page files unpacked from the exe. The installer moves both folders; this
/// is the same move again at start, for a copy updated silently or installed from another admin account.
/// </summary>
public static class Data
{
    public static string Dir { get; private set; } = "";
    public static string Browser { get; private set; } = "";

    /// <summary>Called first thing, before anything opens a file in either folder.</summary>
    public static void Move() => Move(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static void Move(string roaming, string local)
    {
        var dir = Path.Combine(roaming, "ProtagonistLabs", "Glaze");
        Dir = MoveFolder(Path.Combine(roaming, "Glaze"), dir);
        // Into the new folder only once the settings are there: moved first, it would make the new
        // folder "hold data" and keep the settings from ever following.
        Browser = Dir == dir
            ? MoveFolder(Path.Combine(local, "Glaze"), Path.Combine(dir, "Browser"))
            : Path.Combine(local, "Glaze");
    }

    /// <summary>
    /// One rename when <paramref name="to"/> is missing or empty and <paramref name="from"/> exists:
    /// instant at any size. When <paramref name="to"/> already holds data nothing is mixed and
    /// <paramref name="from"/> stays. When the rename fails (a file held open, another volume)
    /// <paramref name="from"/> is used this time and the move is tried again at the next start - never
    /// a partial copy. Returns the folder to use.
    /// </summary>
    internal static string MoveFolder(string from, string to)
    {
        if (!Directory.Exists(from)) return to;
        if (Directory.Exists(to) && Directory.EnumerateFileSystemEntries(to).Any())
        {
            System.Diagnostics.Debug.WriteLine($"[data] {to} already holds data; {from} is left where it is");
            return to;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (Directory.Exists(to)) Directory.Delete(to); // empty: a move will not replace a folder
            Directory.Move(from, to);
            return to;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"[data] could not move {from} to {to} ({ex.Message}); using it where it is");
            return from;
        }
    }
}
