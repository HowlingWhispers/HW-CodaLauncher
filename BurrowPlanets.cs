using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace HowlingWhispers.CodaLauncher;

/// <summary>A saved planet of the player's own: its file, what it is called, and when it was last played.</summary>
internal sealed record BurrowPlanet(string File, string Title, string Detail, DateTime Played);

/// <summary>A server to join straight from the launcher.</summary>
internal sealed record BurrowServer(string Name, string Address);

/// <summary>
/// The player's own planets, read from the folder the game saves in (Saved Games\Burrow), and how to start the game
/// straight onto one of them or onto a server. Nothing here writes to that folder: it is only looked at.
/// The game understands: --world "planet 7 sea 40.burrow", and --join host:port with --name to use if none was typed in the game before.
/// </summary>
internal static partial class BurrowPlanets
{
    internal static readonly BurrowServer TestServer = new("Project Burrow test server", "thehowlingwhispers.com:24570");
    internal static IReadOnlyList<BurrowServer> Servers => [TestServer];

    /// <summary>The first game that knows --join and --world. An older one takes the words for a planet number or a test, so it gets none.</summary>
    // Counted by the release's number (16: the 16th release), not by its version: the versions were renumbered once
    // (0.16 became 0.4.4), and the numbers never change.
    internal const int FirstGameThatKnows = 16;
    internal static bool Knows(int? releaseNumber) => releaseNumber >= FirstGameThatKnows;

    /// <summary>Newest first. Only names the game itself would give, so nothing else is ever handed to it.</summary>
    internal static List<BurrowPlanet> Find(string folder)
    {
        var found = new List<BurrowPlanet>();
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("planet *.burrow"))
                if (Describe(file.Name) is var (title, detail)) found.Add(new BurrowPlanet(file.Name, title, detail, file.LastWriteTime));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        found.Sort((a, b) => b.Played.CompareTo(a.Played));
        return found;
    }

    /// <summary>"planet 7 sea 40 size 4.burrow" is ("Planet 7", "sea 40 · size x4"). Null for any other name.</summary>
    internal static (string Title, string Detail)? Describe(string file)
    {
        var m = FileName().Match(file);
        if (!m.Success) return null;
        var parts = m.Groups[2].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries).Chunk(2)
            .Select(p => p[0] == "size" ? "size x" + p[1] : p[0] + " " + p[1]);
        return ("Planet " + m.Groups[1].Value, string.Join(" · ", parts));
    }

    /// <summary>Is this one of the planets in the folder? Only those can be started.</summary>
    internal static bool IsThere(string folder, string file) =>
        Describe(file) is not null && Find(folder).Any(p => p.File == file);

    internal static string[] JoinArguments(BurrowServer server, string name) =>
        name.Trim() == "" ? ["--join", server.Address] : ["--join", server.Address, "--name", name.Trim()];

    internal static string[] WorldArguments(string file) => ["--world", file];

    /// <summary>Where the game saves: the user's own Saved Games folder, wherever Windows keeps it.</summary>
    internal static string SavesFolder()
    {
        var savedGames = new Guid("4C5C32FF-BB9D-43B0-B5B4-2D72E54EAAA4");
        if (SHGetKnownFolderPath(savedGames, 0, IntPtr.Zero, out var path) == 0)
            try { return Path.Combine(Marshal.PtrToStringUni(path)!, "Burrow"); }
            finally { Marshal.FreeCoTaskMem(path); }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games", "Burrow");
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    [GeneratedRegex(@"\Aplanet ([0-9]{1,19})((?: [a-z]{1,20} [0-9]{1,6})*)\.burrow\z")] private static partial Regex FileName();
}
