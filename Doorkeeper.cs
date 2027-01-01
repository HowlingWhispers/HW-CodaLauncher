using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace HowlingWhispers.CodaLauncher;

internal enum DoorAnswer { In, Guest, NoRank, SignIn, Closed }
internal sealed record DoorResult(DoorAnswer Answer, string Message);

/// <summary>
/// Signs in with Discord and fetches the pass the game asks for. Discord's answer comes back to this PC only
/// (127.0.0.1), and goes to Brumm on our own server, who asks Discord who you are and gives the pass. Everybody gets one; the answers about ranks are only for a door that is set to let in some ranks.
/// The password stays with Discord. What is kept here is a word from Discord that only works for this, locked to the Windows user.
/// </summary>
internal sealed class Doorkeeper
{
    internal const string App = "1581482703717540050";
    internal const string Invite = "https://discord.gg/PeZfE9ru5X";
    internal const int Port = 24571;
    private const string Brumm = "https://thehowlingwhispers.com/burrow/enter";

    private readonly string _passFile, _keptFile, _brumm, _discord;
    private readonly string? _creatorFile;
    private readonly Func<byte[], byte[]> _lock, _unlock;
    private readonly HttpClient _http;
    private sealed record Kept(string Refresh, string Name);
    private Kept? _kept;

    internal Doorkeeper(string passFile, string keptFile, Func<byte[], byte[]> locking, Func<byte[], byte[]> unlocking,
        string brumm = Brumm, string discord = "https://discord.com/oauth2/authorize", string? creatorFile = null)
    {
        (_passFile, _keptFile, _lock, _unlock, _brumm, _discord, _creatorFile) = (passFile, keptFile, locking, unlocking, brumm, discord, creatorFile);
        _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(25), MaxResponseContentBufferSize = 64 * 1024 };
        try { _kept = File.Exists(_keptFile) ? JsonSerializer.Deserialize<Kept>(_unlock(File.ReadAllBytes(_keptFile))) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { }
        if (string.IsNullOrEmpty(_kept?.Refresh)) _kept = null;
    }

    internal bool SignedIn => _kept is not null;
    internal string Name => _kept?.Name ?? "";

    internal void SignOut() { _kept = null; Delete(_keptFile); Delete(_passFile); if (_creatorFile is not null) Delete(_creatorFile); }

    /// <summary>Has the Creator rank: Brumm's note for the Burrow Engine is here and has not run out. The editor checks who signed it.</summary>
    internal bool Creator => _creatorFile is not null && Until(_creatorFile, "creator1", 4, 3) > DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    /// <summary>A fresh pass for who signed in before. Without internet the pass that is here will do until it runs out.</summary>
    internal Task<DoorResult> EnterAsync(CancellationToken ct) =>
        _kept is { } kept ? AskAsync(new { refresh = kept.Refresh }, ct)
            : Task.FromResult(new DoorResult(DoorAnswer.SignIn, "Brumm: \"Who are you? Sign in with Discord, then you can go in.\""));

