using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AC2ModL;

/// <summary>How a line in the ACTIVITY log (and the latest-activity line at the bottom) is coloured.</summary>
internal enum LogKind { Info, Good, Warn, Bad }

/// <summary>One saved character, as the main screen lists it.</summary>
public sealed class CharacterRow
{
    internal SavedCharacter Character { get; init; } = new("", "", 0, 0, 0, 1, 0, 0);
    public string Name => Character.Name;
    public string Title => Character.Title;
    public string LevelText => $"Level {Character.Level}";
    public string AccountText => Character.Account;
}

/// <summary>One line of the components checklist in Settings.</summary>
public sealed class ComponentRow
{
    public string Key { get; init; } = "";
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Glyph { get; init; } = "";
    public Brush GlyphBrush { get; init; } = Brushes.Gray;
    public Brush NameBrush { get; init; } = Brushes.Gray;
    public string Action { get; init; } = "";
    public string Tip { get; init; } = "";
    public Visibility ActionVisibility => Action.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
}

/// <summary>One person in the lobby's PEOPLE list: a friend (online or not) or someone else who is online.</summary>
public sealed class PersonRow
{
    public string Name { get; init; } = "";
    public bool IsFriend { get; init; }
    public bool Online { get; init; }
    public string Dot => Online ? "●" : "○";
    public string Star => IsFriend ? "★" : "";
    public Brush DotBrush { get; init; } = Brushes.Gray;
    public Brush NameBrush { get; init; } = Brushes.Gray;
}

/// <summary>
/// AC2ModL, the launcher for Asheron's Call 2: Legions: one main screen, with the rest a link away at the bottom of the window.
/// <list type="bullet">
/// <item><b>Play</b> (the main screen): your saved characters, the world (www.mod-ac2.net/legions, or this PC's own), the account to sign in as, and PLAY.</item>
/// <item><b>Lobby</b>: chat rooms, whispers and a friends list, served by the site.</item>
/// <item><b>Settings</b>: every component needed to play or host and what AC2ModL can fetch for it, updates, hosting the world, and the activity log.</item>
/// </list>
/// The bottom line also shows the latest activity (a click opens the whole log) and how far the restoration has come (a click opens the site).
/// </summary>
public partial class MainWindow : Window
{
    private readonly Settings _settings = SettingsStore.Load();
    private Process? _game;
    private bool _loading = true;   // while the window is being built
    private string _legionsFolder = "";
    private string _runningName = "The game";
    private bool _starting;                     // while PLAY waits for a world to come up
    private readonly SideWorldBridge _bridge = new(); // the encrypted bridge to the site's Legions world, while one is played
    private string _signedPassword = "";        // the password the sign-in dialog gave, for the online world and the lobby
    private string? _bridgeWarning;             // the bridge's last warning, already in the log (a failed join returns it: it is not written twice)
    private bool? _siteOnline;                  // whether the site's Legions world answered at the last look (null: not known)
    private int? _sitePlayers;
    private bool UseLocal => PlayLocalBox.IsChecked == true;
    private PrivateWorld? _private;             // the private world chosen with "Join a private world…" (kept as its join link in the settings)
    private bool _privateChosen;                // PLAY joins it, unless this PC's own world is ticked in Settings
    private bool UsePrivate => !UseLocal && _privateChosen && _private is not null;
    /// <summary>The account book's area for the world PLAY joins: a private world's own, else Legions (www.mod-ac2.net and this PC's world).</summary>
    private string Area => UsePrivate ? _private!.Area : AccountBook.Legions;

    private readonly AccountBook _book = AccountBook.Load();
    private (string Area, string Name, DateTime Start)? _session;   // the account being played, for the play-time record

    private UpdateInfo? _update;                // what the site says is newest
    private bool _updateBusy, _updateInstalled;
    private bool _engineOffered;                // the banner at the top is offering a newer world engine (not a newer AC2ModL)
    private bool _setupBusy;

    private readonly LobbyClient _lobby = new();
    private bool _syncingRoom;                  // while the room buttons are set from the server's word, not by a click

    private bool InPlay => AreaPlay.IsChecked == true;
    private bool InLobby => AreaLobby.IsChecked == true;
    private bool InSetup => AreaSetup.IsChecked == true;

