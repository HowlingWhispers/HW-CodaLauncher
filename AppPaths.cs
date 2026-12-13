using System.IO;

namespace HowlingWhispers.CodaLauncher;

internal static class AppPaths
{
    private static readonly string Local = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HowlingWhispers");
    private static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string WebViewData => Path.Combine(Local, "CodaLauncher", "WebView2");
    public static string DiscordWord => Path.Combine(Local, "CodaLauncher", "discord.bin");
    public static string BurrowRoot => Path.Combine(Local, "ProjectBurrow");
    public static string BurrowPass => Path.Combine(BurrowRoot, "pass.txt");      // the game looks for it there
    public static string EngineRoot => Path.Combine(Local, "BurrowEngine");
    public static string CreatorNote => Path.Combine(EngineRoot, "creator.txt");  // the editor looks for it there

    /// <summary>What the Minecraft launcher left behind (worlds, mods). It is only ever opened, never changed.</summary>
    public static string? OldMinecraftFiles => new[] { ".howlingshispers", ".howlingwhispers" }
        .Select(name => Path.Combine(Roaming, name))
        .FirstOrDefault(root => Directory.Exists(Path.Combine(root, "minecraft")) || Directory.Exists(Path.Combine(root, "nightly")));
}
