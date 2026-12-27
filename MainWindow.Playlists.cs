// BY @YUZUCREATION
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace Otobiyori;

public partial class MainWindow
{
    private ContextMenu? _songMenu;

    private void ShowSongMenu(ContextMenu menu, FrameworkElement anchor, PlacementMode placement)
    {
        CloseSongMenu();
        _songMenu = menu;
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(_songMenu, menu)) _songMenu = null;
        };
        menu.PlacementTarget = anchor;
        menu.Placement = placement;
        menu.IsOpen = true;
    }

    private void CloseSongMenu()
    {
        var menu = _songMenu;
        _songMenu = null;
        if (menu is not null) menu.IsOpen = false;
    }

    private ContextMenu CreateSongMenu()
    {
        var menu = new ContextMenu { Style = (Style)FindResource("SongMenu") };
        menu.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Tab) e.Handled = true;
        };
        return menu;
    }

    private void OnSidebarPlaylistContext(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(ImportedLists, e.OriginalSource as DependencyObject) is not ListBoxItem
            { DataContext: ExternalPlaylist playlist } row) return;
        OpenPlaylistMenu(playlist, row, PlacementMode.MousePoint);
        e.Handled = true;
    }

    private void OnPlaylistCardContext(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Button { Tag: LobbyPlaylist { Playlist: { } playlist } } card) return;
        OpenPlaylistMenu(playlist, card, PlacementMode.MousePoint);
        e.Handled = true;
    }

    private void OnManagePlaylist(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && _selectedPlaylist is { } playlist)
            OpenPlaylistMenu(playlist, button, PlacementMode.Bottom);
    }

    private void OpenPlaylistMenu(ExternalPlaylist playlist, FrameworkElement anchor, PlacementMode placement)
    {
        var menu = CreateSongMenu();
        var rename = SongMenuItem("重命名", () => _ = PromptPlaylistName(playlist.Id));
        var cover = SongMenuItem("更换封面…", () => _ = ChoosePlaylistCover(playlist.Id));
        var delete = SongMenuItem("删除歌单", () => _ = ConfirmDeletePlaylist(playlist.Id));
        rename.IsEnabled = cover.IsEnabled = delete.IsEnabled = !_importing;
        menu.Items.Add(rename);
        menu.Items.Add(cover);
        if (_customPlaylistCovers.Contains(playlist.Id))
        {
            var reset = SongMenuItem("恢复自动封面", () => _ = ChangePlaylistCover(playlist.Id, null));
            reset.IsEnabled = !_importing;
            menu.Items.Add(reset);
        }
        menu.Items.Add(delete);
        ShowSongMenu(menu, anchor, placement);
    }

    private async Task ChoosePlaylistCover(string id)
    {
        if (_importing) return;
        var picker = new OpenFileDialog
        {
            Title = "选择歌单封面",
            Filter = "图片和图标 (*.jpg;*.png;*.bmp;*.gif;*.tif;*.ico)|*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.tif;*.tiff;*.ico",
            CheckFileExists = true,
        };
        if (picker.ShowDialog(this) == true) await ChangePlaylistCover(id, picker.FileName);
    }

    private async Task ChangePlaylistCover(string id, string? path)
    {
        if (_importing || _externalPlaylists.FirstOrDefault(playlist => playlist.Id == id) is not { } playlist) return;
        SetImportBusy(true);
        var token = _windowLifetime.Token;
        try
        {
            var image = await Task.Run(() =>
            {
                var cover = path is null ? ((byte[]? Png, ImageSource? Image))(null, null) : ArtworkLibrary.PrepareCustomCover(path);
                token.ThrowIfCancellationRequested();
                _importedLibrary.SaveCustomCover(id, cover.Png);
                return cover.Image;
            }, token);
            token.ThrowIfCancellationRequested();
            if (image is null) _customPlaylistCovers.Remove(id);
            else _customPlaylistCovers.Add(id);
            GetPlaylistCover(playlist, image);
            ShowNotice(image is null ? "已恢复自动封面。" : "歌单封面已更新。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is FileFormatException or InvalidDataException or NotSupportedException or ArgumentException)
        {
            ShowNotice("无法读取这张图片，请选择有效的 JPG、PNG 或其他常见图片。");
        }
        catch (Exception error) when (IsImportError(error)) { ShowNotice("无法保存歌单封面，请稍后重试。"); }
        finally { SetImportBusy(false); }
    }

    private PlaylistCoverView GetPlaylistCover(ExternalPlaylist playlist, ImageSource? prepared = null)
    {
        if (!_playlistCovers.TryGetValue(playlist.Id, out var view))
            _playlistCovers.Add(playlist.Id, view = new PlaylistCoverView());

        var first = playlist.Songs.FirstOrDefault();
        var source = new PlaylistCoverSource(playlist.CoverUrl, first, first?.Path, first?.CoverUrl, _customPlaylistCovers.Contains(playlist.Id));
        if (prepared is not null)
        {
            view.Source = source;
            view.Show(prepared);
        }
        else if (view.Source != source)
        {
            view.Source = source;
            _ = LoadPlaylistCover(playlist, view, source);
        }
        return view;
    }

    private void SetPlaylistCover(ExternalPlaylist? playlist)
    {
        var view = playlist is null ? null : GetPlaylistCover(playlist);
        if (ReferenceEquals(view, _artworkCover)) return;
        _artworkCover = view;
        if (view is null)
        {
            BindingOperations.ClearBinding(PlaylistCover, ImageBrush.ImageSourceProperty);
            PlaylistCover.ImageSource = ArtworkLibrary.Default;
        }
        else
        {
            BindingOperations.SetBinding(PlaylistCover, ImageBrush.ImageSourceProperty,
                new Binding(nameof(PlaylistCoverView.Image)) { Source = view });
        }
    }

    private async Task LoadPlaylistCover(ExternalPlaylist playlist, PlaylistCoverView view, PlaylistCoverSource source)
    {
        var token = _windowLifetime.Token;
        try
        {
            ImageSource? image = null;
            if (source.HasCustomCover)
            {
                try
                {
                    image = await Task.Run(() => _importedLibrary.ReadCustomCover(playlist.Id) is { } bytes
                        ? ArtworkLibrary.DecodeCustomCover(bytes) : null, token);
                }
                catch (Exception error) when (error is FileFormatException || IsImportError(error)) { }
            }
            image ??= await ArtworkLibrary.ReadPlaylist(playlist, token);
            if (image is null && source.FirstSong is { } first)
                image = await ArtworkLibrary.ReadSong(first, token);
            if (ReferenceEquals(view.Source, source) && !token.IsCancellationRequested)
                view.Show(image ?? ArtworkLibrary.Default);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private sealed record PlaylistCoverSource(string? ProviderUrl, Song? FirstSong, string? FirstPath, string? FirstCoverUrl, bool HasCustomCover);

    private sealed class PlaylistCoverView : INotifyPropertyChanged
    {
        public ImageSource Image { get; private set; } = ArtworkLibrary.Default;
        internal PlaylistCoverSource? Source { get; set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Show(ImageSource image)
        {
            if (ReferenceEquals(Image, image)) return;
            Image = image;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Image)));
        }
    }

    private async Task PromptPlaylistName(string id)
    {
        if (_importing || _externalPlaylists.FirstOrDefault(item => item.Id == id) is not { } playlist) return;
        var dialog = new TextEntryDialog(this, "重命名歌单", "歌单名称", "保存", 80,
            _preferences.Animations, _preferences.IgnoreSystemScale, initialValue: playlist.Name);
        if (dialog.ShowDialog() == true) await RenamePlaylist(id, dialog.Value);
    }

    private Task RenamePlaylist(string id, string name)
    {
        if (_externalPlaylists.FirstOrDefault(item => item.Id == id) is not { } playlist ||
            name.Length == 0 || playlist.Name == name) return Task.CompletedTask;
        if (_externalPlaylists.Any(item => item.Id != id && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ShowNotice("这个歌单名称已存在。");
            return Task.CompletedTask;
        }
        return SavePlaylist(playlist with { Name = name }, open: false, $"歌单已重命名为「{name}」。");
    }

    private async Task ConfirmDeletePlaylist(string id)
    {
        if (_importing || _externalPlaylists.FirstOrDefault(item => item.Id == id) is not { } playlist) return;
        var dialog = new ConfirmationDialog(this, "删除歌单", $"要删除「{playlist.Name}」吗？歌曲仍保留在本地曲库。",
            "取消", "删除歌单", "playlist-delete", _preferences.Animations, _preferences.IgnoreSystemScale);
        if (dialog.ShowDialog() == true) await DeletePlaylist(id);
    }

    private async Task DeletePlaylist(string id)
    {
        if (_importing || _externalPlaylists.FirstOrDefault(item => item.Id == id) is not { } playlist) return;
        SetImportBusy(true);
        var token = _windowLifetime.Token;
        try
        {
            await Task.Run(() => _importedLibrary.DeletePlaylist(playlist), token);
            token.ThrowIfCancellationRequested();
            _externalPlaylists.Remove(playlist);
            _playlistCovers.Remove(id);
            _customPlaylistCovers.Remove(id);
            if (_selectedPlaylist?.Id == id) ShowSection(Section.Lobby);
            else if (IsLibrarySection) RefreshList();
            ShowNotice($"已删除「{playlist.Name}」。");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsImportError(error)) { ShowNotice("无法删除歌单，请稍后重试。"); }
        finally { SetImportBusy(false); }
    }

    private Task RemoveTrackFromPlaylist(Song song, string id)
    {
        if (_externalPlaylists.FirstOrDefault(item => item.Id == id) is not { } playlist ||
            !playlist.Songs.Contains(song)) return Task.CompletedTask;
        var updated = playlist with { Songs = playlist.Songs.Where(track => track != song).ToArray() };
        return SavePlaylist(updated, open: false, $"已将「{song.Title}」移出歌单。", retain: song);
    }

    private async void OnRemoveTrackFromPlaylist(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TrackRow { CanRemoveFromPlaylist: true } row } && _selectedPlaylist is { } playlist)
            await RemoveTrackFromPlaylist(row.Song, playlist.Id);
    }

    private void OnOpenTrackLocation(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TrackRow { HasAudio: true } row } button) return;
        var path = row.Song.Path;
        if (!File.Exists(path))
        {
            button.IsEnabled = false;
            button.ToolTip = "缺少本地音频";
            ShowNotice("这首歌的文件已被移动或删除。");
            return;
        }
        try
        {
            using var explorer = Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{Path.GetFullPath(path)}\"")
            {
                UseShellExecute = false,
            });
        }
        catch (Exception error) when (error is Win32Exception or ArgumentException or IOException or UnauthorizedAccessException)
        {
            ShowNotice("暂时无法打开歌曲位置。");
        }
    }
}
