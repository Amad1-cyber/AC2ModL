using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AC2ModL;

/// <summary>How a line in the ACTIVITY log is coloured.</summary>
internal enum LogKind { Info, Good, Warn, Bad }

/// <summary>One saved character, as the Play tab lists it.</summary>
public sealed class CharacterRow
{
    internal SavedCharacter Character { get; init; } = new("", "", 0, 0, 0, 1, 0, 0);
    public string Name => Character.Name;
    public string Title => Character.Title;
    public string LevelText => $"Level {Character.Level}";
    public string AccountText => Character.Account;
}

/// <summary>One subject of the restoration list, as the Play tab shows it.</summary>
public sealed class RestoreRow
{
    public string Title { get; init; } = "";
    public string PercentText { get; init; } = "";
}

/// <summary>One line of the SETUP checklist.</summary>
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
/// AC2ModL, the launcher for Asheron's Call 2: Legions, in three tabs:
/// <list type="bullet">
/// <item><b>PLAY</b>: your saved characters, the world (www.mod-ac2.net/legions, or this PC's own) and the account to sign in as.</item>
/// <item><b>LOBBY</b>: chat rooms, whispers and a friends list, served by the site.</item>
/// <item><b>SETUP</b>: every component needed to play or host and what AC2ModL can fetch for it, updates, and hosting the world.</item>
/// </list>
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
    private bool? _siteOnline;                  // whether the site's Legions world answered at the last look (null: not known)
    private int? _sitePlayers;
    private bool UseLocal => PlayLocalBox.IsChecked == true;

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
        HeroVersion.Text = AppInfo.Short;

        _legionsFolder = _settings.GameFolder.Trim();
        PlayLocalBox.IsEnabled = LocalWorld.Installed;
        PlayLocalBox.IsChecked = _settings.World == "local" && LocalWorld.Installed;
        AutoUpdateBox.IsChecked = _settings.CheckForUpdates;
        AccountBox.Text = _settings.Account.Length > 0 ? _settings.Account : LastUsedLegionsAccount();
        LogBox.Document.Blocks.Clear();
        LogBox.Document.PagePadding = new Thickness(0);
        ChatLog.Document.Blocks.Clear();
        ChatLog.Document.PagePadding = new Thickness(0);
        ChatLog.IsReadOnly = true;

        // "AC2ModL.exe --lobby | --setup" opens that tab; "--host" opens this PC's world to the site as soon as the window is up.
        var launchArgs = Environment.GetCommandLineArgs().Skip(1).ToArray();
        bool Asked(string flag) => launchArgs.Contains(flag, StringComparer.OrdinalIgnoreCase);
        if (Asked("--lobby")) AreaLobby.IsChecked = true;
        else if (Asked("--setup") || Asked("--host")) AreaSetup.IsChecked = true;
        _loading = false;

        UpdateCheck.CleanUp();
        Log("AC2ModL ready.", LogKind.Good);
        if (DesktopShortcut.Refresh() is { } shortcut) Log($"The desktop shortcut is now named \"{shortcut}\".", LogKind.Info);
        ApplyArea();
        if (GameInstall.Check(_legionsFolder) is { } clientProblem) Log(clientProblem + " Open SETUP to choose the folder.", LogKind.Warn);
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

    // ---------------------------------------------------------------- tabs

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
        PlayButton.Visibility = InPlay ? Visibility.Visible : Visibility.Collapsed;
        if (InPlay) { RefreshCharacters(); Refresh(); }
        else if (InLobby) ShowLobby();
        else RefreshSetup();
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
            var where = UseLocal ? "the world on this PC" : "Legions at www.mod-ac2.net";
            StatusText.Text = named ? $"Ready: {where} as {inputs.Account}" : $"Ready: {where}";
            SubStatusText.Text = _settings.AskSignIn ? "Press Play to sign in and start the Legions client." : "Press Play to start the Legions client.";
        }
        else
        {
            StatusText.Text = "Not ready";
            SubStatusText.Text = problem;
        }
    }

    /// <summary>The world on the Play tab: which one, whether it is up, and what Play will do.</summary>
    private void ShowWorldCard()
    {
        if (UseLocal)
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
            PlayNote.Text = "Press PLAY, sign in with your account name and PIN code, and keep AC2ModL open while you play. New here? Press REGISTER to make an account. " +
                            "The game's own character screen lists your characters.";
        }
    }

    private void PersistFields()
    {
        _settings.GameFolder = _legionsFolder;
        _settings.World = UseLocal ? "local" : "online";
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
        var line = new Paragraph(new Run($"{DateTime.Now:HH:mm:ss}  {text}") { Foreground = brush }) { Margin = new Thickness(0, 0, 0, 2) };
        LogBox.Document.Blocks.Add(line);
        LogBox.ScrollToEnd();
    }

    private void OnFieldChanged(object sender, RoutedEventArgs e) => Refresh();

    private void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    // ---------------------------------------------------------------- the world and Play

    /// <summary>Asks the site whether its Legions world answers, and shows the result.</summary>
    private async Task RefreshSiteStatusAsync()
    {
        (_siteOnline, _sitePlayers) = await SideWorldBridge.AskStatusAsync();
        HeroWorld.Text = _siteOnline switch
        {
            true => _sitePlayers is { } n ? $"●  online  ·  {n} in the world" : "●  online",
            false => "●  offline  ·  the host PC is not serving it",
            _ => "●  not reachable",
        };
        HeroWorld.Foreground = (Brush)FindResource(_siteOnline == true ? "GoldHi" : _siteOnline == false ? "Amber" : "SilverLo");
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
        // "Searching for logon server".
        if (!UseLocal)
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
        var needsHostPin = online && HostAccountNeedsPin(inputs.Account);
        // The online world asks for the account's PIN code, so the dialog opens whenever there is none to use (it always opens when asked to).
        if (!needsHostPin && (_settings.AskSignIn || online && SavedPassword(inputs.Account) is null))
        {
            var account = AskSignIn(inputs.Account, playing: true, needsPassword: online);
            if (account is null) return; // cancelled
            inputs = inputs with { Account = account };
            needsHostPin = online && HostAccountNeedsPin(inputs.Account); // the dialog may have named another account
        }
        if (needsHostPin)
        {
            if (await GiveHostAccountPinAsync(inputs.Account) is not { } ownerPin) return; // the host chose not to, or it did not work (said in the log)
            _signedPassword = ownerPin;
        }
        if (online && _signedPassword.Length == 0) _signedPassword = SavedPassword(inputs.Account) ?? "";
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
                StatusText.Text = "Connecting to the online Legions world…";
                SubStatusText.Text = "Signing in through the encrypted bridge to www.mod-ac2.net.";
                failed = await _bridge.ConnectAsync(SideWorldBridge.SiteEndpoint, SideWorldBridge.Code, inputs.Account, _signedPassword,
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
        if (failed is not null) { Log(failed, LogKind.Bad); _bridge.Stop(); Refresh(); return; }

        try
        {
            Track(GameLauncher.Start(inputs.Folder, host, port, inputs.Account, _settings.ReadOnlyDat), "The game");
            StartSession(AccountBook.Legions, inputs.Account, online ? SideWorldBridge.Site : host);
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

    private string? SavedPassword(string account)
    {
        var entry = _book.Find(AccountBook.Legions, account);
        return entry is null ? null : _book.ReadPassword(entry) is { Length: > 0 } password ? password : null;
    }

    /// <summary>Keeps a PIN code in the account book (sealed for this Windows user) when asked to; otherwise forgets any kept one.</summary>
    private void RememberPin(string account, string pin, bool remember)
    {
        var entry = _book.Add(AccountBook.Legions, account, "", "typed");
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
        if (HostAccounts.NeedsPassword(LocalWorld.CharactersFile, LocalWorld.AccountsFile, account) is not { } characters) return SavedPassword(account) ?? "";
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
        RememberPin(account, dialog.Pin, dialog.Remember);
        Log($"The PIN code of {account} is set on this PC's world.", LogKind.Good);
        return dialog.Pin;
    }

    /// <summary>REGISTER: a new account on the online world, with the PIN code its owner chooses (the world keeps only a salted check value).</summary>
    private async void OnRegisterClick(object sender, RoutedEventArgs e)
    {
        if (_starting) return;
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

        RememberPin(dialog.AccountName, dialog.Pin, dialog.Remember);
        AccountBox.Text = dialog.AccountName;
        PersistFields();
        Log($"Account {dialog.AccountName} is registered on {SideWorldBridge.Site}. Press PLAY LEGIONS to sign in with its PIN code.", LogKind.Good);
        Refresh();
    }

    private void OnWorldModeChanged(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        PersistFields();
        Refresh();
    }

    // ---------------------------------------------------------------- restoration (Play tab)

    /// <summary>Shows how far the Legions restoration has come: the comment, the total and the five subjects, each from 1 to 100%.</summary>
    private async Task LoadRestorationAsync()
    {
        var info = await Restoration.LoadAsync();
        if (info is null) return; // the plain "being restored" line stays
        RestoreTotal.Text = info.Total + "%";
        RestoreComment.Text = Restoration.FirstSentence(info.Comment) is { Length: > 0 } sentence ? sentence : RestoreComment.Text;
        RestoreList.ItemsSource = info.Subjects.Select(s => new RestoreRow { Title = $"{s.Id}  {s.Title}", PercentText = s.Percent + "%" }).ToList();
        RestoreTrack.Visibility = Visibility.Visible;
        _ = Dispatcher.BeginInvoke(() => SetBar(RestoreTrack, RestoreFill, info.Total / 100.0), DispatcherPriority.Loaded);
        RestoreTotal.ToolTip = $"Legions restored: {info.Total}%  ·  www.mod-ac2.net/legions" + (info.Updated.Length > 0 ? $"  ·  updated {info.Updated}" : "");
    }

    // ---------------------------------------------------------------- characters (Play tab)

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
    private string LastUsedLegionsAccount() =>
        _book.For(AccountBook.Legions).OrderByDescending(a => a.LastPlayed ?? DateTime.MinValue).FirstOrDefault()?.Name ?? "";

    /// <summary>Opens the sign-in dialog. Returns the account name to use, or null if it was cancelled.</summary>
    private string? AskSignIn(string initialName, bool playing, bool needsPassword = false)
    {
        if (initialName.Length == 0) initialName = LastUsedLegionsAccount();
        var dialog = new SignInDialog(_book, initialName, UseLocal && playing ? "this PC" : SideWorldBridge.Site, playing, _settings.AskSignIn, needsPassword) { Owner = this };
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
        PlayButton.Visibility = Visibility.Collapsed;
        PeopleActions.IsEnabled = connected;
        StatusText.Text = connected ? $"In the lobby as {_lobby.Name}" : "Lobby";
        SubStatusText.Text = connected ? "Rooms, whispers and friends, served by www.mod-ac2.net." : "Sign in to chat with the other Legions players.";
        if (connected) RebuildPeople();
    }

    private async void OnLobbyConnect(object sender, RoutedEventArgs e)
    {
        var account = AccountBox.Text.Trim();
        var password = Validation.CheckAccount(account) is null ? SavedPassword(account) ?? "" : "";
        if (password.Length == 0)
        {
            var name = AskSignIn(account, playing: false, needsPassword: true);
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
        finally { CheckUpdateButton.IsEnabled = true; UpdateCurrent.Text = $"this    {AppInfo.Short}"; }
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
    /// the banner away when it is not (or no engine is installed; the SETUP tab offers the first download).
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
                            $"Stop the world first (SETUP). The download is {GameInstall.FormatSize(engine.Size)} and is checked before it is installed.";
        UpdateButton.Content = "UPDATE WORLD";
        UpdateButton.IsEnabled = true;
        UpdateTrack.Visibility = Visibility.Collapsed;
        UpdateBanner.Visibility = Visibility.Visible;
        if (announce && first) Log($"A newer Legions world engine is ready: {name}. Stop the world, then press UPDATE WORLD at the top of the window.", LogKind.Good);
    }

    /// <summary>The banner's button while it offers the world engine: the same download as the engine's row on the SETUP tab.</summary>
    private async Task UpdateEngineFromBannerAsync()
    {
        if (_setupBusy || _updateBusy) return;
        UpdateButton.IsEnabled = false;
        UpdateDetail.Text = "Downloading the world engine…";
        var done = await RunComponentAsync(Components.EngineKey); // refreshes the banner itself when it is through
        if (!done && _engineOffered) UpdateDetail.Text = "The world engine was not updated (the log below says why). If the world is running, stop it on the SETUP tab, then press UPDATE WORLD again.";
    }

    private async void OnCheckUpdates(object sender, RoutedEventArgs e) => await CheckUpdatesAsync(silent: false);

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

    private void RefreshSetup()
    {
        PlayButton.Visibility = Visibility.Collapsed;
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

        StatusText.Text = "Setup";
        SubStatusText.Text = rows.Any(r => r.Glyph == "✖") ? "Something needed to play is missing." : "Everything needed to play is in place.";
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
                    if (failed is null && LocalWorld.EngineVersion() is { } now) what += $" {now.ToString(3)} (build {Math.Max(now.Revision, 0)})";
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

    /// <summary>The world's state on the Setup tab: the start/stop and host buttons and a line saying what is up.</summary>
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
