// Project Burrow's updates, with a made-up download page and a made-up key. `-- --live` also asks the real page.
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HowlingWhispers.CodaLauncher;

int bad = 0;
void Check(bool ok, string what) { Console.WriteLine((ok ? "ok    " : "FAIL  ") + what); if (!ok) bad++; }

if (args.Contains("--live"))
{
    string place = Path.Combine(Path.GetTempPath(), "burrow-live-" + Guid.NewGuid().ToString("N"));
    try
    {
        var live = await new BurrowGame(place).PrepareAsync((m, p) => { if (p is null or 0 or 100) Console.WriteLine($"      {m} {p}"); }, default);
        Check(live.Updated && File.Exists(live.Executable), $"the real page gives version {live.Version.Version}, {live.Version.Size} bytes, with a good signature");
        var again = await new BurrowGame(place).PrepareAsync((_, _) => { }, default);
        Check(!again.Updated && !again.Offline, "the second time there is nothing to do");
        var engine = await new BurrowGame(Path.Combine(place, "engine"), product: BurrowGame.Engine).PrepareAsync((_, _) => { }, default);
        Check(engine.Updated && File.Exists(engine.Executable) && engine.Executable.EndsWith("burrow_editor.exe"), $"the real page gives the Burrow Engine {engine.Version.Version}, {engine.Version.Size} bytes, with a good signature");
    }
    finally { if (Directory.Exists(place)) Directory.Delete(place, true); }
    return bad;
}


