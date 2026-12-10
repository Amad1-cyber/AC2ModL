using System.Windows;

namespace AC2ModL;

/// <summary>Grey placeholder text for a TextBox, shown while it is empty (see the TextBox template in Theme.xaml).</summary>
public static class Hint
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.RegisterAttached("Text", typeof(string), typeof(Hint), new PropertyMetadata(""));

    public static string GetText(DependencyObject element) => (string)element.GetValue(TextProperty);
    public static void SetText(DependencyObject element, string value) => element.SetValue(TextProperty, value);
}