    public MainWindow()
    {
        InitializeComponent();

        Title = AppInfo.Full;
        TitleVersion.Text = AppInfo.Short;

        _legionsFolder = _settings.GameFolder.Trim();
        PlayLocalBox.IsEnabled = LocalWorld.Installed;
        PlayLocalBox.IsChecked = _settings.World == "local" && LocalWorld.Installed;
        _private = PrivateWorld.FromLink(_settings.PrivateWorld);
        _privateChosen = _settings.World == "private" && _private is not null;
        AutoUpdateBox.IsChecked = _settings.CheckForUpdates;
        AccountBox.Text = _settings.Account.Length > 0 ? _settings.Account : LastUsedLegionsAccount();
        LogBox.Document.Blocks.Clear();
        LogBox.Document.PagePadding = new Thickness(0);
        ChatLog.Document.Blocks.Clear();
        ChatLog.Document.PagePadding = new Thickness(0);
        ChatLog.IsReadOnly = true;

        // "AC2ModL.exe --lobby | --settings" (or the older --setup) opens that page; "--host" opens this PC's world to the site as soon as the window is up.
        var launchArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        bool Asked(string flag) => launchArgs.Contains(flag, StringComparer.OrdinalIgnoreCase);
        if (Asked("--lobby")) AreaLobby.IsChecked = true;
        else if (Asked("--settings") || Asked("--setup") || Asked("--host")) AreaSetup.IsChecked = true;
        _loading = false;

        UpdateCheck.CleanUp();
        Log("AC2ModL ready.", LogKind.Good);
        if (DesktopShortcut.Refresh() is { } shortcut) Log($"The desktop shortcut is now named \"{shortcut}\".", LogKind.Info);
        ApplyArea();
        if (GameInstall.Check(_legionsFolder) is { } clientProblem) Log(clientProblem + " Open Settings to choose the folder.", LogKind.Warn);
        else Log($"Found Asheron's Call 2: Legions client {GameInstall.ClientVersion(_legionsFolder)} in {_legionsFolder}", LogKind.Good);

        _bridge.Disconnected += reason => Dispatcher.Invoke(() =>
            Log($"The connection to the online world ended: {reason} Close the game and press Play to join again.", LogKind.Warn));
        WireLobby();
        Closing += (_, e) =>
        {
            if (_bridge.Running && _game is { HasExited: false } &&
                MessageBox.Show(this, "The online game plays through AC2ModL. Closing it disconnects the game. Close anyway?", "AC2ModL",
                                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            { e.Cancel = true; return; }
            _bridge.Stop(); _lobby.Close(); EndSession(); PersistFields();
        };

        _ = RefreshSiteStatusAsync();
        _ = LoadRestorationAsync();
        if (_settings.CheckForUpdates) _ = CheckUpdatesAsync(silent: true);
        if (Asked("--host")) Loaded += async (_, _) => await StartHostingAsync();

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        var ticks = 0;
        timer.Tick += (_, _) =>
        {
            if (InSetup) RefreshWorld();
            ticks++;
            if (ticks % 10 == 0) _ = RefreshSiteStatusAsync();
            if (ticks % 600 == 0) _ = LoadRestorationAsync();
            if (ticks % 600 == 0 && _settings.CheckForUpdates && !_updateBusy) _ = CheckUpdatesAsync(silent: true);
        };
        timer.Start();
    }

    // ---------------------------------------------------------------- the main screen, the Lobby and Settings (the links at the bottom)

    private void OnAreaChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return; // the initial Checked fires while the window is still being built
        ApplyArea();
    }

    private void ApplyArea()
    {
        PlayGrid.Visibility = InPlay ? Visibility.Visible : Visibility.Collapsed;
        LobbyGrid.Visibility = InLobby ? Visibility.Visible : Visibility.Collapsed;
        SetupGrid.Visibility = InSetup ? Visibility.Visible : Visibility.Collapsed;
        PlayBar.Visibility = InPlay ? Visibility.Visible : Visibility.Collapsed;
        LastActivity.Visibility = InSetup ? Visibility.Hidden : Visibility.Visible; // Settings shows the whole log; Hidden keeps the links where they are
        if (InPlay) { RefreshCharacters(); Refresh(); }
        else if (InLobby) ShowLobby();
        else
        {
            RefreshSetup();
            // The log only scrolls while it is shown: bring its newest lines into view once Settings is laid out.
            _ = Dispatcher.BeginInvoke(() => LogBox.ScrollToEnd(), DispatcherPriority.Loaded);
        }
    }

    /// <summary>The latest-activity line: opens Settings, where the whole log is.</summary>
    private void OnLastActivityClick(object sender, RoutedEventArgs e) => AreaSetup.IsChecked = true;

    /// <summary>The restoration link: the site's page, where the list is drawn in full.</summary>
    private void OnRestorationClick(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo(Restoration.Page) { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { Log($"Could not open {Restoration.Page}: {ex.Message}", LogKind.Warn); }
    }

    // ---------------------------------------------------------------- play state

    private sealed record Inputs(string Folder, string Host, int Port, string Account);

    /// <summary>Reads and checks every field. Null (with the reason in <paramref name="problem"/>) if anything is not ready.</summary>
    private Inputs? Read(out string? problem, bool requireAccount = true)
    {
        var host = UseLocal ? LocalWorld.Host : SideWorldBridge.Site;
        var account = AccountBox.Text.Trim();
        var port = UseLocal ? LocalWorld.Port : 443;

        problem = GameInstall.Check(_legionsFolder)
                  ?? (UseLocal ? LocalWorld.Problem() : null)
                  ?? (requireAccount ? Validation.CheckAccount(account) : null);
        return problem is null ? new Inputs(_legionsFolder, host, port, account) : null;
    }

    private void Refresh()
    {
        if (_loading) return;
        ShowWorldCard();
        if (!InPlay) return;
        var running = _game is { HasExited: false };
        // With the sign-in dialog on, the account is asked for when Play is pressed, so it need not be filled in yet.
        var inputs = Read(out var problem, requireAccount: !_settings.AskSignIn);

        PlayButton.IsEnabled = inputs is not null && !running && !_starting;
        if (running)
        {
            StatusText.Text = $"{_runningName} running";
            SubStatusText.Text = _bridge.Running ? "Keep AC2ModL open while you play online." : "AC2ModL has started the client. You can close this window; the game keeps going.";
        }
        else if (inputs is not null)
        {
            var named = Validation.CheckAccount(inputs.Account) is null;
            var where = UseLocal ? "the world on this PC" : UsePrivate ? $"the private world {_private!.Address}" : "Legions at www.mod-ac2.net";
            StatusText.Text = named ? $"Ready: {where} as {inputs.Account}" : $"Ready: {where}";
            SubStatusText.Text = _settings.AskSignIn ? "Press Play to sign in and start the Legions client." : "Press Play to start the Legions client.";
        }
        else
        {
            StatusText.Text = "Not ready";
            SubStatusText.Text = problem;
        }
    }

    /// <summary>The world on the main screen: which one, whether it is up, and what Play will do.</summary>
    private void ShowWorldCard()
    {
        MainWorldLink.Visibility = MainWorldDot.Visibility = UsePrivate ? Visibility.Visible : Visibility.Collapsed;
        RegisterButton.ToolTip = UsePrivate ? $"Create an account on {_private!.Address} with a PIN code (when its host lets players make accounts)"
            : "Create an account on www.mod-ac2.net/legions with a PIN code";
        if (UsePrivate)
        {
            RegisterButton.Visibility = Visibility.Visible;
            WorldTitle.Text = "WORLD  ·  PRIVATE  ·  " + _private!.Address.ToUpperInvariant();
            OnlineStatus.Text = "●  a world a player hosts";
            OnlineStatus.Foreground = (Brush)FindResource("SilverHi");
            WorldDetail.Text = _private.Endpoint.Scheme == "wss"
                ? "Reached at its host's own secure address (a Cloudflare tunnel)."
                : "Reached directly at its address and port (its host's network or the internet).";
            PlayNote.Text = "Sign in with this world's own account and PIN code, not your www.mod-ac2.net one, and keep AC2ModL open while you play. " +
                            "New on this world? REGISTER, if its host lets players make accounts; otherwise ask the host for one.";
        }
        else if (UseLocal)
        {
            WorldTitle.Text = "WORLD  ·  THIS PC";
            var running = LocalWorld.Running() is not null;
            OnlineStatus.Text = running ? "●  running" : "●  starts when you press Play";
            OnlineStatus.Foreground = (Brush)FindResource(running ? "GoldHi" : "SilverLo");
            WorldDetail.Text = $"{LocalWorld.Host}:{LocalWorld.Port}";
            PlayNote.Text = "No PIN code: any account name works, and its characters are kept in this PC's world.";
            RegisterButton.Visibility = Visibility.Collapsed;
        }
        else
        {
            RegisterButton.Visibility = Visibility.Visible;
            WorldTitle.Text = "WORLD  ·  WWW.MOD-AC2.NET/LEGIONS";
            OnlineStatus.Text = _siteOnline switch
            {
                true => _sitePlayers is { } n ? $"●  online  ·  {n} in the world" : "●  online",
                false => "●  offline",
                _ => "●  not reachable",
            };
            OnlineStatus.Foreground = (Brush)FindResource(_siteOnline == true ? "GoldHi" : _siteOnline == false ? "Amber" : "SilverLo");
            WorldDetail.Text = _siteOnline switch
            {
                true => "The world is up. Your game travels inside an encrypted connection to the site.",
                false => "The site answers, but the host PC is not serving the world right now.",
                _ => "The site's Legions world could not be reached (it may not be open yet, or there is no connection).",
            };
            PlayNote.Text = "Press PLAY, sign in with your account name and PIN code, and keep AC2ModL open while you play. " +
                            "Characters made online are listed on the game's own character screen.";
        }
    }

    private void PersistFields()
    {
        _settings.GameFolder = _legionsFolder;
        _settings.World = UseLocal ? "local" : UsePrivate ? "private" : "online";
        _settings.PrivateWorld = _private?.Link ?? _settings.PrivateWorld;
        _settings.Account = AccountBox.Text.Trim();
        SettingsStore.Save(_settings);
    }

    // ---------------------------------------------------------------- log

    private void Log(string text, LogKind kind = LogKind.Info)
    {
        var brush = (Brush)FindResource(kind switch
        {
            LogKind.Good => "GoldHi",
            LogKind.Warn => "Amber",
            LogKind.Bad => "Danger",
            _ => "Silver",
        });
        var stamped = $"{DateTime.Now:HH:mm:ss}  {text}";
        var line = new Paragraph(new Run(stamped) { Foreground = brush }) { Margin = new Thickness(0, 0, 0, 2) };
        LogBox.Document.Blocks.Add(line);
        LogBox.ScrollToEnd();

        // The bottom line repeats the newest entry, quieter, so the main screen still says what just happened.
        LastActivityText.Text = stamped;
        LastActivityText.Foreground = kind switch { LogKind.Warn or LogKind.Bad => brush, LogKind.Good => (Brush)FindResource("Silver"), _ => (Brush)FindResource("SilverLo") };
        LastActivity.ToolTip = stamped + "\n\nThe whole activity log is in Settings.";
    }

    private void OnFieldChanged(object sender, RoutedEventArgs e) => Refresh();

    private void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    // ---------------------------------------------------------------- the world and Play

    /// <summary>Asks the site whether its Legions world answers, and shows the result.</summary>
    private async Task RefreshSiteStatusAsync()
    {
        (_siteOnline, _sitePlayers) = await SideWorldBridge.AskStatusAsync();
        ShowWorldCard();
        if (InSetup && !_setupBusy) RefreshSetup();
    }

    private async void OnPlay(object sender, RoutedEventArgs e) => await PlayLegionsAsync();

    private async Task PlayLegionsAsync()
    {
        // With the sign-in dialog on, the account is asked for below, so it need not be filled in yet (the same rule Refresh() uses to enable Play).
        var inputs = Read(out var problem, requireAccount: !_settings.AskSignIn);
        if (inputs is null) { Log(problem ?? "Not ready.", LogKind.Bad); return; }

        // Online: is the world answering? If not, say why, and offer this PC's own world rather than a game that would only sit at
        // "Searching for logon server". (A private world answers for itself when its bridge is asked: ConnectAsync says why if not.)
        if (!UseLocal && !UsePrivate)
        {
            await RefreshSiteStatusAsync();
            if (_siteOnline != true)
            {
                var why = _siteOnline == false
                    ? $"The Legions world at {SideWorldBridge.Site} is offline: the host PC is not serving it right now."
                    : $"The Legions world at {SideWorldBridge.Site} could not be reached. It may not be open yet, or this PC has no connection.";
                if (!LocalWorld.Installed) { Log(why, LogKind.Bad); return; }
                var answer = MessageBox.Show(this, why + Environment.NewLine + Environment.NewLine + "Play on the Legions world on this PC instead?",
                                             "AC2ModL", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer != MessageBoxResult.Yes) return;
                PlayLocalBox.IsChecked = true; // OnWorldModeChanged shows this PC's world
                inputs = Read(out problem, requireAccount: !_settings.AskSignIn);
                if (inputs is null) { Log(problem ?? "Not ready.", LogKind.Bad); return; }
            }
        }

        var online = !UseLocal;
        _signedPassword = "";
        // An account this PC's world had before PIN codes is closed to the online door until its host (this PC) gives it one. The host is the person
        // at this keyboard, so that is done below instead of asking for a PIN the world does not have yet.
        var needsHostPin = online && !UsePrivate && HostAccountNeedsPin(inputs.Account);
        // The online world asks for the account's PIN code, so the dialog opens whenever there is none to use (it always opens when asked to).
        if (!needsHostPin && (_settings.AskSignIn || online && SavedPassword(inputs.Account, Area) is null))
        {
            var account = AskSignIn(inputs.Account, playing: true, needsPassword: online);
            if (account is null) return; // cancelled
            inputs = inputs with { Account = account };
            needsHostPin = online && !UsePrivate && HostAccountNeedsPin(inputs.Account); // the dialog may have named another account
        }
        if (needsHostPin)
        {
            if (await GiveHostAccountPinAsync(inputs.Account) is not { } ownerPin) return; // the host chose not to, or it did not work (said in the log)
            _signedPassword = ownerPin;
        }
        if (online && _signedPassword.Length == 0) _signedPassword = SavedPassword(inputs.Account, Area) ?? "";
        if (online && _signedPassword.Length == 0) { Log("The online world needs the account's PIN code. Press SIGN IN… to enter it, or REGISTER for a new account.", LogKind.Bad); return; }

        PersistFields();
        _starting = true;
        Refresh();
        string? failed = null;
        var host = inputs.Host;
        var port = inputs.Port;
        try
        {
            if (online)
            {
                StatusText.Text = UsePrivate ? $"Connecting to the private world {_private!.Address}…" : "Connecting to the online Legions world…";
                SubStatusText.Text = UsePrivate ? "Signing in through the world's own bridge with this world's PIN code."
                    : "Signing in through the encrypted bridge to www.mod-ac2.net.";
                _bridgeWarning = null;
                failed = await _bridge.ConnectAsync(UsePrivate ? _private!.Endpoint : SideWorldBridge.SiteEndpoint, UsePrivate ? _private!.Code : SideWorldBridge.Code,
                                                    inputs.Account, _signedPassword,
                                                    (line, warning) => Dispatcher.Invoke(() => LogBridge(line, warning)), CancellationToken.None);
                host = LocalWorld.Host; // the game is pointed at the bridge on this PC
                port = _bridge.Port;
            }
            else
            {
                StatusText.Text = "Starting the local Legions world…";
                SubStatusText.Text = "The world loads the Legions data; this takes about 20 seconds the first time.";
                failed = await LocalWorld.EnsureRunningAsync(m => Log(m, LogKind.Info));
            }
        }
        catch (Exception ex) { failed = ex.Message; }
        finally { _signedPassword = ""; _starting = false; }
        if (failed is not null) { if (failed != _bridgeWarning) Log(failed, LogKind.Bad); _bridgeWarning = null; _bridge.Stop(); Refresh(); return; }

        try
        {
            Track(GameLauncher.Start(inputs.Folder, host, port, inputs.Account, _settings.ReadOnlyDat), "The game");
            StartSession(Area, inputs.Account, UsePrivate ? _private!.Address : online ? SideWorldBridge.Site : host);
            Log($"Started Legions (process {_game!.Id}) as {inputs.Account}.", LogKind.Good);
            Log(online ? "Keep AC2ModL open while you play online. If the game shows a Configuration window, press OK; connecting can take about 30 seconds."
                       : "If the game shows a Configuration window, press OK. Connecting can take about 30 seconds.", LogKind.Info);
        }
        catch (Exception ex)
        {
            Log($"Could not start Legions: {ex.Message}", LogKind.Bad);
            _bridge.Stop();
            _game = null;
        }
        Refresh();
    }

    /// <summary>A bridge line in the log, without its internal progress tags.</summary>
    private void LogBridge(string line, bool warning)
    {
        if (line.StartsWith("[latency]", StringComparison.Ordinal) || line.StartsWith("[progress:", StringComparison.Ordinal)) return;
        if (warning) _bridgeWarning = line;
        Log(line, warning ? LogKind.Warn : LogKind.Info);
    }

    private void Track(Process process, string name)
    {
        _game = process;
        _runningName = name;
        process.EnableRaisingEvents = true;
        process.Exited += (_, _) => Dispatcher.Invoke(OnGameExited);
    }

    private void OnGameExited()
    {
        _bridge.Stop();
        EndSession();
        var code = _game?.ExitCode;
        Log($"{_runningName} closed (exit code {code}).", code == 0 ? LogKind.Info : LogKind.Warn);
        _game = null;
        Refresh();
    }

    /// <summary>The PIN code kept for an account of that world (<see cref="Area"/>: a private world's accounts are its own).</summary>
    private string? SavedPassword(string account, string area)
    {
        var entry = _book.Find(area, account);
        return entry is null ? null : _book.ReadPassword(entry) is { Length: > 0 } password ? password : null;
    }

    /// <summary>Keeps a PIN code in the account book (sealed for this Windows user) when asked to; otherwise forgets any kept one.</summary>
    private void RememberPin(string account, string pin, bool remember, string area)
    {
        var entry = _book.Add(area, account, "", "typed");
        if (remember) _book.SavePassword(entry, pin);
        else _book.ForgetPassword(entry);
        _book.Save();
    }

    // ---------------------------------------------------------------- accounts and PIN codes

    /// <summary>
    /// Whether this PC is hosting the world online and the account has characters on it but no PIN code yet (it was made before PIN codes). The online
    /// door keeps such an account closed, so that nobody can take over its characters by joining with its name first, until its host gives it one.
    /// </summary>
    private static bool HostAccountNeedsPin(string account) =>
        LocalWorld.Installed && LocalWorld.HostingOnline() && Validation.CheckAccount(account) is null &&
        HostAccounts.NeedsPassword(LocalWorld.CharactersFile, LocalWorld.AccountsFile, account) is not null;

    /// <summary>
    /// The host (this PC's owner) gives an account from before PIN codes its PIN: asked once, set on the world, and kept here if wanted. Returns the PIN to
    /// sign in with, or null when the host declined or it could not be set (said in the log).
    /// </summary>
    private async Task<string?> GiveHostAccountPinAsync(string account)
    {
        if (HostAccounts.NeedsPassword(LocalWorld.CharactersFile, LocalWorld.AccountsFile, account) is not { } characters) return SavedPassword(account, AccountBook.Legions) ?? "";
        var dialog = new PinDialog(PinMode.SetPin, account, SideWorldBridge.Site, characters) { Owner = this };
        if (dialog.ShowDialog() != true)
        {
            Log($"{account} stays closed to the online door until it has a PIN code.", LogKind.Warn);
            return null;
        }
        string? failed;
        _starting = true; Refresh();
        try { failed = await HostAccounts.SetAsync(LocalWorld.ServerExe, LocalWorld.CharactersFile, account, dialog.Pin); }
        catch (Exception ex) { failed = ex.Message; }
        finally { _starting = false; }
        if (failed is not null) { Log(failed, LogKind.Bad); Refresh(); return null; }
        RememberPin(account, dialog.Pin, dialog.Remember, AccountBook.Legions);
        Log($"The PIN code of {account} is set on this PC's world.", LogKind.Good);
        return dialog.Pin;
    }

    /// <summary>REGISTER: a new account on the online world, with the PIN code its owner chooses (the world keeps only a salted check value).</summary>
    private async void OnRegisterClick(object sender, RoutedEventArgs e)
    {
        if (_starting) return;
        if (UsePrivate) { await RegisterOnPrivateWorldAsync(_private!); return; }
        await RefreshSiteStatusAsync();
        if (_siteOnline != true)
        {
            Log(_siteOnline == false
                ? $"The Legions world at {SideWorldBridge.Site} is offline: the host PC is not serving it right now, so a new account cannot be registered."
                : $"The Legions world at {SideWorldBridge.Site} could not be reached, so a new account cannot be registered. It may not be open yet, or this PC has no connection.", LogKind.Bad);
            return;
        }
        var dialog = new PinDialog(PinMode.Register, "", SideWorldBridge.Site) { Owner = this };
        if (dialog.ShowDialog() != true) return;

        _starting = true; Refresh();
        StatusText.Text = $"Registering {dialog.AccountName}…";
        SubStatusText.Text = "Asking the world to make the account.";
        string? failed;
        try { failed = await SideWorldBridge.RegisterAsync(SideWorldBridge.SiteEndpoint, SideWorldBridge.Code, dialog.AccountName, dialog.Pin, CancellationToken.None); }
        catch (Exception ex) { failed = ex.Message; }
        finally { _starting = false; }
        if (failed is not null) { Log("Register: " + failed, LogKind.Bad); Refresh(); return; }

        RememberPin(dialog.AccountName, dialog.Pin, dialog.Remember, AccountBook.Legions);
        AccountBox.Text = dialog.AccountName;
        PersistFields();
        Log($"Account {dialog.AccountName} is registered on {SideWorldBridge.Site}. Press PLAY LEGIONS to sign in with its PIN code.", LogKind.Good);
        Refresh();
    }

    /// <summary>REGISTER on a private world: the same account-and-PIN making, asked of that world's own bridge (its host may keep it closed).</summary>
    private async Task RegisterOnPrivateWorldAsync(PrivateWorld world)
    {
        var dialog = new PinDialog(PinMode.Register, "", world.Address) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        _starting = true; Refresh();
        StatusText.Text = $"Registering {dialog.AccountName} on {world.Address}…";
        SubStatusText.Text = "Asking the private world to make the account.";
        string? failed;
        try { failed = await SideWorldBridge.RegisterAsync(world.Endpoint, world.Code, dialog.AccountName, dialog.Pin, CancellationToken.None); }
        catch (Exception ex) { failed = ex.Message; }
        finally { _starting = false; }
        if (failed is not null) { Log($"Register on {world.Address}: {failed}", LogKind.Bad); Refresh(); return; }
        RememberPin(dialog.AccountName, dialog.Pin, dialog.Remember, world.Area);
        AccountBox.Text = dialog.AccountName;
        PersistFields();
        Log($"Account {dialog.AccountName} is registered on the private world {world.Address}. Press PLAY LEGIONS to sign in with its PIN code.", LogKind.Good);
        Refresh();
    }

    /// <summary>"Join a private world…": its address and server code (or a join link); PLAY then joins it until "Back to www.mod-ac2.net".</summary>
    private void OnJoinWorldClick(object sender, RoutedEventArgs e)
    {
        var dialog = new JoinDialog(_settings.RecentPrivateWorlds, _private) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.World is not { } world) return;
        _private = world;
        _privateChosen = true;
        // Newest first, one entry a world (by its address), eight at most.
        _settings.RecentPrivateWorlds = new[] { world.Link }.Concat(_settings.RecentPrivateWorlds
            .Where(link => PrivateWorld.FromLink(link) is { } old && !old.Address.Equals(world.Address, StringComparison.OrdinalIgnoreCase)))
            .Take(8).ToList();
        _loading = true;
        PlayLocalBox.IsChecked = false; // a private world, not this PC's own
        _loading = false;
        AccountBox.Text = LastUsedLegionsAccount(world.Area);
        PersistFields();
        Log($"PLAY now joins the private world {world.Address}. Sign in with that world's account and PIN code (REGISTER if you have none there).", LogKind.Good);
        Refresh();
    }

    private void OnMainWorldClick(object sender, RoutedEventArgs e)
    {
        _privateChosen = false;
        AccountBox.Text = LastUsedLegionsAccount(AccountBook.Legions);
        PersistFields();
        Log("PLAY joins Legions at www.mod-ac2.net again.", LogKind.Good);
        _ = RefreshSiteStatusAsync();
        Refresh();
    }

    private void OnWorldModeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        PersistFields();
        Refresh();
    }