    /// <summary>Opens Discord in the browser and waits until you come back.</summary>
    internal async Task<DoorResult> SignInAsync(Action<string> openBrowser, CancellationToken ct)
    {
        string verifier = Word(), state = Word();
        var door = new TcpListener(IPAddress.Loopback, Port) { ExclusiveAddressUse = true };
        try { door.Start(); }
        catch (SocketException) { throw new IOException("Another program is in the way of signing in. Is CodaLauncher open twice?"); }
        string? code;
        try
        {
            openBrowser(_discord + "?response_type=code&client_id=" + App + "&scope=identify%20guilds.members.read&state=" + state
                + "&redirect_uri=" + Uri.EscapeDataString($"http://127.0.0.1:{Port}/")
                + "&code_challenge=" + Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) + "&code_challenge_method=S256");
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(5));
            try { code = await WaitForCodeAsync(door, state, limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return new DoorResult(DoorAnswer.SignIn, "That took too long. Press the button to try again."); }
        }
        finally { door.Stop(); }
        return code is null ? new DoorResult(DoorAnswer.SignIn, "You said no at Discord. Press the button if you change your mind.")
            : await AskAsync(new { code, verifier }, ct);
    }

    /// <summary>The code, or null if the answer at Discord was no.</summary>
    private static async Task<string?> WaitForCodeAsync(TcpListener door, string state, CancellationToken ct)
    {
        while (true)
        {
            using var visitor = await door.AcceptTcpClientAsync(ct);
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(3));          // browsers also open lines they never use
                var stream = visitor.GetStream();
                var buffer = new byte[8192];
                int have = 0;
                while (have < buffer.Length && !Encoding.ASCII.GetString(buffer, 0, have).Contains("\r\n\r\n"))
                {
                    int n = await stream.ReadAsync(buffer.AsMemory(have), limit.Token);
                    if (n == 0) break;
                    have += n;
                }
                string[] line = Encoding.ASCII.GetString(buffer, 0, have).Split("\r\n")[0].Split(' ');
                var asked = line.Length == 3 && line[0] == "GET" && line[1].StartsWith("/?") ? Query(line[1][2..]) : [];
                bool ours = asked.GetValueOrDefault("state") is { } s && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(s), Encoding.ASCII.GetBytes(state));
                string? code = asked.GetValueOrDefault("code");
                bool no = asked.ContainsKey("error");
                bool done = ours && (no || !string.IsNullOrEmpty(code));
                await stream.WriteAsync(Page(done, no), limit.Token);
                if (done) return no ? null : code;
            }
            catch (Exception error) when (error is IOException || (error is OperationCanceledException && !ct.IsCancellationRequested)) { }
        }
    }

    private static Dictionary<string, string> Query(string text)
    {
        var all = new Dictionary<string, string>();
        foreach (string part in text.Split('&')) { int e = part.IndexOf('='); if (e > 0) all[part[..e]] = Uri.UnescapeDataString(part[(e + 1)..].Replace('+', ' ')); }
        return all;
    }

    private static byte[] Page(bool done, bool no)
    {
        string words = !done ? "There is nothing to see here." : no ? "Alright. You can close this page." : "Thank you, I am looking you up. You can close this page and go back to the launcher.";
        byte[] body = Encoding.UTF8.GetBytes("<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><title>Brumm</title><style>body{margin:0;min-height:100vh;display:grid;place-content:center;text-align:center;"
            + "background:#0a1228;color:#e8f0ff;font:20px system-ui}h1{color:#9fe}</style><div><h1>Brumm, at the door</h1><p>" + words + "</p></div></html>");
        return [.. Encoding.ASCII.GetBytes($"HTTP/1.1 {(done ? "200 OK" : "404 Not Found")}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\n"
            + "Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n"), .. body];
    }

    private async Task<DoorResult> AskAsync(object question, CancellationToken ct)
    {
        string why, name = "", refresh = "", pass = "", creator = "";
        try
        {
            using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(question));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var response = await _http.PostAsync(_brumm, content, ct);
            using var answer = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            string Read(string key) => answer.RootElement.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
            (why, name, refresh, pass, creator) = (Read("why"), Read("name"), Read("refresh"), Read("pass"), Read("creator"));
            if (answer.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True && pass != "") why = "ok";
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or InvalidOperationException || (error is OperationCanceledException && !ct.IsCancellationRequested)) { why = "later"; }

        if (refresh != "") Keep(new Kept(refresh, name != "" ? name : Name));        // each word works once; this is the next one
        if (_creatorFile is not null && why is ("ok" or "rank" or "guest"))
        {
            if (creator.StartsWith("creator1 ") && creator.Length < 1000) Write(_creatorFile, Encoding.ASCII.GetBytes(creator));
            else Delete(_creatorFile);
        }
        switch (why)
        {
            case "ok":
                Write(_passFile, Encoding.ASCII.GetBytes(pass));
                return new DoorResult(DoorAnswer.In, $"Brumm: \"Welcome, {(Name != "" ? Name : "traveller")}. Go on in.\"");
            case "rank":
                Delete(_passFile);
                return new DoorResult(DoorAnswer.NoRank, "Brumm: \"You are not on my list. Ask for the Tester rank on our Discord, then come back.\"");
            case "guest":
                Delete(_passFile);
                return new DoorResult(DoorAnswer.Guest, "Brumm: \"I have not seen you on our Discord. Join us there and ask for the Tester rank.\"");
            case "again":
                SignOut();
                return new DoorResult(DoorAnswer.SignIn, "Brumm: \"I do not recognise you any more. Please sign in with Discord again.\"");
            default:
                return PassIsGood() ? new DoorResult(DoorAnswer.In, "Brumm is not at the door right now, but your pass is still good.")
                    : new DoorResult(DoorAnswer.Closed, "Brumm is not at the door right now. Is the internet on? Try again in a minute.");
        }
    }

    private bool PassIsGood() => Until(_passFile, "burrow1", 5, 3) > DateTimeOffset.UtcNow.ToUnixTimeSeconds();

    private static long Until(string file, string kind, int count, int at)
    {
        try
        {
            string[] words = File.ReadAllText(file).Split('\n')[0].Split(' ');
            return words.Length == count && words[0] == kind && long.TryParse(words[at], out long until) ? until : 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return 0; }
    }

    private void Keep(Kept kept) { _kept = kept; Write(_keptFile, _lock(JsonSerializer.SerializeToUtf8Bytes(kept))); }

    private static void Write(string file, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllBytes(file + ".new", bytes);
        File.Move(file + ".new", file, true);
    }
    private static void Delete(string file) { try { File.Delete(file); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { } }
    private static string Word() => Base64Url(RandomNumberGenerator.GetBytes(32));
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
