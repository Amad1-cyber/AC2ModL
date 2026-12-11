using System.Windows.Controls;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal sealed partial class MainWindow
{
    private readonly ListBox _regions = new() { Height = 160 };
    private readonly Inspector _regionInspector = new();
    private CraftRegion? _editingRegion;

    private DockPanel RegionsPanel()
    {
        var panel = new DockPanel();
        var top = new StackPanel();
        DockPanel.SetDock(top, Dock.Top);
        panel.Children.Add(top);
        top.Children.Add(Theme.Note("Select a placement or click the ground, then add a region. Its box shows the area the rule covers."));
        var actions = new WrapPanel();
        top.Children.Add(actions);
        var add = Theme.Button("Add region", (_, _) => Safely(AddRegion));
        var remove = Theme.Button("Remove", (_, _) => Safely(RemoveRegion));
        add.IsEnabled = remove.IsEnabled = !_readOnly;
        actions.Children.Add(add);
        actions.Children.Add(remove);
        actions.Children.Add(Theme.Button("Focus", (_, _) =>
        {
            if (_regions.SelectedItem is not CraftRegion region) return;
            var p = region.Centre;
            _scene.FocusOn((p.CellId >> 24) * Terrain.Block + p.X, ((p.CellId >> 16) & 255) * Terrain.Block + p.Y, p.Z);
        }));
        top.Children.Add(_regions);
        panel.Children.Add(_regionInspector);
        _regionInspector.IsEnabled = !_readOnly;
        _regions.SelectionChanged += (_, _) =>
        {
            _editingRegion = _regions.SelectedItem is CraftRegion region ? CraftDocument.Clone(region) : null;
            _regionInspector.Show(_editingRegion, "Choose a region to edit its rule.");
        };
        _regionInspector.Changed += _ => Safely(() =>
        {
            if (_editingRegion is not { } draft) return;
            draft.Validate();
            var index = _document.Regions.FindIndex(r => r.Id == draft.Id);
            PushUndo();
            _document.Regions[index] = CraftDocument.Clone(draft);
            RefreshRegions();
            Dirty($"{draft.Name} changed. Save to apply.");
        });
        return panel;
    }

    private void AddRegion()
    {
        if (_document.Regions.Count == 128) throw new InvalidDataException("The world already has 128 regions.");
        var centre = SelectedRows().FirstOrDefault()?.Point ??
            (_scene.LastGround is { } p ? Point(p.X, p.Y, p.Z) : null);
        if (centre is null) throw new InvalidDataException("Select a placement or click the ground first.");
        var name = Ask.Text(this, "Add region", "Name this region.");
        if (name is null) return;
        if ((centre.CellId & 0xFFFF) <= 64)
            centre = Point((centre.CellId >> 24) * Terrain.Block + centre.X, ((centre.CellId >> 16) & 255) * Terrain.Block + centre.Y, centre.Z);
        var region = new CraftRegion { Name = name, Centre = centre, Message = $"You enter {name}." };
        region.Validate();
        PushUndo();
        _document.Regions.Add(region);
        RefreshRegions(region.Id);
        Dirty($"{name} added. Save to apply.");
    }

    private void RemoveRegion()
    {
        if (_regions.SelectedItem is not CraftRegion region) return;
        PushUndo();
        _document.Regions.Remove(region);
        RefreshRegions();
        Dirty($"{region.Name} removed. Save to apply.");
    }

    private void RefreshRegions(Guid? selected = null)
    {
        selected ??= (_regions.SelectedItem as CraftRegion)?.Id;
        _regions.ItemsSource = _document.Regions.ToList();
        _regions.SelectedItem = _document.Regions.FirstOrDefault(r => r.Id == selected);
        _scene.DrawRegions();
    }
}