    // ---------------------------------------------------------------- restoration (the link at the bottom)

    /// <summary>
    /// Shows how far the Legions restoration has come on the restoration link: the total on the link, the comment and the five subjects
    /// (each from 1 to 100%) in its tooltip. The site's page draws the whole list.
    /// </summary>
    private async Task LoadRestorationAsync()
    {
        var info = await Restoration.LoadAsync();
        if (info is null) return; // the plain "Restoration" link stays
        RestorePercent.Text = $"  {info.Total}%";
        var lines = new List<string> { $"Legions restored: {info.Total}%" + (info.Updated.Length > 0 ? $"  ·  updated {info.Updated}" : "") };
        if (Restoration.FirstSentence(info.Comment) is { Length: > 0 } sentence) lines.Add(sentence);
        lines.Add("");
        lines.AddRange(info.Subjects.Select(s => $"{s.Id}.  {s.Title}:  {s.Percent}%"));
        lines.Add("");
        lines.Add("Click to see the whole list on www.mod-ac2.net/legions.");
        RestoreLink.ToolTip = string.Join("\n", lines);
    }

    // ---------------------------------------------------------------- characters (the main screen)

    private void RefreshCharacters()
    {
        var all = CharacterBook.Load();
        CharacterList.ItemsSource = all.Select(c => new CharacterRow { Character = c }).ToList();
        CharacterEmpty.Visibility = all.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CharacterEmpty.Text = LocalWorld.Installed
            ? "No characters saved on this PC yet. Press PLAY, sign in and make one on the game's character screen; it is listed here, with its title, as soon as the world saves it."
            : "Characters you make in the online world are kept by that world and listed on the game's own character screen. Characters saved on a world hosted on this PC are listed here, with their titles.";
        var accounts = all.Select(c => c.Account).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        CharacterTotals.Text = all.Count == 0 ? "" : $"{all.Count} character{(all.Count == 1 ? "" : "s")}  ·  {accounts} account{(accounts == 1 ? "" : "s")}";
    }

