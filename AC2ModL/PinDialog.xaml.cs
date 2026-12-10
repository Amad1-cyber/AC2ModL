using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AC2ModL;

/// <summary>What the PIN dialog is for.</summary>
internal enum PinMode
{
    /// <summary>A new account: the person chooses its name and PIN code (REGISTER).</summary>
    Register,
    /// <summary>An account made on this PC's world before PIN codes existed: its host (this PC's owner) gives it one.</summary>
    SetPin,
}

/// <summary>
/// Asks for a PIN code twice (and, to register, the account's name). It only collects: the caller registers the account or sets the PIN, and keeps the
/// PIN in the account book (sealed with Windows data protection) when <see cref="Remember"/> is on. The PIN is not kept in this window after it closes.
/// </summary>
public partial class PinDialog : Window
{
    /// <summary>The account the PIN is for (valid only when the dialog returned true).</summary>
    public string AccountName { get; private set; } = "";

    /// <summary>The PIN code chosen (valid only when the dialog returned true).</summary>
    public string Pin { get; private set; } = "";

    /// <summary>Keep the PIN on this PC, so signing in does not ask for it again.</summary>
    public bool Remember { get; private set; }

    internal PinDialog(PinMode mode, string account, string server, IReadOnlyList<string>? characters = null)
    {
        InitializeComponent();
        if (mode == PinMode.Register)
        {
            HeadingText.Text = "REGISTER";
            SubtitleText.Text = $"A NEW LEGIONS ACCOUNT  ·  {server.ToUpperInvariant()}";
            ExplainText.Text = "Choose an account name and a PIN code. The PIN code is how you sign in: AC2ModL proves it to the world before the game starts, " +
                               "and the world keeps only a salted check value of it.";
            OkButton.Content = "REGISTER";
        }
        else
        {
            HeadingText.Text = "SET A PIN CODE";
            SubtitleText.Text = $"{account.ToUpperInvariant()}  ·  THIS PC'S WORLD";
            ExplainText.Text = $"{account} has characters on this PC's Legions world ({string.Join(", ", characters ?? [])}) from before PIN codes. " +
                               $"The world keeps the account closed to the online door until its host gives it a PIN code. You host this world, so you can do that now; " +
                               $"you will use the PIN each time you sign in as {account}.";
            OkButton.Content = "SET PIN & PLAY";
            NameBox.Text = account;
            NameBox.IsReadOnly = true;
        }
        Loaded += (_, _) => (mode == PinMode.Register ? (Control)NameBox : PinBox).Focus();
        Closed += (_, _) => { PinBox.Clear(); PinAgainBox.Clear(); };
    }

    private void OnDigitsOnly(object sender, TextCompositionEventArgs e) => e.Handled = !e.Text.All(char.IsAsciiDigit);

    private void OnAnyChanged(object sender, RoutedEventArgs e) => ErrorText.Visibility = Visibility.Collapsed;

    private void OnOk(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        var problem = Validation.CheckAccount(name) ?? Validation.CheckPin(PinBox.Password);
        if (problem is null && PinBox.Password != PinAgainBox.Password) problem = "The two PIN codes are not the same.";
        if (problem is not null)
        {
            ErrorText.Text = problem;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        AccountName = name;
        Pin = PinBox.Password;
        Remember = RememberBox.IsChecked == true;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
