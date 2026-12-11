using System.Text.RegularExpressions;
using System.Windows;

namespace LegionsServerTool;

/// <summary>An account the host adds (or a new PIN code for one): its name, its PIN code twice, and whether it is an admin.</summary>
public partial class AccountDialog : Window
{
    internal string AccountName { get; private set; } = "";
    internal string Pin { get; private set; } = "";
    internal bool Admin => AdminBox.IsChecked == true;

    public AccountDialog(string? existing)
    {
        InitializeComponent();
        if (existing is not null)
        {
            TitleText.Text = "A NEW PIN CODE";
            NameBox.Text = existing;
            NameBox.IsReadOnly = true;
        }
        else TitleText.Text = "ADD AN ACCOUNT";
        Loaded += (_, _) => (existing is null ? (System.Windows.Controls.Control)NameBox : PinBox).Focus();
        Closed += (_, _) => { PinBox.Clear(); AgainBox.Clear(); };
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        void Fail(string text) { ErrorText.Text = text; ErrorText.Visibility = Visibility.Visible; }
        var name = NameBox.Text.Trim();
        if (!Regex.IsMatch(name, @"^[A-Za-z0-9_.\-]{3,32}$")) { Fail("The name is 3 to 32 letters, digits, dot, dash or underscore."); return; }
        if (!Regex.IsMatch(PinBox.Password, @"^[0-9]{6,12}$")) { Fail("The PIN code is 6 to 12 digits."); return; }
        if (PinBox.Password != AgainBox.Password) { Fail("The two PIN codes are not the same."); return; }
        AccountName = name;
        Pin = PinBox.Password;
        DialogResult = true;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
