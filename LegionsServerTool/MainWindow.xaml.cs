using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace LegionsServerTool;

/// <summary>
/// The Legions Server Tool (10 December 2026, your "Create a server tool for this app; so players can make their own servers with
/// their own rules ... a guidance step by step to operating a server of IP / LAN / WAN / Cloudflare", a program of its own): the
/// worlds on this PC, each with its rules (rules.json), the way it is opened (this PC, the network, the internet by IP address,
/// a Cloudflare tunnel), its accounts, the step-by-step guide for that way, and the world running with its PIN bridge.
/// </summary>
public partial class MainWindow : Window
{
    private readonly List<ServerProfile> _profiles = ProfileStore.Load();
    private ServerProfile? _current;
    private ServerProfile? _running;            // the world being hosted (one at a time)
    private readonly HostedWorld _host = new();
    private bool _filling;                      // while the panels are being filled from a profile
    private bool _busy;
    private int? _players;

    private sealed record AccountRow(string Name, string Detail);
    private sealed record GuideRow(int Number, string Title, string Text);

    public MainWindow()
    {
        InitializeComponent();
        VersionText.Text = "v" + (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "1.0.0")
            .Replace("+build.", " · build ", StringComparison.Ordinal);
        LogBox.Document.Blocks.Clear();
        LogBox.Document.PagePadding = new Thickness(0);
        _host.Line += (line, warning) => Dispatcher.BeginInvoke(() => Log(line, warning ? Brush("Amber") : Brush("SilverLo"), quiet: true));
        _host.Ended += () => Dispatcher.BeginInvoke(async () =>
        {
            if (_running is null) return;
            Log($"{_running.Name}: a part of the world stopped by itself; the rest is stopped too (the ACTIVITY tab and the logs folder say why).", Brush("Danger"));
            await StopAsync();
        });
        Closing += OnClosing;

        var engine = Engine.Exe();
        Log(Engine.Problem(engine) is { } problem ? problem : $"Legions engine {Engine.VersionOf(engine!)} at {engine}.", Engine.Problem(engine) is null ? Brush("GoldHi") : Brush("Amber"));
        RefreshList();
        WorldList.SelectedIndex = _profiles.Count > 0 ? 0 : -1;
        if (_profiles.Count == 0) ShowWorld(null);

        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += async (_, _) =>
        {
            if (_running is null) return;
            _players = await HostedWorld.PlayersAsync(_running);
            if (_current == _running) { ShowState(); RefreshShare(); }
        };
        timer.Start();
    }

    private static Brush Brush(string key) => (Brush)Application.Current.FindResource(key);

    // ---------------------------------------------------------------- the worlds

    private void RefreshList()
    {
        var selected = _current;
        WorldList.ItemsSource = null;
        WorldList.ItemsSource = _profiles.Select(p => new { p.Name, Reach = Describe(p) + (p == _running ? "  ·  running" : "") }).ToList();
        if (selected is not null) WorldList.SelectedIndex = _profiles.IndexOf(selected);
    }

    private static string Describe(ServerProfile p) => p.Reach switch
    {
        Reach.ThisPc => "this PC only",
        Reach.Lan => "home network",
        Reach.Internet => p.RentedServer ? "internet (rented server)" : "internet by IP address",
        _ => p.QuickTunnel ? "Cloudflare quick tunnel" : "Cloudflare tunnel",
    };

    private void OnWorldSelected(object sender, SelectionChangedEventArgs e)
    {
        if (WorldList.SelectedIndex < 0 || WorldList.SelectedIndex >= _profiles.Count) return;
        ShowWorld(_profiles[WorldList.SelectedIndex]);
    }

