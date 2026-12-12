using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WorldCraft3
{
    /// <summary>
    /// The program's name, version and build count (World Craft 3, the Legions editor). The version (VersionPrefix in WorldCraft3.csproj) counts
    /// releases with new features; the build (build.number, raised by publish-worldcraft3.ps1 on every publish) counts every build ever published.
    /// Both show in the window, on the toolbar's version button, and in the desktop shortcut's name.
    /// </summary>
    internal static class AppInfo
    {
        public const string Name = "MOD-AC2 World Craft 3";
        public const string Game = "Asheron's Call 2: Legions";
        private static string Informational =>
            typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
        /// <summary>The version alone, e.g. 3.1.0.</summary>
        public static string Number => Informational.Split('+')[0];
        /// <summary>The build count, e.g. 4 (0 when unknown).</summary>
        public static int Build => Informational.Split("+build.") is [_, var b] && int.TryParse(b, out var n) ? n : 0;
        /// <summary>"3.1.0 build 4", as the files World Craft 3 writes name it.</summary>
        public static string Version => Build > 0 ? $"{Number} build {Build}" : Number;
        /// <summary>"v3.1.0 · Build 4", as the window and the shortcut show it.</summary>
        public static string Label => Build > 0 ? $"v{Number} · Build {Build}" : $"v{Number}";

        /// <summary>What each version brought (newest first): the toolbar's version button shows it.</summary>
        public static readonly (string Version, string Builds, string What)[] History =
        [
            ("3.3.0", "build 7", "Show strip on the 3D view: Objects, Assets, Portals, NPCs, Enemies and Items, each in its own colour with how many are in view. " +
                                 "A chip outlines every placement of its kind (a box and a pin, sized to stay visible near and far; click either to select it); " +
                                 "All or O outlines them all; Select them or Ctrl+A selects every outlined placement in view, and right-clicking a chip selects that kind."),
            ("3.2.0", "build 6", "New gold portal app icon."),
            ("3.2.0", "build 5", "Portal Creator: send players to a map location, region, object, person or a point you pick in the 3D view."),
            ("3.1.0", "build 4", "P player start: press P on the land (or the toolbar's P) and every race starts there, on the land you made, facing your view; " +
                                 "Land → Put land in the game copy, so the game shows land you made; AC2ModL can be switched to that copy from the Land tab; " +
                                 "starts under the land are lifted onto it when you save; version and build count in the window and the desktop shortcut."),
            ("3.0.0", "build 3", "Save to AC2Worlds… and Load from AC2Worlds…, for the Legions Server Tool."),
            ("3.0.0", "builds 1–2", "World Craft 3: the 3D world editor for Legions, made from World Craft 1 as a program of its own."),
        ];
    }
}

namespace WorldCraft3
{
    /// <summary>
    /// World Craft 3's look: the AC2ModL launcher's black, gold and silver (World Craft 1 was navy and royal blue). The names are World Craft 1's:
    /// Navy is the window ink, Royal the accent a pressed or chosen control takes (here a dark gold), Gold the headings and highlights.
    /// </summary>
    internal static class Theme
    {
        public static readonly Color NavyColor = Color.FromRgb(6, 6, 6), PanelColor = Color.FromRgb(13, 13, 14), FieldColor = Color.FromRgb(24, 24, 26),
            LineColor = Color.FromRgb(58, 58, 62), RoyalColor = Color.FromRgb(140, 107, 18), SilverColor = Color.FromRgb(196, 199, 204),
            DimColor = Color.FromRgb(150, 154, 161), EmberColor = Color.FromRgb(214, 102, 95), GoldColor = Color.FromRgb(212, 175, 55);
        public static readonly SolidColorBrush Navy = Frozen(NavyColor), Panel = Frozen(PanelColor), Field = Frozen(FieldColor), Line = Frozen(LineColor),
            Royal = Frozen(RoyalColor), Silver = Frozen(SilverColor), Dim = Frozen(DimColor), Ember = Frozen(EmberColor), Gold = Frozen(GoldColor);

        private static SolidColorBrush Frozen(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }

