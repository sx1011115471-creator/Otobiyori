// BY @YUZUCREATION
using System.Windows;

namespace Otobiyori;

public partial class ConfirmationDialog : Window
{
    private readonly FloatingDialogMotion _motion;

    internal ConfirmationDialog(Window owner, string title, string message, string cancel, string confirm, string icon,
        bool animate, bool physicalScale)
    {
        InitializeComponent();
        Title = Heading.Text = title;
        Prompt.Text = message;
        CancelButton.Content = cancel;
        ConfirmButton.Content = confirm;
        HeadingGlyph.Data = NavigationIconExtension.Load(icon);
        _motion = new FloatingDialogMotion(this, owner, Surface, CancelButton, animate, physicalScale);
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => _motion.Dismiss(true);

    private void OnCancel(object sender, RoutedEventArgs e) => _motion.Dismiss(false);
}
