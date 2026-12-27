// BY @YUZUCREATION
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Otobiyori;

public partial class MainWindow
{
    private CancellationTokenSource? _onlineLookup;
    private CancellationTokenSource? _onlinePlayRequest;
    private (bool Online, bool Docked)? _searchLayout;
    private Song? _onlineTarget;
    private IReadOnlyList<OnlineTrack>? _titleSearchResults;
    private (Section Section, ExternalPlaylist? Playlist)? _onlineOrigin;

    private void ArrangeSearch(bool docked, bool animate = false)
    {
        var online = _section == Section.OnlineSearch;
        if (_searchLayout == (online, docked)) return;
        var move = animate && SearchField.IsVisible && SearchField.ActualWidth > 0 && PageMotion.GetEnabled(SearchField);
        Rect SearchBounds() => new(SearchField.TranslatePoint(new Point(), BrowserContents), SearchField.RenderSize);
        var previous = move ? SearchBounds() : default;
        _searchLayout = (online, docked);

        SearchField.RenderTransform = Transform.Identity;
        SearchField.BeginAnimation(WidthProperty, null);
        SearchField.BeginAnimation(HeightProperty, null);
        Grid.SetRow(SearchField, docked ? 1 : 0);
        Grid.SetRowSpan(SearchField, online && !docked ? 3 : 1);
        SearchField.HorizontalAlignment = !online ? HorizontalAlignment.Right :
            docked ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        SearchField.Width = !online ? 318 : docked ? 368 : 468;
        SearchField.Height = !online ? 38 : docked ? 42 : 56;
        SearchDock.Visibility = OnlineContents.Visibility = docked ? Visibility.Visible : Visibility.Collapsed;
        if (!docked) ResetArtistSearch();
        if (!move) return;

        BrowserContents.UpdateLayout();
        PageMotion.MorphFrom(SearchField, previous, SearchBounds());
        if (docked) PageMotion.Reveal(OnlineContents, enabled: true, distance: 10);
    }

    private void OnSearchFieldMouseDown(object sender, MouseButtonEventArgs e)
    {
        var input = ReferenceEquals(sender, ArtistSearchField) ? ArtistSearchBox : SearchBox;
        if (!input.IsKeyboardFocusWithin && input.Focus()) e.Handled = true;
    }

