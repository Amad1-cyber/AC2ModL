using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MODAC2.WorldCraft;

namespace WorldCraft3;

/// <summary>
/// A property inspector (World Craft 0.5.4): every public property of the shown object, grouped by its [Category] with its
/// [Description] as a tip; read-only ones greyed. A change is written to the object and reported (the property's name) for the
/// caller to validate and commit; a value that does not parse is refused in place.
/// </summary>
internal sealed class Inspector : ScrollViewer
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(6) };
    private object? _target;
    public event Action<string>? Changed;

    public Inspector()
    {
        Content = _panel; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Background = Theme.Panel;
    }

    public object? Target => _target;

    public void Show(object? target, string? empty = null, Action? editMerchant = null)
    {
        _target = target; _panel.Children.Clear();
        if (target is null) { _panel.Children.Add(Theme.Note(empty ?? "Nothing selected.")); return; }
        var properties = target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.CanRead && p.GetCustomAttribute<BrowsableAttribute>()?.Browsable != false && p.GetIndexParameters().Length == 0)
            .Where(p => p.Name != nameof(CraftActor.PortalDestination) || target is CraftActor { Kind: "Portal" })
            .GroupBy(p => p.GetCustomAttribute<CategoryAttribute>()?.Category ?? "General");
        foreach (var group in properties)
        {
            _panel.Children.Add(Theme.Heading(group.Key));
            foreach (var property in group) _panel.Children.Add(Row(target, property));
        }
        if (editMerchant is not null)
            _panel.Children.Add(Theme.Button("Edit merchant stock…", (_, _) => editMerchant()));
    }

    private FrameworkElement Row(object target, PropertyInfo property)
    {
        var grid = new Grid { Margin = new Thickness(2, 1, 2, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var tip = property.GetCustomAttribute<DescriptionAttribute>()?.Description;
        var label = new TextBlock { Text = property.Name, VerticalAlignment = VerticalAlignment.Center, ToolTip = tip, Foreground = Theme.Dim };
        grid.Children.Add(label);
        var readOnly = !property.CanWrite || property.GetCustomAttribute<ReadOnlyAttribute>()?.IsReadOnly == true;
        var value = property.GetValue(target);
        FrameworkElement editor;
        if (property.PropertyType == typeof(bool))
        {
            var box = new CheckBox { IsChecked = (bool)value!, IsEnabled = !readOnly, ToolTip = tip };
            box.Click += (_, _) => { property.SetValue(target, box.IsChecked == true); Changed?.Invoke(property.Name); };
            editor = box;
        }
        else if (property.PropertyType.IsEnum)
        {
            var box = new ComboBox { ItemsSource = Enum.GetValues(property.PropertyType), SelectedItem = value, IsEnabled = !readOnly, ToolTip = tip };
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is not { } choice) return;
                property.SetValue(target, choice);
                Changed?.Invoke(property.Name);
            };
            editor = box;
        }
        else if (property.PropertyType == typeof(List<string>))
        {
            var box = new TextBox { Text = string.Join(Environment.NewLine, (List<string>?)value ?? []), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
                MinHeight = 60, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, IsReadOnly = readOnly, ToolTip = tip };
            box.LostKeyboardFocus += (_, _) =>
            {
                var lines = box.Text.Split(["\r\n", "\n"], StringSplitOptions.None).Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
                if (lines.SequenceEqual((List<string>?)property.GetValue(target) ?? [])) return;
                property.SetValue(target, lines); Changed?.Invoke(property.Name);
            };
            editor = box;
        }
        else
        {
            var box = new TextBox { Text = Format(value), IsReadOnly = readOnly, ToolTip = tip };
            if (readOnly) box.Foreground = Theme.Dim;
            void Commit()
            {
                if (readOnly || box.Text == Format(property.GetValue(target))) return;
                var parsed = Parse(box.Text, property.PropertyType);
                if (parsed is not null || property.Name == nameof(CraftActor.PortalDestination) && string.IsNullOrWhiteSpace(box.Text))
                {
                    box.BorderBrush = Theme.Line; property.SetValue(target, parsed); Changed?.Invoke(property.Name);
                    box.Text = Format(property.GetValue(target));
                }
                else box.BorderBrush = Theme.Ember;
            }
            box.LostKeyboardFocus += (_, _) => Commit();
            box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
            editor = box;
        }
        Grid.SetColumn(editor, 1); grid.Children.Add(editor);
        return grid;
    }

    private static string Format(object? value) => value switch
    {
        null => "",
        CraftPoint p => FormattableString.Invariant($"{p.Cell} {p.X:R} {p.Y:R} {p.Z:R} {p.Heading}"),
        float f => f.ToString("0.###", CultureInfo.InvariantCulture),
        double d => d.ToString("0.###", CultureInfo.InvariantCulture),
        IFormattable x => x.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? ""
    };

    private static object? Parse(string text, Type type)
    {
        text = text.Trim();
        var i = CultureInfo.InvariantCulture;
        if (type == typeof(string)) return text;
        if (type == typeof(float)) return float.TryParse(text, NumberStyles.Float, i, out var f) && float.IsFinite(f) ? f : null;
        if (type == typeof(double)) return double.TryParse(text, NumberStyles.Float, i, out var d) && double.IsFinite(d) ? d : null;
        if (type == typeof(uint)) return uint.TryParse(text, NumberStyles.Integer, i, out var u) ? u : null;
        if (type == typeof(int)) return int.TryParse(text, NumberStyles.Integer, i, out var n) ? n : null;
        if (type == typeof(byte)) return byte.TryParse(text, NumberStyles.Integer, i, out var b) ? b : null;
        if (type == typeof(CraftPoint))
        {
            var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 5 && float.TryParse(parts[1], NumberStyles.Float, i, out var x) &&
                float.TryParse(parts[2], NumberStyles.Float, i, out var y) && float.TryParse(parts[3], NumberStyles.Float, i, out var z) &&
                byte.TryParse(parts[4], NumberStyles.Integer, i, out var heading))
            {
                var point = new CraftPoint { Cell = parts[0], X = x, Y = y, Z = z, Heading = heading };
                try { point.Validate(); return point; }
                catch (Exception e) when (e is FormatException or OverflowException or InvalidDataException) { return null; }
            }
        }
        return null;
    }
}
