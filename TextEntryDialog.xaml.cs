// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;

namespace Otobiyori;

public partial class TextEntryDialog : Window
{
    private readonly FloatingDialogMotion _motion;

    internal TextEntryDialog(Window owner, string title, string label, string action, int maxLength, bool animate, bool physicalScale,
        string icon = "playlist-new", bool multiline = false, string initialValue = "")
    {
        InitializeComponent();
        Title = title;
        FieldLabel.Text = label;
        HeadingGlyph.Data = NavigationIconExtension.Load(icon);
        Confirm.Content = action;
        Entry.MaxLength = maxLength;
        if (multiline)
        {
            Entry.AcceptsReturn = true;
            Entry.Height = 106;
            Entry.TextWrapping = TextWrapping.Wrap;
            Entry.VerticalContentAlignment = VerticalAlignment.Top;
            Entry.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        Entry.Text = initialValue;
        Entry.SelectAll();
        _motion = new FloatingDialogMotion(this, owner, Surface, Entry, animate, physicalScale);
    }

    internal string Value => Entry.Text.Trim();

    private void OnEntryChanged(object sender, TextChangedEventArgs e)
    {
        if (Confirm is not null) Confirm.IsEnabled = Value.Length > 0;
    }

    private void OnConfirm(object sender, RoutedEventArgs e)
    {
        if (Value.Length > 0) _motion.Dismiss(true);
    }

    private void OnCancel(object sender, RoutedEventArgs e) => _motion.Dismiss(false);
}