    private void ShowWorld(ServerProfile? p)
    {
        _current = p;
        _filling = true;
        try
        {
            EmptyPanel.Visibility = p is null ? Visibility.Visible : Visibility.Collapsed;
            StartButton.IsEnabled = FolderButton.IsEnabled = RemoveButton.IsEnabled = LoadButton.IsEnabled = p is not null;
            WorldName.Text = p?.Name ?? "No world yet";
            if (p is null) { WorldState.Text = ""; WorldCraftText.Visibility = Visibility.Collapsed; ShowTab(); return; }

            var rules = WorldRules.Load(p.RulesFile);
            MaxLevelBox.Text = rules.MaxLevel.ToString(CultureInfo.InvariantCulture);
            XpRateBox.Text = rules.ExperienceRate.ToString("0.##", CultureInfo.InvariantCulture);
            CraftRateBox.Text = rules.CraftExperienceRate.ToString("0.##", CultureInfo.InvariantCulture);
            StartLevelBox.Text = rules.StartLevel.ToString(CultureInfo.InvariantCulture);
            StartGoldBox.Text = rules.StartGold.ToString(CultureInfo.InvariantCulture);
            MaxPlayersBox.Text = rules.MaxPlayers.ToString(CultureInfo.InvariantCulture);
            CharactersBox.Text = (rules.MaxCharactersPerAccount == 0 ? 5 : rules.MaxCharactersPerAccount).ToString(CultureInfo.InvariantCulture);
            (rules.NewAccounts == "host" ? HostAccounts : OpenAccounts).IsChecked = true;
            (rules.GameMasterCommands switch { "everyone" => GmEveryone, "admins" => GmAdmins, _ => GmNobody }).IsChecked = true;

            (p.Reach switch { Reach.ThisPc => ReachThisPc, Reach.Lan => ReachLan, Reach.Internet => ReachInternet, _ => ReachCloudflare }).IsChecked = true;
            RentedBox.IsChecked = p.RentedServer;
            var lan = Network.LanAddresses();
            LanCombo.ItemsSource = lan.Select(a => $"{a.Address}   ({a.Adapter})").ToList();
            var index = lan.FindIndex(a => a.Address == p.LanAddress);
            LanCombo.SelectedIndex = index >= 0 ? index : lan.Count > 0 ? 0 : -1;
            if (index < 0 && lan.Count > 0) p.LanAddress = lan[0].Address;
            PublicBox.Text = p.PublicAddress;
            (p.QuickTunnel ? QuickTunnelRadio : NamedTunnelRadio).IsChecked = true;
            TokenBox.Password = p.TunnelToken ?? "";
            HostnameBox.Text = p.TunnelHostname;
            PlayersPortBox.Text = p.PlayersPort.ToString(CultureInfo.InvariantCulture);
            BridgePortBox.Text = p.BridgePort.ToString(CultureInfo.InvariantCulture);
            WorldPortBox.Text = p.WorldPort.ToString(CultureInfo.InvariantCulture);
        }
        finally { _filling = false; }
        ShowHostingBlocks();
        RefreshShare();
        RefreshAccounts();
        RefreshGuide();
        ShowState();
        ShowTab();
    }

    private void ShowState()
    {
        if (_current is null) return;
        var running = _current == _running && _host.Running;
        WorldState.Text = running ? $"●  running  ·  {(_players is { } n ? $"{n} player{(n == 1 ? "" : "s")} signed in" : "players: not known yet")}  ·  {Describe(_current)}"
            : _running is not null ? $"●  stopped  ·  {_running.Name} is running (one world at a time)" : $"●  stopped  ·  {Describe(_current)}";
        WorldCraftText.Text = $"World Craft 3 world: {_current.WorldCraftSource}";
        WorldCraftText.Visibility = _current.WorldCraftSource.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        WorldState.Foreground = Brush(running ? "GoldHi" : "SilverLo");
        StartButton.Content = running ? "■  STOP" : "▶  START";
        StartButton.IsEnabled = !_busy && (running || _running is null);
    }