    /// <summary>Choosing a character fills in its account; the game's own character screen then picks the character.</summary>
    private void OnCharacterSelected(object sender, SelectionChangedEventArgs e)
    {
        if (CharacterList.SelectedItem is not CharacterRow row) return;
        AccountBox.Text = row.Character.Account;
        Log($"Legions will sign in as {row.Character.Account}; choose {row.Character.Name} on the game's character screen.", LogKind.Good);
    }

    // ---------------------------------------------------------------- sign-in and the account book

    private void StartSession(string area, string name, string server)
    {
        _book.RecordStart(area, name, server);
        _session = (area, name, DateTime.UtcNow);
    }

    /// <summary>Adds the time since the session started to the account's record. Also runs if this window closes while the game goes on.</summary>
    private void EndSession()
    {
        if (_session is not { } session) return;
        _book.RecordEnd(session.Area, session.Name, DateTime.UtcNow - session.Start);
        _session = null;
    }

    /// <summary>The Legions account used most recently, or the first one saved; empty when the book has none.</summary>
    private string LastUsedLegionsAccount(string? area = null) =>
        _book.For(area ?? Area).OrderByDescending(a => a.LastPlayed ?? DateTime.MinValue).FirstOrDefault()?.Name ?? "";

    /// <summary>Opens the sign-in dialog. Returns the account name to use, or null if it was cancelled.</summary>
    private string? AskSignIn(string initialName, bool playing, bool needsPassword = false, string? area = null)
    {
        area ??= Area;
        if (initialName.Length == 0) initialName = LastUsedLegionsAccount(area);
        var server = UseLocal && playing ? "this PC" : area == AccountBook.Legions ? SideWorldBridge.Site : _private?.Address ?? SideWorldBridge.Site;
        var dialog = new SignInDialog(_book, initialName, server, playing, _settings.AskSignIn, needsPassword, area) { Owner = this };
        if (dialog.ShowDialog() != true) return null;

        _settings.AskSignIn = dialog.AskEachTime;
        AccountBox.Text = dialog.AccountName;
        _signedPassword = dialog.Password;
        PersistFields();
        return dialog.AccountName;
    }

