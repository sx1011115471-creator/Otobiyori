// BY @YUZUCREATION
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Otobiyori;

public partial class PlaylistImportDialog : Window
{
    internal PlaylistImportDialog(string provider, IReadOnlyList<ExternalPlaylist> playlists, bool animations)
    {
        InitializeComponent();
        PageMotion.SetEnabled(this, animations && SystemParameters.ClientAreaAnimation);
        ProviderLabel.Text = $"{provider} · {playlists.Count} 个歌单";
        Playlists.ItemsSource = playlists;
        Loaded += (_, _) => PageMotion.Reveal(DialogSurface, animations, 16);
    }

    internal void UsePhysicalScale(Window owner) => FixedWindowSize.UsePhysicalScale(this, DialogSurface, owner);

    internal IReadOnlyList<ExternalPlaylist> Selection => Playlists.Items.Cast<ExternalPlaylist>()
        .Where(Playlists.SelectedItems.Contains).ToArray();

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var count = Playlists.SelectedItems.Count;
        ImportButton.IsEnabled = count > 0;
        ImportButton.Content = count == 0 ? "导入所选" : $"导入 {count} 个歌单";
        SelectAllButton.Content = count == Playlists.Items.Count ? "取消全选" : "全选";
    }

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        if (Playlists.SelectedItems.Count == Playlists.Items.Count) Playlists.UnselectAll();
        else Playlists.SelectAll();
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab) e.Handled = true;
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            DialogResult = false;
        }
    }
}