    private void OnSearchFieldFocusChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (SearchFocusOutline is null) return;
        var focus = (bool)e.NewValue;
        var from = SearchFocusOutline.Opacity;
        SearchFocusOutline.BeginAnimation(OpacityProperty, null);
        SearchFocusOutline.Opacity = focus ? 0.79 : 0;
        if (!PageMotion.GetEnabled(SearchField)) return;
        SearchFocusOutline.BeginAnimation(OpacityProperty, new DoubleAnimation(from, SearchFocusOutline.Opacity, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        });
        if (focus && _section == Section.OnlineSearch) SweepSearchBorder();
    }

    private void SweepSearchBorder()
    {
        if (!PageMotion.GetEnabled(SearchField)) return;
        var duration = TimeSpan.FromMilliseconds(500);
        SearchGlint.BeginAnimation(OpacityProperty, new DoubleAnimation(0.82, 0, duration)
        {
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn },
            FillBehavior = FillBehavior.Stop,
        });
        SearchGlintOffset.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-0.64, 0.6, duration)
        {
            FillBehavior = FillBehavior.Stop,
        });
    }

    private void UpdateSearchButton()
    {
        var searching = _onlineLookup is not null;
        SubmitOnlineSearchButton.IsEnabled = !searching && !string.IsNullOrWhiteSpace(SearchBox.Text);
        SubmitArtistSearchButton.IsEnabled = !searching;
        SearchSubmitLabel.Text = searching ? "搜索中" : "搜索";
        System.Windows.Automation.AutomationProperties.SetName(SubmitOnlineSearchButton, SearchSubmitLabel.Text);
        SearchSubmitArrow.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        SearchProgressArc.Visibility = searching ? Visibility.Visible : Visibility.Collapsed;
        SearchProgressRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        if (searching && PageMotion.GetEnabled(SearchField))
            SearchProgressRotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(790))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            });
    }

    private void OnFindTrackSource(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TrackRow row }) _ = FindOnlineSource(row.Song);
    }

    private Task FindOnlineSource(Song song)
    {
        var origin = (_section, _selectedPlaylist);
        ShowSection(Section.OnlineSearch);
        _onlineOrigin = origin;
        _onlineTarget = song;
        OnlineTarget.Text = $"为 {song.Title} · {song.Artist} 查找音源";
        OnlineTarget.Visibility = Visibility.Visible;
        SearchBox.Text = song.Title;
        return SubmitOnlineSearch();
    }

    private async void OnSubmitOnlineSearch(object sender, RoutedEventArgs e) => await SubmitOnlineSearch();

    private async void OnArtistSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await SubmitOnlineSearch();
    }

    private async Task SubmitOnlineSearch()
    {
        var query = SearchBox.Text.Trim();
        if (_section != Section.OnlineSearch || query.Length == 0 || _onlineLookup is not null) return;
        var artist = ArtistSearchBox.Text.Trim();

        CancelOnlinePlayback();
        ArrangeSearch(docked: true, animate: true);
        SweepSearchBorder();
        var request = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
        _onlineLookup = request;
        UpdateSearchButton();
        var target = _onlineTarget;
        OnlineResults.ItemsSource = null;
        QqSearchFallback.Visibility = Visibility.Collapsed;
        OnlineStatus.Text = "正在查找网络歌曲…";
        try
        {
            var (tracks, unavailable) = await OnlineMusicSearch.Find(query, target, request.Token, artist,
                artist.Length == 0 ? null : _titleSearchResults);
            if (!ReferenceEquals(_onlineLookup, request) || _section != Section.OnlineSearch) return;

            if (artist.Length == 0) _titleSearchResults = tracks;
            if (ArtistSearchField.Visibility != Visibility.Visible)
            {
                ArtistSearchField.Visibility = Visibility.Visible;
                PageMotion.Reveal(ArtistSearchField, _preferences.Animations, distance: 6);
            }
            var rows = tracks.Select(track => new OnlineSearchRow(track, target)).ToArray();
            OnlineResults.ItemsSource = rows;
            if (rows.Length > 0) PageMotion.Fade(OnlineResults, _preferences.Animations);
            QqSearchFallback.Visibility = !rows.Any(row => row.Provider == "QQ 音乐") ? Visibility.Visible : Visibility.Collapsed;
            OnlineStatus.Text = rows.Length == 0 ? "没有找到歌曲，可试试其他关键词。" : $"找到 {rows.Length} 条结果";
            if (target is not null && rows.Length > 0 && !rows.Any(row => row.CanFill))
                OnlineStatus.Text += " · 暂无可直接尝试补齐的匹配项";
            if (unavailable.Length > 0) OnlineStatus.Text += $" · {string.Join("、", unavailable)}暂未响应";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(_onlineLookup, request))
            {
                _onlineLookup = null;
                UpdateSearchButton();
            }
            request.Dispose();
        }
    }

    private void CancelOnlineSearch()
    {
        var request = _onlineLookup;
        _onlineLookup = null;
        request?.Cancel();
        UpdateSearchButton();
    }

    private void CancelOnlinePlayback()
    {
        var request = _onlinePlayRequest;
        _onlinePlayRequest = null;
        request?.Cancel();
        KugouAlternativePanel.Visibility = Visibility.Collapsed;
        PlayKugouAlternative.Tag = null;
    }

    private void ResetOnlineResults()
    {
        CancelOnlinePlayback();
        ResetArtistSearch();
        OnlineResults.ItemsSource = null;
        QqSearchFallback.Visibility = Visibility.Collapsed;
        OnlineTarget.Visibility = _onlineTarget is null ? Visibility.Collapsed : Visibility.Visible;
        OnlineStatus.Text = "输入歌名或歌手，按回车搜索。";
    }

    private void ResetArtistSearch()
    {
        _titleSearchResults = null;
        ArtistSearchField.Visibility = Visibility.Collapsed;
        if (ArtistSearchBox.Text.Length > 0) ArtistSearchBox.Clear();
    }

    private void OnOpenOnlineTrack(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: OnlineSearchRow row }) OpenSourcePage(row.Track.Page);
    }

    private void OnOpenQqSearch(object sender, RoutedEventArgs e)
    {
        var query = SearchBox.Text.Trim();
        var artist = ArtistSearchBox.Text.Trim();
        if (artist.Length > 0) query = $"{query} {artist}";
        if (query.Length > 0) OpenSourcePage(new Uri($"https://y.qq.com/n/ryqq/search?w={Uri.EscapeDataString(query)}"));
    }

    private void OpenSourcePage(Uri page)
    {
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { ShowNotice("无法打开来源页。"); }
    }

    private async void OnPlayOnlineTrack(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: OnlineSearchRow row }) await PlayOnlineTrack(row);
    }

    private async Task PlayOnlineTrack(OnlineSearchRow row)
    {
        if (_section != Section.OnlineSearch || !row.CanPlay) return;
        CancelOnlinePlayback();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_windowLifetime.Token);
        _onlinePlayRequest = request;
        var track = row.Track.Song;
        try
        {
            var preferQuality = _preferences.HigherAudioQuality && ExternalMusic.TryGetNetEaseId(track, out _);
            var local = track.ExternalId is { } id && _songsByProvider.GetValueOrDefault(id) is { HasAudio: true } saved &&
                        File.Exists(saved.Path) ? saved : null;
            if (local is not null && (!preferQuality || Path.GetExtension(local.Path).Equals(".flac", StringComparison.OrdinalIgnoreCase)))
            {
                PlaySearchSong(local);
                return;
            }

            var stream = row.Track.Preview ?? row.Track.File?.Address ?? row.Track.Stream;
            string? quality = null;
            if (stream is null && row.Track.Kugou is { } kugou)
            {
                ShowNotice("正在连接酷狗音乐音源…");
                var (uri, issue) = await OnlineMusicSearch.ResolveKugou(kugou, track.Duration, request.Token);
                if (request.IsCancellationRequested) return;
                if (uri is null)
                {
                    await OfferKugouAlternative(row, issue, request.Token);
                    return;
                }
                stream = uri;
            }
            else if (stream is null)
            {
                ShowNotice($"正在连接{row.Provider}音源…");
                var session = AuthorizationContents.Session;
                var (uri, issue, streamQuality) = await new NetEaseDownload(() => session).PlaybackUri(track, preferQuality, request.Token);
                if (request.IsCancellationRequested) return;
                if (uri is null)
                {
                    if (local is not null) PlaySearchSong(local);
                    else ShowNotice(issue.Describe());
                    return;
                }
                stream = uri;
                if (preferQuality) quality = streamQuality;
            }

            PlaySearchSong(new Song(track.Title, track.Artist, "", track.Duration, track.ExternalId,
                coverUrl: track.CoverUrl, streamUri: stream, isPreview: row.Track.Preview is not null, streamQuality: quality));
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (IsImportError(error)) { ShowNotice("暂时无法连接音源，请重试或打开来源页。"); }
        finally
        {
            if (ReferenceEquals(_onlinePlayRequest, request)) _onlinePlayRequest = null;
        }
    }

    private async Task OfferKugouAlternative(OnlineSearchRow row, AudioIssue issue, CancellationToken token)
    {
        if (issue == AudioIssue.NetworkError)
        {
            ShowNotice("暂时无法连接酷狗音乐，请稍后重试。");
            return;
        }

        ShowNotice("正在查找同歌手的可播版本…");
        var results = OnlineResults.Items.OfType<OnlineSearchRow>().Select(item => item.Track).ToArray();
        var alternative = await OnlineMusicSearch.FindKugouAlternative(row.Track, results, token);
        token.ThrowIfCancellationRequested();
        var reason = issue == AudioIssue.MembershipRequired ? "需要付费" : "暂无完整音源";
        if (alternative is null)
        {
            ShowNotice($"酷狗的这个版本{reason}，也未找到同歌手的可播版本。");
            return;
        }

        _notice.Hide();
        KugouAlternativeText.Text = $"《{row.Title}》{row.Duration} 版{reason}。酷狗有同歌手的可播版本。";
        PlayKugouAlternative.Content = $"播放 {alternative.Duration} 版本";
        PlayKugouAlternative.Tag = new OnlineSearchRow(alternative, row.Target);
        KugouAlternativePanel.Visibility = Visibility.Visible;
        PageMotion.Reveal(KugouAlternativePanel, _preferences.Animations, distance: 4);
    }

    private void PlaySearchSong(Song song)
    {
        _queue.Replace("网络聚合搜索", [song], song);
        Stage.SetQueue(_queue, song);
        TransitionToSong(song, reveal: false);
    }

    private async void OnDownloadOnlineTrack(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: OnlineSearchRow row }) await DownloadOnlineTrack(row);
    }

    private async Task DownloadOnlineTrack(OnlineSearchRow row)
    {
        if (!row.CanDownload) return;
        if (_importing)
        {
            ShowNotice("已有下载或导入正在进行。");
            return;
        }

        SetImportBusy(true);
        ImportProgress.Start("正在下载网络歌曲", 1, _preferences.Animations);
        var token = _windowLifetime.Token;
        try
        {
            var (audio, issue) = await TransferOnlineAudio(row.Track, token);
            token.ThrowIfCancellationRequested();
            if (audio is null)
            {
                ImportProgress.FailDownload(DescribeTransferIssue(row.Track, issue));
                return;
            }

            const string downloadsId = "local:online-downloads";
            var list = _externalPlaylists.FirstOrDefault(playlist => playlist.Id == downloadsId)
                ?? new ExternalPlaylist(downloadsId, "网络下载", "本地歌单", []);
            var songs = list.Songs.Select(song => song.ExternalId == audio.ExternalId ? audio : song).ToArray();
            if (!songs.Contains(audio)) songs = [.. songs, audio];
            var updated = list with { Songs = songs };
            await Task.Run(() => _importedLibrary.Save([updated]), token);
            token.ThrowIfCancellationRequested();
            var saved = AddPlaylist(updated);
            if (_selectedPlaylist?.Id == saved.Id) ShowSection(Section.ImportedPlaylist, saved);
            else if (IsLibrarySection) RefreshList();
            ImportProgress.FinishDownload(saved.Name);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsImportError(error)) { ImportProgress.FailDownload("无法保存音频，请检查下载目录后重试。"); }
        finally { SetImportBusy(false); }
    }

    private Task<(Song? Song, AudioIssue Issue)> TransferOnlineAudio(OnlineTrack track, CancellationToken token)
    {
        IProgress<ImportTrackUpdate> progress = new Progress<ImportTrackUpdate>(ImportProgress.Report);
        var session = AuthorizationContents.Session;
        var folder = _preferences.DownloadFolder;
        void Report(long bytes, long total) => progress.Report(new ImportTrackUpdate(0, track.Title, ImportPhase.Downloading, bytes, total));
        return Task.Run(() => track.File is { } file
            ? ImportedMusicLibrary.StorePublicAudio(track.Song, folder, file, Report, token)
            : ImportedMusicLibrary.StoreDownload(track.Song, folder, new NetEaseDownload(() => session), Report, token), token);
    }

    private static string DescribeTransferIssue(OnlineTrack track, AudioIssue issue) =>
        track.File is not null && issue == AudioIssue.NetworkError ? $"无法连接{track.Provider}，请稍后重试。" : issue.Describe();

    private async void OnUseOnlineSource(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: OnlineSearchRow row }) await UseOnlineSource(row);
    }

    private async Task UseOnlineSource(OnlineSearchRow row)
    {
        if (_importing || !row.CanFill || row.Target is not { } target || !ReferenceEquals(target, _onlineTarget)) return;

        SetImportBusy(true);
        ImportProgress.Start("正在尝试补齐网络音源", 1, _preferences.Animations);
        var related = _externalPlaylists.Where(list => list.Songs.Contains(target)).ToArray();
        var token = _windowLifetime.Token;
        try
        {
            var (audio, issue) = await TransferOnlineAudio(row.Track, token);
            token.ThrowIfCancellationRequested();
            if (audio is null)
            {
                ImportProgress.Fail(DescribeTransferIssue(row.Track, issue));
                return;
            }
            if (row.Track.File is not null && !OnlineMusicSearch.IsSameRecording(target, audio))
            {
                ImportProgress.Fail("实际音频与原曲时长不符。");
                return;
            }

            var linked = new Song(target.Title, target.Artist, audio.Path, audio.Duration, target.ExternalId, coverUrl: target.CoverUrl);
            await Task.Run(() => SaveAudioInPlaylists(related, target, linked), token);
            token.ThrowIfCancellationRequested();
            AttachAudio(target, linked);
            ImportProgress.FinishAutoFill(1, 0);
            if (_section == Section.OnlineSearch && ReferenceEquals(target, _onlineTarget) && _onlineOrigin is { } origin)
                ShowSection(origin.Section, origin.Playlist);
            else if (IsLibrarySection) RefreshList();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsImportError(error)) { ImportProgress.Fail("暂时无法保存找到的音频。"); }
        finally { SetImportBusy(false); }
    }

    private void SaveAudioInPlaylists(IReadOnlyList<ExternalPlaylist> related, Song target, Song linked)
    {
        _importedLibrary.Save(related.Select(list => list with
        {
            Songs = list.Songs.Select(song => song == target ? linked : song).ToArray(),
        }).ToArray(), [linked]);
    }
}