    private void OnSignInClick(object sender, RoutedEventArgs e)
    {
        var name = AskSignIn(AccountBox.Text.Trim(), playing: false);
        _signedPassword = "";
        if (name is not null) Log($"Legions will sign in as {name}. Press Play to start.", LogKind.Good);
        Refresh();
    }

    // ---------------------------------------------------------------- lobby

    private void WireLobby()
    {
        void OnUi(Action action) => Dispatcher.BeginInvoke(action);
        _lobby.Line += line => OnUi(() => ShowLine(line));
        _lobby.Joined += (room, history) => OnUi(() =>
        {
            ChatLog.Document.Blocks.Clear();
            ChatNote($"You are in #{room}. Type /help for what you can do here.");
            foreach (var line in history) ShowLine(line);
        });
        _lobby.OnlineChanged += _ => OnUi(RebuildPeople);
        _lobby.FriendsChanged += _ => OnUi(RebuildPeople);
        _lobby.Notice += text => OnUi(() => ChatNote(text));
        _lobby.Disconnected += reason => OnUi(() =>
        {
            Log($"The lobby connection ended: {reason}", LogKind.Warn);
            ChatNote("Disconnected: " + reason);
            ShowLobby();
        });
    }

    private void ShowLobby()
    {
        var connected = _lobby.Connected;
        ChatPanel.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        LobbyConnectPanel.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        PeopleActions.IsEnabled = connected;
        if (connected) RebuildPeople();
    }

    private async void OnLobbyConnect(object sender, RoutedEventArgs e)
    {
        var account = AccountBox.Text.Trim();
        var password = Validation.CheckAccount(account) is null ? SavedPassword(account, AccountBook.Legions) ?? "" : "";
        if (password.Length == 0)
        {
            var name = AskSignIn(account, playing: false, needsPassword: true, area: AccountBook.Legions); // the lobby is www.mod-ac2.net's
            if (name is null) return;
            account = name; password = _signedPassword; _signedPassword = "";
        }
        await ConnectLobbyAsync(account, password);
    }

    private async Task ConnectLobbyAsync(string account, string password)
    {
        if (_lobby.Connected) return;
        LobbyConnectButton.IsEnabled = false;
        LobbyConnectNote.Text = "Connecting…";
        try
        {
            var failed = await _lobby.ConnectAsync(account, password);
            if (failed is not null)
            {
                LobbyConnectNote.Text = failed;
                Log("Lobby: " + failed, LogKind.Warn);
                return;
            }
            Log($"Signed in to the lobby as {_lobby.Name}.", LogKind.Good);
            _syncingRoom = true; RoomLobby.IsChecked = true; _syncingRoom = false;
            ChatLog.Document.Blocks.Clear();
        }
        finally
        {
            LobbyConnectButton.IsEnabled = true;
            if (_lobby.Connected) LobbyConnectNote.Text = "Chat rooms, whispers and a friends list for everyone playing Legions on www.mod-ac2.net. You sign in with the same account name and PIN code you play with.";
            if (InLobby) ShowLobby();
        }
    }

    private void ShowLine(LobbyLine line)
    {
        var time = line.At.ToString("HH:mm");
        Paragraph paragraph;
        if (line.IsWhisper)
        {
            var mine = string.Equals(line.From, _lobby.Name, StringComparison.OrdinalIgnoreCase);
            var label = mine ? $"to {line.To}" : $"from {line.From}";
            paragraph = new Paragraph(new Run($"{time}  [whisper {label}]  {line.Text}") { Foreground = (Brush)FindResource("Amber") });
        }
        else
        {
            paragraph = new Paragraph();
            paragraph.Inlines.Add(new Run($"{time}  ") { Foreground = (Brush)FindResource("SilverLo") });
            paragraph.Inlines.Add(new Run(line.From) { Foreground = (Brush)FindResource("GoldHi"), FontWeight = FontWeights.SemiBold });
            paragraph.Inlines.Add(new Run("  " + line.Text) { Foreground = (Brush)FindResource("Silver") });
        }
        paragraph.Margin = new Thickness(0, 0, 0, 3);
        ChatLog.Document.Blocks.Add(paragraph);
        ChatLog.ScrollToEnd();
    }

    private void ChatNote(string text)
    {
        ChatLog.Document.Blocks.Add(new Paragraph(new Run(text) { Foreground = (Brush)FindResource("SilverLo"), FontStyle = FontStyles.Italic }) { Margin = new Thickness(0, 0, 0, 3) });
        ChatLog.ScrollToEnd();
    }

