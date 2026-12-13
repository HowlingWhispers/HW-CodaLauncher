using System.IO;

namespace HowlingWhispers.CodaLauncher;

internal static class AppPaths
{
    private static readonly string Local = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HowlingWhispers");
    private static readonly string Roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    public static string WebViewData => Path.Combine(Local, "CodaLauncher", "WebView2");
    public static string BurrowRoot => Path.Combine(Local, "ProjectBurrow");

    /// <summary>What the Minecraft launcher left behind (worlds, mods). It is only ever opened, never changed.</summary>
    public static string? OldMinecraftFiles => new[] { ".howlingshispers", ".howlingwhispers" }
        .Select(name => Path.Combine(Roaming, name))
        .FirstOrDefault(root => Directory.Exists(Path.Combine(root, "minecraft")) || Directory.Exists(Path.Combine(root, "nightly")));
}
