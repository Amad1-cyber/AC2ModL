using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using MODAC2.WorldCraft;

namespace WorldCraft3;

internal static class MerchantStockDialog
{
    private sealed record CatalogItem(uint Definition, string Name)
    {
        public override string ToString() => $"{Name} ({Definition:X8})";
    }

    internal static bool Edit(Window owner, CraftActor merchant, Dictionary<uint, string> items,
        List<CraftStockOffer> inherited, out List<CraftStockOffer>? stock)
    {
        var window = new Window { Title = $"Merchant stock · {merchant.Name}", Width = 680, Height = 520,
            Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new DockPanel { Margin = new Thickness(16) };
        var toolbar = new StackPanel();
        toolbar.Children.Add(Theme.Note("Add an item from this world's catalog. Enter one offer per line with the hexadecimal item ID, price in pyreal, and quantity or unlimited."));
        var picker = new ComboBox { ItemsSource = items.Select(p => new CatalogItem(p.Key, p.Value)).OrderBy(item => item.Name).ToList(),
            IsEditable = true, IsTextSearchEnabled = true, MinWidth = 350 };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(picker);
        toolbar.Children.Add(row);
        DockPanel.SetDock(toolbar, Dock.Top);
        panel.Children.Add(toolbar);

        var controls = new StackPanel();
        var status = new TextBlock { Foreground = Theme.Ember, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        controls.Children.Add(status);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        controls.Children.Add(buttons);
        DockPanel.SetDock(controls, Dock.Bottom);
        panel.Children.Add(controls);
        var input = new TextBox { AcceptsReturn = true, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            FontFamily = new System.Windows.Media.FontFamily("Consolas"), Margin = new Thickness(4) };
        input.Text = string.Join(Environment.NewLine, (merchant.MerchantStock ?? inherited).DistinctBy(o => o.Definition).Select(o =>
            FormattableString.Invariant($"{o.Definition:X8} {o.Price} {o.Quantity?.ToString(CultureInfo.InvariantCulture) ?? "unlimited"}")));
        panel.Children.Add(input);
        row.Children.Add(Theme.Button("Add offer", (_, _) =>
        {
            if (picker.SelectedItem is not CatalogItem item) { status.Text = "Select an item from the catalog first."; return; }
            status.Text = "";
            if (input.Text.Length > 0 && !input.Text.EndsWith('\n')) input.AppendText(Environment.NewLine);
            input.AppendText($"{item.Definition:X8} 1 unlimited{Environment.NewLine}");
            input.ScrollToEnd();
        }));

        List<CraftStockOffer>? result = null;
        buttons.Children.Add(Theme.Button("Use template stock", (_, _) => window.DialogResult = true));
        buttons.Children.Add(new Button { Content = "Cancel", IsCancel = true });
        buttons.Children.Add(Theme.Button("Apply stock", (_, _) =>
        {
            try
            {
                var rows = input.Text.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var offers = new List<CraftStockOffer>();
                for (var i = 0; i < rows.Length; i++)
                {
                    var parts = rows[i].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length != 3 || !uint.TryParse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var definition) ||
                        !items.ContainsKey(definition) || !uint.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var price))
                        throw new InvalidDataException($"Line {i + 1} needs a catalog item ID, its price, and its quantity.");
                    uint? quantity = null;
                    if (!parts[2].Equals("unlimited", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!uint.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                            throw new InvalidDataException($"Line {i + 1} needs a whole-number quantity or unlimited.");
                        quantity = count;
                    }
                    offers.Add(new CraftStockOffer(definition, price, quantity));
                }
                CraftStockOffer.Validate(offers);
                result = offers;
                window.DialogResult = true;
            }
            catch (InvalidDataException e) { status.Text = e.Message; }
        }));
        window.Content = panel;
        var accepted = window.ShowDialog() == true;
        stock = result;
        return accepted;
    }
}
