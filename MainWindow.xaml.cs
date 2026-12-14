using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace HowlingWhispers.CodaLauncher;

public partial class MainWindow : Window
{
    private readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);
    private readonly LogBuffer _logs = new();
    private readonly BurrowGame _game = new(AppPaths.BurrowRoot);
    private readonly BurrowGame _engine = new(AppPaths.EngineRoot, product: BurrowGame.Engine);
    private readonly Doorkeeper _door = new(AppPaths.BurrowPass, AppPaths.DiscordWord,
        open => ProtectedData.Protect(open, null, DataProtectionScope.CurrentUser), shut => ProtectedData.Unprotect(shut, null, DataProtectionScope.CurrentUser),
        creatorFile: AppPaths.CreatorNote);
    private CancellationTokenSource? _signingIn;
    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly DispatcherTimer _updateTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private readonly CancellationTokenSource _windowLifetime = new();
    private readonly bool _resumePlayOnReady;
    private LauncherUpdateInfo? _availableLauncherUpdate;
    private DateTime _lastLauncherUpdateCheck = DateTime.MinValue;
    private DateTime _rateLimitedLauncherUpdatesUntil = DateTime.MinValue;
    private bool _checkingLauncherUpdate, _updateWindowOpen, _uiReady;

    // What the page shows about the game
    private BurrowVersion? _version;
    private string _message = "";
    private int? _percent;
    private bool _working, _running, _trouble, _needsRank, _needsJoin;
    private List<BurrowPlanet> _planets = [];
    private readonly string _saves = BurrowPlanets.SavesFolder();

    // What the page shows about the Burrow Engine
    private BurrowVersion? _engineVersion;
    private string _engineMessage = "";
    private bool _engineRunning, _engineTrouble, _engineNeedsRank;

    public MainWindow(bool resumePlayOnReady = false)
    {
        _resumePlayOnReady = resumePlayOnReady;
        InitializeComponent();
        _logs.LineAdded += line => Dispatcher.BeginInvoke(() => { if (_uiReady) Send(new { type = "log", line }); });
        Loaded += OnLoaded;
        _updateTimer.Tick += async (_, _) => await CheckLauncherUpdateAsync();
        Activated += async (_, _) => { if (_uiReady) { LookForPlanets(); SendState(); await CheckLauncherUpdateAsync(); } };
        Closed += (_, _) => { _updateTimer.Stop(); _windowLifetime.Cancel(); };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            _logs.Add("CodaLauncher " + App.LauncherVersion + " starting.");
            _version = _game.FindInstalled();
            _engineVersion = _engine.FindInstalled();
            LookForPlanets();
            Browser.DefaultBackgroundColor = System.Drawing.Color.FromArgb(0x0a, 0x12, 0x28);
            Directory.CreateDirectory(AppPaths.WebViewData);
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: AppPaths.WebViewData);
            await Browser.EnsureCoreWebView2Async(environment);
            Browser.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            Browser.CoreWebView2.Settings.IsStatusBarEnabled = false;
            Browser.CoreWebView2.WebMessageReceived += OnWebMessage;
            Browser.CoreWebView2.NavigationStarting += OnNavigationStarting;
            Browser.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            Browser.CoreWebView2.SetVirtualHostNameToFolderMapping("codalauncher.local",
                Path.Combine(AppContext.BaseDirectory, "web"), CoreWebView2HostResourceAccessKind.Allow);
            Browser.Source = new Uri("https://codalauncher.local/index.html");
        }
        catch (Exception ex)
        {
            if (App.IsSmokeTest) { Application.Current.Shutdown(1); return; }
            MessageBox.Show("CodaLauncher could not start its interface.\n\n" + ex.Message, "CodaLauncher", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            using var doc = JsonDocument.Parse(e.WebMessageAsJson);
            switch (doc.RootElement.TryGetProperty("action", out var a) ? a.GetString() : null)
            {
                case "ready":
                    if (App.IsSmokeTest) { Application.Current.Shutdown(0); return; }
                    // Only the real page's word confirms that an update of the launcher works.
                    SelfUpdater.MarkPostUpdateHealthy();
                    _uiReady = true;
                    _updateTimer.Start();
                    foreach (string line in _logs.Snapshot()) Send(new { type = "log", line });
                    SendState();
                    _ = CheckLauncherUpdateAsync(force: true);
                    await GameAsync(start: _resumePlayOnReady && _door.SignedIn);       // gets the newest version while you read the news
                    break;
                case "play":
                    await GameAsync(start: true);
                    break;
                case "joinServer" or "playPlanet" when !BurrowPlanets.Knows(_version?.Version):
                    Show("This needs a newer Project Burrow. Press Play to get it.");
                    break;
                case "joinServer":                                   // straight onto our test server, no menus
                    await GameAsync(start: true, BurrowPlanets.JoinArguments(BurrowPlanets.TestServer, _door.Name), "Off to the test server…");
                    break;
                case "playPlanet":                                   // straight onto one of your own planets
                    string file = doc.RootElement.TryGetProperty("file", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()! : "";
                    if (BurrowPlanets.IsThere(_saves, file)) await GameAsync(start: true, BurrowPlanets.WorldArguments(file), "Off to " + BurrowPlanets.Describe(file)!.Value.Title + "…");
                    else { LookForPlanets(); Show("That planet is not there any more."); }
                    break;
                case "openEngine":
                    await EngineAsync();
                    break;
                case "signIn":
                    await SignInAsync();
                    break;
                case "cancelSignIn":
                    _signingIn?.Cancel();
                    break;
                case "signOut":
                    if (_running || _working || _signingIn is not null) break;
                    _door.SignOut(); _needsRank = _needsJoin = _trouble = false;
                    Show("You are signed out.");
                    break;
                case "openDiscord":
                    OpenInBrowser(Doorkeeper.Invite);
                    break;
                case "updateLauncher":
                    await OpenLauncherUpdateAsync();
                    break;
                case "copyLog":
                    Clipboard.SetText(string.Join(Environment.NewLine, _logs.Snapshot()));
                    Send(new { type = "logCopied" });
                    break;
                case "openGameFolder":
                    Directory.CreateDirectory(AppPaths.BurrowRoot);
                    OpenFolder(AppPaths.BurrowRoot);
                    break;
                case "openOldMinecraft":
                    if (AppPaths.OldMinecraftFiles is { } old) OpenFolder(old);
                    break;
            }
        }
        catch (Exception ex) { _logs.Add("That did not work: " + ex.Message); }
    }

    /// <summary>Gets the newest version of the game, and starts it if asked.</summary>
    private async Task GameAsync(bool start, string[]? arguments = null, string going = "Have fun!")
    {
        if (_running || !await _busy.WaitAsync(0)) return;
        try
        {
            _working = true; _trouble = false;
            BurrowReady ready;
            try
            {
                ready = await Task.Run(() => _game.PrepareAsync((message, percent) =>
                    Dispatcher.BeginInvoke(() => { if (_working) Show(message, percent); }), _windowLifetime.Token));
            }
            finally { _working = false; }
            _version = ready.Version; _trouble = ready.Offline;
            _logs.Add($"Project Burrow {ready.Version.Version}: {ready.Message}");
            Show(_door.SignedIn || ready.Offline ? ready.Message : (await _door.EnterAsync(_windowLifetime.Token)).Message);
            if (!start) return;
            _working = true; Show("Brumm is looking at his list…");
            DoorResult door;
            try { door = await _door.EnterAsync(_windowLifetime.Token); }
            finally { _working = false; }
            if (Told(door)) Start(ready, arguments ?? [], going);
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            _trouble = true;
            _logs.Add("Project Burrow: " + error);
            Show(error.Message);
        }
        finally { _busy.Release(); }
    }

    /// <summary>Discord in the browser, then straight into the game.</summary>
    private async Task SignInAsync()
    {
        if (_running || _signingIn is not null || !await _busy.WaitAsync(0)) return;
        bool inside = false;
        using var signingIn = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
        _signingIn = signingIn;
        try
        {
            _trouble = _needsRank = _needsJoin = false;
            Show("Say yes to Brumm at Discord, in your browser. Then come back here.");
            var door = await _door.SignInAsync(OpenInBrowser, signingIn.Token);
            _signingIn = null;
            inside = Told(door);
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }
        catch (OperationCanceledException) { _signingIn = null; if (!_windowLifetime.IsCancellationRequested) Show("Not signed in."); }
        catch (Exception error) { _signingIn = null; _trouble = true; _logs.Add("Signing in: " + error); Show(error.Message); }
        finally { _busy.Release(); }
        if (inside) SendState();
    }

    /// <summary>The Burrow Engine: only for who has the Creator rank. Gets its newest version, then opens it.</summary>
    private async Task EngineAsync()
    {
        if (_engineRunning || !await _busy.WaitAsync(0)) return;
        void Say(string message, bool trouble = false) { _engineMessage = message; _engineTrouble = trouble; SendState(); }
        try
        {
            _working = true; _engineNeedsRank = false;
            Say("Brumm is looking at his list…");
            var door = await _door.EnterAsync(_windowLifetime.Token);
            _logs.Add("The door, for the engine: " + door.Answer + (_door.Creator ? ", creator" : ""));
            if (!_door.Creator)
            {
                _engineNeedsRank = door.Answer != DoorAnswer.Closed;
                Say(door.Answer == DoorAnswer.Closed ? door.Message : "Brumm: \"The Burrow Engine is for creators. Ask for the Creator rank on our Discord.\"", true);
                return;
            }
            BurrowReady ready = await Task.Run(() => _engine.PrepareAsync((message, percent) =>
                Dispatcher.BeginInvoke(() => { if (_working) { _engineMessage = message; Show(_message, percent); } }), _windowLifetime.Token));
            _engineVersion = ready.Version;
            _logs.Add($"Burrow Engine {ready.Version.Version}: {ready.Message}");
            _working = false;
            Process process;
            try
            {
                process = Process.Start(new ProcessStartInfo(ready.Executable) { WorkingDirectory = AppPaths.EngineRoot, UseShellExecute = false })
                    ?? throw new IOException("Windows did not start the Burrow Engine.");
            }
            catch (System.ComponentModel.Win32Exception error) { throw new IOException("Windows did not let the Burrow Engine start: " + error.Message, error); }
            _engineRunning = true;
            Say(ready.Offline ? ready.Message : "Have fun making!");
            _ = WatchEngineAsync(process);
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            _logs.Add("Burrow Engine: " + error);
            Say(error.Message, true);
        }
        finally { _working = false; _percent = null; _busy.Release(); SendState(); }
    }

    private async Task WatchEngineAsync(Process process)
    {
        using (process)
        {
            try
            {
                await process.WaitForExitAsync(_windowLifetime.Token);
                _logs.Add("The Burrow Engine was closed (code " + process.ExitCode + ").");
            }
            catch (OperationCanceledException) { return; }
            _engineRunning = false;
            _engineMessage = "Welcome back.";
            SendState();
        }
    }

    private bool Told(DoorResult door)
    {
        _needsRank = door.Answer is DoorAnswer.Guest or DoorAnswer.NoRank;
        _needsJoin = door.Answer == DoorAnswer.Guest;           // not on our Discord yet
        _trouble = door.Answer != DoorAnswer.In;
        _logs.Add("The door: " + door.Answer);
        Show(door.Message);
        return door.Answer == DoorAnswer.In;
    }

    private void Start(BurrowReady ready, string[] arguments, string going)
    {
        Process process;
        try
        {
            var how = new ProcessStartInfo(ready.Executable) { WorkingDirectory = AppPaths.BurrowRoot, UseShellExecute = false };
            foreach (string a in arguments) how.ArgumentList.Add(a);          // each one quoted as it should be
            if (arguments.Length > 0) _logs.Add("Starting the game with: " + string.Join(" ", arguments.Select(a => a.Contains(' ') ? "\"" + a + "\"" : a)));
            process = Process.Start(how) ?? throw new IOException("Windows did not start the game.");
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new IOException("Windows did not let the game start: " + error.Message, error);
        }
        _running = true;
        Show(going);
        _ = WatchAsync(process);
    }

    private async Task WatchAsync(Process process)
    {
        using (process)
        {
            try
            {
                // Out of the way once the game has its window, so the game is the one in front.
                await Task.Run(() => process.WaitForInputIdle(15_000));
                if (!process.HasExited && !_windowLifetime.IsCancellationRequested) WindowState = WindowState.Minimized;
                await process.WaitForExitAsync(_windowLifetime.Token);
                _logs.Add("The game was closed (code " + process.ExitCode + ").");
            }
            catch (OperationCanceledException) { return; }            // the launcher closed first; the game goes on
            catch (InvalidOperationException) { }                     // it was closed before it had a window
            _running = false;
            LookForPlanets();
            Show("Welcome back.");
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        }
    }

    private void LookForPlanets() => _planets = BurrowPlanets.Find(_saves);

    private void Show(string message, int? percent = null) { _message = message; _percent = percent; SendState(); }

    private void SendState() => Send(new
    {
        type = "state",
        launcherVersion = App.LauncherVersion,
        launcherUpdate = _availableLauncherUpdate?.Version,
        launcherUpdating = _updateWindowOpen,
        installed = _version?.Version,
        news = _version?.News,
        message = _message,
        percent = _percent,
        working = _working,
        running = _running,
        trouble = _trouble,
        signedIn = _door.SignedIn,
        signingIn = _signingIn is not null,
        needsRank = _needsRank,
        needsJoin = _needsJoin,
        name = _door.Name,
        oldMinecraft = AppPaths.OldMinecraftFiles is not null,
        engineInstalled = _engineVersion?.Version,
        engineMessage = _engineMessage,
        engineRunning = _engineRunning,
        engineTrouble = _engineTrouble,
        engineNeedsRank = _engineNeedsRank,
        creator = _door.Creator,
        startsDirect = BurrowPlanets.Knows(_version?.Version),
        planets = _planets.Select(p => new { file = p.File, title = p.Title, detail = p.Detail, played = p.Played.ToString("yyyy-MM-dd  HH:mm") }),
        servers = BurrowPlanets.Servers.Select(v => new { name = v.Name, address = v.Address })
    });

    private async Task CheckLauncherUpdateAsync(bool force = false)
    {
        if (_checkingLauncherUpdate || _updateWindowOpen || _windowLifetime.IsCancellationRequested) return;
        if (DateTime.UtcNow < _rateLimitedLauncherUpdatesUntil) return;
        if (!force && DateTime.UtcNow - _lastLauncherUpdateCheck < TimeSpan.FromMinutes(1)) return;
        _checkingLauncherUpdate = true;
        _lastLauncherUpdateCheck = DateTime.UtcNow;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            _availableLauncherUpdate = await SelfUpdater.CheckAsync(App.LauncherVersion, timeout.Token);
            if (!_windowLifetime.IsCancellationRequested) SendState();
        }
        catch (OperationCanceledException) { }               // no update service must never stand in the way of the game
        catch (HttpRequestException ex) when (ex.StatusCode is System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.TooManyRequests)
        {
            _rateLimitedLauncherUpdatesUntil = DateTime.UtcNow.AddHours(1);
            _logs.Add("GitHub asks to slow down. The launcher looks for its own updates again in an hour.");
        }
        catch (Exception ex) { _logs.Add("Looking for a launcher update failed: " + ex.Message); }
        finally { _checkingLauncherUpdate = false; }
    }

    private async Task OpenLauncherUpdateAsync()
    {
        if (_updateWindowOpen || _running || _signingIn is not null || _availableLauncherUpdate is null || !await _busy.WaitAsync(0)) return;
        _updateWindowOpen = true;
        SendState();
        try
        {
            var updater = new UpdateWindow(_availableLauncherUpdate) { Owner = this };
            updater.ShowDialog();
            if (updater.RestartRequested) Application.Current.Shutdown();
        }
        finally
        {
            _updateWindowOpen = false;
            _busy.Release();
            if (!_windowLifetime.IsCancellationRequested) SendState();
        }
    }

    private static void OpenInBrowser(string address) => Process.Start(new ProcessStartInfo(address) { UseShellExecute = true });
    private static void OpenFolder(string folder) => Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });

    private static void OnNavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e) =>
        e.Cancel = !(Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) && uri.Host.Equals("codalauncher.local", StringComparison.OrdinalIgnoreCase));

    private void Send(object value)
    {
        if (_uiReady && !_windowLifetime.IsCancellationRequested) Browser.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(value, _json));
    }
}