    private void RebuildPeople()
    {
        var selected = (PeopleList.SelectedItem as PersonRow)?.Name;
        var online = new HashSet<string>(_lobby.Online, StringComparer.OrdinalIgnoreCase);
        var friends = _lobby.Friends.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var rows = new List<PersonRow>();
        PersonRow Make(string name, bool friend, bool isOnline) => new()
        {
            Name = name, IsFriend = friend, Online = isOnline,
            DotBrush = (Brush)FindResource(isOnline ? "GoldHi" : "SilverLo"),
            NameBrush = (Brush)FindResource(isOnline ? "SilverHi" : "SilverLo"),
        };
        rows.AddRange(friends.Where(online.Contains).Select(f => Make(f, true, true)));
        rows.AddRange(friends.Where(f => !online.Contains(f)).Select(f => Make(f, true, false)));
        var friendSet = new HashSet<string>(friends, StringComparer.OrdinalIgnoreCase);
        rows.AddRange(_lobby.Online.Where(n => !friendSet.Contains(n) && !string.Equals(n, _lobby.Name, StringComparison.OrdinalIgnoreCase))
                                   .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => Make(n, false, true)));
        PeopleList.ItemsSource = rows;
        PeopleList.SelectedItem = rows.FirstOrDefault(r => string.Equals(r.Name, selected, StringComparison.OrdinalIgnoreCase));
        PeopleTotals.Text = $"{_lobby.Online.Count} online  ·  {friends.Count} friend{(friends.Count == 1 ? "" : "s")}";
        UpdatePersonButtons();
    }

    private void UpdatePersonButtons()
    {
        var row = PeopleList.SelectedItem as PersonRow;
        MessageButton.IsEnabled = row is not null;
        FriendToggleButton.IsEnabled = row is not null;
        FriendToggleButton.Content = row is { IsFriend: true } ? "REMOVE FRIEND" : "ADD FRIEND";
    }

    private void OnPersonSelected(object sender, SelectionChangedEventArgs e) => UpdatePersonButtons();
    private void OnPersonDoubleClick(object sender, MouseButtonEventArgs e) => OnMessagePerson(sender, e);

    private void OnMessagePerson(object sender, RoutedEventArgs e)
    {
        if (PeopleList.SelectedItem is not PersonRow row) return;
        ChatInput.Text = $"/w {row.Name} ";
        ChatInput.Focus();
        ChatInput.CaretIndex = ChatInput.Text.Length;
    }

    private async void OnToggleFriend(object sender, RoutedEventArgs e)
    {
        if (PeopleList.SelectedItem is not PersonRow row) return;
        if (row.IsFriend) await _lobby.RemoveFriendAsync(row.Name); else await _lobby.AddFriendAsync(row.Name);
    }

    private async void OnAddFriend(object sender, RoutedEventArgs e)
    {
        var name = FriendBox.Text.Trim();
        if (Validation.CheckAccount(name) is not null) { ChatNote("A friend's name is 3-32 letters, digits . - _"); return; }
        await _lobby.AddFriendAsync(name);
        FriendBox.Clear();
    }

    private void OnFriendKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { OnAddFriend(sender, e); e.Handled = true; }
    }

    private async void OnRoomChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingRoom || !_lobby.Connected || sender is not RadioButton { Tag: string room }) return;
        await _lobby.JoinAsync(room);
    }

    private void OnChatKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { OnChatSend(sender, e); e.Handled = true; }
    }

    private async void OnChatSend(object sender, RoutedEventArgs e)
    {
        var text = ChatInput.Text.Trim();
        if (text.Length == 0 || !_lobby.Connected) return;
        ChatInput.Clear();

        if (!text.StartsWith('/')) { await _lobby.SayAsync(text); return; }
        var parts = text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        switch (parts[0].ToLowerInvariant())
        {
            case "/w" or "/msg" or "/whisper" or "/tell":
                if (parts.Length < 3) ChatNote("Whisper like this:  /w name message");
                else await _lobby.WhisperAsync(parts[1], parts[2]);
                break;
            case "/join" or "/room":
                if (parts.Length < 2 || !_lobby.Rooms.Contains(parts[1].TrimStart('#').ToLowerInvariant())) ChatNote("Rooms: " + string.Join(", ", _lobby.Rooms.Select(r => "#" + r)));
                else
                {
                    var room = parts[1].TrimStart('#').ToLowerInvariant();
                    _syncingRoom = true;
                    (room switch { "trade" => RoomTrade, "help" => RoomHelp, _ => RoomLobby }).IsChecked = true;
                    _syncingRoom = false;
                    await _lobby.JoinAsync(room);
                }
                break;
            case "/friend" or "/friends":
                if (parts.Length < 3) ChatNote("Friends:  /friend add name   or   /friend remove name   (you have " + _lobby.Friends.Count + ")");
                else if (parts[1].Equals("remove", StringComparison.OrdinalIgnoreCase)) await _lobby.RemoveFriendAsync(parts[2]);
                else await _lobby.AddFriendAsync(parts[2]);
                break;
            default:
                ChatNote("/w name message  whisper   ·   /join #room   ·   /friend add|remove name   ·   rooms: " + string.Join(", ", _lobby.Rooms.Select(r => "#" + r)));
                break;
        }
    }

    // ---------------------------------------------------------------- updates

    /// <summary>Asks the site for its newest AC2ModL; shows the banner when it is newer than this one.</summary>
    private async Task CheckUpdatesAsync(bool silent)
    {
        if (_updateBusy) return;
        CheckUpdateButton.IsEnabled = false;
        try
        {
            var info = await UpdateCheck.FetchAsync();
            if (info is null)
            {
                UpdateLatest.Text = "site    not available";
                if (!silent) Log("Could not read the newest version from www.mod-ac2.net (the site may not publish one yet, or there is no connection).", LogKind.Warn);
                return;
            }
            _update = info;
            UpdateLatest.Text = $"site    {info.Short}";
            UpdateNotes.Text = info.Notes.Length > 0 ? string.Join(Environment.NewLine, info.Notes.Select(n => "·  " + n)) : "";
            NotesToggle.Visibility = UpdateNotes.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (UpdateNotes.Text.Length == 0) ShowNotes(false);
            if (UpdateCheck.IsNewer(info))
            {
                _engineOffered = false;
                ShowUpdateBanner(info);
                Log($"A newer AC2ModL is ready: {info.Short} (you have {AppInfo.Short}). Press DOWNLOAD UPDATE at the top of the window.", LogKind.Good);
            }
            else
            {
                if (!_updateInstalled && !_setupBusy) RefreshEngineBanner(info, announce: true);
                if (!silent) Log($"AC2ModL is up to date ({AppInfo.Short}).", LogKind.Good);
            }
            if (InSetup && !_setupBusy) RefreshSetup();
        }
        finally { CheckUpdateButton.IsEnabled = true; UpdateCurrent.Text = $"this    {AppInfo.Short}"; RefreshUpdateTimes(); }
    }

    private void ShowUpdateBanner(UpdateInfo info)
    {
        UpdateTitle.Text = $"UPDATE READY  ·  AC2ModL {info.Short}";
        UpdateDetail.Text = $"You have {AppInfo.Short}. " + (info.Notes.Length > 0 ? info.Notes[0] + " " : "") +
                            $"The download is {GameInstall.FormatSize(info.App.Size)} and is checked before it is installed.";
        UpdateButton.Content = "DOWNLOAD UPDATE";
        UpdateButton.IsEnabled = true;
        UpdateTrack.Visibility = Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// With AC2ModL itself up to date: offers the site's world engine in the banner when the one installed on this PC is older, and takes
    /// the banner away when it is not (or no engine is installed; Settings offers the first download).
    /// </summary>
    private void RefreshEngineBanner(UpdateInfo? info, bool announce)
    {
        if (Components.EngineUpdate(info) is not { } engine)
        {
            _engineOffered = false;
            UpdateBanner.Visibility = Visibility.Collapsed;
            return;
        }
        var first = !_engineOffered;
        _engineOffered = true;
        var name = Components.EngineText(engine.Version);
        UpdateTitle.Text = $"WORLD UPDATE READY  ·  Legions world engine {name}";
        UpdateDetail.Text = (info is { Notes.Length: > 0 } ? info.Notes[0] + " " : "") +
                            $"Stop the world first (Settings). The download is {GameInstall.FormatSize(engine.Size)} and is checked before it is installed.";
        UpdateButton.Content = "UPDATE WORLD";
        UpdateButton.IsEnabled = true;
        UpdateTrack.Visibility = Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
        if (announce && first) Log($"A newer Legions world engine is ready: {name}. Stop the world, then press UPDATE WORLD at the top of the window.", LogKind.Good);
    }

    /// <summary>The banner's button while it offers the world engine: the same download as the engine's row in Settings.</summary>
    private async Task UpdateEngineFromBannerAsync()
    {
        if (_setupBusy || _updateBusy) return;
        UpdateButton.IsEnabled = false;
        UpdateDetail.Text = "Downloading the world engine…";
        var done = await RunComponentAsync(Components.EngineKey); // refreshes the banner itself when it is through
        if (!done && _engineOffered) UpdateDetail.Text = "The world engine was not updated. See the activity log in Settings for details. If the world is running, stop it in Settings, then press UPDATE WORLD again.";
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e) => await CheckUpdatesAsync(silent: false);

    /// <summary>The release notes in Settings stay folded (so the hosting buttons below them stay in view) until asked for.</summary>
    private void OnNotesToggle(object sender, RoutedEventArgs e) => ShowNotes(UpdateNotes.Visibility != Visibility.Visible);

    private void ShowNotes(bool show)
    {
        UpdateNotes.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        NotesToggle.Content = show ? "Hide release notes" : "Show release notes";
    }

    private void OnAutoUpdateChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.CheckForUpdates = AutoUpdateBox.IsChecked == true;
        PersistFields();
    }

    private async void OnUpdateButton(object sender, RoutedEventArgs e)
    {
        if (_updateInstalled) { RestartIntoUpdate(); return; }
        if (_engineOffered) { await UpdateEngineFromBannerAsync(); return; }
        if (_update is not { } info || _updateBusy) return;
        _updateBusy = true;
        UpdateButton.IsEnabled = false;
        UpdateTrack.Visibility = Visibility.Visible;
        UpdateDetail.Text = "Downloading…";
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            SetBar(UpdateTrack, UpdateFill, p.Total > 0 ? (double)p.Done / p.Total : 0);
            UpdateDetail.Text = $"Downloading… {GameInstall.FormatSize(p.Done)} of {GameInstall.FormatSize(p.Total)}";
        });
        string? failed;
        try { failed = await UpdateCheck.InstallAsync(info, progress, CancellationToken.None); }
        catch (Exception ex) { failed = ex.Message; }
        _updateBusy = false;

        if (failed is not null)
        {
            Log("Update failed: " + failed, LogKind.Bad);
            ShowUpdateBanner(info);
            UpdateDetail.Text = failed;
            return;
        }
        _updateInstalled = true;
        _settings.LauncherUpdate = new($"{info.Version}.{info.Build}", DateTimeOffset.UtcNow, info.App.PublishedAt);
        PersistFields();
        RefreshUpdateTimes();
        UpdateTitle.Text = $"UPDATED  ·  AC2ModL {info.Short} is installed";
        UpdateDetail.Text = "It starts the next time you open AC2ModL. Restart now to use it.";
        UpdateButton.Content = "RESTART NOW";
        UpdateButton.IsEnabled = true;
        UpdateTrack.Visibility = Visibility.Collapsed;
        Log($"AC2ModL {info.Short} is installed. Restart to use it.", LogKind.Good);
    }

    private void RestartIntoUpdate()
    {
        if (_game is { HasExited: false } &&
            MessageBox.Show(this, "The game is running through AC2ModL. Restarting disconnects it. Restart anyway?", "AC2ModL",
                            MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        if (!UpdateCheck.Restart()) { Log("Could not start the new AC2ModL. Close this window and open it again.", LogKind.Warn); return; }
        Close();
    }

    private static void SetBar(Border track, Border fill, double fraction) =>
        fill.Width = Math.Max(0, Math.Min(1, fraction)) * Math.Max(0, track.ActualWidth);

    // ---------------------------------------------------------------- setup: components and hosting

    private void RefreshUpdateTimes()
    {
        static string Time(DateTimeOffset stamp) => stamp.ToLocalTime().ToString("g");
        static string Installed(InstalledUpdate? update) => update is null
            ? "No install recorded"
            : $"{Time(update.InstalledAt)} ({update.Version})";
        static DateTimeOffset? LatestRelease(SiteFile? site, string? siteVersion, InstalledUpdate? local)
        {
            if (site is null) return local?.PublishedAt;
            if (Version.TryParse(local?.Version, out var installed) &&
                Version.TryParse(siteVersion, out var offered) && installed >= offered)
                return installed == offered ? site.PublishedAt ?? local!.PublishedAt : local!.PublishedAt;
            return site.PublishedAt;
        }

        var latestApp = LatestRelease(_update?.App, _update is { } latest ? $"{latest.Version}.{latest.Build}" : null, _settings.LauncherUpdate);
        var appPublished = latestApp is { } app ? Time(app)
            : !string.IsNullOrEmpty(_update?.Released) ? _update.Released : "Unavailable";
        var enginePublished = LatestRelease(_update?.Engine, _update?.Engine?.Version, _settings.EngineUpdate);
        UpdateTimes.Text = $"Launcher published  {appPublished}\n" +
            $"Launcher installed  {Installed(_settings.LauncherUpdate)}\n" +
            $"World engine published  {(enginePublished is { } engine ? Time(engine) : "Unavailable")}\n" +
            $"World engine installed  {Installed(_settings.EngineUpdate)}";
    }

    private void RefreshSetup()
    {
        RefreshUpdateTimes();
        UpdateCurrent.Text = $"this    {AppInfo.Short}";
        if (_update is null) UpdateLatest.Text = "site    not checked yet";

        var rows = Components.Inspect(_legionsFolder, _update, _siteOnline, _sitePlayers).Select(c => new ComponentRow
        {
            Key = c.Key, Name = c.Name, Detail = c.Detail, Action = c.Action ?? "", Tip = c.Tip ?? c.Detail,
            Glyph = c.Status switch { ComponentStatus.Ok => "✔", ComponentStatus.Missing => "✖", _ => "○" },
            GlyphBrush = (Brush)FindResource(c.Status switch { ComponentStatus.Ok => "Gold", ComponentStatus.Missing => "Danger", _ => "SilverLo" }),
            NameBrush = (Brush)FindResource(c.Status switch { ComponentStatus.Ok => "SilverHi", ComponentStatus.Missing => "Danger", _ => "Silver" }),
        }).ToList();
        ComponentList.ItemsSource = rows;
        var have = rows.Count(r => r.Glyph == "✔");
        ComponentTotals.Text = $"{have} of {rows.Count} ready";
        GetAllButton.IsEnabled = !_setupBusy && rows.Any(r => r.Action.Length > 0 && r.Key != Components.ClientKey);
        RefreshWorld();
    }

    private void OnSetupRecheck(object sender, RoutedEventArgs e)
    {
        _ = RefreshSiteStatusAsync();
        RefreshSetup();
    }

    private async void OnComponentAction(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string key } || _setupBusy) return;
        if (key == Components.ClientKey) { ChooseClientFolder(); return; }
        await RunComponentAsync(key);
    }

    private void ChooseClientFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose the Asheron's Call 2: Legions folder" };
        if (Directory.Exists(_legionsFolder)) dialog.InitialDirectory = _legionsFolder;
        if (dialog.ShowDialog(this) != true) return;
        _legionsFolder = dialog.FolderName;
        PersistFields();
        if (GameInstall.Check(_legionsFolder) is { } problem) Log(problem, LogKind.Bad);
        else Log($"Found Asheron's Call 2: Legions client {GameInstall.ClientVersion(_legionsFolder)} in {_legionsFolder}", LogKind.Good);
        RefreshSetup();
    }

    /// <summary>Fetches or builds one component, showing progress; logs the outcome.</summary>
    private async Task<bool> RunComponentAsync(string key)
    {
        _setupBusy = true;
        ComponentList.IsEnabled = GetAllButton.IsEnabled = false;
        SetupTrack.Visibility = Visibility.Visible;
        SetBar(SetupTrack, SetupFill, 0);
        var progress = new Progress<(long Done, long Total)>(p =>
        {
            SetBar(SetupTrack, SetupFill, p.Total > 0 ? (double)p.Done / p.Total : 0);
            SetupNote.Text = p.Total > 0 ? $"{GameInstall.FormatSize(p.Done)} of {GameInstall.FormatSize(p.Total)}" : GameInstall.FormatSize(p.Done);
        });
        string? failed;
        string what;
        try
        {
            switch (key)
            {
                case Components.EngineKey:
                    what = "the Legions world engine";
                    SetupNote.Text = "Downloading the engine…";
                    failed = _update?.Engine is { } engine ? await Components.InstallEngineAsync(engine, progress, CancellationToken.None) : "The site does not offer the engine.";
                    if (failed is null && LocalWorld.EngineVersion() is { } now)
                    {
                        what += $" {now.ToString(3)} (build {Math.Max(now.Revision, 0)})";
                        _settings.EngineUpdate = new(now.ToString(), DateTimeOffset.UtcNow, _update?.Engine?.PublishedAt);
                        PersistFields();
                    }
                    break;
                case Components.DataKey:
                    what = "the Legions world data";
                    SetupNote.Text = "Preparing the data from your client…";
                    failed = await Components.BuildWorldDataAsync(_legionsFolder, new Progress<string>(m => Log(m, LogKind.Info)), CancellationToken.None);
                    break;
                case Components.CloudflaredKey:
                    what = "cloudflared";
                    SetupNote.Text = "Downloading cloudflared from Cloudflare's release…";
                    failed = await Components.InstallCloudflaredAsync(progress, CancellationToken.None);
                    break;
                default: return false;
            }
        }
        catch (Exception ex) { what = key; failed = ex.Message; }

        _setupBusy = false;
        ComponentList.IsEnabled = true;
        SetupTrack.Visibility = Visibility.Collapsed;
        SetupNote.Text = "";
        if (failed is null) Log($"Ready: {what}.", LogKind.Good); else Log($"Could not get {what}: {failed}", LogKind.Bad);
        PlayLocalBox.IsEnabled = LocalWorld.Installed;
        // The banner's engine offer goes away once the engine is current (whichever button fetched it), and comes back if it was not.
        if (key == Components.EngineKey && !_updateInstalled && !_updateBusy && _update is { } site && !UpdateCheck.IsNewer(site)) RefreshEngineBanner(site, announce: false);
        if (InSetup) RefreshSetup();
        return failed is null;
    }

    private async void OnGetAll(object sender, RoutedEventArgs e)
    {
        foreach (var key in new[] { Components.EngineKey, Components.DataKey, Components.CloudflaredKey })
        {
            var row = ComponentList.ItemsSource is List<ComponentRow> rows ? rows.FirstOrDefault(r => r.Key == key) : null;
            if (row is null || row.Action.Length == 0) continue;
            if (!await RunComponentAsync(key)) break;
        }
    }

    /// <summary>The world's state in Settings: the start/stop and host buttons and a line saying what is up.</summary>
    private void RefreshWorld()
    {
        var installed = LocalWorld.Installed;
        using var world = installed ? LocalWorld.Running() : null;
        var hosting = installed && LocalWorld.HostingOnline();
        WorldButton.Content = world is null ? "START WORLD" : "STOP WORLD";
        HostButton.Content = hosting ? "STOP HOSTING" : "HOST ONLINE";
        WorldButton.IsEnabled = installed && !_starting;
        HostButton.IsEnabled = installed && !_starting && (hosting || LocalWorld.OnlineProblem() is null);
        WorldStatus.Text = !installed
            ? "The world engine and data are not on this PC, so it cannot be hosted from here. Press GET EVERYTHING MISSING."
            : _starting ? "Working…"
            : $"This PC's world: {(world is null ? "stopped" : $"running (process {world.Id})")}{Environment.NewLine}Open to www.mod-ac2.net/legions: {(hosting ? "yes" : "no")}" +
              (hosting || LocalWorld.OnlineProblem() is not { } why ? "" : Environment.NewLine + why);
    }

    private async void OnWorldButton(object sender, RoutedEventArgs e)
    {
        if (_starting) return;
        if (LocalWorld.Running() is not null)
        {
            if (_game is { HasExited: false } &&
                MessageBox.Show(this, "The game is running. Stopping the world drops it. Stop the world anyway?", "AC2ModL",
                                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            LocalWorld.StopOnline(); // a world that stops takes the site's door with it
            LocalWorld.Stop();
            Log("The local Legions world was stopped.", LogKind.Info);
            RefreshWorld();
            return;
        }
        _starting = true; RefreshWorld();
        string? failed;
        try { failed = await LocalWorld.EnsureRunningAsync(m => Log(m, LogKind.Info)); }
        catch (Exception ex) { failed = ex.Message; }
        _starting = false;
        if (failed is not null) Log(failed, LogKind.Bad);
        RefreshWorld();
    }

    /// <summary>HOST ONLINE: opens this PC's Legions world to www.mod-ac2.net (the tunnel host and the tunnel); STOP HOSTING closes the door again.</summary>
    private async void OnHostOnline(object sender, RoutedEventArgs e)
    {
        if (_starting) return;
        if (LocalWorld.HostingOnline())
        {
            if (MessageBox.Show(this, "Players online are dropped when the world closes to the site. Stop hosting?", "AC2ModL",
                                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            LocalWorld.StopOnline();
            Log("The Legions world is no longer open to www.mod-ac2.net.", LogKind.Info);
            RefreshWorld();
            _ = RefreshSiteStatusAsync();
            return;
        }
        await StartHostingAsync();
    }

    private async Task StartHostingAsync()
    {
        if (_starting || LocalWorld.HostingOnline()) return;
        _starting = true; RefreshWorld();
        string? failed;
        try { failed = await LocalWorld.StartOnlineAsync(m => Log(m, LogKind.Info)); }
        catch (Exception ex) { failed = ex.Message; }
        _starting = false;
        Log(failed ?? "Players can now join the Legions world at www.mod-ac2.net/legions. Keep this PC on while it is open.", failed is null ? LogKind.Good : LogKind.Bad);
        RefreshWorld();
        _ = RefreshSiteStatusAsync();
    }
}
