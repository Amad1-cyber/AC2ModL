using System.Windows;
using System.Windows.Controls;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal sealed partial class MainWindow
{
    private enum PortalTarget { Place, Object, Person, Ground }

    private sealed record PortalChoice(string Name, CraftPoint Point, string Detail)
    {
        public override string ToString() => $"{Name}  ·  {Detail}  ·  {Point.Cell} ({Point.X:0.0}, {Point.Y:0.0})";
    }

    private List<PortalDestinations.MapPlace>? _portalMapPlaces;
    private Action<CraftPoint>? _pickPortalDestination;

    private Button PortalCreatorButton()
    {
        var button = Theme.Button("Portal Creator…", (_, _) => Safely(() => OpenPortalCreator()),
            "Choose where a portal leads, then place its entrance in the 3D view.");
        button.IsEnabled = !_readOnly;
        return button;
    }

    private void OpenPortalCreator(CraftActor? existing = null)
    {
        if (_readOnly) return;
        if (existing is not null && _scene.IsLocked(existing.Id))
            throw new InvalidDataException("Unlock the portal to change its destination.");

        var template = existing ?? _catalog.FirstOrDefault(a => a.Kind == "Portal" && a.Name == "Portal" && SceneView.Outdoor(a))
            ?? _catalog.FirstOrDefault(a => a.Kind == "Portal" && a.Name.StartsWith("Portal: ", StringComparison.Ordinal) && SceneView.Outdoor(a))
            ?? throw new InvalidDataException("Use Re-read world to load a travel portal template.");
        var name = AuthorField(existing?.Name ?? "", 120);
        name.ToolTip = "Leave blank to use the destination's name.";
        var kinds = new Choice<PortalTarget>[]
        {
            new("Area, town, or place", PortalTarget.Place), new("Object", PortalTarget.Object),
            new("Person", PortalTarget.Person), new("Pick on the 3D map", PortalTarget.Ground)
        };
        var kind = new ComboBox { ItemsSource = kinds, SelectedIndex = 0 };
        var search = AuthorField("", 120);
        search.ToolTip = "Search by name or cell ID.";
        var list = new ListBox { Height = 230, Margin = new Thickness(2) };
        var hint = Theme.Note("");
        var searchRow = Row("Search", search);
        var destinationPanel = new StackPanel();
        destinationPanel.Children.Add(searchRow);
        destinationPanel.Children.Add(list);
        destinationPanel.Children.Add(hint);
        var options = new Dictionary<PortalTarget, PortalChoice[]>();
        PortalTarget Target() => ((Choice<PortalTarget>)kind.SelectedItem).Value;

        void Filter()
        {
            var target = Target();
            var map = target == PortalTarget.Ground;
            searchRow.Visibility = list.Visibility = map ? Visibility.Collapsed : Visibility.Visible;
            if (map)
            {
                hint.Text = "Click the landing point in the 3D view. Press Esc to cancel.";
                return;
            }
            if (!options.TryGetValue(target, out var choices))
            {
                choices = PortalChoices(target, existing?.Id).OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(choice => choice.Point.Cell, StringComparer.Ordinal).ToArray();
                options[target] = choices;
            }
            var query = search.Text.Trim();
            var matches = choices.Where(choice => choice.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                choice.Point.Cell.Contains(query, StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource = matches;
            if (matches.Length == 1) list.SelectedIndex = 0;
            hint.Text = matches.Length == 0 ? "No destinations found. Try another search or pick a point on the map." :
                target == PortalTarget.Place ? "Players arrive on walkable ground near the map marker or region centre." :
                "The portal will land at or near this placement's current location.";
        }

        kind.SelectionChanged += (_, _) => Filter();
        search.TextChanged += (_, _) => Filter();
        Filter();
        UIElement[] fields = existing is null
            ? [Row("Portal name", name), Row("Destination", kind), destinationPanel]
            : [Row("Destination", kind), destinationPanel];
        AuthorForm(existing is null ? "Portal Creator" : $"Destination for {existing.Name}", "Choose destination", fields, () =>
        {
            var enteredName = name.Text.Trim();
            if (enteredName.Any(char.IsControl)) throw new InvalidDataException("Enter a portal name on one line.");

            void Apply(CraftPoint destination, string label)
            {
                destination.Validate();
                if (existing is not null)
                {
                    var portal = CraftDocument.Clone(Row(existing.Id) ?? existing);
                    portal.PortalDestination = destination;
                    Commit([portal], $"{portal.Name} now leads to {label}. Save to apply.");
                    SetTool(Tool.Select);
                    SelectOnly(portal.Id, focus: false);
                    return;
                }
                var draft = CraftDocument.Clone(template);
                draft.Name = enteredName.Length > 0 ? enteredName : $"Portal to {label}";
                if (draft.Name.Length > 120) draft.Name = draft.Name[..120];
                draft.PortalDestination = destination;
                _placing = draft;
                _placingPrefab = null;
                SetTool(Tool.Place);
                Say($"Click the ground to place {draft.Name}. Press Esc to cancel.");
            }

            if (Target() == PortalTarget.Ground)
            {
                _pickPortalDestination = point => Apply(point, $"cell {point.Cell}");
                SetTool(Tool.PortalDestination);
                Say("Click the ground where players should arrive. Press Esc to cancel.");
            }
            else if (list.SelectedItem is PortalChoice selected)
                Apply(selected.Point, selected.Name);
            else throw new InvalidDataException("Choose a destination from the list.");
        });
    }

    private void PickPortalLanding(double x, double y)
    {
        if (_scene.Land?.PortalLandingHeight(x, y) is not { } height)
            throw new InvalidDataException("Click a walkable spot for the portal destination.");
        _pickPortalDestination?.Invoke(PortalDestinations.Ground(x, y, height));
    }

    private IEnumerable<PortalChoice> PortalChoices(PortalTarget target, string? sourceId)
    {
        if (target == PortalTarget.Place)
        {
            var towns = PortalDestinations.ReadTowns(_world.Engine());
            foreach (var town in towns)
                yield return new PortalChoice(town.Name, town.Point, "Town");
            _portalMapPlaces ??= PortalDestinations.ReadMapPlaces(_world.GameFolder);
            foreach (var place in _portalMapPlaces)
                if (!towns.Any(town => town.Name.Equals(place.Name, StringComparison.OrdinalIgnoreCase)) &&
                    PortalDestinations.NearMapPoint(_scene.Land, place.X, place.Y) is { } destination)
                    yield return new PortalChoice(place.Name, destination, "Map");
            foreach (var region in _document.Regions)
            {
                var point = region.Centre;
                if (OutdoorStart(point))
                {
                    var (x, y) = WorldOf(point);
                    if (PortalDestinations.NearMapPoint(_scene.Land, x, y) is not { } destination) continue;
                    point = destination;
                }
                yield return new PortalChoice(region.Name, CraftDocument.Clone(point), "Region");
            }
            yield break;
        }

        // Use the draft over the base catalog, including destinations beyond a project's editable area.
        foreach (var actor in _document.Actors.Concat(_catalog).DistinctBy(actor => actor.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (!actor.Enabled || actor.Id.Equals(sourceId, StringComparison.OrdinalIgnoreCase)) continue;
            bool matches = target == PortalTarget.Person ? actor.Kind == "NPC" :
                actor.Kind is "Prop" or "Lifestone" or "Item" or "Portal";
            if (matches)
                yield return new PortalChoice(actor.Name, PortalDestinations.ByPlacement(actor, _scene.Land), actor.Kind);
        }
    }
}