// Brumm at the door, with a browser that says yes at once. `-- --door <Brumm> <Discord>` asks others than the made-up ones here.
{
    string place = Path.Combine(Path.GetTempPath(), "burrow-door-" + Guid.NewGuid().ToString("N"));
    string passFile = Path.Combine(place, "game", "pass.txt"), keptFile = Path.Combine(place, "kept", "discord.bin");
    byte[] Turn(byte[] b) => b.Select(x => (byte)(x ^ 0x5a)).ToArray();
    using var web = new HttpClient();
    using var fake = new HttpListener();
    string answer = "", asked = "";
    int at = Array.IndexOf(args, "--door");
    string brumm = at >= 0 ? args[at + 1] : "http://localhost:24598/", discord = at >= 0 ? args[at + 2] : "http://localhost:24598/authorize";
    if (at < 0)
    {
        fake.Prefixes.Add("http://localhost:24598/"); fake.Start();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                var c = await fake.GetContextAsync();
                if (c.Request.Url!.AbsolutePath == "/authorize")
                    c.Response.Redirect(c.Request.QueryString["redirect_uri"] + "?code=abc&state=" + c.Request.QueryString["state"]);
                else
                {
                    asked = await new StreamReader(c.Request.InputStream).ReadToEndAsync();
                    var b = Encoding.UTF8.GetBytes(answer);
                    c.Response.OutputStream.Write(b);
                }
                c.Response.Close();
            }
        });
    }
    string creatorFile = Path.Combine(place, "engine", "creator.txt");
    Doorkeeper Door(string? other = null) => new(passFile, keptFile, Turn, Turn, other ?? brumm, discord, creatorFile);
    void Yes(string address) => _ = web.GetAsync(address);
    try
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        string good = $"burrow1 111111111111111111 {now} {now + 1000} {now + 500}\\nsig\\nkey\\n";
        var door = Door();
        Check(!door.SignedIn && (await door.EnterAsync(default)).Answer == DoorAnswer.SignIn, "nobody signed in: asks to sign in");
        answer = "{\"ok\":true,\"name\":\"Tess\",\"refresh\":\"r1\",\"pass\":\"" + good + "\"}";
        var r = await door.SignInAsync(Yes, default);
        Check(r.Answer == DoorAnswer.In && door.SignedIn && door.Name == "Tess" && File.ReadAllText(passFile).StartsWith("burrow1 111111111111111111 "), "signs in with Discord and gets a pass");
        Check(!Encoding.UTF8.GetString(File.ReadAllBytes(keptFile)).Contains("Tess"), "what is kept is locked");
        Check(Door().SignedIn && (await Door().EnterAsync(default)).Answer == DoorAnswer.In, "the next time it goes by itself");
        if (at < 0)
        {
            Check(asked == "{\"refresh\":\"r1\"}", "with the word from last time");
            foreach (string strange in new[] { "/?code=evil&state=wrong", "/?code=evil", "/favicon.ico", "/" })
            {
                string? seen = null;
                await Door().SignInAsync(a => _ = Task.Run(async () =>
                {
                    try { seen = (await web.GetAsync("http://127.0.0.1:24571" + strange)).StatusCode.ToString(); } catch (HttpRequestException) { }
                    await web.GetAsync(a);
                }), default);
                Check(seen == "NotFound" && !asked.Contains("evil"), "somebody else's answer is not taken: " + strange);
            }
            r = await Door().SignInAsync(a => _ = web.GetAsync("http://127.0.0.1:24571/?error=access_denied&state=" + a.Split("state=")[1].Split('&')[0]), default);
            Check(r.Answer == DoorAnswer.SignIn, "saying no at Discord is fine");
            using (var stop = new CancellationTokenSource(300))
            {
                bool stopped = false;
                try { await Door().SignInAsync(_ => { }, stop.Token); } catch (OperationCanceledException) { stopped = true; }
                Check(stopped, "waiting can be stopped");
            }
            foreach (string closed in new[] { "{\"ok\":false,\"why\":\"later\",\"refresh\":\"r2\"}", "<html>", "[]", "{\"ok\":true}" })
            {
                answer = closed;
                Check((await Door().EnterAsync(default)).Answer == DoorAnswer.In, "Brumm is away, the pass is still good: " + closed);
            }
            Check((await Door("http://localhost:1/").EnterAsync(default)).Answer == DoorAnswer.In, "no internet, the pass is still good");
            File.WriteAllText(passFile, good.Replace((now + 1000).ToString(), (now - 1).ToString()).Replace("\\n", "\n"));
            Check((await Door("http://localhost:1/").EnterAsync(default)).Answer == DoorAnswer.Closed, "no internet, and the pass ran out");
            Check(!Door().Creator && !File.Exists(creatorFile), "a tester is no creator");
            string note = $"creator1 111111111111111111 {now} {now + 1000}\\nsig\\n";
            answer = "{\"ok\":true,\"name\":\"Tess\",\"pass\":\"" + good + "\",\"creator\":\"" + note + "\",\"refresh\":\"rc1\"}";
            Check((await Door().EnterAsync(default)).Answer == DoorAnswer.In && Door().Creator && File.ReadAllText(creatorFile).StartsWith("creator1 111111111111111111 "), "gets the Creator rank: the note is kept");
            answer = "{\"ok\":false,\"why\":\"rank\",\"creator\":\"" + note + "\",\"refresh\":\"rc2\"}";
            Check((await Door().EnterAsync(default)).Answer == DoorAnswer.NoRank && Door().Creator && !File.Exists(passFile), "a creator who is no tester: the note, but no pass to play");
            File.WriteAllText(creatorFile, note.Replace((now + 1000).ToString(), (now - 1).ToString()).Replace("\\n", "\n"));
            Check(!Door().Creator, "a note that ran out does not count");
            answer = "{\"ok\":true,\"name\":\"Tess\",\"pass\":\"" + good + "\",\"refresh\":\"rc3\"}";
            Check((await Door().EnterAsync(default)).Answer == DoorAnswer.In && !Door().Creator && !File.Exists(creatorFile), "the Creator rank taken away: the note is gone");
            answer = "{\"ok\":false,\"why\":\"rank\",\"refresh\":\"r3\"}";
            Check((await Door().EnterAsync(default)).Answer == DoorAnswer.NoRank && !File.Exists(passFile) && Door().SignedIn, "no rank any more: the pass is gone, you stay signed in");
            answer = "{\"ok\":false,\"why\":\"guest\",\"refresh\":\"r4\"}";
            Check((await Door().EnterAsync(default)).Answer == DoorAnswer.Guest && asked == "{\"refresh\":\"r3\"}", "not on our Discord");
            answer = "{\"ok\":false,\"why\":\"again\"}";
            Check((await Door().EnterAsync(default)).Answer == DoorAnswer.SignIn && !Door().SignedIn, "Discord forgot you: sign in again");
        }
        else { door = Door(); door.SignOut(); Check(!File.Exists(passFile) && !File.Exists(keptFile) && !File.Exists(creatorFile) && !Door().SignedIn, "signing out leaves nothing"); return bad; }
    }
    finally { if (Directory.Exists(place)) Directory.Delete(place, true); }
}