    private void OnNewWorld(object sender, RoutedEventArgs e)
    {
        var dialog = new NewWorldDialog { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Created is not { } profile) return;
        _profiles.Add(profile);
        ProfileStore.Save(_profiles);
        RefreshList();
        WorldList.SelectedIndex = _profiles.Count - 1;
        Log($"{profile.Name} is made in {profile.Folder}" + (dialog.FromWorldCraft is { } wc ? $", starting from the World Craft 3 world {wc}." : "."), Brush("GoldHi"));
        ShowState();
        TabHosting.IsChecked = true;
    }

    private void OnRemoveWorld(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        if (_current == _running) { Log("Stop the world before removing it from the list.", Brush("Amber")); return; }
        if (MessageBox.Show(this, $"Remove {_current.Name} from the list? Its folder and characters stay in {_current.Folder}.", "Legions Server Tool",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _profiles.Remove(_current);
        ProfileStore.Save(_profiles);
        _current = null;
        RefreshList();
        WorldList.SelectedIndex = _profiles.Count > 0 ? 0 : -1;
        if (_profiles.Count == 0) ShowWorld(null);
    }

    /// <summary>
    /// LOAD WORLD… (10 December 2026, your "let it work to save the world to load into Server Tool Legions"): a World Craft 3 world saved in
    /// AC2Worlds becomes this world's world-craft.json (the previous one kept); a running world applies it and says so.
    /// </summary>
    private async void OnLoadWorld(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var profile = _current;
        var running = profile == _running && _host.Running;
        var dialog = new LoadWorldDialog(profile, running) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Chosen is not { } craft) return;
        string? kept;
        try { kept = SavedWorlds.LoadInto(profile, craft); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { Log("The World Craft 3 world was not loaded: " + ex.Message, Brush("Danger")); return; }
        profile.WorldCraftSource = SavedWorlds.NameOf(craft);
        ProfileStore.Save(_profiles);
        ShowState();
        Log($"{profile.Name} has the World Craft 3 world {profile.WorldCraftSource} now" + (kept is null ? "." : $"; its previous one is kept in {kept}.") +
            (running ? "" : " It applies when the world starts."), Brush("GoldHi"));
        if (!running) return;
        Log($"Waiting for {profile.Name} to put it live…", Brush("SilverLo"));
        var receipt = await SavedWorlds.WaitAppliedAsync(profile);
        Log(receipt switch
        {
            { Applied: true } r => $"Live: {profile.Name} applied it. {r.Message} Species starts apply to new characters.",
            { } r => $"{profile.Name} did not apply it: {r.Message}",
            null => $"{profile.Name} has not confirmed it yet: a running world applies a new World Craft world within 2 seconds (see ACTIVITY).",
        }, receipt is { Applied: false } ? Brush("Danger") : Brush("GoldHi"));
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        Directory.CreateDirectory(_current.Folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_current.Folder}\"") { UseShellExecute = true })?.Dispose();
    }

    // ---------------------------------------------------------------- start and stop

    private async void OnStartStop(object sender, RoutedEventArgs e)
    {
        if (_current is null || _busy) return;
        if (_current == _running) { await StopAsync(); return; }
        if (SaveRules(quiet: true) is false) { TabRules.IsChecked = true; return; }
        var engine = Engine.Exe();
        if (Engine.Problem(engine) is { } problem) { Log(problem, Brush("Danger")); return; }
        _busy = true; ShowState();
        var profile = _current;
        Log($"Starting {profile.Name}: the world, then its bridge{(profile.Reach == Reach.Cloudflare ? ", then the Cloudflare tunnel" : "")}…", Brush("Silver"));
        TabActivity.IsChecked = true;
        string? failed;
        try { failed = await _host.StartAsync(profile, engine!, Engine.Cloudflared(), CancellationToken.None); }
        catch (Exception ex) { failed = ex.Message; }
        _busy = false;
        if (failed is not null) { Log(failed, Brush("Danger")); ShowState(); return; }
        _running = profile;
        _players = 0;
        RefreshList();
        ShowState();
        RefreshShare();
        RefreshGuide();
        Log($"{profile.Name} is running. Players join with {Guide.PlayerAddress(profile, _host.QuickTunnelAddress) ?? "the address in HOSTING"} and the server code (HOSTING, COPY JOIN LINK).", Brush("GoldHi"));
    }

