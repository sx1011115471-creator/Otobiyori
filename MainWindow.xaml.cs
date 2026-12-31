// @daoko
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace Otobiyori;

public partial class MainWindow : Window
{
    private enum Section { OnlineSearch, Lobby, Library, Favorites, Imports, ImportedPlaylist, Settings, NetEaseAuthorization }

    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private readonly DispatcherTimer _elapsedClock = new(DispatcherPriority.Render);
    private readonly DispatcherTimer _fadeClock = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly DispatcherTimer _sourceClock = new() { Interval = TimeSpan.FromSeconds(30) };
    private readonly DispatcherTimer _searchClock = new() { Interval = TimeSpan.FromMilliseconds(155) };
    private readonly DispatcherTimer _favoriteSaveDelay = new() { Interval = TimeSpan.FromMilliseconds(310) };
    private readonly SystemAudioVolume _systemVolume = new();
    private readonly List<Song> _localSongs = [];
    private readonly List<Song> _favorites = [];
    private bool _favoritesDirty;
    private IReadOnlyList<TrackRow> _visibleRows = [];
    private ILookup<Song, TrackRow> _rowsBySong = Array.Empty<TrackRow>().ToLookup(row => row.Song);
    private readonly ObservableCollection<ExternalPlaylist> _externalPlaylists = [];
    private readonly Dictionary<string, Song> _songsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Song> _songsByProvider = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Song> _songsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<Song, ImageSource?> _covers = [];
    private readonly Dictionary<Song, Task<ImageSource?>> _coverLoads = [];
    private readonly Dictionary<string, PlaylistCoverView> _playlistCovers = new(StringComparer.Ordinal);
    private readonly HashSet<string> _customPlaylistCovers = new(StringComparer.Ordinal);
    private readonly PlaybackQueue _queue = new("我的歌单", []);
    private readonly CancellationTokenSource _windowLifetime = new();
    private readonly ImportedMusicLibrary _importedLibrary = new(ImportedMusicLibrary.DefaultFolder);
    private PlayerPreferences _preferences = PlayerPreferences.Read();
    private PlaybackAudio? _player;
    private BrandEntrance? _entrance;
    private Song? _current;
    private string? _openedAudioPath;
    private CancellationTokenSource? _detailsRequest;
    private int _artworkVersion;
    private PlaylistCoverView? _artworkCover;
    private ExternalPlaylist? _selectedPlaylist;
    private Section _section = Section.OnlineSearch;
    private bool IsLibrarySection => _section is not (Section.Settings or Section.NetEaseAuthorization);
    private bool _ready;
    private long _shownElapsedSeconds;
    private bool _shouldPlay;
    private bool _settingProgress;
    private bool _settingVolume;
    private bool _revealWhenPlaying;
    private bool _importing;
    private bool _audible;
    private bool _sleepBlocked;
    private bool _systemVolumeActive;
    private bool _systemMuted;
    private WindowState _restoreWindowState;
    private readonly TimedNotice _notice;
    private readonly AdaptiveVolumeBalance _adaptiveVolume;
    private readonly PubgMatchMonitor _pubgMatch;
    private Song? _pubgPausedSong;
    private int _pubgRound;
    private bool _confirmingClose;
    private (IntPtr Foreground, uint LastInput) _entranceInput;
    private bool _exitConfirmed;
    private bool _autoOnlineChecked;
    private bool _retryAfterImport;
    private TimeSpan _resumeAt;
    private Action? _fadeFinished;
    private long _fadeStart;
    private double _fadeFrom;
    private double _fadeTo;
    private bool _pubgFade;
    private double _gain = 1;
    private double _localVolume = 52;
    private Slider? _pointerSlider;
    private IntPtr _windowHandle;
    private IntPtr _idleCapture;

    internal event Action<string>? PlaybackStatusChanged;