using var key = RSA.Create(2048);
using var stranger = RSA.Create(2048);
string root = Path.Combine(Path.GetTempPath(), "burrow-test-" + Guid.NewGuid().ToString("N"));
var net = new Net();
BurrowGame Game() => new(root, net, key.ExportSubjectPublicKeyInfoPem()) { CheckPatience = TimeSpan.FromSeconds(1), StallPatience = TimeSpan.FromSeconds(1) };
byte[] one = Bytes(300_000, 1), two = Bytes(400_000, 2), three = Bytes(500_000, 3);

byte[] Note(int number, string version, byte[] game, RSA? by = null, string? sha = null, long? size = null)
{
    var payload = JsonSerializer.SerializeToUtf8Bytes(new { schema = 1, number, version, size = size ?? game.Length, sha256 = sha ?? Convert.ToHexString(SHA256.HashData(game)).ToLowerInvariant(),
        news = new[] { new { date = "2026-12-13", title = "T", text = "- a\n- b" } } });
    return JsonSerializer.SerializeToUtf8Bytes(new { payload, signature = (by ?? key).SignData(payload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1) });
}
async Task<(BurrowReady? Ready, string Error)> Try(BurrowGame? game = null)
{
    try { return (await (game ?? Game()).PrepareAsync((_, _) => { }, default), ""); }
    catch (Exception error) when (error is IOException or InvalidDataException) { return (null, error.Message); }
}
bool Has(byte[] game) => File.Exists(Path.Combine(root, BurrowGame.FileName)) && File.ReadAllBytes(Path.Combine(root, BurrowGame.FileName)).AsSpan().SequenceEqual(game);

