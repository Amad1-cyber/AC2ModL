using System.Windows;
using System.Windows.Controls;

namespace AC2ModL;

/// <summary>
/// Join a private world: its address (an IP address with its port, or the host's server name) and its server code, or a pasted join
/// link; the worlds joined before are listed to pick again. OK returns the world (<see cref="World"/>).
/// </summary>
public partial class JoinDialog : Window
{
    private readonly List<string> _recent;
    private bool _filling;

    internal PrivateWorld? World { get; private set; }

    internal JoinDialog(IReadOnlyList<string> recentLinks, PrivateWorld? current)
    {
        InitializeComponent();
        _recent = recentLinks.ToList();
        var shown = _recent.Select(PrivateWorld.FromLink).OfType<PrivateWorld>().Select(w => w.Address).ToList();
        RecentList.ItemsSource = shown;
        RecentEmpty.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (current is not null) Fill(current);
        Loaded += (_, _) => (AddressBox.Text.Length == 0 ? AddressBox : CodeBox).Focus();
    }

    private void Fill(PrivateWorld world)
    {
        _filling = true;
        AddressBox.Text = world.Address;
        CodeBox.Text = world.Code;
        _filling = false;
    }

    private void OnChanged(object sender, TextChangedEventArgs e)
    {
        if (!_filling) ErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnRecentPicked(object sender, SelectionChangedEventArgs e)
    {
        if (RecentList.SelectedIndex < 0) return;
        var worlds = _recent.Select(PrivateWorld.FromLink).OfType<PrivateWorld>().ToList();
        if (RecentList.SelectedIndex < worlds.Count) Fill(worlds[RecentList.SelectedIndex]);
        ErrorText.Visibility = Visibility.Collapsed;
    }

    private void OnJoin(object sender, RoutedEventArgs e)
    {
        var world = PrivateWorld.Parse(AddressBox.Text, CodeBox.Text, out var problem);
        if (world is null)
        {
            ErrorText.Text = problem;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        World = world;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