    public MainWindow()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => UpdateWindowPresentation();
        Activated += (_, _) => Stage.SetWindowForeground(true);
        Deactivated += (_, _) =>
        {
            Stage.SetWindowForeground(false);
            EndWindowInteraction();
        };
        _notice = new TimedNotice(PlaybackNoticePanel, PlaybackNotice);
        _adaptiveVolume = new AdaptiveVolumeBalance(Dispatcher, ApplyAudioGain);
        _pubgMatch = new PubgMatchMonitor(Dispatcher, OnPubgMatchChanged, status => SettingsContents.PubgStatus.Text = status);
        MiniCoverFaces.Show(ArtworkLibrary.Default, animate: false);
        ImportedLists.ItemsSource = _externalPlaylists;
        WireSeekSlider(SeekSlider);
        WireSeekSlider(Stage.SeekSlider);
        VolumeSlider.ValueChanged += OnVolumeChanged;
        Stage.VolumeSlider.ValueChanged += OnVolumeChanged;
        Stage.MuteButton.Click += OnMute;
        Stage.PlayPauseButton.Click += OnPlayPause;
        Stage.PreviousButton.Click += OnPrevious;
        Stage.NextButton.Click += OnNext;
        Stage.ModeButton.Click += OnCyclePlaybackMode;
        Stage.QueueSongChosen += PlayQueueSong;
        Stage.LyricsLinkRequested += () =>
        {
            if (_current is { } song) ChooseTrackLyrics(song);
        };
        Stage.LyricSeekRequested += time => Seek(time.TotalSeconds);
        SettingsContents.Load(_preferences);
        SettingsContents.Changed += ApplyPreferences;
        AuthorizationContents.AuthorizationChanged += OnNetEaseSessionChanged;
        AuthorizationContents.AudioRetryRequested += () => _ = AutoFillAudio(forceOnline: true);
        ApplyPreferences(_preferences);
        _fadeClock.Tick += (_, _) => AdvanceFade();
        _elapsedClock.Tick += (_, _) => UpdateElapsedClock();
        _sourceClock.Tick += (_, _) => _ = AutoFillAudio();
        _searchClock.Tick += (_, _) => SubmitSearch();
        _favoriteSaveDelay.Tick += (_, _) => FlushFavorites();
        _clock.Tick += (_, _) =>
        {
            CheckIdleCapture();
            if (_preferences.FollowSystemVolume) RefreshSystemVolume();
            if (CanPresent && _ready && _pointerSlider is null)
            {
                SetProgress(_player!.Position.TotalSeconds);
            }
            if (_audible && _preferences.FadeMusic) ApplyAudioGain();
        };
    }

    internal void Open()
    {
        var workArea = SystemParameters.WorkArea;
        ApplyWindowScale(VisualTreeHelper.GetDpi(this));
        try
        {
            foreach (var playlist in _importedLibrary.Read()) AddPlaylist(playlist);
            _customPlaylistCovers.UnionWith(_importedLibrary.ReadCustomCoverIds());
            _favorites.AddRange(_importedLibrary.ReadFavorites().Select(AddImportedSong).Distinct());
            foreach (var song in _importedLibrary.ReadRetainedSongs())
            {
                if (song.ExternalId is not { } id || !_songsByProvider.TryGetValue(id, out var known) ||
                    (!known.HasAudio && song.HasAudio))
                    AddImportedSong(song);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SqliteException)
        {
            ShowNotice("暂时无法读取已保存的歌单。");
        }
        ShowSection(Section.OnlineSearch);
        RestorePlayback();
        _pubgMatch.SetEnabled(_preferences.PauseDuringPubgMatch);
        _ = LoadInstalledProviders();
        _clock.Start();
        _sourceClock.Start();
        Loaded += OnFirstLoaded;
        if (_preferences.Animations && SystemParameters.ClientAreaAnimation)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = workArea.Left + (workArea.Width - Width) / 2;
            Top = workArea.Top + (workArea.Height - Height) / 2;
            BeginEntrance();
        }
        else
        {
            Show();
        }
    }

    internal void RevealFromDesktop()
    {
        if (_confirmingClose) return;
        if (!IsVisible && _entrance is not null)
        {
            EndEntrance();
            Show();
            AnimateCurrentPage();
        }
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = _restoreWindowState;
        Activate();
    }

    private async void OnFirstLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnFirstLoaded;
        await AuthorizationContents.RestoreAsync();
        if (!_windowLifetime.IsCancellationRequested) await AutoFillAudio();
    }

    private void OnNetEaseSessionChanged()
    {
        _autoOnlineChecked = false;
        if (AuthorizationContents.Session is null || !AuthorizationContents.IsVisible || !_preferences.DownloadMissing) return;
        if (_importing) _retryAfterImport = true;
        else _ = AutoFillAudio();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            _windowHandle = source.Handle;
            FixedWindowSize.Install(source);
            source.AddHook(OnWindowMoveMessage);
            WindowTransitions.Apply(_windowHandle, _preferences.Animations);
        }
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => ApplyWindowScale(newDpi));
    }

    private void ApplyWindowScale(DpiScale dpi)
    {
        var x = _preferences.IgnoreSystemScale ? dpi.DpiScaleX : 1;
        var y = _preferences.IgnoreSystemScale ? dpi.DpiScaleY : 1;
        WindowSurface.LayoutTransform = _preferences.IgnoreSystemScale ? new ScaleTransform(1 / x, 1 / y) : Transform.Identity;
        MinWidth = 800 / x;
        MinHeight = 590 / y;
        var work = SystemParameters.WorkArea;
        Width = Math.Max(MinWidth, Math.Min(1080 / x, work.Width - 24 / x));
        Height = Math.Max(MinHeight, Math.Min(740 / y, work.Height - 16 / y));
        WindowChrome.GetWindowChrome(this).CaptionHeight = 43 / y;
        UpdateLayoutForSize(Width, Height);
    }

    private void BeginEntrance()
    {
        if (_entrance is not null)
        {
            return;
        }

        _entranceInput = DesktopInput.Snapshot();
        var dpi = VisualTreeHelper.GetDpi(WindowSurface);
        var snapshot = CaptureEntranceSurface(Width, Height, dpi);
        var radius = WindowChrome.GetWindowChrome(this).CornerRadius.TopLeft;
        var entrance = new BrandEntrance(snapshot, radius)
        {
            Left = this.Left, Top = this.Top, Width = this.Width, Height = this.Height,
        };
        if (!DesktopInput.MakePassiveOverlay(new WindowInteropHelper(entrance).EnsureHandle()))
        {
            entrance.Close();
            ShowAfterEntrance();
            return;
        }
        entrance.Finished += OnEntranceFinished;
        entrance.Closed += OnEntranceClosed;
        _entrance = entrance;
        entrance.Start();
    }

    private RenderTargetBitmap CaptureEntranceSurface(double width, double height, DpiScale dpi)
    {
        var snapshot = new RenderTargetBitmap(
            (int)Math.Ceiling(width * dpi.DpiScaleX), (int)Math.Ceiling(height * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        Content = null;
        try
        {
            var size = new Size(width, height);
            WindowSurface.Measure(size);
            WindowSurface.Arrange(new Rect(size));
            WindowSurface.UpdateLayout();
            snapshot.Render(WindowSurface);
        }
        finally
        {
            Content = WindowSurface;
        }

        snapshot.Freeze();
        return snapshot;
    }

    private void OnEntranceFinished(object? sender, EventArgs e)
    {
        if (!ReferenceEquals(sender, _entrance))
        {
            return;
        }

        try { ShowAfterEntrance(); }
        finally { EndEntrance(); }
    }

    private void OnEntranceClosed(object? sender, EventArgs e)
    {
        if (ReferenceEquals(sender, _entrance))
        {
            _entrance = null;
            ShowAfterEntrance();
        }
    }

    private void ShowAfterEntrance()
    {
        ShowActivated = _entranceInput == DesktopInput.Snapshot();
        Show();
        AnimateCurrentPage();
    }

    private void EndEntrance()
    {
        if (_entrance is { } entrance)
        {
            _entrance = null;
            entrance.Finished -= OnEntranceFinished;
            entrance.Closed -= OnEntranceClosed;
            entrance.Close();
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        EndWindowInteraction();
        _windowHandle = IntPtr.Zero;
        CancelOnlineSearch();
        CancelOnlinePlayback();
        FlushFavorites();
        _notice.Hide();
        SettingsContents.Flush();
        SavePlayback();
        EndEntrance();
        _clock.Stop();
        _sourceClock.Stop();
        _searchClock.Stop();
        _pubgMatch.Dispose();
        _fadeClock.Stop();
        _audible = false;
        UpdatePlaybackActivity();
        _systemVolume.Dispose();
        _windowLifetime.Cancel();
        AuthorizationContents.Close();
        _detailsRequest?.Cancel();
        _player?.Close();
        _player = null;
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e) => UpdateLayoutForSize(e.NewSize.Width, e.NewSize.Height);

    private void UpdateLayoutForSize(double width, double height)
    {
        if (SidebarColumn is null)
        {
            return;
        }

        if (_preferences.IgnoreSystemScale)
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            width *= dpi.DpiScaleX;
            height *= dpi.DpiScaleY;
        }
        SidebarColumn.Width = new GridLength(Math.Clamp(width * 0.205, 175, 248));
        var coverSize = Math.Clamp((height - 110) / 4, 120, 178);
        PlaylistArtwork.Width = PlaylistArtwork.Height = coverSize;
    }

    private IntPtr OnWindowMoveMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int enterMove = 0x0231;
        const int exitMove = 0x0232;
        if (message is enterMove or exitMove) Stage.SetWindowMoving(message == enterMove);
        return IntPtr.Zero;
    }

    private void OnMinimize(object sender, RoutedEventArgs e) => MinimizeWindow();

    private void MinimizeWindow() => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e)
    {
        if (_preferences.CloseAction == CloseButtonAction.Minimize) MinimizeWindow();
        else RequestExit();
    }

    internal void RequestExit()
    {
        if (!_confirmingClose) Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel || !_audible || _exitConfirmed || Dispatcher.HasShutdownStarted) return;
        e.Cancel = true;
        if (_confirmingClose) return;

        _confirmingClose = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Normal, ConfirmPlaybackExit);
    }

    private void ConfirmPlaybackExit()
    {
        try
        {
            if (_windowLifetime.IsCancellationRequested) return;
            var dialog = new ConfirmationDialog(this, "关闭 Otobiyori", "正在播放音乐中,要关掉Otobiyori吗?",
                "继续播放", "关闭 Otobiyori", "tray-play", _preferences.Animations, _preferences.IgnoreSystemScale);
            if (dialog.ShowDialog() != true) return;

            _exitConfirmed = true;
            Close();
        }
        finally
        {
            _exitConfirmed = false;
            _confirmingClose = false;
        }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized) _restoreWindowState = WindowState;
        else EndWindowInteraction();
        UpdateWindowPresentation();
        var maximized = WindowState == WindowState.Maximized;
        MaximizeGlyph.Data = NavigationIconExtension.Load(maximized ? "window-restore" : "window-maximize");
        MaximizeButton.ToolTip = maximized ? "还原" : "最大化";
        AutomationProperties.SetName(MaximizeButton, maximized ? "还原" : "最大化");
    }

    private bool CanPresent => IsVisible && WindowState != WindowState.Minimized;

    private void UpdateWindowPresentation()
    {
        var present = CanPresent;
        SearchPetals.SetPresentationEnabled(present);
        Stage.SetPresentationEnabled(present);
        AuthorizationContents.SetWindowPresent(present);
        if (present && _ready && _player is { } player && _pointerSlider is null)
            SetProgress(player.Position.TotalSeconds, immediateLyrics: true);
        else if (!present) _elapsedClock.Stop();
    }

    private void EndWindowInteraction()
    {
        _idleCapture = IntPtr.Zero;
        var seekInterrupted = _pointerSlider is not null;
        _pointerSlider = null;
        CloseSongMenu();
        if (Mouse.Captured is DependencyObject target && ReferenceEquals(Window.GetWindow(target), this))
            Mouse.Capture(null);
        DesktopInput.ReleaseCaptureOwnedBy(_windowHandle);
        if (seekInterrupted && CanPresent) UpdateElapsedClock();
    }

    private void CheckIdleCapture()
    {
        // Open context menus can legitimately hold capture between mouse clicks.
        var capture = _songMenu?.IsOpen == true ? IntPtr.Zero :
            DesktopInput.IdleCaptureOwnedBy(_windowHandle);
        if (capture != IntPtr.Zero && capture == _idleCapture) EndWindowInteraction();
        else _idleCapture = capture;
    }

    private void OnLibrary(object sender, RoutedEventArgs e) => ShowSection(Section.OnlineSearch);
    private void OnOnlineLobbyPage(object sender, RoutedEventArgs e)
    {
        if (_section != Section.OnlineSearch) ShowSection(Section.OnlineSearch);
    }
    private void OnPlaylistLobbyPage(object sender, RoutedEventArgs e)
    {
        if (_section != Section.Lobby) ShowSection(Section.Lobby);
    }
    private void OnFavorites(object sender, RoutedEventArgs e) => ShowSection(Section.Favorites);
    private void OnShowImports(object sender, RoutedEventArgs e) => ShowSection(Section.Imports);

    private async void OnNewPlaylist(object sender, RoutedEventArgs e)
    {
        if (_importing) return;
        var dialog = new TextEntryDialog(this, "新建歌单", "歌单名称", "创建", 80, _preferences.Animations, _preferences.IgnoreSystemScale);
        if (dialog.ShowDialog() == true) await CreatePlaylist(dialog.Value);
    }

    private Task CreatePlaylist(string name)
    {
        if (_externalPlaylists.Any(playlist => playlist.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            ShowNotice("这个歌单名称已存在。");
            return Task.CompletedTask;
        }

        return SavePlaylist(new ExternalPlaylist($"local:{Guid.NewGuid():N}", name, "本地歌单", []), open: true, "已新建歌单。");
    }
    private void OnSettings(object sender, RoutedEventArgs e)
    {
        if (Stage.IsVisible) ReturnToLibrary();
        ShowSection(Section.Settings);
    }
    private void OnNetEaseAuthorization(object sender, RoutedEventArgs e) => ShowSection(Section.NetEaseAuthorization);

    private void ApplyPreferences(PlayerPreferences preferences)
    {
        var previous = _preferences;
        var lyricsChanged = previous.ShowLyrics != preferences.ShowLyrics;
        _preferences = preferences;
        if (preferences.PauseDuringPubgMatch != previous.PauseDuringPubgMatch)
            _pubgMatch.SetEnabled(preferences.PauseDuringPubgMatch);
        var closeLabel = preferences.CloseAction == CloseButtonAction.Minimize ? "最小化" : "关闭 Otobiyori";
        CloseButton.ToolTip = closeLabel;
        AutomationProperties.SetName(CloseButton, closeLabel);
        PageMotion.SetEnabled(WindowSurface, preferences.Animations && SystemParameters.ClientAreaAnimation);
        if (previous.Animations != preferences.Animations)
            WindowTransitions.Apply(_windowHandle, preferences.Animations);
        if (previous.IgnoreSystemScale != preferences.IgnoreSystemScale) ApplyWindowScale(VisualTreeHelper.GetDpi(this));
        if (_current is null || previous.Volume != preferences.Volume) _localVolume = preferences.Volume;
        if (preferences.FollowSystemVolume) RefreshSystemVolume();
        else
        {
            _systemVolume.Dispose();
            _systemVolumeActive = _systemMuted = false;
            ShowVolume(_localVolume, muted: _localVolume == 0);
            ApplyAudioGain();
        }
        if (_current is null || previous.Mode != preferences.Mode)
        {
            _queue.SetMode(preferences.Mode, _current);
            Stage.SetPlaybackMode(_queue.Mode);
        }
        if (!preferences.FadeMusic && _fadeClock.IsEnabled && !_pubgFade)
        {
            _fadeClock.Stop();
            _gain = _fadeTo;
            ApplyAudioGain();
            var finished = _fadeFinished;
            _fadeFinished = null;
            finished?.Invoke();
        }
        UpdatePlaybackActivity();
        if (preferences.RememberPosition && !previous.RememberPosition) SavePlayback();
        if ((!previous.AutoFillSources && preferences.AutoFillSources) || (!previous.DownloadMissing && preferences.DownloadMissing))
        {
            _autoOnlineChecked = false;
            _ = AutoFillAudio();
        }
        Stage.MotionEnabled = SettingsContents.MotionEnabled = preferences.Animations;
        Stage.SetCoverStyle(preferences.RoundPlaybackCover);
        Stage.SetLyricsVisible(preferences.ShowLyrics);
        if (_current is { } active && _player is { } output)
        {
            var enableEqualizerOnNative = !previous.EqualizerProfile.Enabled && preferences.EqualizerProfile.Enabled && output.UsesNativeOutput;
            if (previous.StereoEffect != preferences.StereoEffect || previous.OutputDeviceId != preferences.OutputDeviceId || enableEqualizerOnNative)
            {
                OpenSong(active, _shouldPlay, resume: output.Position);
                return;
            }
            if (previous.EqualizerProfile != preferences.EqualizerProfile) output.SetEqualizer(preferences.EqualizerProfile);
        }
        if (lyricsChanged && _current is { } song && _player is { } player)
        {
            if (preferences.ShowLyrics) ReadPlaybackDetails(song, player);
            else _detailsRequest?.Cancel();
        }
    }

    private void OnImportedPlaylistSelected(object sender, SelectionChangedEventArgs e)
    {
        if (e.Source == ImportedLists && ImportedLists.SelectedItem is ExternalPlaylist playlist &&
            !ReferenceEquals(_selectedPlaylist, playlist))
        {
            ShowSection(Section.ImportedPlaylist, playlist);
        }
    }

    private void ShowSection(Section section, ExternalPlaylist? imported = null)
    {
        CancelOnlineSearch();
        CancelOnlinePlayback();
        _onlineTarget = null;
        _onlineOrigin = null;
        if (_section != section || !ReferenceEquals(_selectedPlaylist, imported))
            TrackList.SelectedItem = null;
        _section = section;
        _searchClock.Stop();
        _selectedPlaylist = imported;
        ImportedLists.SelectedItem = imported;
        SettingsButton.Tag = section == Section.Settings ? "Active" : null;
        AuthorizationButton.Tag = section == Section.NetEaseAuthorization ? "Active" : null;
        BrowserContents.Visibility = IsLibrarySection ? Visibility.Visible : Visibility.Collapsed;
        SettingsContents.Visibility = section == Section.Settings ? Visibility.Visible : Visibility.Collapsed;
        AuthorizationContents.Visibility = section == Section.NetEaseAuthorization ? Visibility.Visible : Visibility.Hidden;
        if (SearchBox.Text.Length > 0) SearchBox.Clear();
        else if (section == Section.OnlineSearch) ResetOnlineResults();
        else if (IsLibrarySection) RefreshList();
        if (section == Section.OnlineSearch)
        {
            ArrangeSearch(docked: false);
            RefreshList();
        }
        if (!IsLibrarySection) LibraryButton.Tag = FavoritesButton.Tag = ImportButton.Tag = null;
        AnimateCurrentPage();
    }

    private void AnimateCurrentPage()
    {
        if (!IsVisible) return;
        if (_section == Section.OnlineSearch) PageMotion.Fade(SearchField, _preferences.Animations);
        else if (_section == Section.NetEaseAuthorization) PageMotion.Fade(AuthorizationContents, _preferences.Animations);
        else if (_preferences.Animations)
        {
            var page = _section switch
            {
                Section.Settings => (FrameworkElement)SettingsContents,
                _ when LobbyContents.Visibility == Visibility.Visible => LobbyContents,
                _ => LibraryContents.Visibility == Visibility.Visible ? LibraryContents : EmptyTracks,
            };
            PageMotion.Unfold(page);
        }
        var selected = _section switch
        {
            Section.ImportedPlaylist => FindSelectedPlaylistRow(),
            Section.Favorites => FavoritesButton,
            Section.Imports => ImportButton,
            Section.Settings => null,
            Section.NetEaseAuthorization => AuthorizationButton,
            _ => LibraryButton,
        };
        NavigationMarker.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        if (selected is null) return;
        if (_section == Section.ImportedPlaylist) NavigationScroll.Reveal(selected);
        var center = selected.TranslatePoint(new Point(0, selected.ActualHeight / 2), NavigationSurface).Y;
        if (_preferences.Animations) PageMotion.SlideTo(NavigationIndicator, center - 9);
        else
        {
            NavigationIndicator.BeginAnimation(TranslateTransform.YProperty, null);
            NavigationIndicator.Y = center - 9;
        }
    }

    private FrameworkElement? FindSelectedPlaylistRow()
    {
        if (_selectedPlaylist is not { } playlist) return null;
        if (ImportedLists.ItemContainerGenerator.ContainerFromItem(playlist) is FrameworkElement row) return row;

        ImportedLists.UpdateLayout();
        if (ImportedLists.ItemContainerGenerator.ContainerFromItem(playlist) is FrameworkElement realized) return realized;

        ImportedLists.ScrollIntoView(playlist);
        ImportedLists.UpdateLayout();
        return ImportedLists.ItemContainerGenerator.ContainerFromItem(playlist) as FrameworkElement;
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (EmptyTracks is null || SearchPlaceholder is null || ClearSearch is null || TrackList is null)
        {
            return;
        }

        var hasText = SearchBox.Text.Length > 0;
        SearchPlaceholder.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;
        ClearSearch.Visibility = hasText ? Visibility.Visible : Visibility.Hidden;
        _searchClock.Stop();
        if (_section == Section.OnlineSearch)
        {
            CancelOnlineSearch();
            ResetOnlineResults();
            if (!hasText && _onlineTarget is null) ArrangeSearch(docked: false, animate: true);
            return;
        }
        if (!IsLibrarySection) return;
        if (hasText) _searchClock.Start();
        else RefreshList();
    }

    private void SubmitSearch()
    {
        _searchClock.Stop();
        if (IsLibrarySection) RefreshList();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            if (_section == Section.OnlineSearch) _ = SubmitOnlineSearch();
            else SubmitSearch();
        }
        else if (e.Key == Key.Escape && SearchBox.Text.Length > 0) SearchBox.Clear();
        else return;
        e.Handled = true;
    }

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void RefreshList()
    {
        var online = _section == Section.OnlineSearch;
        ArrangeSearch(docked: online && _searchLayout is (true, true));
        SearchPetals.Visibility = online ? Visibility.Visible : Visibility.Collapsed;
        LobbyPages.Visibility = _section is Section.OnlineSearch or Section.Lobby ? Visibility.Visible : Visibility.Collapsed;
        OnlineLobbyButton.Tag = online ? "Active" : null;
        PlaylistLobbyButton.Tag = _section == Section.Lobby ? "Active" : null;
        SubmitOnlineSearchButton.Visibility = online ? Visibility.Visible : Visibility.Collapsed;
        SearchPlaceholder.Text = online ? "搜索网络歌曲或歌手" : "搜索歌曲、歌手或歌单";
        AutomationProperties.SetName(SearchBox, SearchPlaceholder.Text);
        if (online)
        {
            LibraryButton.Tag = "Active";
            FavoritesButton.Tag = ImportButton.Tag = null;
            SearchField.Visibility = Visibility.Visible;
            LobbyContents.Visibility = LibraryContents.Visibility = EmptyTracks.Visibility = MatchedPlaylists.Visibility = Visibility.Collapsed;
            return;
        }
        var terms = SearchBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var searching = terms.Length > 0;
        var lobby = _section == Section.Lobby && !searching;
        var favorites = _section == Section.Favorites;
        var imports = _section == Section.Imports;
        var playlistDetail = _selectedPlaylist is not null && !searching;
        var matchingPlaylists = searching ? PlaylistCards(terms).ToArray() : [];
        LobbyContents.Visibility = lobby ? Visibility.Visible : Visibility.Collapsed;
        if (lobby)
        {
            LobbyPlaylistCards.ItemsSource = PlaylistCards().ToArray();
            LobbyImportHint.Visibility = _localSongs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        SearchPlaylistCards.ItemsSource = matchingPlaylists;
        MatchedPlaylists.Visibility = matchingPlaylists.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var playlist = _section switch
        {
            Section.Favorites => new Playlist("我喜欢的", "", _favorites),
            Section.Imports => new Playlist("导入外部歌单", "", []),
            Section.ImportedPlaylist when _selectedPlaylist is { } chosen => new Playlist(chosen.Name, chosen.Source, chosen.Songs),
            _ => new Playlist("本地曲库", "本地", lobby ? [] : _localSongs),
        };
        IReadOnlyList<Song> songs = searching
            ? _localSongs.Where(song => terms.All(term => Matches(song.Title, term) || Matches(song.Artist, term)))
                .ToArray()
            : playlist.Songs;

        LibraryButton.Tag = _section is Section.Lobby or Section.Library ? "Active" : null;
        FavoritesButton.Tag = favorites ? "Active" : null;
        ImportButton.Tag = imports ? "Active" : null;
        SearchField.Visibility = imports ? Visibility.Collapsed : Visibility.Visible;
        PlaylistArtwork.Visibility = searching ? Visibility.Collapsed : Visibility.Visible;
        PlaylistHeading.Margin = searching ? new Thickness(0) : new Thickness(23, 0, 0, 0);
        ListTitle.FontSize = searching ? 26 : 34;
        ListTitle.Text = searching ? "搜索结果" : playlist.Name;
        ListSubtitle.Text = !searching && playlist.Source.Length > 0
            ? $"{playlist.Source} · {songs.Count} 首歌曲"
            : $"{songs.Count} 首歌曲";
        if (!searching && _section == Section.ImportedPlaylist)
        {
            var ready = songs.Count(song => song.HasAudio);
            if (ready < songs.Count) ListSubtitle.Text += $" · {ready} 首可播放";
        }
        var qqPlaylist = QqMusicPlaylists.IsQqPlaylist(_selectedPlaylist);
        var needsAudio = !searching && songs.Any(song => !song.HasAudio);
        PlaylistManageButton.Visibility = playlistDetail ? Visibility.Visible : Visibility.Collapsed;
        TrackActionColumn.Width = new GridLength(playlistDetail ? 104 : 70);
        FillLocalAudioButton.Visibility = needsAudio && (qqPlaylist ||
            _selectedPlaylist?.Id.StartsWith("netease:", StringComparison.Ordinal) == true) ? Visibility.Visible : Visibility.Collapsed;
        QqAudioFolderButton.Visibility = needsAudio && qqPlaylist ? Visibility.Visible : Visibility.Collapsed;
        QqPlaylistActions.Visibility = !searching && QqMusicPlaylists.Page(_selectedPlaylist) is not null ? Visibility.Visible : Visibility.Collapsed;
        var empty = songs.Count == 0;
        PlayAllButton.IsEnabled = songs.Any(song => song.HasAudio);
        EmptyTracks.Visibility = empty && !lobby && matchingPlaylists.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        LibraryContents.Visibility = !empty || playlistDetail ? Visibility.Visible : Visibility.Collapsed;
        EmptyListTitle.Text = imports ? "导入外部歌单" : searching ? "没有找到歌曲" : favorites ? "还没有喜欢的歌曲" :
            playlistDetail ? "歌单里还没有歌曲" : "还没有歌曲";
        EmptyListNotice.Text = searching ? "试试其他歌曲、歌手或歌单名。"
            : favorites ? "在歌曲列表中右键点击，将喜欢的歌曲加到这里。"
            : imports ? "选择音乐软件，导入本机可读取的歌单和音频。"
            : playlistDetail ? "在歌曲上右键，选择「添加到歌单」。"
            : "没有任何音频文件，需要从下列软件一键导入吗？";
        EmptyImportButton.Visibility = !searching && !favorites && !playlistDetail ? Visibility.Visible : Visibility.Collapsed;
        SuggestedImports.Visibility = EmptyImportButton.Visibility;
        SetPlaylistCover(searching ? null : _selectedPlaylist);

        var selectedSong = (TrackList.SelectedItem as TrackRow)?.Song ?? _current;
        var defaultCover = ArtworkLibrary.Default;
        var favoriteSongs = _favorites.ToHashSet();
        var rows = new TrackRow[songs.Count];
        for (var index = 0; index < songs.Count; index++)
        {
            var song = songs[index];
            var current = song == _current;
            rows[index] = new TrackRow(song, index + 1, _covers.GetValueOrDefault(song) ?? defaultCover)
            {
                IsCurrent = current,
                IsPlaying = current && _shouldPlay,
                IsFavorite = favoriteSongs.Contains(song),
                CanRemoveFromPlaylist = playlistDetail,
            };
        }

        if (TrackList.Template?.FindName("ListScroll", TrackList) is LinearScrollViewer scroller) scroller.StopMotion();
        _visibleRows = rows;
        _rowsBySong = rows.ToLookup(row => row.Song);
        TrackList.ItemsSource = rows;
        TrackList.SelectedItem = Array.Find(rows, row => row.Song == selectedSong);
    }

    private static bool Matches(string text, string term) => text.Contains(term, StringComparison.OrdinalIgnoreCase);

    private IEnumerable<LobbyPlaylist> PlaylistCards(string[]? terms = null)
    {
        bool Include(string name) => terms is null || terms.All(term => Matches(name, term));
        if (Include("本地曲库")) yield return new LobbyPlaylist("本地曲库", _localSongs.Count, Section.Library, null);
        if (Include("我喜欢的")) yield return new LobbyPlaylist("我喜欢的", _favorites.Count, Section.Favorites, null);
        foreach (var playlist in _externalPlaylists)
        {
            if (Include(playlist.Name))
                yield return new LobbyPlaylist(playlist.Name, playlist.Songs.Count, Section.ImportedPlaylist, playlist, GetPlaylistCover(playlist));
        }
    }

    private void OnOpenPlaylistCard(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: LobbyPlaylist card }) ShowSection(card.Target, card.Playlist);
    }

    private void OnTrackCoverLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TrackRow row }) _ = ShowSongCover(row.Song);
    }

    private void OnTrackCoverContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement { IsLoaded: true } && e.NewValue is TrackRow row) _ = ShowSongCover(row.Song);
    }

    private async Task ShowSongCover(Song song)
    {
        try
        {
            if (!_covers.TryGetValue(song, out var cover))
            {
                if (!_coverLoads.TryGetValue(song, out var pending))
                    _coverLoads[song] = pending = ArtworkLibrary.ReadSong(song, _windowLifetime.Token);
                cover = await pending;
                if (_coverLoads.GetValueOrDefault(song) == pending)
                {
                    _coverLoads.Remove(song);
                    _covers[song] = cover;
                }
                else if (!_covers.TryGetValue(song, out cover)) return;
            }
            var visible = cover ?? ArtworkLibrary.Default;
            foreach (var row in _rowsBySong[song]) row.SetCover(visible);
            if (_current == song) PresentArtwork(cover);
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
    }

    private void PresentArtwork(ImageSource? cover)
    {
        MiniCoverFaces.Show(cover ?? ArtworkLibrary.Default, _preferences.Animations);
        Stage.SetCover(cover);
    }

    private async Task PresentFallbackIfArtworkIsSlow(Task artwork, int version)
    {
        var grace = Task.Delay(360, _windowLifetime.Token);
        if (await Task.WhenAny(artwork, grace) == grace && version == _artworkVersion && !grace.IsCanceled &&
            !artwork.IsCompleted && _current is { } song && !_covers.ContainsKey(song))
            PresentArtwork(null);
    }

    private void OnPlayAll(object sender, RoutedEventArgs e)
    {
        if (_visibleRows.FirstOrDefault(row => row.Song.HasAudio) is { } first)
        {
            PlayRow(first);
        }
        else
        {
            ShowNotice("这个歌单还没有可播放的本地文件");
        }
    }

    private void OnTrackDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && !Stage.IsVisible &&
            e.OriginalSource is DependencyObject origin &&
            ItemsControl.ContainerFromElement(TrackList, origin) is ListBoxItem { DataContext: TrackRow row } item &&
            !IsTrackButton(origin, item))
        {
            var inPlaylist = (_section is Section.ImportedPlaylist or Section.Favorites) && string.IsNullOrWhiteSpace(SearchBox.Text);
            if (!inPlaylist && _preferences.DoubleClick == TrackDoubleClick.AppendToQueue) AppendTrack(row);
            else PlayRow(row);
            e.Handled = true;
        }
    }

    private static bool IsTrackButton(DependencyObject? source, ListBoxItem row)
    {
        for (var element = source; element is not null && element != row;
             element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is ButtonBase) return true;
        }
        return false;
    }

    private void OnTrackFavoriteClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: TrackRow row, Content: System.Windows.Shapes.Path glyph }) return;
        PageMotion.PopGlyph(glyph, _preferences.Animations);
        ToggleFavorite(row.Song);
        e.Handled = true;
    }

    private void OnTrackKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && TrackList.SelectedItem is TrackRow row)
        {
            PlayRow(row);
            e.Handled = true;
        }
    }

    private void PlayRow(TrackRow row)
    {
        TrackList.SelectedItem = row;
        if (!row.Song.HasAudio)
        {
            ShowNotice($"{row.Song.AudioIssue.Describe()}。可以点击「关联音频」，也可以在原软件中下载后重新导入。");
            _ = AutoFillAudio(row.Song, playAfterFill: true);
            return;
        }

        _queue.Replace(ListTitle.Text, _visibleRows.Where(item => item.Song.HasAudio).Select(item => item.Song).ToArray(), row.Song);
        Stage.SetQueue(_queue, row.Song);
        PlaySong(row.Song);
    }

    private void AppendTrack(TrackRow row)
    {
        TrackList.SelectedItem = row;
        if (!row.Song.HasAudio)
        {
            ShowNotice(row.Song.AudioIssue.Describe());
            _ = AutoFillAudio(row.Song, appendAfterFill: true);
            return;
        }
        if (_queue.Songs.Contains(row.Song))
        {
            ShowNotice("这首歌已在播放队列中。");
            return;
        }
        if (_current is not { } current)
        {
            _queue.Replace("播放队列", [row.Song], row.Song);
            Stage.SetQueue(_queue, row.Song);
            PlaySong(row.Song);
            return;
        }
        _queue.Append(row.Song);
        Stage.SetQueue(_queue, current);
        ShowNotice("已添加到播放队列末尾。");
    }

    private void PlayQueueSong(Song song)
    {
        _queue.SetCurrent(song);
        PlaySong(song);
    }

    private void PlaySong(Song song)
    {
        if (song == _current && _player is not null && song.Path == _openedAudioPath)
        {
            SetPlayback(true, reveal: true);
        }
        else
        {
            TransitionToSong(song, reveal: true);
        }
    }

    private void OnTrackRightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(TrackList, e.OriginalSource as DependencyObject) is not ListBoxItem
            { DataContext: TrackRow row } item)
        {
            return;
        }

        TrackList.SelectedItem = row;
        var menu = CreateSongMenu();
        menu.Items.Add(SongMenuItem(row.IsFavorite ? "从我喜欢的移除" : "添加到我喜欢的", () => ToggleFavorite(row.Song)));
        var add = SongMenuItem("添加到歌单");
        foreach (var playlist in _externalPlaylists)
        {
            var destination = SongMenuItem(playlist.Name);
            destination.IsEnabled = !_importing && !playlist.Songs.Contains(row.Song);
            destination.Click += async (_, _) => await AddTrackToPlaylist(row.Song, playlist.Id);
            add.Items.Add(destination);
        }
        if (!add.HasItems) add.Items.Add(new MenuItem { Header = "暂无歌单", Style = (Style)FindResource("SongMenuItem"), IsEnabled = false });
        menu.Items.Add(add);
        if (!row.Song.HasAudio || _externalPlaylists.Any(list => list.Songs.Contains(row.Song)))
        {
            menu.Items.Add(SongMenuItem(row.Song.HasAudio ? "更换本地音频" : "关联本地音频", () => ChooseTrackAudio(row.Song)));
        }
        if (!row.Song.HasAudio && ExternalMusic.TryGetNetEaseId(row.Song, out var trackId))
        {
            menu.Items.Add(SongMenuItem("打开网易云歌曲页", () => OpenNetEaseSong(trackId)));
        }
        if (!row.Song.HasAudio) menu.Items.Add(SongMenuItem("在网络上查找音源", () => _ = FindOnlineSource(row.Song)));
        var lyrics = SongMenuItem("关联歌词", () => ChooseTrackLyrics(row.Song));
        lyrics.IsEnabled = row.Song.HasAudio || row.Song.ExternalId is not null;
        menu.Items.Add(lyrics);
        ShowSongMenu(menu, item, PlacementMode.MousePoint);
        e.Handled = true;
    }

    private MenuItem SongMenuItem(string label, Action? action = null)
    {
        var item = new MenuItem { Header = label, Style = (Style)FindResource("SongMenuItem") };
        if (action is not null) item.Click += (_, _) => action();
        return item;
    }

    private Task AddTrackToPlaylist(Song song, string id)
    {
        var playlist = _externalPlaylists.FirstOrDefault(item => item.Id == id);
        if (playlist is null || playlist.Songs.Contains(song)) return Task.CompletedTask;
        return SavePlaylist(playlist with { Songs = [.. playlist.Songs, song] }, open: false, $"已添加到「{playlist.Name}」。");
    }

    private async Task SavePlaylist(ExternalPlaylist playlist, bool open, string notice, Song? retain = null)
    {
        if (_importing) return;
        SetImportBusy(true);
        try
        {
            await Task.Run(() => _importedLibrary.Save([playlist], retain is null ? null : [retain]), _windowLifetime.Token);
            if (_windowLifetime.IsCancellationRequested) return;

            var saved = AddPlaylist(playlist);
            if (open || _selectedPlaylist?.Id == saved.Id) ShowSection(Section.ImportedPlaylist, saved);
            else if (IsLibrarySection) RefreshList();
            ShowNotice(notice);
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsImportError(error)) { ShowNotice("无法保存歌单，请检查曲库目录后重试。"); }
        finally { SetImportBusy(false); }
    }

    private void OpenNetEaseSong(long trackId)
    {
        try
        {
            Process.Start(new ProcessStartInfo($"https://music.163.com/#/song?id={trackId}") { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            ShowNotice("无法打开网易云歌曲页。");
        }
    }

    private void ToggleFavorite(Song song)
    {
        var favorite = !_favorites.Remove(song);
        if (favorite) _favorites.Add(song);
        foreach (var row in _visibleRows.Where(row => row.Song == song)) row.IsFavorite = favorite;
        QueueFavoritesSave();

        if (string.IsNullOrWhiteSpace(SearchBox.Text) && _section is Section.Favorites or Section.Lobby) RefreshList();
    }

    private void QueueFavoritesSave()
    {
        _favoritesDirty = true;
        _favoriteSaveDelay.Stop();
        _favoriteSaveDelay.Start();
    }

    private void FlushFavorites()
    {
        _favoriteSaveDelay.Stop();
        if (!_favoritesDirty) return;

        try
        {
            _importedLibrary.SaveFavorites(_favorites);
            _favoritesDirty = false;
        }
        catch (Exception error) when (IsImportError(error))
        {
            if (IsVisible) ShowNotice("暂时无法保存「我喜欢的」。");
        }
    }

    private async void OnImport(object sender, RoutedEventArgs e)
    {
        if (_importing)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Title = "选择本机歌单或音频",
            Filter = $"歌单和音频|*.m3u;*.m3u8;{MusicLibrary.AudioPatterns}|歌单文件|*.m3u;*.m3u8|音频文件|{MusicLibrary.AudioPatterns}",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        SetImportBusy(true);
        try
        {
            var (songs, skipped) = await Task.Run(() => MusicLibrary.Import(dialog.FileNames));
            var count = _songsByPath.Count;
            foreach (var song in songs) AddImportedSong(song);
            var added = _songsByPath.Count - count;
            ShowSection(Section.Library);
            ShowNotice(skipped > 0 ? $"已导入 {added} 首，有 {skipped} 条音源不可用"
                : added == 0 ? "所选曲目已在本地曲库" : $"已导入 {added} 首歌曲");
        }
        finally
        {
            SetImportBusy(false);
        }
    }

    private async Task LoadInstalledProviders()
    {
        var installed = await Task.Run(ExternalMusic.Detect);
        InstalledProviders.ItemsSource = installed;
        ProviderStatus.Text = installed.Count > 0 ? ""
            : "未检测到网易云音乐、QQ 音乐或酷狗音乐，也可以选择本地文件。";
        ProviderStatus.Visibility = installed.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_preferences.Animations && SuggestedImports.IsVisible && installed.Count > 0) PageMotion.Unfold(InstalledProviders);
    }

    private async void OnImportFromApp(object sender, RoutedEventArgs e)
    {
        if (_importing || sender is not Button { Tag: InstalledMusicApp source }) return;
        SetImportBusy(true);
        ProviderStatus.Visibility = Visibility.Visible;
        ProviderStatus.Text = $"正在读取{source.Name}的本地歌单和音频…";
        var progressStarted = false;
        try
        {
            var token = _windowLifetime.Token;
            var imported = await Task.Run(() => ExternalMusic.Read(source), token);
            token.ThrowIfCancellationRequested();
            if (imported.Playlists.Count == 0 && imported.Downloads.Count == 0)
            {
                ProviderStatus.Text = source.Id == "qq" ? "没有找到可直接读取的 QQ 音乐本地歌单或音频，可以导入分享歌单。"
                    : $"{source.Name}暂无可读取的本地歌单或音频。";
                return;
            }

            IReadOnlyList<ExternalPlaylist> candidates = imported.Playlists.Count > 0 ? imported.Playlists :
                [new ExternalPlaylist($"{source.Id}:downloads", $"{source.Name}的本地下载", source.Name, imported.Downloads)];
            if (SelectPlaylists(source.Name, candidates) is not { } selection)
            {
                ProviderStatus.Visibility = Visibility.Collapsed;
                return;
            }

            progressStarted = true;
            ProviderStatus.Visibility = Visibility.Collapsed;
            var prepared = await SaveExternalPlaylists(selection, $"正在导入{source.Name}", _preferences.DownloadMissing, token, importPolicies: true);
            token.ThrowIfCancellationRequested();
            FinishPlaylistImport(selection, prepared);
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsImportError(error))
        {
            if (progressStarted) ImportProgress.Fail("无法保存本次导入，请检查音频保存位置后重试。");
            else
            {
                ProviderStatus.Text = $"暂时无法读取{source.Name}的歌单。";
                ProviderStatus.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            SetImportBusy(false);
        }
    }

    private async void OnImportQqPlaylist(object sender, RoutedEventArgs e)
    {
        if (_importing) return;
        var dialog = new TextEntryDialog(this, "导入 QQ 音乐歌单", "粘贴公开歌单的分享链接或 ID，每行一个。", "读取歌单", 16000,
            _preferences.Animations, _preferences.IgnoreSystemScale, icon: "import", multiline: true);
        if (dialog.ShowDialog() == true) await ImportQqPlaylists(token => QqMusicPlaylists.ReadBatch(dialog.Value, token));
    }

    private async void OnImportQqExport(object sender, RoutedEventArgs e)
    {
        if (_importing) return;
        var picker = new OpenFileDialog
        {
            Title = "选择 QQ 音乐歌单 JSON", Filter = "Playlist Out 歌单|*.json", Multiselect = true, CheckFileExists = true,
        };
        if (picker.ShowDialog(this) == true)
            await ImportQqPlaylists(token => Task.Run(() => QqMusicPlaylists.ReadExports(picker.FileNames, token), token));
    }

    private async Task ImportQqPlaylists(Func<CancellationToken, Task<(ExternalPlaylist[] Playlists, int Failed)>> read)
    {
        SetImportBusy(true);
        var progressStarted = false;
        var token = _windowLifetime.Token;
        try
        {
            ShowNotice("正在读取 QQ 音乐歌单…");
            var (playlists, failed) = await read(token);
            token.ThrowIfCancellationRequested();
            if (playlists.Length == 0)
            {
                ShowNotice("未读取到 QQ 音乐歌单，请检查链接的公开状态或 JSON 文件格式。");
                return;
            }

            var library = _localSongs.Where(song => song.HasAudio && File.Exists(song.Path)).ToArray();
            playlists = await Task.Run(() => ExternalMusic.MatchQqDownloads(playlists, library, FindQqClient()), token);
            token.ThrowIfCancellationRequested();
            if (failed > 0) ShowNotice($"有 {failed} 个项目未能读取，可先导入找到的歌单。");
            if (SelectPlaylists("QQ 音乐", playlists) is not { } selection) return;

            progressStarted = true;
            var prepared = await SaveExternalPlaylists(selection, "正在导入 QQ 音乐", downloadMissing: false, token, importPolicies: true);
            token.ThrowIfCancellationRequested();
            FinishPlaylistImport(selection, prepared);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsImportError(error))
        {
            if (progressStarted) ImportProgress.Fail("无法保存 QQ 音乐歌单，请检查音频保存位置。");
            else ShowNotice("暂时无法导入 QQ 音乐歌单。");
        }
        finally { SetImportBusy(false); }
    }

    private static InstalledMusicApp? FindQqClient() => ExternalMusic.Detect().FirstOrDefault(app => app.Id == "qq");

    private void OnOpenQqPlaylist(object sender, RoutedEventArgs e)
    {
        if (QqMusicPlaylists.Page(_selectedPlaylist) is not { } page) return;
        try { Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { ShowNotice("无法打开 QQ 音乐歌单页。"); }
    }

    private void OnExportQqPlaylist(object sender, RoutedEventArgs e)
    {
        if (_selectedPlaylist is not { } playlist || QqMusicPlaylists.Page(playlist) is null) return;
        var invalid = Path.GetInvalidFileNameChars();
        var name = string.Concat(playlist.Name.Select(character => invalid.Contains(character) ? '_' : character));
        var picker = new SaveFileDialog { Title = "导出 QQ 音乐歌单", DefaultExt = ".json", Filter = "Playlist Out 歌单|*.json", FileName = name };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            QqMusicPlaylists.WriteExport(picker.FileName, playlist);
            ShowNotice("歌单清单已导出。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ShowNotice("无法保存歌单文件。");
        }
    }

    private IReadOnlyList<ExternalPlaylist>? SelectPlaylists(string source, IReadOnlyList<ExternalPlaylist> candidates)
    {
        var picker = new PlaylistImportDialog(source, candidates, _preferences.Animations) { Owner = this };
        if (_preferences.IgnoreSystemScale) picker.UsePhysicalScale(this);
        return picker.ShowDialog() == true ? picker.Selection : null;
    }

    private void FinishPlaylistImport(IReadOnlyList<ExternalPlaylist> selection, IReadOnlyList<ExternalPlaylist> prepared)
    {
        var added = prepared.Select(AddPlaylist).ToArray();
        ShowSection(Section.ImportedPlaylist, added[0]);
        var songs = added.SelectMany(list => list.Songs).Distinct().ToArray();
        var playable = songs.Count(song => song.HasAudio);
        ImportProgress.Finish(playable, songs.Length - playable, ImportedMusicLibrary.CountTracks(selection) - songs.Length);
    }

    private async void OnFillLocalAudio(object sender, RoutedEventArgs e) => await FillLocalAudio();

    private async void OnPickQqAudioFolder(object sender, RoutedEventArgs e)
    {
        if (_importing || !QqMusicPlaylists.IsQqPlaylist(_selectedPlaylist)) return;
        var picker = new OpenFolderDialog { Title = "选择 QQ 音乐下载目录", InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic) };
        if (picker.ShowDialog(this) == true) await FillLocalAudio(picker.FolderName);
    }

    private async Task FillLocalAudio(string? qqFolder = null)
    {
        if (_importing || _selectedPlaylist is not { } playlist) return;
        var qq = QqMusicPlaylists.IsQqPlaylist(playlist);
        if (!qq && !playlist.Id.StartsWith("netease:", StringComparison.Ordinal)) return;
        var source = qq ? "QQ 音乐" : "网易云";

        var progressStarted = false;
        SetImportBusy(true);
        try
        {
            ShowNotice($"正在检查{source}的本地下载…");
            var token = _windowLifetime.Token;
            var before = playlist.Songs.Count(song => File.Exists(song.Path));
            var library = _localSongs.Where(song => song.HasAudio && File.Exists(song.Path)).ToArray();
            var matched = await Task.Run(() => qq ? ExternalMusic.MatchQqDownloads([playlist], library, FindQqClient(), qqFolder)[0]
                : ExternalMusic.MatchNetEaseDownloads(playlist), token);
            token.ThrowIfCancellationRequested();
            if (matched.Songs.Count(song => File.Exists(song.Path)) <= before)
            {
                ShowNotice(qq && qqFolder is null ? "暂未匹配到 QQ 音乐文件，可用「选择音频目录」指定下载位置。"
                    : $"{source}本地下载中暂未匹配到待补曲目，可逐首关联音频。");
                return;
            }

            progressStarted = true;
            var saved = await SaveExternalPlaylists([matched], $"正在补齐{source}本地音源", downloadMissing: false, token);
            var updated = AddPlaylist(saved.Single());
            if (ReferenceEquals(_selectedPlaylist, playlist))
            {
                _selectedPlaylist = updated;
                ImportedLists.SelectedItem = updated;
            }
            if (IsLibrarySection) RefreshList();
            var available = updated.Songs.Count(song => song.HasAudio);
            ImportProgress.FinishLocalFill(Math.Max(0, available - before), updated.Songs.Count - available);
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested)
        {
        }
        catch (Exception error) when (IsImportError(error))
        {
            if (progressStarted) ImportProgress.Fail("无法保存本地音频，请检查音频保存位置后重试。");
            else ShowNotice($"暂时无法读取{source}本地下载。");
        }
        finally
        {
            SetImportBusy(false);
        }
    }

    private async Task AutoFillAudio(Song? requested = null, bool playAfterFill = false, bool appendAfterFill = false,
        bool forceOnline = false)
    {
        if (_importing || (!forceOnline && !_preferences.AutoFillSources && !_preferences.DownloadMissing)) return;
        var requestedRound = _pubgRound;
        var local = _preferences.AutoFillSources || forceOnline;
        var lists = _externalPlaylists.Where(list =>
            (forceOnline ? list.Id.StartsWith("netease:", StringComparison.Ordinal) :
                local || list.Id.StartsWith("netease:", StringComparison.Ordinal)) &&
            list.Songs.Any(song => !song.HasAudio && (requested is null || song == requested))).ToArray();
        if (lists.Length == 0)
        {
            if (forceOnline) ShowNotice("当前歌单里没有待补齐的网易云音源。");
            return;
        }
        var online = forceOnline || (_preferences.DownloadMissing &&
            lists.Any(list => list.Id.StartsWith("netease:", StringComparison.Ordinal)) &&
            (!_autoOnlineChecked || requested?.AudioIssue is AudioIssue.Unknown or AudioIssue.NetworkError));
        if (!local && !online) return;

        var started = false;
        SetImportBusy(true);
        try
        {
            var token = _windowLifetime.Token;
            var library = _localSongs.Where(song => song.HasAudio).ToArray();
            var matches = local ? await Task.Run(() => ExternalMusic.MatchLocalDownloads(lists, library), token) : lists;
            token.ThrowIfCancellationRequested();
            if (!online)
                matches = matches.Where((list, index) => list.Songs.Zip(lists[index].Songs)
                    .Any(pair => pair.First.HasAudio && !pair.Second.HasAudio)).ToArray();
            if (matches.Length == 0) return;

            started = true;
            var before = matches.SelectMany(list => lists.First(item => item.Id == list.Id).Songs)
                .Distinct().Count(song => song.HasAudio);
            var attemptedSession = AuthorizationContents.Session;
            var saved = await SaveExternalPlaylists(matches, "正在自动补齐音源", online, token);
            if (requested is null && online && ReferenceEquals(attemptedSession, AuthorizationContents.Session))
                _autoOnlineChecked = true;
            var visible = _selectedPlaylist?.Id;
            var updated = saved.Select(AddPlaylist).ToArray();
            if (updated.FirstOrDefault(list => list.Id == visible) is { } selected)
            {
                _selectedPlaylist = selected;
                ImportedLists.SelectedItem = selected;
            }
            if (IsLibrarySection) RefreshList();
            var tracks = updated.SelectMany(list => list.Songs).Distinct().ToArray();
            var ready = tracks.Count(song => song.HasAudio);
            ImportProgress.FinishAutoFill(Math.Max(0, ready - before), tracks.Length - ready);

            if (requested is { HasAudio: true } && _visibleRows.FirstOrDefault(row => row.Song == requested) is { } restored)
            {
                // A pending play request from before boarding must not override the game's pause.
                if (appendAfterFill && (_current is not null || requestedRound == _pubgRound)) AppendTrack(restored);
                else if (playAfterFill && requestedRound == _pubgRound) PlayRow(restored);
            }
        }
        catch (OperationCanceledException) when (_windowLifetime.IsCancellationRequested) { }
        catch (Exception error) when (IsImportError(error))
        {
            if (started) ImportProgress.Fail("暂时无法保存自动补齐的音源。");
        }
        finally { SetImportBusy(false); }
    }

    private async Task<IReadOnlyList<ExternalPlaylist>> SaveExternalPlaylists(IReadOnlyList<ExternalPlaylist> selection,
        string heading, bool downloadMissing, CancellationToken token, bool importPolicies = false)
    {
        var preferences = _preferences;
        _notice.Hide();
        ImportProgress.Start(heading, ImportedMusicLibrary.CountTracks(selection), preferences.Animations);
        var progress = new Progress<ImportTrackUpdate>(ImportProgress.Report);
        var storedNames = _externalPlaylists.ToDictionary(playlist => playlist.Id, playlist => playlist.Name);
        var named = selection.Select(playlist => playlist with { Name = storedNames.GetValueOrDefault(playlist.Id, playlist.Name) }).ToArray();
        var prepared = await Task.Run(() => _importedLibrary.Import(
            named, preferences.DownloadFolder, downloadMissing, progress, token,
            importPolicies ? preferences.DownloadFailure : MissingTrackAction.Keep,
            importPolicies ? preferences.NoSource : MissingTrackAction.Keep, () => AuthorizationContents.Session), token);
        token.ThrowIfCancellationRequested();
        return prepared;
    }

    private void SetImportBusy(bool busy)
    {
        _importing = busy;
        NewPlaylistButton.IsEnabled = QqPlaylistLinkButton.IsEnabled = QqPlaylistJsonButton.IsEnabled = InstalledProviders.IsEnabled =
            EmptyImportButton.IsEnabled = FillLocalAudioButton.IsEnabled = QqAudioFolderButton.IsEnabled = PlaylistManageButton.IsEnabled = !busy;
        AuthorizationContents.SetDownloadBusy(busy);
        if (!busy && _retryAfterImport)
        {
            _retryAfterImport = false;
            if (!_windowLifetime.IsCancellationRequested)
                Dispatcher.BeginInvoke(DispatcherPriority.Background, () => _ = AutoFillAudio());
        }
    }

    private ExternalPlaylist AddPlaylist(ExternalPlaylist list)
    {
        var updated = list with { Songs = list.Songs.Select(AddImportedSong).Distinct().ToArray() };
        var existing = _externalPlaylists.FirstOrDefault(item => item.Id == updated.Id);
        if (existing is null) _externalPlaylists.Add(updated);
        else _externalPlaylists[_externalPlaylists.IndexOf(existing)] = updated;
        return updated;
    }

    private void OnLinkTrackAudio(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: TrackRow row })
        {
            TrackList.SelectedItem = row;
            ChooseTrackAudio(row.Song);
        }
    }

    private async void ChooseTrackAudio(Song song)
    {
        if (_importing) return;
        var dialog = new OpenFileDialog
        {
            Title = $"为「{song.Title}」选择音频",
            Filter = $"音频文件|{MusicLibrary.AudioPatterns}",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        SetImportBusy(true);
        try
        {
            var related = _externalPlaylists.Where(list => list.Songs.Contains(song)).ToArray();
            var folder = _preferences.DownloadFolder;
            var linked = await Task.Run(() =>
            {
                var local = MusicLibrary.OpenAudio(dialog.FileName, null, TimeSpan.Zero);
                if (local is null) return null;
                var saved = ImportedMusicLibrary.StoreAudio(song, local, folder);
                SaveAudioInPlaylists(related, song, saved);
                return saved;
            });
            if (linked is null)
            {
                ShowNotice("无法读取所选音频。");
                return;
            }

            AttachAudio(song, linked);
            if (IsLibrarySection) RefreshList();
            ShowNotice("音频已关联，双击曲目即可播放。");
        }
        catch (Exception error) when (IsImportError(error))
        {
            ShowNotice("无法保存所选音频，请检查文件和音频保存位置。");
        }
        finally
        {
            SetImportBusy(false);
        }
    }

    private async void ChooseTrackLyrics(Song song)
    {
        var dialog = new OpenFileDialog
        {
            Title = $"为「{song.Title}」选择歌词",
            Filter = "LRC 歌词|*.lrc",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var path = dialog.FileName;
            if (!await Task.Run(() => LyricLibrary.Link(song, path)))
            {
                ShowNotice("所选文件没有可读取的歌词。");
                return;
            }
            if (_current == song && _player is { } player) ReadPlaybackDetails(song, player);
            ShowNotice("歌词已关联。");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ShowNotice("无法保存歌词，请检查文件和曲库目录。");
        }
    }

    private static bool IsImportError(Exception error) => error is IOException or UnauthorizedAccessException or
        SqliteException or InvalidOperationException or ArgumentException or NotSupportedException or
        System.Security.Cryptography.CryptographicException or System.Runtime.InteropServices.COMException;

    private Song AddImportedSong(Song incoming)
    {
        var key = ExternalMusic.SongKey(incoming.Title, incoming.Artist);
        var shared = incoming.ExternalId is { } source ? _songsByProvider.GetValueOrDefault(source) : null;
        if (shared is null && incoming.ExternalId is null && incoming.HasAudio)
            shared = _songsByPath.GetValueOrDefault(incoming.Path);
        if (shared is null && incoming.Artist != "未知歌手" && _songsByName.TryGetValue(key, out var named) &&
            (incoming.ExternalId is null || named.ExternalId is null) && (!incoming.HasAudio || !named.HasAudio))
            shared = named;
        if (shared is null)
        {
            shared = incoming;
            _localSongs.Add(shared);
        }
        else if (incoming.HasAudio && (!shared.HasAudio || !File.Exists(shared.Path)))
        {
            AttachAudio(shared, incoming);
        }
        else if (!shared.HasAudio)
        {
            shared.AudioIssue = incoming.AudioIssue;
        }
        if (!string.IsNullOrWhiteSpace(incoming.CoverUrl) && incoming.CoverUrl != shared.CoverUrl)
        {
            shared.CoverUrl = incoming.CoverUrl;
            _covers.Remove(shared);
            _coverLoads.Remove(shared);
        }

        _songsByName[key] = shared;
        if (shared.HasAudio) _songsByPath.TryAdd(shared.Path, shared);
        if (incoming.ExternalId is { } id) _songsByProvider[id] = shared;
        return shared;
    }

    private void AttachAudio(Song song, Song audio)
    {
        if (_songsByPath.GetValueOrDefault(song.Path) == song) _songsByPath.Remove(song.Path);
        song.AttachAudio(audio.Path);
        if (audio.Duration > TimeSpan.Zero) song.Duration = audio.Duration;
        _songsByPath.TryAdd(song.Path, song);
        _covers.Remove(song);
        _coverLoads.Remove(song);
        if (_favorites.Contains(song)) QueueFavoritesSave();
    }

    private void TransitionToSong(Song song, bool reveal, bool fromEnd = false)
    {
        CancelOnlinePlayback();
        _pubgPausedSong = null;
        if (_ready && _audible && _preferences.FadeMusic && !fromEnd)
            FadeTo(0, () => OpenSong(song, autoPlay: true, reveal));
        else OpenSong(song, autoPlay: true, reveal);
    }

    private void OpenSong(Song song, bool autoPlay, bool reveal = false, TimeSpan resume = default, bool useAudioOptions = true)
    {
        CancelOnlinePlayback();
        var firstSong = _current is null;
        var artworkVersion = ++_artworkVersion;
        SavePlayback();
        _fadeClock.Stop();
        _fadeFinished = null;
        _audible = false;
        _gain = _preferences.FadeMusic ? 0 : 1;
        _detailsRequest?.Cancel();
        _player?.Close();
        _player = null;
        if (_current is { StreamUri: not null } previous && !ReferenceEquals(previous, song))
        {
            _covers.Remove(previous);
            _coverLoads.Remove(previous);
        }
        _current = song;
        _openedAudioPath = song.Path;
        _resumeAt = resume;
        _ready = false;
        _pointerSlider = null;
        _shouldPlay = autoPlay;
        _revealWhenPlaying = autoPlay && reveal;
        UpdatePlaybackActivity();
        SetSeekDuration(song.Duration, canSeek: false);
        NowTitle.Text = song.Title;
        NowArtist.Text = song.Artist;
        PlaybackHeading.Text = song.Title;
        OpenPlaybackButton.IsEnabled = PlayPauseButton.IsEnabled = true;
        PreviousButton.IsEnabled = NextButton.IsEnabled = true;
        Stage.SetSong(song);
        var cached = _covers.TryGetValue(song, out var cover);
        if (cached || firstSong) PresentArtwork(cover);
        var artwork = ShowSongCover(song);
        if (!cached && !firstSong && !artwork.IsCompleted) _ = PresentFallbackIfArtworkIsSlow(artwork, artworkVersion);
        Stage.SetQueueSelection(song);
        SetProgress(0, immediateLyrics: true);
        _notice.Hide();
        foreach (var row in _visibleRows)
        {
            row.IsCurrent = row.Song == song;
        }

        UpdatePlaybackButton();
        if (song.StreamUri is null && !File.Exists(song.Path))
        {
            PlaybackFailed("找不到这首歌的音频文件");
            return;
        }

        var player = new PlaybackAudio(_preferences.StereoEffect && useAudioOptions, Dispatcher,
            useAudioOptions ? _preferences.OutputDeviceId : "", useAudioOptions ? _preferences.EqualizerProfile : null);
        _player = player;
        ApplyAudioGain();
        player.MediaOpened += OnMediaOpened;
        player.MediaEnded += OnMediaEnded;
        player.MediaFailed += OnMediaFailed;
        if (song.StreamUri is { } stream)
        {
            ShowNotice("正在缓冲网络音频…");
            player.OpenRemote(stream);
        }
        else player.Open(song.Path);
        if (ReferenceEquals(_player, player)) ReadPlaybackDetails(song, player);
    }

    private void ReadPlaybackDetails(Song song, PlaybackAudio player)
    {
        _detailsRequest?.Cancel();
        var request = new CancellationTokenSource();
        _detailsRequest = request;
        _ = LoadPlaybackDetails(song, player, request);
    }

    private async Task LoadPlaybackDetails(Song song, PlaybackAudio player, CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            var details = song.StreamUri is null
                ? await Task.Run(() => PlaybackDetails.Read(song.Path, LyricLibrary.ManualPath(song)), token)
                : await Task.Run(() => new PlaybackDetails(null, [], []).WithLyrics(LyricLibrary.ReadFile(LyricLibrary.ManualPath(song))), token);
            if (player.RemoteDetails is { } remote && await remote.WaitAsync(token) is { } tagged)
            {
                details = details.HasLyrics || details.IsInstrumental
                    ? details with { Cover = tagged.Cover, Composer = tagged.Composer ?? details.Composer }
                    : tagged;
            }
            if (player != _player || token.IsCancellationRequested) return;
            SetPlaybackHeading(song, details.Composer);
            if (details.Cover is { } embedded && _covers.GetValueOrDefault(song) is null)
            {
                _coverLoads.Remove(song);
                _covers[song] = embedded;
                _ = ShowSongCover(song);
            }
            if (details.HasLyrics || details.IsInstrumental || !_preferences.ShowLyrics)
            {
                Stage.SetLyrics(details);
                return;
            }

            Stage.SetLyrics(null);
            var online = await LyricLibrary.ReadOnline(song, token);
            if (player == _player && !token.IsCancellationRequested)
            {
                details = details.WithLyrics(online.Text);
                SetPlaybackHeading(song, details.Composer);
                Stage.SetLyrics(song.IsPreview ? details.AsPreviewReference() : details, online.Notice, song.IsPreview);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (_detailsRequest == request) _detailsRequest = null;
            request.Dispose();
        }
    }

    private void SetPlaybackHeading(Song song, string? composer) =>
        PlaybackHeading.Text = string.IsNullOrWhiteSpace(composer) ? song.Title : $"{song.Title} - {composer}";

    private void SetSeekDuration(TimeSpan duration, bool canSeek)
    {
        _settingProgress = true;
        SeekSlider.Maximum = Stage.SeekSlider.Maximum = Math.Max(1, duration.TotalSeconds);
        SeekSlider.IsEnabled = Stage.SeekSlider.IsEnabled = canSeek && duration > TimeSpan.Zero;
        DurationText.Text = Stage.DurationText.Text = duration > TimeSpan.Zero ? Song.FormatTime(duration) : "--:--";
        _settingProgress = false;
    }

    private void OnMediaOpened(object? sender, EventArgs e)
    {
        if (sender is not PlaybackAudio player || player != _player || _current is null)
        {
            return;
        }

        _ready = true;
        if (_current.StreamQuality is { } quality) ShowNotice($"当前音源 · {quality}");
        else if (_current.StreamUri is not null) _notice.Hide();
        if (player.Duration > TimeSpan.Zero)
        {
            _current.Duration = player.Duration;
            SetSeekDuration(_current.Duration, canSeek: true);
            foreach (var row in _visibleRows.Where(row => row.Song == _current))
            {
                row.NotifyDuration();
            }
        }
        if (_resumeAt > TimeSpan.Zero)
        {
            var resume = Math.Clamp(_resumeAt.TotalSeconds, 0, Math.Max(0, _current.Duration.TotalSeconds - 0.15));
            _resumeAt = TimeSpan.Zero;
            Seek(resume);
        }

        SetPlayback(_shouldPlay);
    }

    private void OnMediaEnded(object? sender, EventArgs e)
    {
        if (sender != _player) return;

        // The track may finish during the fade-out. Prepare the next track silently.
        var pausedForMatch = _pubgPausedSong is not null;
        _audible = false;
        if (_queue.Mode == PlaybackMode.RepeatOne ||
            (_queue.Mode == PlaybackMode.RepeatPlaylist && _queue.Songs.Count == 1))
        {
            Seek(0);
            SetPlayback(!pausedForMatch);
        }
        else if (pausedForMatch && _queue.Move(_current, 1, automatic: true) is { } next)
        {
            _pubgPausedSong = next;
            OpenSong(next, autoPlay: false);
        }
        else if (pausedForMatch || !MoveTrack(1, automatic: true))
        {
            _pubgPausedSong = null;
            SetPlayback(false);
            Seek(0);
        }
    }

    private void OnMediaFailed(PlaybackAudio sender, Exception error)
    {
        if (sender == _player)
        {
            if (_player is { HasCustomOutput: true } && _current is { } song)
            {
                var position = _ready ? _player.Position : _resumeAt;
                var message = _player.DeviceId.Length > 0 ? "所选播放设备暂不可用，已切回系统默认设备。" :
                    "当前音效暂不可用，已切回普通播放。";
                OpenSong(song, _shouldPlay, _revealWhenPlaying, position, useAudioOptions: false);
                ShowNotice(message);
                return;
            }
            PlaybackFailed(_current?.StreamUri is null ? "无法播放这首歌，请检查文件格式或文件是否完整" :
                "音源暂时无法在线播放，可以重试或打开来源页。");
        }
    }

    private void PlaybackFailed(string message)
    {
        _pubgPausedSong = null;
        _ready = false;
        _shouldPlay = false;
        _audible = false;
        _fadeClock.Stop();
        _fadeFinished = null;
        UpdatePlaybackActivity();
        _player?.Close();
        _player = null;
        SetSeekDuration(_current?.Duration ?? TimeSpan.Zero, canSeek: false);
        _revealWhenPlaying = false;
        Stage.PlaybackError.Text = message;
        Stage.PlaybackError.Visibility = Visibility.Visible;
        UpdatePlaybackButton();
        ShowNotice(message);
    }

    private void ShowNotice(string message) => _notice.Show(message, _preferences.Animations);

    private void OnPubgMatchChanged(bool inMatch)
    {
        if (inMatch)
        {
            _pubgRound++;
            CancelOnlinePlayback();
            if (!_shouldPlay || _current is not { } song) return;
            _pubgPausedSong = song;
            SetPlayback(false);
            return;
        }

        if (_pubgPausedSong is { } paused && ReferenceEquals(_current, paused) && _player is not null)
            SetPlayback(true);
    }

    private void SetPlayback(bool playing, bool reveal = false)
    {
        var forMatch = _pubgPausedSong is not null;
        // Keep the resume intent until a buffering player is ready to start its fade.
        if (playing && _ready) _pubgPausedSong = null;
        _shouldPlay = playing;
        _revealWhenPlaying = playing && (reveal || _revealWhenPlaying);
        if (_ready)
        {
            _fadeClock.Stop();
            _fadeFinished = null;
            if (playing)
            {
                if (forMatch && !_audible)
                {
                    _gain = 0;
                    ApplyAudioGain();
                }
                _player!.Play();
                if (_player is null || !_ready) return;
                _audible = true;
                UpdatePlaybackActivity();
                if (forMatch || _preferences.FadeMusic) FadeTo(1, forMatch: forMatch);
                else
                {
                    _gain = 1;
                    ApplyAudioGain();
                }
                if (_revealWhenPlaying)
                {
                    _revealWhenPlaying = false;
                    ShowPlaybackPage();
                }
            }
            else
            {
                if (_audible && (forMatch || _preferences.FadeMusic)) FadeTo(0, PauseAudio, forMatch);
                else PauseAudio();
            }
        }

        UpdatePlaybackButton();
    }

    private void PauseAudio()
    {
        _player?.Pause();
        _audible = false;
        UpdatePlaybackActivity();
        SavePlayback();
    }

    private void FadeTo(double gain, Action? finished = null, bool forMatch = false)
    {
        _pubgFade = forMatch;
        _fadeFrom = _gain;
        _fadeTo = gain;
        _fadeFinished = finished;
        _fadeStart = Stopwatch.GetTimestamp();
        _fadeClock.Start();
    }

    private void AdvanceFade()
    {
        var elapsed = Stopwatch.GetElapsedTime(_fadeStart).TotalMilliseconds;
        var duration = _pubgFade ? (_fadeTo == 0 ? 800 : 1200) : 300;
        var fraction = Math.Clamp(elapsed / duration, 0, 1);
        var progress = _pubgFade ? fraction * fraction * (3 - 2 * fraction) : fraction;
        _gain = _fadeFrom + (_fadeTo - _fadeFrom) * progress;
        ApplyAudioGain();
        if (fraction < 1) return;
        _fadeClock.Stop();
        var finished = _fadeFinished;
        _fadeFinished = null;
        finished?.Invoke();
    }

    private void ApplyAudioGain()
    {
        if (_player is not { } output) return;
        var volume = _systemVolumeActive ? 1 : _localVolume / 100;
        var tail = 1d;
        if (_preferences.FadeMusic && _audible && _ready && output.Duration > TimeSpan.Zero)
            tail = Math.Clamp((output.Duration - output.Position).TotalMilliseconds / 320, 0, 1);
        var balance = _preferences.FollowSystemVolume ? 1 : _adaptiveVolume.Gain;
        output.Volume = volume * Math.Min(_gain, tail) * balance;
    }

    private void UpdatePlaybackActivity()
    {
        _adaptiveVolume.SetActive(_ready && _audible && _preferences.AdaptiveVolumeBalance && !_preferences.FollowSystemVolume);
        var status = _ready && _current is { } song
            ? _audible ? $"Otobiyori - 正在播放:{song.Title} - {song.Artist}" : "Otobiyori - 已暂停"
            : "Otobiyori - 未在播放";
        if (Title != status)
        {
            Title = status;
            PlaybackStatusChanged?.Invoke(status);
        }
        UpdateElapsedClock();
        Stage.SetCoverPlaying(_ready && _audible);
        var block = _preferences.PreventSleep && _audible;
        if (block == _sleepBlocked) return;
        _sleepBlocked = block;
        DesktopPlayback.PreventSleep(block);
    }

    private void SavePlayback()
    {
        if (!_preferences.RememberPosition || !_ready || _current is not { HasAudio: true } song || _player is not { } player)
            return;
        new PlaybackBookmark(song.Title, song.Artist, song.Path, song.ExternalId, song.Duration,
            player.Position.TotalSeconds, song.CoverUrl).Save();
    }

    private void RestorePlayback()
    {
        if (!_preferences.RememberPosition || PlaybackBookmark.Read() is not { } bookmark) return;
        var song = bookmark.ExternalId is { } id ? _songsByProvider.GetValueOrDefault(id) : _songsByPath.GetValueOrDefault(bookmark.Path);
        if (song?.HasAudio != true && File.Exists(bookmark.Path))
            song = AddImportedSong(new Song(bookmark.Title, bookmark.Artist, bookmark.Path, bookmark.Duration,
                bookmark.ExternalId, coverUrl: bookmark.CoverUrl));
        if (song?.HasAudio != true || !File.Exists(song.Path)) return;
        var playlist = _externalPlaylists.FirstOrDefault(list => list.Songs.Contains(song));
        var queue = (playlist?.Songs ?? _localSongs).Where(track => track.HasAudio).ToArray();
        _queue.Replace(playlist?.Name ?? "我的歌单", queue, song);
        Stage.SetQueue(_queue, song);
        var position = double.IsFinite(bookmark.Seconds) ? Math.Clamp(bookmark.Seconds, 0, TimeSpan.MaxValue.TotalSeconds / 2) : 0;
        OpenSong(song, autoPlay: false, resume: TimeSpan.FromSeconds(position));
        RefreshList();
    }

    private void UpdatePlaybackButton()
    {
        PlayPauseGlyph.Data = Stage.PlayPauseGlyph.Data = (Geometry)FindResource(_shouldPlay ? "IconTransportPause" : "IconTransportPlay");
        AutomationProperties.SetName(PlayPauseButton, _shouldPlay ? "暂停" : "播放");
        AutomationProperties.SetName(Stage.PlayPauseButton, _shouldPlay ? "暂停" : "播放");
        foreach (var row in _visibleRows)
        {
            row.IsPlaying = row.IsCurrent && _shouldPlay;
        }
    }

    private void OnPlayPause(object sender, RoutedEventArgs e) => TogglePlayback();

    private void TogglePlayback(bool reveal = true)
    {
        if (_current is null)
        {
            return;
        }

        if (_player is null)
        {
            OpenSong(_current, autoPlay: true, reveal);
        }
        else
        {
            if (_shouldPlay) _pubgPausedSong = null;
            SetPlayback(!_shouldPlay, reveal);
        }

        PageMotion.PulsePlayButton(PlayPauseButton, PlayPauseGlyph, _preferences.Animations);
        PageMotion.PulsePlayButton(Stage.PlayPauseButton, Stage.PlayPauseGlyph, _preferences.Animations);
    }

    private void OnPrevious(object sender, RoutedEventArgs e) => MoveTrack(-1, reveal: true);
    private void OnNext(object sender, RoutedEventArgs e) => MoveTrack(1, reveal: true);

    internal bool CanSkipTrackFromTray(int step) => _queue.CanSwitchTrack(step);
    internal void SkipTrackFromTray(int step) => MoveTrack(step);
    internal bool CanTogglePlaybackFromTray => _current is { HasAudio: true } or { StreamUri: not null };
    internal bool IsPlayingFromTray => _shouldPlay;
    internal void TogglePlaybackFromTray() => TogglePlayback(reveal: false);

    private void OnCyclePlaybackMode(object sender, RoutedEventArgs e)
    {
        _queue.CycleMode(_current);
        Stage.SetPlaybackMode(_queue.Mode);
    }

    private bool MoveTrack(int step, bool reveal = false, bool automatic = false)
    {
        var next = _queue.Move(_current, step, automatic);
        if (next is null)
        {
            return false;
        }

        TransitionToSong(next, reveal, fromEnd: automatic);
        return true;
    }

    private void OnShowNowPlaying(object sender, RoutedEventArgs e) => ShowPlaybackPage();

    private void ShowPlaybackPage()
    {
        if (_current is null || Stage.IsVisible)
        {
            return;
        }

        Point? coverOrigin = MiniArtwork.IsVisible
            ? MiniArtwork.TranslatePoint(new Point(MiniArtwork.ActualWidth / 2, MiniArtwork.ActualHeight / 2), WindowSurface)
            : null;
        LibraryPage.Visibility = Visibility.Collapsed;
        AppTitle.Visibility = Visibility.Collapsed;
        PlaybackHeading.Visibility = Visibility.Visible;
        BackButton.Visibility = Visibility.Visible;
        Stage.Visibility = Visibility.Visible;
        Stage.StartEntrance(WindowSurface, coverOrigin);
        Stage.SetLyricPosition(_ready ? _player!.Position.TotalSeconds : 0, immediate: true);
        Stage.Focus();
    }

    private void OnReturn(object sender, RoutedEventArgs e) => ReturnToLibrary();

    private void ReturnToLibrary()
    {
        _revealWhenPlaying = false;
        Stage.CloseQueue();
        if (_pointerSlider is { } slider)
        {
            CompleteSeek(slider);
        }

        Stage.Visibility = Visibility.Collapsed;
        Stage.StopEntrance();
        BackButton.Visibility = Visibility.Collapsed;
        PlaybackHeading.Visibility = Visibility.Collapsed;
        AppTitle.Visibility = Visibility.Visible;
        LibraryPage.Visibility = Visibility.Visible;
        AnimateCurrentPage();
        OpenPlaybackButton.Focus();
    }

    private void SetProgress(double seconds, bool immediateLyrics = false)
    {
        _settingProgress = true;
        SeekSlider.Value = Stage.SeekSlider.Value = Math.Clamp(seconds, 0, SeekSlider.Maximum);
        _settingProgress = false;
        var immediate = immediateLyrics || !_audible;
        Stage.ShowProgress(seconds, animate: !immediate, immediate: immediate);
        if (immediate) SetElapsed(seconds, animate: false);
        if (immediateLyrics) ScheduleElapsed(seconds);
        Stage.SetLyricPosition(seconds, immediateLyrics);
    }

    private void UpdateElapsedClock()
    {
        if (!_ready || _pointerSlider is not null || _player is not { } player)
        {
            _elapsedClock.Stop();
            return;
        }

        var seconds = player.Position.TotalSeconds;
        SetElapsed(seconds, animate: _audible);
        ScheduleElapsed(seconds);
    }

    private void ScheduleElapsed(double seconds)
    {
        _elapsedClock.Stop();
        if (!CanPresent || !_ready || !_audible || _pointerSlider is not null) return;

        var untilNextSecond = 1 - (seconds - Math.Floor(seconds));
        _elapsedClock.Interval = TimeSpan.FromMilliseconds(Math.Max(8, Math.Ceiling(untilNextSecond * 1000)));
        _elapsedClock.Start();
    }

    private void SetElapsed(double seconds, bool animate)
    {
        var wholeSecond = (long)Math.Max(0, seconds);
        if (_shownElapsedSeconds == wholeSecond || (animate && wholeSecond < _shownElapsedSeconds)) return;

        var roll = animate && wholeSecond == _shownElapsedSeconds + 1;
        _shownElapsedSeconds = wholeSecond;
        var time = Song.FormatTime(TimeSpan.FromSeconds(wholeSecond));
        ElapsedText.Text = time;
        Stage.ShowElapsed(time, roll);
    }

    private void WireSeekSlider(Slider slider)
    {
        slider.PreviewMouseLeftButtonDown += OnSeekStarted;
        slider.PreviewMouseLeftButtonUp += OnSeekEnded;
        slider.LostMouseCapture += OnSeekCaptureLost;
        slider.ValueChanged += OnSeekChanged;
    }

    private void OnSeekStarted(object sender, MouseButtonEventArgs e)
    {
        _pointerSlider = (Slider)sender;
        _elapsedClock.Stop();
    }
    private void OnSeekEnded(object sender, MouseButtonEventArgs e) => CompleteSeek((Slider)sender);
    private void OnSeekCaptureLost(object sender, MouseEventArgs e)
    {
        if (Mouse.LeftButton == MouseButtonState.Released)
        {
            CompleteSeek((Slider)sender);
        }
    }

    private void CompleteSeek(Slider slider)
    {
        if (_pointerSlider == slider)
        {
            _pointerSlider = null;
            Seek(slider.Value);
        }
    }

    private void OnSeekChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        // The animated rail has its own RangeBase value change, routed through the seek slider.
        if (ReferenceEquals(e.OriginalSource, sender) && !_settingProgress && _ready)
        {
            if (_pointerSlider == sender)
            {
                SetElapsed(e.NewValue, animate: false);
                Stage.ShowProgress(e.NewValue, animate: false, immediate: true);
                Stage.SetLyricPosition(e.NewValue, immediate: true);
            }
            else
            {
                Seek(e.NewValue);
            }
        }
    }

    private void Seek(double seconds)
    {
        if (_ready)
        {
            _player!.Position = TimeSpan.FromSeconds(seconds);
            SetProgress(seconds, immediateLyrics: true);
        }
    }

    private void OnVolumeChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_settingVolume || !ReferenceEquals(e.OriginalSource, sender))
        {
            return;
        }

        if (_systemVolumeActive)
        {
            _systemVolume.SetVolume(e.NewValue);
            if (e.NewValue > 0 && _systemMuted) _systemVolume.SetMute(false);
            RefreshSystemVolume();
            return;
        }
        _localVolume = Math.Round(e.NewValue, MidpointRounding.AwayFromZero);
        _preferences = SettingsContents.RememberVolume((int)_localVolume);
        ShowVolume(_localVolume, muted: _localVolume == 0);
        ApplyAudioGain();
    }

    private void RefreshSystemVolume()
    {
        var native = _systemVolume.Read(_player?.DeviceId ?? _preferences.OutputDeviceId);
        _systemVolumeActive = native.HasValue;
        _systemMuted = native?.Muted == true;
        var value = native?.Volume ?? _localVolume;
        ShowVolume(value, _systemMuted || value == 0);
        ApplyAudioGain();
    }

    private void ShowVolume(double value, bool muted)
    {
        _settingVolume = true;
        VolumeSlider.Value = Stage.VolumeSlider.Value = value;
        _settingVolume = false;
        MuteButton.Content = Stage.MuteButton.Content = muted ? "\uE74F" : "\uE767";
        AutomationProperties.SetName(MuteButton, muted ? "取消静音" : "静音");
        AutomationProperties.SetName(Stage.MuteButton, muted ? "取消静音" : "静音");
    }

    private void OnMute(object sender, RoutedEventArgs e)
    {
        if (_systemVolumeActive)
        {
            _systemVolume.SetMute(!_systemMuted);
            RefreshSystemVolume();
            return;
        }
        VolumeSlider.Value = _localVolume > 0 ? 0 : _preferences.LastAudibleVolume;
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Tab)
        {
            e.Handled = true;
            return;
        }

        EndEntrance();
        if (e.Key == Key.Escape && Stage.IsVisible)
        {
            if (!Stage.CloseQueue())
            {
                ReturnToLibrary();
            }

            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.F)
        {
            if (Stage.IsVisible)
            {
                ReturnToLibrary();
            }

            if (!IsLibrarySection) ShowSection(Section.OnlineSearch);
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
        }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.D && _current is not null)
        {
            ToggleFavorite(_current);
            e.Handled = true;
        }
        else if (e.Key == Key.Space && Keyboard.FocusedElement is not (TextBox or ButtonBase or Slider))
        {
            TogglePlayback();
            e.Handled = true;
        }
    }

    private sealed record LobbyPlaylist(string Name, int Count, Section Target, ExternalPlaylist? Playlist, PlaylistCoverView? Cover = null);

    private sealed class TrackRow(Song song, int number, ImageSource cover) : INotifyPropertyChanged
    {
        private bool _isCurrent;
        private bool _isPlaying;
        private bool _isFavorite;

        public Song Song { get; } = song;
        public int DisplayNumber { get; } = number;
        public string Title => Song.Title;
        public string Artist => Song.Artist;
        public string DurationText => Song.DurationText;
        public bool HasAudio => Song.HasAudio;
        public bool CanRemoveFromPlaylist { get; init; }
        public string AudioStatus => HasAudio ? "" : Song.AudioIssue.Describe();
        public ImageSource Cover { get; private set; } = cover;

        internal void SetCover(ImageSource artwork)
        {
            if (Cover == artwork) return;
            Cover = artwork;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Cover)));
        }

        public bool IsCurrent
        {
            get => _isCurrent;
            set
            {
                if (_isCurrent != value)
                {
                    _isCurrent = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsCurrent)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public void NotifyDuration() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DurationText)));

        public bool IsPlaying
        {
            get => _isPlaying;
            set
            {
                if (_isPlaying != value)
                {
                    _isPlaying = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPlaying)));
                }
            }
        }

        public bool IsFavorite
        {
            get => _isFavorite;
            set
            {
                if (_isFavorite == value) return;
                _isFavorite = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
            }
        }
    }
}