try
{
    var r = await Try();
    Check(r.Ready is null && r.Error.Contains("not there yet"), "nothing published yet: says so");

    net.Note = Note(1, "0.1", one); net.Games["0.1"] = one;
    int last = -1; bool up = true;
    var first = await Game().PrepareAsync((_, p) => { if (p is { } x) { up &= x >= last; last = x; } }, default);
    Check(first.Updated && Has(one) && up && last == 100, "installs the first version, and shows how far it is");
    Check(first.Version.News.Single().Title == "T" && Game().FindInstalled()?.Version == "0.1", "brings the news along");

    {   // The Burrow Engine comes the same way, from its own note and its own tags, and leaves the game alone.
        string engineRoot = Path.Combine(root, "engine");
        BurrowGame Engine() => new(engineRoot, net, key.ExportSubjectPublicKeyInfoPem(), BurrowGame.Engine) { CheckPatience = TimeSpan.FromSeconds(1), StallPatience = TimeSpan.FromSeconds(1) };
        net.EngineNote = Note(300, "0.3.0", two); net.Engines["0.3.0"] = two;
        var e = await Engine().PrepareAsync((_, _) => { }, default);
        Check(e.Updated && e.Executable.EndsWith("burrow_editor.exe") && File.ReadAllBytes(e.Executable).AsSpan().SequenceEqual(two) && Has(one), "the engine: installed from its own place, the game untouched");
        net.EngineNote = Note(301, "0.3.1", three);
        var f = await Try(Engine());
        Check(f.Ready is { Offline: true, Version.Version: "0.3.0" }, "an engine version that is missing on the page: the old one still opens");
        net.Engines["0.3.1"] = three;
        f = await Try(Engine());
        Check(f.Ready is { Updated: true, Version.Version: "0.3.1" } && net.Asked.Contains(BurrowGame.Downloads + "/download/engine-v0.3.1/burrow_editor.exe"), "and updates when it is there");
        net.Engines.Clear(); net.EngineNote = null;
    }

    net.Asked.Clear(); r = await Try();
    Check(r.Ready is { Updated: false, Offline: false } && net.Asked.Count == 1, "has it already: downloads nothing");
    Check(Game().Read(Note(5, "0.7.5.1", one)).Version == "0.7.5.1" && Game().Read(Note(5, "0.7.5.1.2", one)).Version == "0.7.5.1.2", "a hotfix version with four or five numbers is fine");
    try { Game().Read(Note(5, "0.7.5.1.2.3", one)); Check(false, "six numbers are refused"); } catch (InvalidDataException) { Check(true, "six numbers are refused"); }

    net.Note = Note(2, "0.2", two); net.Games["0.2"] = two;
    r = await Try(); Check(r.Ready is { Updated: true, Version.Number: 2 } && Has(two), "updates to the next version");

    using (new FileStream(Path.Combine(root, BurrowGame.FileName), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
    {
        net.Note = Note(3, "0.3", three); net.Games["0.3"] = three;
        r = await Try(); Check(r.Ready is { Updated: true } && Has(three), "updates while the old game is still open");
    }

    net.Note = Note(2, "0.2", two);
    r = await Try(); Check(r.Ready is { Updated: false, Version.Number: 3 } && Has(three), "never goes back to an older version");

    net.Note = Note(9, "0.9", one, by: stranger); net.Games["0.9"] = one;
    r = await Try(); Check(r.Ready is { Offline: true, Version.Number: 3 } && Has(three), "signed by somebody else: refused, the old game still plays");

    var changed = Note(9, "0.9", one); changed[40] ^= 1; net.Note = changed;
    r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "one letter changed in the note: refused");
    foreach (var junk in new[] { "", "{}", "[]", "null", "<html>", "{\"payload\":1,\"signature\":2}", "{\"payload\":\"!\",\"signature\":\"\"}" })
    {
        net.Note = Encoding.UTF8.GetBytes(junk);
        r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "nonsense instead of a note is refused: " + junk);
    }
    net.Note = new byte[2_000_000];
    r = await Try(); Check(r.Ready is { Offline: true }, "a note without end is refused");
    foreach (string version in new[] { "../../evil", "1", "0.4/../0.3", "0.4\n" })
    {
        net.Note = Note(10, version, one);
        r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "a strange version name is refused: " + version.Trim());
    }

    net.Note = Note(4, "0.4", one);
    net.Games["0.4"] = two; r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "a game that is too long: refused");
    net.Games["0.4"] = one[..1000]; r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "half a game: refused");
    var swapped = (byte[])one.Clone(); swapped[5]++; net.Games["0.4"] = swapped;
    r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "another game of the same length: refused");
    net.Games.Remove("0.4"); r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "the game is missing on the page: the old one still plays");
    net.Games["0.4"] = one; net.Stall = true; r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "the download stands still: gives up, the old one still plays"); net.Stall = false;
    Check(!Directory.EnumerateFiles(root, "*.new").Any(), "and leaves no halves behind");

    net.Down = true; r = await Try(); Check(r.Ready is { Offline: true } && Has(three), "no internet: the version that is here plays");
    File.WriteAllBytes(Path.Combine(root, BurrowGame.FileName), Bytes(500_000, 8));
    r = await Try(); Check(r.Ready is null, "no internet and a changed game: not started");
    net.Down = false; net.Note = Note(3, "0.3", three);
    r = await Try(); Check(r.Ready is { Updated: true } && Has(three), "a changed game is fetched again");
    File.WriteAllText(Path.Combine(root, "installed.json"), "x");
    r = await Try(); Check(r.Ready is not null && Has(three) && Game().FindInstalled()?.Number == 3, "a damaged note beside the game is mended");
    Directory.Delete(root, true); net.Down = true;
    r = await Try(); Check(r.Ready is null && r.Error.Contains("internet"), "no internet and no game: says so");
    net.Down = false; net.Silent = true;
    r = await Try(); Check(r.Ready is null && r.Error.Contains("internet"), "a page that never answers: gives up");
}
finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
// Your planets: read from the game's save folder, only names the game itself gives, newest first. Join and world arguments.
{
    string place = Path.Combine(Path.GetTempPath(), "burrow-planets-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(place);
    try
    {
        Check(BurrowPlanets.Find(Path.Combine(place, "not there")).Count == 0, "no save folder is no planets, and no trouble");
        string[] good = ["planet 7.burrow", "planet 12 sea 40 size 4.burrow", "planet 3 mountains 200.burrow"];
        string[] wrong = ["planet 7.burrow.bak", "planet .burrow", "planet 7 sea.burrow", "settings.txt", "planet 7 Sea 40.burrow", "planet 7 sea -4.burrow", "planet 8 sea 40\".burrow"];
        int age = 0;
        foreach (string n in good) { File.WriteAllText(Path.Combine(place, n), "x"); File.SetLastWriteTime(Path.Combine(place, n), DateTime.Now.AddHours(-++age)); }
        foreach (string n in wrong) try { File.WriteAllText(Path.Combine(place, n), "x"); } catch (Exception e) when (e is IOException or ArgumentException) { }
        var found = BurrowPlanets.Find(place);
        Check(found.Select(f => f.File).SequenceEqual(good), "the three planets are found, newest first, and nothing else");
        Check(found[1].Title == "Planet 12" && found[1].Detail == "sea 40 · size x4" && found[0].Detail == "", "names are said plainly");
        Check(BurrowPlanets.IsThere(place, "planet 7.burrow") && !BurrowPlanets.IsThere(place, "planet 9.burrow") && !BurrowPlanets.IsThere(place, "..\\planet 7.burrow"),
            "only a planet that is in the folder can be started");
        Check(BurrowPlanets.WorldArguments("planet 12 sea 40 size 4.burrow").SequenceEqual(["--world", "planet 12 sea 40 size 4.burrow"]), "a planet is started with --world and its file");
        Check(BurrowPlanets.JoinArguments(BurrowPlanets.TestServer, " Player ").SequenceEqual(["--join", "thehowlingwhispers.com:24570", "--name", "Player"])
            && BurrowPlanets.JoinArguments(BurrowPlanets.TestServer, "").SequenceEqual(["--join", "thehowlingwhispers.com:24570"]), "joining gives the test server, and the Discord name if there is one");
        Check(!BurrowPlanets.Knows(15) && !BurrowPlanets.Knows(null) && !BurrowPlanets.Knows(0) && BurrowPlanets.Knows(16) && BurrowPlanets.Knows(17) && BurrowPlanets.Knows(40),
            "only a game that knows --join and --world gets them");
    }
    finally { Directory.Delete(place, true); }
}

Console.WriteLine(bad == 0 ? "All checks passed" : bad + " checks FAILED");
return bad;

static byte[] Bytes(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }

sealed class Net : HttpMessageHandler
{
    public byte[]? Note;
    public Dictionary<string, byte[]> Games = [], Engines = [];
    public byte[]? EngineNote;
    public List<string> Asked = [];
    public bool Down, Silent, Stall;
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        string url = request.RequestUri!.AbsoluteUri;
        Asked.Add(url);
        if (Down) throw new HttpRequestException("no such host");
        if (Silent) await Task.Delay(-1, ct);
        byte[]? body = null;
        if (url == BurrowGame.Downloads + "/latest/download/burrow.json") body = Note;
        else if (url.StartsWith(BurrowGame.Downloads + "/download/v") && url.EndsWith("/" + BurrowGame.FileName)) Games.TryGetValue(url.Split('/')[^2][1..], out body);
        else if (url == BurrowGame.Downloads + "/download/engine/engine.json") body = EngineNote;
        else if (url.StartsWith(BurrowGame.Downloads + "/download/engine-v") && url.EndsWith("/burrow_editor.exe")) Engines.TryGetValue(url.Split('/')[^2][8..], out body);
        if (body is null) return new(HttpStatusCode.NotFound);
        return new(HttpStatusCode.OK) { Content = Stall && !url.EndsWith(".json") ? new StreamContent(new Stuck()) : new ByteArrayContent(body) };
    }
}
sealed class Stuck : MemoryStream
{
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(-1, ct); return 0; }
}
