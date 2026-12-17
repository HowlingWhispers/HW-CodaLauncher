using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace HowlingWhispers.CodaLauncher;

internal sealed record BurrowNews(string Date, string Title, string Text);     // Date: since the renumbering it holds the version, e.g. "0.5.0"
internal sealed record BurrowVersion(int Schema, int Number, string Version, long Size, string Sha256, List<BurrowNews> News);
internal sealed record BurrowReady(BurrowVersion Version, string Executable, string Message, bool Updated, bool Offline);
/// <summary>What is fetched: the program, where its note is, and the start of its versions' tags on the download page.</summary>
internal sealed record BurrowProduct(string File, string Note, string Tag);

/// <summary>
/// Fetches Project Burrow from its public downloads. burrow.json says which version is newest and is signed:
/// {"payload": base64 of the json of a BurrowVersion, "signature": base64, RSA PKCS#1 SHA-256 of those bytes}.
/// Nothing is started that the signature and the SHA-256 do not vouch for, and it never goes back to an older version.
/// </summary>
internal sealed partial class BurrowGame
{
    internal const string Downloads = "https://github.com/HowlingWhispers/Project-Burrow-Releases/releases";
    internal const string FileName = "burrow_play.exe";
    internal static readonly BurrowProduct Game = new(FileName, "latest/download/burrow.json", "v");
    /// <summary>The Burrow Engine's editor, for creators. Its note is on the release "engine", which is never the latest.</summary>
    internal static readonly BurrowProduct Engine = new("burrow_editor.exe", "download/engine/engine.json", "engine-v");
    private const int MaxManifest = 512 * 1024;
    private const long MaxGame = 512L * 1024 * 1024;
    private const string PublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAudfqNM27Rc1IFg22UADu
        2ECZT4XQE6TnJD0nvCwCA1GxWpl4/COjbnwef1LZ1H8u5Kzze7C43XHrcBB3DRvC
        ZjuHetxY/hDpNhEqQobctqsyOlqNzQscR/NFvKww1lJIcYhFFxc/mYLCE1p/5wYi
        h4lG2A/L/ggHsTghwEO4+5LHGCZ0B9adJMFF1j3A9qcQ/7CocDipZ5ahIZbsqiEo
        yrut6uP3smpHrRTtmJ2Zj/jL/AVHA1uSLheoxBjYsFJr2kTLIYaeZ+DkfayufZt6
        crSH1URgh36nufSyVELvYazRkL9NS1pa09oMG6I/Mb1M88dJjt4CdWBOyg8J8r5I
        gmDYheGj6GJEShUaAXttVCdLJZ4GpWR+mNnOJn6hK4Tky41riy6OhwiuBV6IrWkL
        XnWfYjiL/Fp/s1+/xXGt0VVefhboySrCWWsvgdRSs7bf6Xls20vq3+8xgrQJf+bZ
        6vVEycW9Sapt+KcZFsqVkU/m23nn4RcUfPkLflWR6VZrAgMBAAE=
        -----END PUBLIC KEY-----
        """;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string _root;
    private readonly BurrowProduct _product;
    private readonly string _publicKey;
    private readonly HttpClient _http;
    internal TimeSpan CheckPatience { get; init; } = TimeSpan.FromSeconds(12);
    internal TimeSpan StallPatience { get; init; } = TimeSpan.FromSeconds(30);

    internal BurrowGame(string root, HttpMessageHandler? network = null, string? publicKey = null, BurrowProduct? product = null)
    {
        _root = root;
        _product = product ?? Game;
        _publicKey = publicKey ?? PublicKey;
        _http = network is null ? new HttpClient() : new HttpClient(network);
        _http.Timeout = Timeout.InfiniteTimeSpan;                // every request has its own limit
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("CodaLauncher");
    }

    internal string Executable => Path.Combine(_root, _product.File);
    private string Installed => Path.Combine(_root, "installed.json");

    /// <summary>What is on this PC, if the signed note beside it is good. The game itself is checked before it starts.</summary>
    internal BurrowVersion? FindInstalled()
    {
        try { return File.Exists(Executable) && File.Exists(Installed) ? Read(File.ReadAllBytes(Installed)) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException) { return null; }
    }

    internal BurrowVersion Read(byte[] manifest)
    {
        try
        {
            using var outer = JsonDocument.Parse(manifest);
            var payload = outer.RootElement.GetProperty("payload").GetBytesFromBase64();
            var signature = outer.RootElement.GetProperty("signature").GetBytesFromBase64();
            using var key = RSA.Create();
            key.ImportFromPem(_publicKey);
            if (!key.VerifyData(payload, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
                throw new InvalidDataException("The signature on the update is wrong.");
            var version = JsonSerializer.Deserialize<BurrowVersion>(payload, Json);
            if (version is not { Schema: 1, Number: > 0, News: not null } || !VersionPattern().IsMatch(version.Version ?? "")
                || !Sha256Pattern().IsMatch(version.Sha256 ?? "") || version.Size is <= 0 or > MaxGame)
                throw new InvalidDataException("The note about the update makes no sense.");
            return version;
        }
        catch (Exception error) when (error is JsonException or FormatException or KeyNotFoundException or InvalidOperationException or CryptographicException)
        {
            throw new InvalidDataException("The note about the update is damaged.", error);
        }
    }

    /// <summary>Makes sure the newest version is here and whole. Without internet the version that is here will do.</summary>
    internal async Task<BurrowReady> PrepareAsync(Action<string, int?> progress, CancellationToken ct)
    {
        var have = FindInstalled();
        progress("Looking for a new version…", null);
        byte[]? note = null;
        BurrowVersion? newest = null;
        string? trouble = null;
        try
        {
            note = await GetNoteAsync(ct);
            newest = Read(note);
        }
        catch (InvalidDataException error) { trouble = error.Message + " It was not installed."; }
        catch (Exception error) when (IsNetworkTrouble(error, ct))
        {
            trouble = error is HttpRequestException { StatusCode: HttpStatusCode.NotFound }
                ? "The download is not there yet." : "Could not reach the download page. Is the internet on?";
        }

        bool whole = have is not null && await IsWholeAsync(Executable, have, ct);
        if (newest is null || note is null || (have is not null && newest.Number < have.Number))
        {
            if (have is not null && whole)
                return new BurrowReady(have, Executable, trouble is null ? "Ready." : trouble + " You can play the version you have.", false, trouble is not null);
            throw new IOException(trouble ?? "The game on this PC is damaged, and the download page has only an older version.");
        }
        if (have is not null && whole && newest.Sha256 == have.Sha256)
        {
            if (newest.Number != have.Number) WriteWhole(Installed, note);      // the same game under a new number
            return new BurrowReady(newest, Executable, "You have the newest version.", false, false);
        }

        Directory.CreateDirectory(_root);
        string incoming = Executable + ".new";
        try
        {
            await DownloadAsync(newest, incoming, progress, ct);
            progress("Checking the download…", 100);
            if (!await IsWholeAsync(incoming, newest, ct)) throw new InvalidDataException("The download is damaged. It was not installed.");
            PutInPlace(incoming);
            WriteWhole(Installed, note);                     // last: until then the old note does not fit, and it is fetched again
        }
        catch (Exception error) when (error is InvalidDataException or UnauthorizedAccessException || IsNetworkTrouble(error, ct))
        {
            try { File.Delete(incoming); } catch (Exception left) when (left is IOException or UnauthorizedAccessException) { }
            string why = error is InvalidDataException or UnauthorizedAccessException ? error.Message : "The download stopped halfway.";
            if (have is not null && await IsWholeAsync(Executable, have, ct))
                return new BurrowReady(have, Executable, why + " You can play the version you have.", false, true);
            throw new IOException(why, error);
        }
        return new BurrowReady(newest, Executable, have is null ? "Installed. Have fun!" : "Updated to " + newest.Version + ".", true, false);
    }

    private static bool IsNetworkTrouble(Exception error, CancellationToken ct) =>
        error is HttpRequestException or IOException || (error is OperationCanceledException && !ct.IsCancellationRequested);

    private async Task<byte[]> GetNoteAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(CheckPatience);
        using var response = await _http.GetAsync(Downloads + "/" + _product.Note, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token);
        using var all = new MemoryStream();
        var buffer = new byte[16 * 1024];
        for (int n; (n = await input.ReadAsync(buffer, limit.Token)) > 0;)
        {
            all.Write(buffer, 0, n);
            if (all.Length > MaxManifest) throw new InvalidDataException("The note about the update is too long.");
        }
        return all.ToArray();
    }

    private async Task DownloadAsync(BurrowVersion version, string file, Action<string, int?> progress, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(StallPatience);                    // starts again with every piece that comes in
        using var response = await _http.GetAsync($"{Downloads}/download/{_product.Tag}{version.Version}/{_product.File}", HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        await using var input = await response.Content.ReadAsStreamAsync(limit.Token);
        await using var output = new FileStream(file, FileMode.Create, FileAccess.Write, FileShare.None);
        var buffer = new byte[128 * 1024];
        long done = 0;
        int shown = -1;
        for (int n; (n = await input.ReadAsync(buffer, limit.Token)) > 0;)
        {
            limit.CancelAfter(StallPatience);
            done += n;
            if (done > version.Size) throw new InvalidDataException("The download is longer than it should be. It was not installed.");
            await output.WriteAsync(buffer.AsMemory(0, n), ct);
            int percent = (int)(done * 100 / version.Size);
            if (percent != shown) progress($"Getting version {version.Version}…", shown = percent);
        }
    }

    // A game that is still open cannot be written over, but it can be moved aside.
    private void PutInPlace(string incoming)
    {
        foreach (string old in Directory.EnumerateFiles(_root, "old-*.exe"))
            try { File.Delete(old); } catch (Exception busy) when (busy is IOException or UnauthorizedAccessException) { }
        string aside = Path.Combine(_root, "old-" + Guid.NewGuid().ToString("N")[..8] + ".exe");
        bool had = File.Exists(Executable);
        if (had) File.Move(Executable, aside);
        try { File.Move(incoming, Executable); }
        catch { if (had) File.Move(aside, Executable); throw; }
    }

    private static void WriteWhole(string file, byte[] bytes)
    {
        File.WriteAllBytes(file + ".new", bytes);
        File.Move(file + ".new", file, true);
    }

    private static async Task<bool> IsWholeAsync(string file, BurrowVersion version, CancellationToken ct)
    {
        try
        {
            await using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return input.Length == version.Size && Convert.ToHexString(await SHA256.HashDataAsync(input, ct)).Equals(version.Sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    [GeneratedRegex(@"\A[0-9]{1,5}(\.[0-9]{1,5}){1,4}\z")] private static partial Regex VersionPattern();
    [GeneratedRegex(@"\A[0-9a-f]{64}\z")] private static partial Regex Sha256Pattern();
}
