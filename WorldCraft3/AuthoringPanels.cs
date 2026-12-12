using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal sealed partial class MainWindow
{
    private readonly ListBox _questList = new() { MinHeight = 140 };
    private readonly ListBox _itemList = new();
    private readonly TextBox _itemSearch = new() { Margin = new Thickness(4) };
    private readonly TextBlock _itemInfo = new() { Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap };
    private CraftMerchantCatalog? _itemCatalog;

    private sealed record Choice<T>(string Label, T Value)
    {
        public override string ToString() => Label;
    }

    private UIElement CreatePanel()
    {
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(Theme.Note("Choose a template and text, then click the ground to place your person or sign."));
        var person = Theme.Button("Create person…", (_, _) => Safely(() => AuthorPlacement(CraftPlacementRole.Person)));
        var sign = Theme.Button("Create sign…", (_, _) => Safely(() => AuthorPlacement(CraftPlacementRole.Sign)));
        person.IsEnabled = sign.IsEnabled = !_readOnly;
        panel.Children.Add(person);
        panel.Children.Add(sign);
        var chest = Theme.Button("Place chest…", (_, _) => Safely(AuthorChest));
        chest.IsEnabled = !_readOnly;
        panel.Children.Add(chest);
        panel.Children.Add(PortalCreatorButton());
        return panel;
    }

    private void AuthorPlacement(CraftPlacementRole role)
    {
        var person = role == CraftPlacementRole.Person;
        var templates = _catalog.Where(a => a.Kind == (person ? "NPC" : "Prop"))
            .OrderByDescending(a => !person && a.Name.Contains("sign", StringComparison.OrdinalIgnoreCase))
            .ThenBy(a => a.Name).DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (templates.Length == 0) throw new InvalidDataException("Read the world to load its placement templates.");
        var choices = new ComboBox { ItemsSource = templates, SelectedIndex = 0, IsTextSearchEnabled = true };
        var name = AuthorField("", 120);
        var text = AuthorField("", person ? 1_000 : 500);
        AuthorForm(person ? "Create person" : "Create sign", "Choose placement", [
            Row("Appearance", choices), Row("Name", name), Row(person ? "Greeting" : "Sign message", text)
        ], () =>
        {
            if (choices.SelectedItem is not CraftActor template || string.IsNullOrWhiteSpace(name.Text) || string.IsNullOrWhiteSpace(text.Text) || text.Text.Any(char.IsControl))
                throw new InvalidDataException("Choose an appearance and enter a name and message.");
            _placing = CraftDocument.Clone(template);
            _placing.Role = role;
            _placing.Name = name.Text.Trim();
            _placing.Description = person ? "" : text.Text.Trim();
            _placing.Lines = person ? [text.Text.Trim()] : [];
            _placingPrefab = null;
            SetTool(Tool.Place);
            Say($"Click the ground to place {_placing.Name}. Press Esc to cancel.");
        });
    }

    private UIElement QuestsPanel()
    {
        var panel = new DockPanel { Margin = new Thickness(8) };
        var buttons = new WrapPanel();
        DockPanel.SetDock(buttons, Dock.Top);
        panel.Children.Add(buttons);
        var add = Theme.Button("New hunt…", (_, _) => Safely(() => EditQuest(null)));
        var edit = Theme.Button("Edit…", (_, _) => Safely(() => { if (_questList.SelectedItem is CraftQuest quest) EditQuest(quest); }));
        var remove = Theme.Button("Remove", (_, _) => Safely(() =>
        {
            if (_questList.SelectedItem is not CraftQuest quest) return;
            PushUndo();
            _document.Quests!.Remove(quest);
            RefreshQuests();
            Dirty($"Removed {quest.Title}.");
        }));
        add.IsEnabled = edit.IsEnabled = remove.IsEnabled = !_readOnly;
        buttons.Children.Add(add); buttons.Children.Add(edit); buttons.Children.Add(remove);
        _questList.DisplayMemberPath = nameof(CraftQuest.Title);
        panel.Children.Add(_questList);
        return panel;
    }

    private void RefreshQuests(uint? selected = null)
    {
        selected ??= (_questList.SelectedItem as CraftQuest)?.Id;
        _questList.ItemsSource = _document.Quests?.ToArray();
        _questList.SelectedItem = _document.Quests?.Find(q => q.Id == selected);
    }

    private void EditQuest(CraftQuest? existing)
    {
        var givers = _rows.Values.Where(a => a is { Enabled: true, Kind: "NPC" }).OrderBy(a => a.Name).ToArray();
        var targets = _catalog.Where(a => a.Kind == "Enemy").OrderBy(a => a.Name).DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        var giver = new ComboBox { ItemsSource = givers.Select(a => new Choice<string>($"{a.Name} · {a.Cell}", a.Id)).ToArray(), IsTextSearchEnabled = true, SelectedValuePath = "Value" };
        giver.SelectedValue = existing?.Giver ?? SelectedRows().FirstOrDefault(a => a.Kind == "NPC")?.Id;
        var target = new ComboBox { ItemsSource = targets.Select(a => new Choice<string>(a.Name, a.Id)).ToArray(), IsTextSearchEnabled = true, SelectedValuePath = "Value" };
        target.SelectedValue = existing?.Target;
        var title = AuthorField(existing?.Title ?? "", 80);
        var instructions = AuthorField(existing?.Text ?? "", 500);
        var count = AuthorField((existing?.Count ?? 3).ToString(CultureInfo.InvariantCulture), 3);
        var level = AuthorField((existing?.Level ?? 1).ToString(CultureInfo.InvariantCulture), 3);
        var xp = AuthorField((existing?.Experience ?? 100).ToString(CultureInfo.InvariantCulture), 8);
        var items = ItemChoices().Prepend(new Choice<uint>("No item", 0)).ToArray();
        var reward = new ComboBox { ItemsSource = items, IsTextSearchEnabled = true, SelectedValuePath = "Value" };
        reward.SelectedValue = existing?.RewardItem ?? 0u;
        var once = new CheckBox { Content = "Once per character", IsChecked = existing?.Once ?? true };
        AuthorForm(existing is null ? "New hunt" : "Edit hunt", "Save hunt", [Row("Title", title), Row("Instructions", instructions), Row("Giver", giver),
            Row("Creature", target), Row("Defeats needed", count), Row("Minimum level", level), Row("Experience", xp), Row("Item reward", reward), once], () =>
        {
            if (giver.SelectedValue is not string giverId || target.SelectedValue is not string targetId || reward.SelectedValue is not uint rewardId ||
                !uint.TryParse(count.Text, out var kills) || !uint.TryParse(level.Text, out var minimum) || !uint.TryParse(xp.Text, out var experience))
                throw new InvalidDataException("Choose a giver and creature, and enter whole numbers for defeats, level and XP.");
            var quests = _document.Quests ?? [];
            if (existing is null && quests.Count >= 128) throw new InvalidDataException("This world already has 128 authored quests.");
            var id = existing?.Id ?? NewQuestId(quests);
            var quest = new CraftQuest(id, title.Text.Trim(), instructions.Text.Trim(), giverId, targetId, kills, minimum, experience, once.IsChecked == true, rewardId);
            quest.Validate();
            PushUndo();
            _document.Quests = quests;
            if (existing is null) quests.Add(quest);
            else quests[quests.IndexOf(existing)] = quest;
            RefreshQuests(id);
            Dirty($"{quest.Title} saved to the draft.");
        });
    }

    private static uint NewQuestId(List<CraftQuest> quests)
    {
        uint id;
        do id = (uint)Random.Shared.Next((int)CraftQuest.FirstId, (int)CraftQuest.LastId + 1);
        while (quests.Any(q => q.Id == id));
        return id;
    }

    private UIElement ItemsPanel()
    {
        var panel = new DockPanel { Margin = new Thickness(8) };
        _itemSearch.ToolTip = "Search item names or hexadecimal definition IDs";
        var search = Row("Search", _itemSearch);
        DockPanel.SetDock(search, Dock.Top);
        panel.Children.Add(search);
        _itemSearch.TextChanged += (_, _) => RefreshItems();
        var details = new StackPanel();
        DockPanel.SetDock(details, Dock.Bottom);
        details.Children.Add(_itemInfo);
        var actions = new WrapPanel();
        details.Children.Add(actions);
        actions.Children.Add(Theme.Button("Copy definition ID", (_, _) => Safely(() =>
        {
            if (_itemList.SelectedItem is not Choice<uint> item) return;
            try { Clipboard.SetText($"{item.Value:X8}"); }
            catch (System.Runtime.InteropServices.ExternalException) { Say("The clipboard is busy. Try again.", true); }
        })));
        var place = Theme.Button("Place item", (_, _) => Safely(AuthorGroundItem));
        var loot = Theme.Button("Edit selected loot…", (_, _) => Safely(EditPlacementLoot));
        place.IsEnabled = loot.IsEnabled = !_readOnly;
        actions.Children.Add(place); actions.Children.Add(loot);
        panel.Children.Add(details);
        _itemList.SelectionChanged += (_, _) => ShowItem();
        panel.Children.Add(_itemList);
        return panel;
    }

    private IEnumerable<Choice<uint>> ItemChoices() => _itemCatalog?.Items.OrderBy(p => p.Value)
        .Select(p => new Choice<uint>($"{p.Value} · {p.Key:X8}", p.Key)) ?? [];

    private void RefreshItems()
    {
        var query = _itemSearch.Text.Trim();
        if (query.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) query = query[2..];
        var rows = ItemChoices().Where(item => item.Label.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
        _itemList.ItemsSource = rows;
        if (rows.Length > 0) _itemList.SelectedIndex = 0;
        else _itemInfo.Text = _itemCatalog is null ? "Re-read the world to load its item definitions." : "No matching items.";
    }

    private void ShowItem()
    {
        if (_itemList.SelectedItem is not Choice<uint> item) return;
        if (_itemCatalog?.Details?.GetValueOrDefault(item.Value) is not { } details)
        {
            _itemInfo.Text = item.Label;
            return;
        }
        var lines = new List<string> { item.Label, $"Model {details.Model:X8}  ·  Icon {details.Icon:X8}" };
        if (details.DamageHigh > 0) lines.Add($"Base damage {details.DamageLow}–{details.DamageHigh}");
        if (details.Armour >= 0) lines.Add($"Armour {details.Armour}");
        if (details.Species.Length > 0) lines.Add(string.Join(", ", details.Species));
        if (details.Text.Length > 0) lines.Add(details.Text);
        _itemInfo.Text = string.Join(Environment.NewLine, lines);
    }

    private static TextBox AuthorField(string text, int maxLength) => new() { Text = text, MaxLength = maxLength, Margin = new Thickness(2) };

    private void AuthorForm(string title, string action, UIElement[] fields, Action accept)
    {
        var window = new Window { Title = title, Owner = this, Width = 540, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(16) };
        foreach (var field in fields) panel.Children.Add(field);
        var problem = new TextBlock { Foreground = Theme.Ember, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        panel.Children.Add(problem);
        var buttons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        var apply = Theme.Button(action, (_, _) =>
        {
            try { accept(); window.DialogResult = true; }
            catch (Exception e) when (e is InvalidDataException or FormatException) { problem.Text = e.Message; }
        });
        apply.IsDefault = true;
        buttons.Children.Add(apply);
        panel.Children.Add(buttons);
        window.Content = panel;
        window.ShowDialog();
    }
}
