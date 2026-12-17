using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace HowlingWhispers.CodaLauncher;

internal sealed record LauncherUpdateInfo(
    string Version,
    string BundleUrl,
    string Sha256,
    string BundleName,
    string ReleaseUrl);

internal sealed record LauncherUpdateProgress(
    string Stage,
    string Message,
    int? Percent = null);

internal sealed record PreparedLauncherUpdate(
    string Version,
    string StagingDirectory,
    string InstallRoot);

internal static class SelfUpdater
{
    private const string ReleasesApi =
        "https://api.github.com/repos/HowlingWhispers/HW-CodaLauncher/releases?per_page=10";
    private static readonly HttpClient Http = CreateHttp();
    private static string? postUpdateHealthMarker;
    private static string RunningVersion =>
        typeof(SelfUpdater).Assembly.GetCustomAttributes(
            typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>()
            .First().InformationalVersion.Split('+', 2)[0];
    private static readonly string UpdateLog = Path.Combine(
        Path.GetTempPath(), "CodaLauncher-update.log");

    private static void LogUpdate(string message)
    {
        try { File.AppendAllText(UpdateLog,
            DateTimeOffset.UtcNow.ToString("O") + " " + message + Environment.NewLine); }
        catch { /* Logging must not prevent recovery. */ }
    }

    /// <summary>
    /// A headless proof that the downloaded EXE can load its runtime. This
    /// runs from staging before the still-running launcher is replaced.
    /// </summary>
    internal static int? RunStagedProbe(string[] args)
    {
        if (args.Length < 2 || args[0] != "--update-probe") return null;
        try
        {
            var root = AppContext.BaseDirectory;
            foreach (string file in new[] { "CodaLauncher.dll", "web/index.html",
                "web/app.js", "web/assets/coda-headshot.png" })
                if (!File.Exists(Path.Combine(root, file)))
                    throw new FileNotFoundException("Staged update missing " + file);
            WriteMarker(args[1], RunningVersion);
            return 0;
        }
        catch (Exception ex) { LogUpdate("Staged executable probe failed: " + ex); return 2; }
    }

    private static void VerifyStagedLauncher(string staging, string version)
    {
        string exe = Path.Combine(staging, "CodaLauncher.exe");
        if (!File.Exists(exe)) throw new InvalidDataException("Staged CodaLauncher.exe is missing");
        string marker = Path.Combine(staging, ".staged-boot-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe)
            {
                WorkingDirectory = staging,
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "--update-probe", marker }
            }) ?? throw new IOException("Windows could not run the staged CodaLauncher executable.");
            if (!process.WaitForExit(20_000))
            {
                try { process.Kill(true); } catch { }
                throw new TimeoutException("Staged CodaLauncher did not finish its startup check.");
            }
            if (process.ExitCode != 0 || !File.Exists(marker)
                || File.ReadAllText(marker).Trim() != version)
                throw new InvalidDataException("Staged launcher did not pass its runtime and version check.");
            LogUpdate("Staged executable passed boot probe for v" + version);
        }
        finally { try { File.Delete(marker); } catch { } }
    }

    /// <summary>
    /// Writes a marker file in one step: the text goes to a side file first,
    /// then a rename puts it in place, so a waiting reader never sees it half
    /// written or still locked by the writer.
    /// </summary>
    private static void WriteMarker(string path, string text)
    {
        string side = path + ".writing-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(side, text);
            File.Move(side, path, true);
        }
        finally { try { if (File.Exists(side)) File.Delete(side); } catch { } }
    }

    internal static void ConfigurePostUpdateHealth(string[] args)
    {
        int index = Array.IndexOf(args, "--update-health");
        if (index >= 0 && index + 1 < args.Length)
            postUpdateHealthMarker = args[index + 1];
    }

    internal static void MarkPostUpdateHealthy()
    {
        string? marker = Interlocked.Exchange(ref postUpdateHealthMarker, null);
        if (marker is null) return;
        try
        {
            WriteMarker(marker, "ready");
            LogUpdate("Updated launcher WebView UI reported ready.");
        }
        catch (Exception ex) { LogUpdate("Could not write UI-ready marker: " + ex); }
    }

    public static async Task<LauncherUpdateInfo?> CheckAsync(string currentVersion, CancellationToken ct)
    {
        using var response = await Http.GetAsync(ReleasesApi, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        foreach (var release in doc.RootElement.EnumerateArray())
        {
            if (release.TryGetProperty("draft", out var draft) && draft.GetBoolean()) continue;

            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var version = tag.StartsWith('v') ? tag[1..] : tag;
            var releaseUrl = release.TryGetProperty("html_url", out var html)
                ? html.GetString() ?? "https://github.com/HowlingWhispers/HW-CodaLauncher/releases"
                : "https://github.com/HowlingWhispers/HW-CodaLauncher/releases";
            if (CompareVersions(version, currentVersion) <= 0) return null;

            string? bundleUrl = null;
            string? manifestUrl = null;
            string? bundleName = null;

            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? "";
                var url = asset.GetProperty("browser_download_url").GetString();
                if (name.StartsWith("CodaLauncher-v", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith("-win64.zip", StringComparison.OrdinalIgnoreCase))
                {
                    bundleName = name;
                    bundleUrl = url;
                }
                else if (name.Equals("launcher-update.json", StringComparison.OrdinalIgnoreCase))
                {
                    manifestUrl = url;
                }
            }

            if (bundleUrl is null || manifestUrl is null || bundleName is null) return null;

            using var manifestResponse = await Http.GetAsync(manifestUrl, ct);
            manifestResponse.EnsureSuccessStatusCode();
            var manifestText = await manifestResponse.Content.ReadAsStringAsync(ct);
            using var manifest = JsonDocument.Parse(manifestText);
            var sha = manifest.RootElement.GetProperty("sha256").GetString() ?? "";
            var manifestVersion = manifest.RootElement.GetProperty("version").GetString() ?? "";

            if (!manifestVersion.Equals(version, StringComparison.OrdinalIgnoreCase) || sha.Length != 64)
                throw new InvalidDataException("Launcher update manifest does not match the release.");

            return new LauncherUpdateInfo(version, bundleUrl, sha, bundleName, releaseUrl);
        }

        return null;
    }

    public static async Task<PreparedLauncherUpdate> DownloadAndStageAsync(
        LauncherUpdateInfo update,
        Action<LauncherUpdateProgress> progress,
        CancellationToken ct)
    {
        var installRoot = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
        var tempRoot = Path.Combine(Path.GetTempPath(), "CodaLauncherUpdate", Guid.NewGuid().ToString("N"));
        var zip = Path.Combine(tempRoot, update.BundleName);
        var staging = Path.Combine(tempRoot, "staging");
        Directory.CreateDirectory(tempRoot);

        progress(new LauncherUpdateProgress(
            "download",
            $"Downloading CodaLauncher {update.Version}...",
            0));

        using (var response = await Http.GetAsync(update.BundleUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;

            await using var input = await response.Content.ReadAsStreamAsync(ct);
            await using var output = File.Create(zip);

            var buffer = new byte[128 * 1024];
            long copied = 0;
            var lastPercent = -1;

            while (true)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
                if (read == 0) break;

                await output.WriteAsync(buffer.AsMemory(0, read), ct);
                copied += read;

                if (total is > 0)
                {
                    var percent = Math.Clamp((int)(copied * 100L / total.Value), 0, 100);
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        progress(new LauncherUpdateProgress(
                            "download",
                            $"Downloading CodaLauncher {update.Version}... {percent}%",
                            percent));
                    }
                }
            }
        }

        progress(new LauncherUpdateProgress(
            "verify",
            "Download complete. Verifying the official copy...",
            100));

        var actual = Sha256(zip);
        if (!actual.Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Launcher update failed SHA-256 verification. Expected {update.Sha256}, got {actual}.");

        progress(new LauncherUpdateProgress(
            "stage",
            "Official copy verified. Staging the update...",
            100));

        ZipFile.ExtractToDirectory(zip, staging, true);
        // Prove the staged EXE and its self-contained runtime can boot before
        // asking the player to close their known-good launcher.
        VerifyStagedLauncher(staging, update.Version);

        progress(new LauncherUpdateProgress(
            "ready",
            "Update ready. Reboot CodaLauncher when you're ready.",
            100));

        return new PreparedLauncherUpdate(update.Version, staging, installRoot);
    }

    public static void StartApplyAndRestart(PreparedLauncherUpdate update, bool resumePlayAfterUpdate = false)
    {
        var stagedExe = Path.Combine(update.StagingDirectory, "CodaLauncher.exe");
        if (!File.Exists(stagedExe))
            throw new InvalidDataException("Staged launcher update is no longer available.");

        var info = new ProcessStartInfo(stagedExe)
        {
            WorkingDirectory = update.StagingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        info.ArgumentList.Add("--apply-update");
        info.ArgumentList.Add(Environment.ProcessId.ToString());
        info.ArgumentList.Add(update.StagingDirectory);
        info.ArgumentList.Add(update.InstallRoot);
        if (resumePlayAfterUpdate) info.ArgumentList.Add("--resume-play");

        LogUpdate("Starting detached updater for v" + update.Version +
            " from " + update.StagingDirectory + " to " + update.InstallRoot);
        var updaterProcess = Process.Start(info);
        if (updaterProcess is null)
            throw new InvalidOperationException("Could not start staged CodaLauncher updater.");
    }

    public static bool TryRunApplyMode(string[] args)
    {
        if (args.Length < 4 || !args[0].Equals("--apply-update", StringComparison.Ordinal))
            return false;

        if (!int.TryParse(args[1], out var parentPid))
            return true;

        var staging = Path.GetFullPath(args[2]);
        var target = Path.GetFullPath(args[3]);

        // Apply from the verified staging copy with a rollback backup.
        var rollback = Path.Combine(Path.GetTempPath(), "CodaLauncherRollback", Guid.NewGuid().ToString("N"));
        var changed = new List<(string Destination, string? Backup)>();
        bool rollbackCompleted = true;
        try
        {
            LogUpdate("Apply started for target " + target + ". Waiting for parent " + parentPid);
            try
            {
                using var parent = Process.GetProcessById(parentPid);
                if (!parent.WaitForExit(60_000))
                    throw new TimeoutException("CodaLauncher did not exit before replacement.");
            }
            catch (ArgumentException) { /* Parent already exited. */ }

            Directory.CreateDirectory(target);
            Directory.CreateDirectory(rollback);
            foreach (var source in Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(staging, source);
                var destination = Path.Combine(target, relative);
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                string? backup = null;
                if (File.Exists(destination))
                {
                    backup = Path.Combine(rollback, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(destination, backup, true);
                }

                var incoming = destination + ".coda-new-" + Guid.NewGuid().ToString("N");
                try
                {
                    // Copy next to the destination, then rename in place.
                    // This avoids leaving half-written application binaries.
                    File.Copy(source, incoming, true);
                    changed.Add((destination, backup));
                    File.Move(incoming, destination, true);
                }
                finally
                {
                    try { if (File.Exists(incoming)) File.Delete(incoming); } catch { }
                }
            }

            var installedExe = Path.Combine(target, "CodaLauncher.exe");
            if (!File.Exists(installedExe))
                throw new FileNotFoundException("Updated launcher executable is missing.", installedExe);
            var restart = new ProcessStartInfo(installedExe)
            {
                WorkingDirectory = target,
                UseShellExecute = true
            };
            if (args.Skip(4).Contains("--resume-play", StringComparer.Ordinal))
                restart.ArgumentList.Add("--resume-play");
            // The special headless probe is used by CI to test the entire
            // replacement/restart flow without modifying a real installation.
            bool smoke = args.Skip(4).Contains("--smoke-update", StringComparer.Ordinal);
            string ready = Path.Combine(Path.GetTempPath(), "CodaLauncherUpdate",
                "ready-" + Guid.NewGuid().ToString("N") + ".txt");
            Directory.CreateDirectory(Path.GetDirectoryName(ready)!);
            if (smoke)
            {
                restart.ArgumentList.Add("--update-probe");
                restart.ArgumentList.Add(ready);
            }
            else
            {
                restart.ArgumentList.Add("--update-health");
                restart.ArgumentList.Add(ready);
            }
            LogUpdate("Files replaced. Starting v" + RunningVersion +
                " from " + installedExe);
            using var launched = Process.Start(restart)
                ?? throw new InvalidOperationException("Updated CodaLauncher did not start.");
            bool confirmed = false;
            for (int attempt = 0; attempt < 240; attempt++)
            {
                if (File.Exists(ready))
                {
                    // The new launcher may still hold the file for a moment;
                    // a busy file just means "look again on the next tick".
                    string? result = null;
                    try { result = File.ReadAllText(ready).Trim(); }
                    catch (IOException) { }
                    confirmed = smoke ? result == RunningVersion : result == "ready";
                    if (confirmed) break;
                }
                if (launched.HasExited)
                    throw new IOException("Updated launcher exited before reporting a ready UI. Exit code: "
                        + launched.ExitCode);
                Thread.Sleep(250);
            }
            try { File.Delete(ready); } catch { }
            if (!confirmed)
            {
                try { launched.Kill(true); } catch { }
                throw new TimeoutException("Updated launcher never reported a working UI within 60 seconds.");
            }
            LogUpdate("Update confirmed: new executable reached " +
                (smoke ? "headless probe" : "user interface") + ".");
        }
        catch (Exception ex)
        {
            LogUpdate("Update failed; restoring previous launcher: " + ex);
            foreach (var (destination, backup) in changed.AsEnumerable().Reverse())
            {
                try
                {
                    if (backup is null) File.Delete(destination);
                    else File.Copy(backup, destination, true);
                }
                catch (Exception restoreError)
                {
                    rollbackCompleted = false;
                    LogUpdate("Rollback could not restore " + destination + ": " + restoreError);
                }
            }
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(),
                    "CodaLauncher-update-error.txt"), ex.ToString());
            }
            catch { }
            if (rollbackCompleted && changed.Count > 0)
            {
                try
                {
                    var original = Path.Combine(target, "CodaLauncher.exe");
                    LogUpdate("Reopening previous launcher after successful rollback.");
                    if (File.Exists(original) && !args.Skip(4).Contains("--smoke-update",
                        StringComparer.Ordinal))
                        Process.Start(new ProcessStartInfo(original)
                        { WorkingDirectory = target, UseShellExecute = true });
                }
                catch (Exception recoveryError)
                {
                    LogUpdate("Reopening previous launcher failed: " + recoveryError);
                }
            }
        }
        finally
        {
            // Preserve original backups if a file could not be restored.
            if (rollbackCompleted)
                try { if (Directory.Exists(rollback)) Directory.Delete(rollback, true); }
                catch { }
        }

        return true;
    }

    private static string Sha256(string file)
    {
        using var sha = SHA256.Create();
        using var input = File.OpenRead(file);
        return Convert.ToHexString(sha.ComputeHash(input)).ToLowerInvariant();
    }

    private static int CompareVersions(string left, string right)
    {
        static int[] Parts(string raw)
        {
            var core = raw.Split('-', 2)[0];
            return core.Split('.')
                .Select(x => int.TryParse(x, out var n) ? n : 0)
                .Concat([0, 0, 0, 0, 0])
                .Take(5)
                .ToArray();
        }

        var a = Parts(left);
        var b = Parts(right);
        for (var i = 0; i < 5; i++)
        {
            var cmp = a[i].CompareTo(b[i]);
            if (cmp != 0) return cmp;
        }
        return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private static HttpClient CreateHttp()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CodaLauncher-SelfUpdater/0.2");
        return client;
    }
}
