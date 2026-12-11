using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WorldCraft3;

/// <summary>
/// Who may edit a world (World Craft 3): every world has its own registry (world-admin.json beside its World Craft document). The first
/// time a world is opened for editing its host registers the admin account and password; every later opening asks for them. The password is
/// kept only as a salted, slow PBKDF2 hash. (World Craft 1 also had a Kingsland password that only its host build knew; Legions has no such world.)
/// </summary>
internal static class Access
{
    public static bool Unlock(CraftWorld world, Window? owner)
    {
        var admin = new WorldAdmin(world.CraftFile);
        var register = !admin.Registered;
        var window = new Window { Title = $"World Craft 3 · {world.Title}", Width = 420, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner, Owner = owner };
        var panel = new StackPanel { Margin = new Thickness(18) };
        panel.Children.Add(Theme.Heading(register ? $"Register {world.Title}'s admin" : $"Sign in to edit {world.Title}"));
        panel.Children.Add(Theme.Note(register
            ? "This world has no editor account yet. Choose the admin account and password that will open it in World Craft 3 from now on " +
              "(kept on this PC beside the world, the password only as a salted hash)."
            : $"Enter this world's admin account and password (registered as {admin.Account})."));
        var account = new TextBox { Margin = new Thickness(4) };
        panel.Children.Add(Theme.Note("Account")); panel.Children.Add(account);
        panel.Children.Add(Theme.Note("Password"));
        var password = new PasswordBox { MaxLength = 64, Margin = new Thickness(4) }; panel.Children.Add(password);
        var again = new PasswordBox { MaxLength = 64, Margin = new Thickness(4) };
        if (register) { panel.Children.Add(Theme.Note("Password again")); panel.Children.Add(again); }
        var problem = new TextBlock { Foreground = Theme.Ember, Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap }; panel.Children.Add(problem);
        var ok = new Button { Content = register ? "Register and open" : "Open", IsDefault = true, HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 120 };
        var tries = 0;
        ok.Click += (_, _) =>
        {
            if (register)
            {
                if (WorldAdmin.Check(account.Text, password.Password, again.Password) is { } why) { problem.Text = why; return; }
                try { admin.Register(account.Text, password.Password); window.DialogResult = true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { problem.Text = e.Message; }
                return;
            }
            if (admin.Verify(account.Text, password.Password)) { window.DialogResult = true; return; }
            password.Clear(); problem.Text = ++tries >= 3 ? "Wrong three times." : "Wrong account or password.";
            if (tries >= 3) window.DialogResult = false;
        };
        panel.Children.Add(ok); window.Content = panel;
        window.Loaded += (_, _) => Keyboard.Focus(account);
        return window.ShowDialog() == true;
    }
}