    private async Task StopAsync()
    {
        if (_running is null) return;
        _busy = true; ShowState();
        var name = _running.Name;
        await _host.StopAsync();
        _running = null;
        _players = null;
        _busy = false;
        RefreshList();
        ShowState();
        RefreshShare();
        Log($"{name} is stopped.", Brush("Silver"));
    }

    private async void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_running is null) return;
        e.Cancel = true;
        if (MessageBox.Show(this, $"{_running.Name} is running. Closing the tool stops it, and its players are disconnected. Close anyway?",
                "Legions Server Tool", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await StopAsync();
        Closing -= OnClosing;
        Close();
    }

    // ---------------------------------------------------------------- rules

    private void OnSaveRules(object sender, RoutedEventArgs e) => SaveRules(quiet: false);

    /// <summary>Reads the RULES fields into the world's rules.json. False (and says why) when a field is not right.</summary>
    private bool SaveRules(bool quiet)
    {
        if (_current is null) return false;
        static bool Number(string text, out double value) => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        if (!Number(MaxLevelBox.Text, out var max) || !Number(XpRateBox.Text, out var xp) || !Number(CraftRateBox.Text, out var craft) ||
            !Number(StartLevelBox.Text, out var start) || !Number(StartGoldBox.Text, out var gold) || !Number(MaxPlayersBox.Text, out var players) ||
            !Number(CharactersBox.Text, out var characters))
        { RulesNote.Text = "Every rule is a number (use a dot for decimals: 1.5)."; RulesNote.Foreground = Brush("Danger"); return false; }
        var rules = new WorldRules
        {
            MaxLevel = (uint)Math.Max(0, max), ExperienceRate = xp, CraftExperienceRate = craft, StartLevel = (uint)Math.Max(0, start),
            StartGold = (uint)Math.Max(0, gold), MaxPlayers = (int)players, MaxCharactersPerAccount = (int)characters,
            NewAccounts = HostAccounts.IsChecked == true ? "host" : "open",
            GameMasterCommands = GmEveryone.IsChecked == true ? "everyone" : GmAdmins.IsChecked == true ? "admins" : "nobody",
        };
        if (rules.Problem() is { } problem) { RulesNote.Text = problem; RulesNote.Foreground = Brush("Danger"); return false; }
        rules.Save(_current.RulesFile);
        RulesNote.Foreground = Brush("SilverLo");
        RulesNote.Text = _current == _running ? "Saved. The world is running: STOP and START it for the rules to take effect." : "Saved. The rules take effect each time the world starts.";
        if (!quiet) Log($"{_current.Name}: rules saved (max level {rules.MaxLevel}, experience x{rules.ExperienceRate:0.##}, craft x{rules.CraftExperienceRate:0.##}, " +
                        $"start level {rules.StartLevel}, {(rules.MaxPlayers == 0 ? "no player limit" : $"up to {rules.MaxPlayers} players")}, " +
                        $"{(rules.NewAccounts == "host" ? "the host adds accounts" : "players register")}, test commands: {rules.GameMasterCommands}).", Brush("GoldHi"));
        return true;
    }

    // ---------------------------------------------------------------- hosting

    private void OnReachChanged(object sender, RoutedEventArgs e) { if (!_filling) OnHostingEdited(sender, e); }

    private void OnHostingEdited(object sender, RoutedEventArgs e)
    {
        if (_filling || _current is null) return;
        var p = _current;
        if (p == _running) { ShowHostingBlocks(); Log("The world is running: STOP it before changing how it is opened.", Brush("Amber")); ShowWorld(p); return; }
        p.Reach = ReachThisPc.IsChecked == true ? Reach.ThisPc : ReachLan.IsChecked == true ? Reach.Lan : ReachInternet.IsChecked == true ? Reach.Internet : Reach.Cloudflare;
        p.RentedServer = RentedBox.IsChecked == true;
        var lan = Network.LanAddresses();
        if (LanCombo.SelectedIndex >= 0 && LanCombo.SelectedIndex < lan.Count) p.LanAddress = lan[LanCombo.SelectedIndex].Address;
        p.PublicAddress = PublicBox.Text.Trim();
        p.QuickTunnel = QuickTunnelRadio.IsChecked == true;
        p.TunnelHostname = HostnameBox.Text.Trim().Replace("https://", "", StringComparison.OrdinalIgnoreCase).TrimEnd('/');
        if ((p.TunnelToken ?? "") != TokenBox.Password.Trim()) p.TunnelToken = TokenBox.Password.Trim();
        foreach (var (box, set) in new (TextBox, Action<int>)[] { (PlayersPortBox, v => p.PlayersPort = v), (BridgePortBox, v => p.BridgePort = v), (WorldPortBox, v => p.WorldPort = v) })
            if (int.TryParse(box.Text.Trim(), out var port) && port is >= 1024 and <= 65534) set(port);
        ProfileStore.Save(_profiles);
        ShowHostingBlocks();
        RefreshShare();
        RefreshGuide();
        RefreshList();
    }

    private void ShowHostingBlocks()
    {
        if (_current is null) return;
        var reach = _current.Reach;
        LanBlock.Visibility = reach is Reach.Lan or Reach.Internet && !_current.RentedServer ? Visibility.Visible : Visibility.Collapsed;
        PublicBlock.Visibility = reach == Reach.Internet ? Visibility.Visible : Visibility.Collapsed;
        AddressRow.Visibility = reach is Reach.Lan or Reach.Internet ? Visibility.Visible : Visibility.Collapsed;
        CloudflareBlock.Visibility = reach == Reach.Cloudflare ? Visibility.Visible : Visibility.Collapsed;
        FirewallButton.Visibility = CheckButton.Visibility = reach is Reach.Lan or Reach.Internet ? Visibility.Visible : Visibility.Collapsed;
        RentedBox.Visibility = reach == Reach.Internet ? Visibility.Visible : Visibility.Collapsed;
        CloudflaredButton.Content = Engine.Cloudflared() is { } found ? $"CLOUDFLARED IS READY ({(found == Engine.OwnCloudflared ? "the tool's" : "AC2ModL's")})" : "DOWNLOAD CLOUDFLARED";
    }

    /// <summary>What players type: the address, the code, the link; and a note on what is still missing.</summary>
    private void RefreshShare()
    {
        if (_current is null) return;
        var quick = _current == _running ? _host.QuickTunnelAddress : null;
        ShareAddressBox.Text = Guide.PlayerAddress(_current, quick) ?? "";
        ShareCodeBox.Text = _current.Code;
        ShareLinkBox.Text = Guide.JoinLink(_current, quick) ?? "";
        HostingNote.Foreground = Brush("SilverLo");
        HostingNote.Text = _current.Reach switch
        {
            Reach.Internet when _current.PublicAddress.Length == 0 => "Type the public address (or press FIND) so players know where to join.",
            Reach.Internet when System.Net.IPAddress.TryParse(_current.PublicAddress, out var ip) && Network.IsSharedByProvider(ip) =>
                "That address is your provider's shared one (100.64 to 100.127): players on the internet cannot reach it. Choose Cloudflare instead.",
            Reach.Internet when System.Net.IPAddress.TryParse(_current.PublicAddress, out var ip) && Network.IsPrivate(ip) =>
                "That is an address of your own network, not the internet's: FIND gives the public one.",
            Reach.Cloudflare when _current.QuickTunnel && quick is null => "The quick tunnel's address appears here once the world is started (it is new each time).",
            Reach.Cloudflare when !_current.QuickTunnel && _current.TunnelHostname.Length == 0 => "Type your tunnel's public hostname (the one you gave it in Cloudflare).",
            Reach.ThisPc => "Only AC2ModL on this PC can join (its \"Join a private world…\" with this address).",
            _ => "Players type the address and the server code in AC2ModL's \"Join a private world…\", or paste the join link there.",
        };
        if (HostingNote.Text.Contains("cannot", StringComparison.Ordinal) || HostingNote.Text.Contains("not the internet", StringComparison.Ordinal))
            HostingNote.Foreground = Brush("Amber");
    }

    private async void OnFindPublic(object sender, RoutedEventArgs e)
    {
        Log("Asking the internet for this network's public address…", Brush("SilverLo"));
        var address = await Network.PublicAddressAsync(CancellationToken.None);
        if (address is null) { Log("The public address could not be found (no internet connection?). Your router's status page shows it too.", Brush("Amber")); return; }
        PublicBox.Text = address; // OnHostingEdited saves it
        Log($"This network's public address: {address}.", Brush("GoldHi"));
    }

    private void OnFirewall(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        var every = _current.Reach == Reach.Internet;
        Log($"Asking Windows to let TCP port {_current.PlayersPort} in ({(every ? "every network" : "private networks")}): Windows asks for your permission.", Brush("SilverLo"));
        Log(Network.AllowThroughFirewall(_current.PlayersPort, every) ? $"Windows Firewall lets TCP port {_current.PlayersPort} in now." : "Windows Firewall was not changed (the prompt was declined, or it failed).",
            Brush("Silver"));
    }

    private async void OnCheckPort(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        if (_current != _running) { Log("Start the world first: the check asks its players' port.", Brush("Amber")); return; }
        var address = _current.LanAddress.Length > 0 ? _current.LanAddress : "127.0.0.1";
        var answered = await Network.AnswersAsync(address, _current.PlayersPort, CancellationToken.None);
        Log(answered
            ? $"The players' port answers at {address}:{_current.PlayersPort}." + (_current.Reach == Reach.Internet ? " For the internet, test from outside your home too (see GUIDE)." : "")
            : $"Nothing answers at {address}:{_current.PlayersPort}. Is ALLOW THROUGH FIREWALL done, and is that this PC's address on the network?", answered ? Brush("GoldHi") : Brush("Amber"));
    }

    private async void OnDownloadCloudflared(object sender, RoutedEventArgs e)
    {
        if (Engine.Cloudflared() is not null && MessageBox.Show(this, "cloudflared is already on this PC. Download the latest one for the tool anyway?", "Legions Server Tool",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        CloudflaredButton.IsEnabled = false;
        var failed = await Engine.DownloadCloudflaredAsync(new Progress<string>(m => Log(m, Brush("Silver"))), CancellationToken.None);
        CloudflaredButton.IsEnabled = true;
        if (failed is not null) Log("cloudflared could not be downloaded: " + failed, Brush("Danger"));
        ShowHostingBlocks();
    }

    private void OnNewCode(object sender, RoutedEventArgs e)
    {
        if (_current is null) return;
        if (_current == _running) { Log("STOP the world before giving it a new code.", Brush("Amber")); return; }
        if (MessageBox.Show(this, "Give the world a new server code? The old code stops working, so tell your players the new one.", "Legions Server Tool",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _current.Code = ServerProfile.NewCode();
        ProfileStore.Save(_profiles);
        RefreshShare();
        RefreshGuide();
        Log($"{_current.Name} has a new server code.", Brush("GoldHi"));
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        var text = ((sender as Button)?.Tag as string) switch { "code" => ShareCodeBox.Text, "link" => ShareLinkBox.Text, _ => ShareAddressBox.Text };
        if (text.Length == 0) { Log("There is nothing to copy yet (see the note under it).", Brush("Amber")); return; }
        Clipboard.SetText(text);
        Log($"Copied: {text}", Brush("Silver"));
    }

    // ---------------------------------------------------------------- accounts

    private void RefreshAccounts()
    {
        if (_current is null) return;
        AccountList.ItemsSource = WorldAccounts.List(_current.Folder)
            .Select(a => new AccountRow(a.Name, (a.HasPin ? "PIN code set" : "no PIN code yet") + (a.Admin ? "  ·  admin" : ""))).ToList();
    }

    private void OnReloadAccounts(object sender, RoutedEventArgs e) => RefreshAccounts();

    private async void OnAddAccount(object sender, RoutedEventArgs e) => await SetPinAsync(null);

    private async void OnResetPin(object sender, RoutedEventArgs e)
    {
        if (AccountList.SelectedItem is not AccountRow row) { Log("Choose an account in the list first.", Brush("Amber")); return; }
        await SetPinAsync(row.Name);
    }

    private async Task SetPinAsync(string? account)
    {
        if (_current is null) return;
        var engine = Engine.Exe();
        if (engine is null) { Log(Engine.Problem(null)!, Brush("Danger")); return; }
        var dialog = new AccountDialog(account) { Owner = this };
        if (dialog.ShowDialog() != true) return;
        Directory.CreateDirectory(_current.Folder);
        var failed = await Engine.SetPinAsync(engine, _current.CharactersFile, dialog.AccountName, dialog.Pin, dialog.Admin);
        if (failed is not null) { Log($"{dialog.AccountName}: {failed}", Brush("Danger")); return; }
        Log($"{dialog.AccountName} has its PIN code on {_current.Name}{(dialog.Admin ? " and is an admin" : "")}. Tell the player the PIN code; the world keeps only a check value.", Brush("GoldHi"));
        RefreshAccounts();
    }

    // ---------------------------------------------------------------- guide, tabs, log

    private void RefreshGuide()
    {
        if (_current is null) return;
        GuideTitle.Text = "HOW TO OPEN THIS WORLD  ·  " + Describe(_current).ToUpperInvariant();
        GuideList.ItemsSource = Guide.For(_current, _current == _running ? _host.QuickTunnelAddress : null)
            .Select((s, i) => new GuideRow(i + 1, s.Title, s.Text)).ToList();
    }

    private void OnOpenGuide(object sender, RoutedEventArgs e)
    {
        var file = Path.Combine(AppContext.BaseDirectory, "GUIDE.md");
        if (!File.Exists(file)) { Log("GUIDE.md is not beside the tool.", Brush("Amber")); return; }
        Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
    }

    private void OnTab(object sender, RoutedEventArgs e) => ShowTab();

    private void ShowTab()
    {
        if (RulesPanel is null) return; // the first Checked comes while the window is built
        var none = _current is null;
        RulesPanel.Visibility = !none && TabRules.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        HostingPanel.Visibility = !none && TabHosting.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        AccountsPanel.Visibility = !none && TabAccounts.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GuidePanel.Visibility = !none && TabGuide.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        LogBox.Visibility = TabActivity.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        EmptyPanel.Visibility = none && TabActivity.IsChecked != true ? Visibility.Visible : Visibility.Collapsed;
        if (LogBox.Visibility == Visibility.Visible) LogBox.ScrollToEnd();
    }

    /// <summary>A line in ACTIVITY; the tool's own lines (not quiet) also show at the bottom of the window.</summary>
    private void Log(string text, Brush brush, bool quiet = false)
    {
        var stamped = $"{DateTime.Now:HH:mm:ss}  {text}";
        LogBox.Document.Blocks.Add(new Paragraph(new Run(stamped) { Foreground = brush }) { Margin = new Thickness(0, 0, 0, 2) });
        while (LogBox.Document.Blocks.Count > 2000) LogBox.Document.Blocks.Remove(LogBox.Document.Blocks.FirstBlock);
        if (LogBox.IsVisible) LogBox.ScrollToEnd();
        if (!quiet) { LastLine.Text = stamped; LastLine.Foreground = brush == Brush("SilverLo") ? brush : Brush("Silver"); if (brush == Brush("Danger") || brush == Brush("Amber")) LastLine.Foreground = brush; }
    }

    private void OnMinimise(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
