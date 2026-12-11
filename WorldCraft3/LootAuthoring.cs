using System.Windows;
using System.Windows.Controls;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal sealed partial class MainWindow
{
    private void AuthorGroundItem()
    {
        if (_itemList.SelectedItem is not Choice<uint> item || _itemCatalog is null) return;
        SetPlacementDraft(new CraftActor { TemplateId = $"{item.Value:X16}", Name = _itemCatalog.Items[item.Value], Kind = "Item", Role = CraftPlacementRole.GroundItem });
    }

    private static bool ChestAppearance(CraftActor actor) => actor.ChestTemplate || actor.Kind == "Prop" &&
        actor.Name.StartsWith("Tier ", StringComparison.OrdinalIgnoreCase) && actor.Name.EndsWith(" Chest", StringComparison.OrdinalIgnoreCase);

    private void AuthorChest()
    {
        var templates = _catalog.Where(ChestAppearance).DistinctBy(a => a.Name).OrderBy(a => a.Name).ToArray();
        if (templates.Length == 0) throw new InvalidDataException("Read the world with an engine that provides treasure chest templates.");
        var model = new ComboBox { ItemsSource = templates, SelectedIndex = 0 };
        var name = AuthorField("Treasure Chest", 120);
        var editor = LootSelector([]);
        AuthorForm("Place chest", "Choose placement", [Row("Appearance", model), Row("Name", name), editor.Panel], () =>
        {
            if (model.SelectedItem is not CraftActor template || string.IsNullOrWhiteSpace(name.Text))
                throw new InvalidDataException("Choose a chest appearance and enter its name.");
            var draft = CraftDocument.Clone(template);
            draft.Name = name.Text.Trim();
            draft.Role = CraftPlacementRole.Chest;
            draft.Loot = editor.Contents();
            SetPlacementDraft(draft);
        });
    }

    private void EditPlacementLoot()
    {
        var rows = SelectedRows();
        if (rows.Count != 1 || _scene.IsLocked(rows[0].Id) || !rows[0].Enabled ||
            !(rows[0].Kind == "Enemy" || rows[0].Role == CraftPlacementRole.Chest || ChestAppearance(rows[0])))
            throw new InvalidDataException("Select one unlocked creature or treasure chest in the 3D view.");
        var actor = CraftDocument.Clone(rows[0]);
        var editor = LootSelector(actor.Loot ?? []);
        var inherited = new CheckBox { Content = "Use the world's normal loot",
            IsEnabled = actor.Role != CraftPlacementRole.Chest || actor.Id == actor.TemplateId };
        AuthorForm($"Loot for {actor.Name}", "Save loot", [editor.Panel, inherited], () =>
        {
            actor.Loot = inherited.IsChecked == true ? null : editor.Contents();
            if (actor.Kind == "Prop") actor.Role = actor.Loot is null ? CraftPlacementRole.Inherit : CraftPlacementRole.Chest;
            Commit([actor], $"Loot saved for {actor.Name}.");
        });
    }

    private (UIElement Panel, Func<List<uint>> Contents) LootSelector(IReadOnlyList<uint> initial)
    {
        if (_itemCatalog is null) throw new InvalidDataException("Read the world to load its item database.");
        var stock = initial.Select(id => new Choice<uint>(_itemCatalog.Items.GetValueOrDefault(id, $"Definition {id:X8}"), id)).ToList();
        var picker = new ComboBox { ItemsSource = ItemChoices().ToArray(), IsTextSearchEnabled = true };
        var chosen = new ListBox { MinHeight = 100 };
        var panel = new StackPanel();
        panel.Children.Add(Row("Item", picker));
        var buttons = new WrapPanel();
        var info = Theme.Note("Add up to eight items. Each row is one item.");
        void Refresh()
        {
            chosen.ItemsSource = stock.ToArray();
            info.Text = $"{stock.Count}/8 items. Each row is one item.";
        }
        buttons.Children.Add(Theme.Button("Add item", (_, _) =>
        {
            if (picker.SelectedItem is Choice<uint> item && stock.Count < 8) { stock.Add(item); Refresh(); }
        }));
        buttons.Children.Add(Theme.Button("Remove item", (_, _) =>
        {
            if (chosen.SelectedIndex >= 0) { stock.RemoveAt(chosen.SelectedIndex); Refresh(); }
        }));
        panel.Children.Add(buttons);
        panel.Children.Add(info);
        panel.Children.Add(chosen);
        Refresh();
        return (panel, () => stock.Select(item => item.Value).ToList());
    }

    private void SetPlacementDraft(CraftActor draft)
    {
        _placing = draft;
        _placingPrefab = null;
        SetTool(Tool.Place);
        Say($"Click the ground to place {draft.Name}. Press Esc to cancel.");
    }
}