        public static void Apply(Application app)
        {
            var r = app.Resources;
            r[SystemColors.WindowBrushKey] = Field; r[SystemColors.ControlBrushKey] = Panel; r[SystemColors.ControlTextBrushKey] = Silver;
            r[SystemColors.WindowTextBrushKey] = Silver; r[SystemColors.HighlightBrushKey] = Royal; r[SystemColors.HighlightTextBrushKey] = Silver;
            r[SystemColors.InactiveSelectionHighlightBrushKey] = Line; r[SystemColors.InactiveSelectionHighlightTextBrushKey] = Silver;
            r[SystemColors.GrayTextBrushKey] = Dim;
            Style For<T>(params (DependencyProperty P, object V)[] setters)
            {
                var s = new Style(typeof(T));
                foreach (var (p, v) in setters) s.Setters.Add(new Setter(p, v));
                r[typeof(T)] = s; return s;
            }
            For<Window>((Control.BackgroundProperty, Navy), (Control.ForegroundProperty, Silver), (Control.FontFamilyProperty, new FontFamily("Segoe UI")),
                (Control.FontSizeProperty, 12.5));
            // No implicit TextBlock style: at application level it would also colour the text WPF makes inside drop-downs (silver on white).
            For<Label>((Control.ForegroundProperty, Silver));
            For<TextBox>((Control.BackgroundProperty, Field), (Control.ForegroundProperty, Silver), (Control.BorderBrushProperty, Line),
                (TextBox.CaretBrushProperty, Silver), (Control.PaddingProperty, new Thickness(4, 2, 4, 2)));
            For<PasswordBox>((Control.BackgroundProperty, Field), (Control.ForegroundProperty, Silver), (Control.BorderBrushProperty, Line),
                (Control.PaddingProperty, new Thickness(4, 3, 4, 3)));
            For<Button>((Control.BackgroundProperty, Field), (Control.ForegroundProperty, Silver), (Control.BorderBrushProperty, Royal),
                (Control.PaddingProperty, new Thickness(10, 4, 10, 4)), (FrameworkElement.MarginProperty, new Thickness(2)),
                (Control.TemplateProperty, Flat(typeof(Button))));
            For<System.Windows.Controls.Primitives.ToggleButton>((Control.BackgroundProperty, Field), (Control.ForegroundProperty, Silver),
                (Control.BorderBrushProperty, Line), (Control.PaddingProperty, new Thickness(10, 4, 10, 4)), (FrameworkElement.MarginProperty, new Thickness(2)),
                (Control.TemplateProperty, Flat(typeof(System.Windows.Controls.Primitives.ToggleButton))));
            For<CheckBox>((Control.ForegroundProperty, Silver), (FrameworkElement.MarginProperty, new Thickness(4, 4, 4, 4)));
            For<ComboBox>((Control.MarginProperty, new Thickness(2)), (Control.ForegroundProperty, Navy)); // dark text on the light box
            For<ListBox>((Control.BackgroundProperty, Field), (Control.ForegroundProperty, Silver), (Control.BorderBrushProperty, Line));
            For<TreeView>((Control.BackgroundProperty, Field), (Control.ForegroundProperty, Silver), (Control.BorderBrushProperty, Line));
            For<TreeViewItem>((Control.ForegroundProperty, Silver));
            For<TabControl>((Control.BackgroundProperty, Panel), (Control.BorderBrushProperty, Line));
            For<TabItem>((Control.ForegroundProperty, Silver), (Control.TemplateProperty, Tab()));
            For<GroupBox>((Control.ForegroundProperty, Gold), (Control.BorderBrushProperty, Line), (FrameworkElement.MarginProperty, new Thickness(4)));
        }

        /// <summary>A flat button: its own background and border, royal blue when pressed or checked, a lighter border under the mouse.</summary>
        private static ControlTemplate Flat(Type type)
        {
            var border = new FrameworkElementFactory(typeof(Border), "Chrome");
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            border.SetBinding(Border.PaddingProperty, new System.Windows.Data.Binding("Padding") { RelativeSource = System.Windows.Data.RelativeSource.TemplatedParent });
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content);
            var template = new ControlTemplate(type) { VisualTree = border };
            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BorderBrushProperty, Gold, "Chrome")); template.Triggers.Add(hover);
            var pressed = new Trigger { Property = System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(Border.BackgroundProperty, Royal, "Chrome")); template.Triggers.Add(pressed);
            if (type == typeof(System.Windows.Controls.Primitives.ToggleButton))
            {
                var on = new Trigger { Property = System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, Value = true };
                on.Setters.Add(new Setter(Border.BackgroundProperty, Royal, "Chrome")); template.Triggers.Add(on);
            }
            var off = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            off.Setters.Add(new Setter(UIElement.OpacityProperty, 0.45, "Chrome")); template.Triggers.Add(off);
            return template;
        }

        /// <summary>A tab header: navy, royal blue when chosen, silver text.</summary>
        private static ControlTemplate Tab()
        {
            var border = new FrameworkElementFactory(typeof(Border), "Chrome");
            border.SetValue(Border.BackgroundProperty, Field);
            border.SetValue(Border.BorderBrushProperty, Line);
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1, 1, 1, 0));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(3, 3, 0, 0));
            border.SetValue(Border.PaddingProperty, new Thickness(10, 4, 10, 4));
            border.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 2, 0));
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.ContentSourceProperty, "Header");
            border.AppendChild(content);
            var template = new ControlTemplate(typeof(TabItem)) { VisualTree = border };
            var chosen = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
            chosen.Setters.Add(new Setter(Border.BackgroundProperty, Royal, "Chrome")); template.Triggers.Add(chosen);
            return template;
        }

        public static TextBlock Heading(string text) => new() { Text = text, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Gold, Margin = new(4, 6, 4, 4) };
        public static TextBlock Note(string text) => new() { Text = text, Foreground = Dim, TextWrapping = TextWrapping.Wrap, Margin = new(4, 2, 4, 6) };
        public static Button Button(string text, RoutedEventHandler click, string? tip = null)
        { var b = new Button { Content = text, ToolTip = tip }; b.Click += click; return b; }
    }
}
