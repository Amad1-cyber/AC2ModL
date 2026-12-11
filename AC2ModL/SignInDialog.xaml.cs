using MODAC2.Server;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace AC2ModL;

/// <summary>One line of the "saved" menu.</summary>
public sealed class SavedRow
{
    public string Name { get; init; } = "";
    public string Detail { get; init; } = "";
    public Brush DetailBrush { get; init; } = Brushes.Gray;
}

/// <summary>
/// The Legions sign-in: a user name (with a menu of the accounts saved on this PC), an optional password and the option to save it.
/// OK writes the choice into the account book (the account, and its password sealed with Windows data protection if asked) and
/// returns the account name; the plain password is not kept anywhere after that.
/// </summary>
public partial class SignInDialog : Window
{
    private readonly AccountBook _book;
    private bool _filling;   // true while the dialog fills its own fields, so that does not count as the person typing

    /// <summary>The account to sign in as (valid only when the dialog returned true).</summary>
    public string AccountName { get; private set; } = "";

    public bool AskEachTime => AskBox.IsChecked == true;

    /// <summary>The password typed (or filled from the saved one) at sign-in; the online world needs it, the local world does not use it.</summary>
    public string Password { get; private set; } = "";

    private readonly bool _needsPassword;
    /// <summary>The account book's area: www.mod-ac2.net's Legions (and this PC's world), or a private world's own (PrivateWorld.Area).</summary>
    private readonly string _area;

    internal SignInDialog(AccountBook book, string initialName, string server, bool playing, bool askEachTime, bool needsPassword = false,
        string area = AccountBook.Legions)
    {
        InitializeComponent();
        _book = book;
        _needsPassword = needsPassword;
        _area = area;

        SubtitleText.Text = $"LEGIONS  ·  {(server.Length > 0 ? server.ToUpperInvariant() : "YOUR SERVER")}";
        OkButton.Content = playing ? "SIGN IN & PLAY" : "SIGN IN";
        PasswordLabel.Text = needsPassword ? "PIN CODE" : "PIN CODE  (OPTIONAL)";
        AskBox.IsChecked = askEachTime;

        _filling = true;
        UserBox.Text = initialName;
        _filling = false;
        ApplyAccount(initialName, fillPassword: true);

        Loaded += (_, _) => { (UserBox.Text.Length == 0 ? UserBox : (Control)PasswordBox).Focus(); };
        Closed += (_, _) => PasswordBox.Clear();
    }

    private AccountEntry? Current => _book.Find(_area, UserBox.Text.Trim());

    /// <summary>For a saved account, shows its saved password (as dots) and the matching options.</summary>
    private void ApplyAccount(string name, bool fillPassword)
    {
        var entry = _book.Find(_area, name.Trim());
        ForgetButton.Visibility = entry is { HasPassword: true } ? Visibility.Visible : Visibility.Collapsed;
        if (!fillPassword) return;

        _filling = true;
        var saved = entry is null ? null : _book.ReadPassword(entry);
        PasswordBox.Password = saved ?? "";
        SavePasswordBox.IsChecked = saved is not null;
        _filling = false;
    }

    private void OnUserChanged(object sender, TextChangedEventArgs e)
    {
        if (_filling) return;
        ErrorText.Visibility = Visibility.Collapsed;
        ForgetButton.Visibility = Current is { HasPassword: true } ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (!_filling) ErrorText.Visibility = Visibility.Collapsed;
    }

    // ---------------------------------------------------------------- the saved menu

    private void OnSavedClick(object sender, RoutedEventArgs e)
    {
        var rows = _book.For(_area)
            .OrderByDescending(a => a.LastPlayed ?? DateTime.MinValue)
            .Select(a => new SavedRow
            {
                Name = a.Name,
                Detail = a.HasPassword ? "PIN saved" : "no PIN saved",
                DetailBrush = (Brush)FindResource(a.HasPassword ? "GoldHi" : "SilverLo"),
            })
            .ToList();
        SavedList.ItemsSource = rows;
        SavedList.SelectedIndex = -1;
        SavedEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SavedPopup.IsOpen = true;
    }

    private void OnSavedPicked(object sender, SelectionChangedEventArgs e)
    {
        if (SavedList.SelectedItem is not SavedRow row) return;
        SavedPopup.IsOpen = false;
        _filling = true;
        UserBox.Text = row.Name;
        _filling = false;
        ErrorText.Visibility = Visibility.Collapsed;
        ApplyAccount(row.Name, fillPassword: true);
        PasswordBox.Focus();
    }

    // ---------------------------------------------------------------- buttons

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var name = UserBox.Text.Trim();
        var password = PasswordBox.Password;

        var problem = Validation.CheckAccount(name);
        if (problem is null && SavePasswordBox.IsChecked == true && password.Length == 0)
            problem = "Type the PIN code to remember it, or untick Remember.";
        if (problem is null && _needsPassword && password.Length is < AccountPasswords.MinLength or > AccountPasswords.MaxLength)
            problem = $"The online world asks for the account's PIN code ({Validation.PinMin} to {Validation.PinMax} digits). To make a new account, cancel and press REGISTER.";
        if (problem is not null)
        {
            ErrorText.Text = problem;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }

        var entry = _book.Add(_area, name, "", "typed");
        if (SavePasswordBox.IsChecked == true) _book.SavePassword(entry, password);
        else _book.ForgetPassword(entry);
        _book.Save();

        AccountName = entry.Name;
        Password = password;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnForget(object sender, RoutedEventArgs e)
    {
        if (Current is not { } entry) return;
        _book.ForgetPassword(entry);
        _filling = true;
        PasswordBox.Clear();
        SavePasswordBox.IsChecked = false;
        _filling = false;
        ForgetButton.Visibility = Visibility.Collapsed;
    }
}
