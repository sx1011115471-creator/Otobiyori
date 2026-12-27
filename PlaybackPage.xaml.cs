// BY @YUZUCREATION
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Otobiyori;

public partial class PlaybackPage : UserControl
{
    private IReadOnlyList<LyricCue> _cues = [];
    private LyricLine[] _lines = [];
    private int _active = -1;
    private int _plainFocus = -1;
    private int _lyricCenter = -1;
    private double _position;
    private bool _updatingQueue;
    private bool _roundCover = true;
    private readonly BitmapCache _recordCache = new(1.5);
    private bool _coverPlaying;
    private bool _presentationEnabled;
    private bool _recordTurning;
    private bool _flying;
    private bool _coverPending;
    private ImageSource? _pendingCover;
    private int _flightVersion;
    private string _coverPath = "";
    private CoverPulse? _pulse;
    private CancellationTokenSource? _pulseRequest;

    internal event Action<Song>? QueueSongChosen;
    internal event Action? LyricsLinkRequested;
    internal event Action<TimeSpan>? LyricSeekRequested;
    private bool _motionEnabled = true;
    internal bool MotionEnabled
    {
        get => _motionEnabled;
        set
        {
            _motionEnabled = value;
            PageMotion.SetEnabled(LyricsScroll, value && SystemParameters.ClientAreaAnimation);
            UpdateCoverMotion();
        }
    }

    public PlaybackPage()
    {
        InitializeComponent();
        CoverFaces.CacheMode = _recordCache;
        SetCover(null);
        PageMotion.SetEnabled(LyricsScroll, SystemParameters.ClientAreaAnimation);
        LyricsScroll.OffsetRequested += FocusPlainLyrics;
        IsVisibleChanged += (_, _) => UpdateCoverMotion();
        Unloaded += (_, _) => _pulseRequest?.Cancel();
    }

    internal void StartEntrance(FrameworkElement windowSurface, Point? coverOrigin)
    {
        const int handoff = CoverFlight.Duration + 120;
        StopEntrance();
        if (!CanAnimateCover) return;

        CoverFlightViewport.Visibility = Visibility.Visible;
        UpdateLayout();
        if (CoverFlightViewport.ActualWidth <= 0 || CoverSurface.ActualWidth <= 0)
        {
            StopEntrance();
            return;
        }

        _flying = true;
        UpdateCoverMotion();
        var origin = coverOrigin is { } point ? windowSurface.TranslatePoint(point, CoverFlightViewport)
            : new Point(36, CoverFlightViewport.ActualHeight - 12);
        origin.Y = Math.Min(origin.Y, CoverFlightViewport.ActualHeight - 15);
        var landing = CoverSurface.TranslatePoint(new Point(CoverSurface.ActualWidth / 2, CoverSurface.ActualHeight / 2), CoverFlightViewport);
        var left = CoverSurface.TranslatePoint(new Point(), CoverFlightViewport);
        var right = CoverSurface.TranslatePoint(new Point(CoverSurface.ActualWidth, 0), CoverFlightViewport);
        var image = new ImageBrush(CoverFaces.Image ?? ArtworkLibrary.Default) { Stretch = Stretch.UniformToFill };
        CoverFlight.Start(CoverFlightViewport, image, _roundCover, origin, landing, 46, (right - left).Length,
            _roundCover ? RecordRotation.Angle : 0);

        var flight = _flightVersion;
        var opacity = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0.64, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        opacity.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(130))));
        opacity.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(CoverFlight.Duration + 48))));
        opacity.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(handoff))));
        opacity.Completed += (_, _) =>
        {
            if (flight == _flightVersion) StopEntrance();
        };
        CoverFlightViewport.BeginAnimation(OpacityProperty, opacity);
        CoverFlight.Motion(CoverCard, OpacityProperty, (0, 0), (CoverFlight.Duration, 0), (CoverFlight.Duration + 48, 1));
        CoverFlight.Motion(CoverEffects, OpacityProperty, (0, 0), (CoverFlight.Duration, 0), (handoff, 1));
        CoverFlight.Motion(LyricsPanel, OpacityProperty, (0, 0), (170, 0), (675, 1));
        CoverFlight.Motion(LyricsArrival, TranslateTransform.XProperty, (0, 55), (170, 55), (690, 0));
        CoverFlight.Motion(LyricsArrival, TranslateTransform.YProperty, (0, 13), (170, 13), (690, 0));
    }

    internal void StopEntrance()
    {
        _flightVersion++;
        _flying = false;
        CoverFlightViewport.BeginAnimation(OpacityProperty, null);
        CoverFlightViewport.Visibility = Visibility.Collapsed;
        CoverFlightViewport.Children.Clear();
        CoverCard.BeginAnimation(OpacityProperty, null);
        CoverEffects.BeginAnimation(OpacityProperty, null);
        LyricsPanel.BeginAnimation(OpacityProperty, null);
        LyricsArrival.BeginAnimation(TranslateTransform.XProperty, null);
        LyricsArrival.BeginAnimation(TranslateTransform.YProperty, null);
        if (_coverPending)
        {
            _coverPending = false;
            SetCover(_pendingCover);
            _pendingCover = null;
        }
        UpdateCoverMotion();
    }

    internal void SetSong(Song song)
    {
        _pulseRequest?.Cancel();
        _pulseRequest = null;
        _pulse = null;
        _coverPath = song.Path;
        CoverEffects.UsePulse(null);
        PlaybackError.Visibility = Visibility.Collapsed;
        _position = 0;
        EmptyHint.Text = song.StreamUri is not null ? "可以为这首歌关联 .lrc 歌词文件" : "把同名 .lrc 文件放在音频旁即可显示歌词";
        SetLyrics(null);
        UpdateCoverMotion();
    }

    internal void SetCover(ImageSource? cover)
    {
        if (_flying)
        {
            _pendingCover = cover;
            _coverPending = true;
            return;
        }

        var duration = _roundCover ? 740 : 460;
        CoverFaces.Show(cover ?? ArtworkLibrary.Default, CanAnimateCover,
            _roundCover ? ArtworkMotion.Record : ArtworkMotion.Sleeve, duration);
        CoverBackdrop.Show(cover, CanAnimateCover, milliseconds: duration);
    }

    internal void SetCoverStyle(bool round)
    {
        if (_roundCover == round) return;
        _roundCover = round;
        CoverFaces.CacheMode = round ? _recordCache : null;
        CoverCard.CornerRadius = new CornerRadius(round ? 163 : 18);
        CoverEffects.Round = round;
        ClipCover(CoverSurface.RenderSize);
        if (!round)
        {
            StopRecordRotation();
            RecordRotation.Angle = 0;
        }
        UpdateCoverMotion();
    }

    private void OnCoverSizeChanged(object sender, SizeChangedEventArgs e) => ClipCover(e.NewSize);

    private void ClipCover(Size size) =>
        CoverSurface.Clip = _roundCover
            ? new EllipseGeometry(new Point(size.Width / 2, size.Height / 2), size.Width / 2, size.Height / 2)
            : new RectangleGeometry(new Rect(size), 17, 17);

    internal void SetCoverPlaying(bool playing)
    {
        _coverPlaying = playing;
        UpdateCoverMotion();
    }

    internal void SetWindowMoving(bool moving) => CoverEffects.WindowMoving = moving;
    internal void SetWindowForeground(bool foreground) => CoverEffects.WindowForeground = foreground;

    internal void SetPresentationEnabled(bool enabled)
    {
        if (_presentationEnabled == enabled) return;
        _presentationEnabled = enabled;
        if (!enabled && _flying) StopEntrance();
        else UpdateCoverMotion();
    }

    private bool CanAnimateCover => _presentationEnabled && IsVisible && MotionEnabled && SystemParameters.ClientAreaAnimation;

    internal void ShowProgress(double seconds, bool animate, bool immediate)
    {
        animate &= IsVisible && SystemParameters.ClientAreaAnimation;
        SeekSlider.ShowPosition(seconds, animate);
        CoverEffects.SetPosition(seconds, immediate);
    }

    internal void ShowElapsed(string time, bool animate) =>
        ElapsedText.Show(time, animate && IsVisible && SystemParameters.ClientAreaAnimation);

    private void UpdateCoverMotion()
    {
        var moving = CanAnimateCover && _coverPlaying && !_flying;
        if (moving && _roundCover && !_recordTurning)
        {
            var angle = RecordRotation.Angle;
            RecordRotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(angle, angle + 360, TimeSpan.FromSeconds(23)) { RepeatBehavior = RepeatBehavior.Forever });
            _recordTurning = true;
        }
        else if (!moving || !_roundCover) StopRecordRotation();

        CoverEffects.SetPlaying(moving);
        if (!CanAnimateCover) _pulseRequest?.Cancel();
        else if (_pulse is null && _pulseRequest is null && File.Exists(_coverPath))
            _ = LoadPulseAsync(_coverPath);
    }

    private void StopRecordRotation()
    {
        if (!_recordTurning) return;
        var angle = RecordRotation.Angle;
        RecordRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        RecordRotation.Angle = angle % 360;
        _recordTurning = false;
    }

    private async Task LoadPulseAsync(string path)
    {
        var request = new CancellationTokenSource();
        _pulseRequest = request;
        try
        {
            var pulse = await Task.Run(() => CoverPulse.Analyze(path, request.Token), request.Token);
            if (_pulseRequest == request && !request.IsCancellationRequested)
            {
                _pulse = pulse;
                CoverEffects.UsePulse(pulse);
            }
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
          catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or COMException or
                                      InvalidOperationException or NotSupportedException or ArgumentException)
        {
            if (_pulseRequest == request) _pulse = new CoverPulse([], []);
        }
        finally
        {
            if (_pulseRequest == request)
            {
                _pulseRequest = null;
                if (request.IsCancellationRequested && IsLoaded) UpdateCoverMotion();
            }
            request.Dispose();
        }
    }

    internal void SetLyricsVisible(bool visible)
    {
        LyricsPanel.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetColumnSpan(Artwork, visible ? 1 : 2);
        if (visible) FollowLyrics(immediate: true);
    }

    private void OnLyricAreaSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateLyricPadding();
        if (_active >= 0) QueueCenterLine(_active, animate: false);
        else if (_cues.Count == 0 && _lines.Length > 0)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => FocusPlainLyrics(LyricsScroll.CurrentOffset));
    }

    internal void SetPlaybackMode(PlaybackMode mode)
    {
        var (label, icon) = mode switch
        {
            PlaybackMode.Shuffle => ("随机播放", "IconShuffle"),
            PlaybackMode.RepeatOne => ("单曲循环", "IconRepeatOne"),
            PlaybackMode.RepeatPlaylist => ("歌单内循环", "IconRepeatPlaylist"),
            _ => ("顺序播放", "IconSequential"),
        };
        ModeGlyph.Data = (Geometry)FindResource(icon);
        ModeButton.ToolTip = label;
        AutomationProperties.SetName(ModeButton, label);
        ModeButton.Tag = mode == PlaybackMode.Sequential ? null : "Active";
    }

    internal void SetQueue(PlaybackQueue queue, Song current)
    {
        _updatingQueue = true;
        QueueDetails.Text = $"{queue.Name} · {queue.Songs.Count} 首";
        QueueList.ItemsSource = queue.Songs;
        _updatingQueue = false;
        SetQueueSelection(current);
    }

    internal void SetQueueSelection(Song song)
    {
        _updatingQueue = true;
        QueueList.SelectedItem = song;
        if (QueuePanel.IsVisible)
        {
            QueueList.RevealTrack(song);
        }

        _updatingQueue = false;
    }

    internal bool CloseQueue()
    {
        if (QueuePanel.Visibility != Visibility.Visible)
        {
            return false;
        }

        var restoreFocus = QueuePanel.IsKeyboardFocusWithin;
        QueuePanel.Visibility = Visibility.Collapsed;
        QueueButton.Tag = null;
        QueueButton.ToolTip = "打开播放队列";
        AutomationProperties.SetName(QueueButton, "打开播放队列");
        if (restoreFocus)
        {
            QueueButton.Focus();
        }

        return true;
    }

    private void OnToggleQueue(object sender, RoutedEventArgs e)
    {
        if (CloseQueue())
        {
            return;
        }

        QueuePanel.Visibility = Visibility.Visible;
        PageMotion.Fade(QueuePanel, MotionEnabled);
        QueueButton.Tag = "Active";
        QueueButton.ToolTip = "关闭播放队列";
        AutomationProperties.SetName(QueueButton, "关闭播放队列");
        if (QueueList.SelectedItem is Song current)
        {
            QueueList.RevealTrack(current);
        }
    }

    private void OnCloseQueue(object sender, RoutedEventArgs e) => CloseQueue();

    private void OnStagePointerDown(object sender, MouseButtonEventArgs e)
    {
        if (QueuePanel.IsVisible && !QueuePanel.IsMouseOver && !QueueButton.IsMouseOver)
        {
            CloseQueue();
        }
    }

    private void OnQueueSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingQueue && QueueList.SelectedItem is Song song)
        {
            QueueSongChosen?.Invoke(song);
        }
    }

    private void OnLinkLyrics(object sender, RoutedEventArgs e) => LyricsLinkRequested?.Invoke();

    private void OnLyricCueClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: LyricLine { CanSeek: true, Start: { } time } })
            LyricSeekRequested?.Invoke(time);
    }

    internal void SetLyrics(PlaybackDetails? details, string? emptyTitle = null, bool previewReference = false)
    {
        _active = -1;
        _plainFocus = -1;
        _lyricCenter = -1;
        _cues = details?.Cues.Where(cue => !string.IsNullOrWhiteSpace(cue.Text)).ToArray() ?? [];
        _lines = _cues.Count > 0
            ? _cues.Select((cue, index) => new LyricLine(cue.Text, cue.Start, Math.Min(index + 1, 5))).ToArray()
            : (details?.PlainLyrics ?? []).Select((text, index) => new LyricLine(text, null, Math.Min(index, 5))).ToArray();
        LyricItems.ItemsSource = _lines;
        LyricsScroll.Visibility = _lines.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyLyrics.Visibility = _lines.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var instrumental = details?.IsInstrumental == true;
        AutomationProperties.SetName(LyricsScroll, previewReference && _lines.Length > 0 ? "试听参考歌词" : "歌词");
        EmptyTitle.Text = instrumental ? "纯享音乐，请欣赏" : details is null ? "正在读取歌词…" : emptyTitle ?? "暂无歌词";
        EmptyHint.Visibility = LinkLyricsButton.Visibility = details is null || instrumental ? Visibility.Collapsed : Visibility.Visible;
        LyricsScroll.MoveTo(0, animate: false);
        UpdateLyricPadding();
        FollowLyrics(immediate: true);
        if (_lines.Length > 0 && LyricsPanel.IsVisible) PageMotion.Fade(LyricsScroll, MotionEnabled);
    }

    internal void SetLyricPosition(double seconds, bool immediate = false)
    {
        _position = seconds;
        FollowLyrics(immediate);
    }

    private void FollowLyrics(bool immediate)
    {
        if (!IsVisible || _cues.Count == 0)
        {
            return;
        }

        var low = 0;
        var high = _cues.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (_cues[middle].Start.TotalSeconds <= _position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        var index = low - 1;
        if (index != _active)
        {
            _active = index;
            SetLyricFocus(index, index);
        }
        else if (!immediate) return;

        if (index < 0)
        {
            LyricsScroll.MoveTo(0, animate: !immediate && MotionEnabled);
            return;
        }

        QueueCenterLine(index, animate: !immediate && MotionEnabled);
    }

    private void SetLyricFocus(int center, int active)
    {
        var first = Math.Max(0, Math.Min(center, _lyricCenter) - 5);
        var last = Math.Min(_lines.Length - 1, Math.Max(center, _lyricCenter) + 5);
        _lyricCenter = center;
        for (var line = first; line <= last; line++)
            _lines[line].SetFocus(Math.Clamp(line - center, -5, 5), line == active);
    }

    private void FocusPlainLyrics(double offset)
    {
        if (_cues.Count > 0 || _lines.Length == 0 || LyricsScroll.VisibleHeight <= 0) return;

        var viewportCenter = offset + LyricsScroll.VisibleHeight / 2;
        var first = 0;
        var last = _lines.Length - 1;
        while (first < last)
        {
            var middle = (first + last) / 2;
            if (LyricItems.ItemContainerGenerator.ContainerFromIndex(middle) is not FrameworkElement row ||
                LyricItems.ItemContainerGenerator.ContainerFromIndex(middle + 1) is not FrameworkElement next) return;

            if (viewportCenter > (LyricCenter(row) + LyricCenter(next)) / 2) first = middle + 1;
            else last = middle;
        }

        if (_plainFocus == first) return;
        _plainFocus = first;
        SetLyricFocus(first, -1);
    }

    private double LyricCenter(FrameworkElement row) =>
        row.TranslatePoint(new Point(0, row.ActualHeight / 2), LyricsContent).Y;

    private void QueueCenterLine(int index, bool animate)
    {
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (!IsVisible || _active != index ||
                LyricItems.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement row)
            {
                return;
            }

            if (UpdateLyricPadding()) LyricsScroll.UpdateLayout();
            var center = LyricCenter(row);
            LyricsScroll.MoveTo(center - LyricsScroll.VisibleHeight / 2, animate);
        });
    }

    private bool UpdateLyricPadding()
    {
        var viewport = LyricsScroll.VisibleHeight;
        var head = _lines.Length == 0 ? 0 : Math.Max(0, (viewport - LyricRowHeight(0)) / 2);
        var tail = _lines.Length == 0 ? 0 : Math.Max(0, (viewport - LyricRowHeight(_lines.Length - 1)) / 2);
        if (Math.Abs(LyricsHead.Height - head) < 0.01 && Math.Abs(LyricsTail.Height - tail) < 0.01) return false;
        LyricsHead.Height = head;
        LyricsTail.Height = tail;
        return true;
    }

    private double LyricRowHeight(int index) =>
        LyricItems.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement { ActualHeight: > 0 } row
            ? row.ActualHeight : 64;

    private sealed class LyricLine(string text, TimeSpan? start, int distance) : INotifyPropertyChanged
    {
        public string Text { get; } = text;
        public TimeSpan? Start { get; } = start;
        public bool CanSeek => Start.HasValue && Text.Length > 0;
        public string SeekHint => CanSeek ? $"跳转到 {Song.FormatTime(Start!.Value)}" : "";
        public int Distance { get; private set; } = distance;
        public bool IsActive { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public void SetFocus(int offset, bool active)
        {
            if (Distance != offset)
            {
                Distance = offset;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Distance)));
            }
            if (IsActive != active)
            {
                IsActive = active;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
            }
        }
    }
}

public sealed class FloatingLyricRow : Grid
{
    public static readonly DependencyProperty FocusDistanceProperty = DependencyProperty.Register(
        nameof(FocusDistance), typeof(int), typeof(FloatingLyricRow), new PropertyMetadata(0, OnPoseChanged));
    private readonly RotateTransform _tilt = new();

    public FloatingLyricRow()
    {
        RenderTransformOrigin = new Point(0.5, 0.5);
        RenderTransform = _tilt;
        Loaded += (_, _) => SetPose(animate: false);
    }

    public int FocusDistance
    {
        get => (int)GetValue(FocusDistanceProperty);
        set => SetValue(FocusDistanceProperty, value);
    }

    private static void OnPoseChanged(DependencyObject source, DependencyPropertyChangedEventArgs e)
    {
        var row = (FloatingLyricRow)source;
        row.SetPose(row.IsLoaded && row.IsVisible && PageMotion.GetEnabled(row));
    }

    private void SetPose(bool animate)
    {
        var distance = Math.Clamp(FocusDistance, -5, 5);
        var depth = Math.Abs(distance);
        var opacity = Math.Max(0.05, Math.Pow(1 - depth / 5d, 1.5));
        var angle = Math.Sign(distance) * (2 + depth);
        var previous = _tilt.Angle;
        Move(_tilt, RotateTransform.AngleProperty, angle, animate && previous * angle >= 0);
        Move(this, OpacityProperty, opacity, animate);
    }

    private static void Move(DependencyObject target, DependencyProperty property, double value, bool animate)
    {
        var previous = (double)target.GetValue(property);
        target.SetValue(property, value);
        var transition = animate && Math.Abs(previous - value) > 0.001
            ? new DoubleAnimation(previous, value, TimeSpan.FromMilliseconds(175))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            } : null;
        ((IAnimatable)target).BeginAnimation(property, transition, HandoffBehavior.SnapshotAndReplace);
    }
}

public sealed class LyricScrollViewer : Decorator
{
    private readonly TranslateTransform _scroll = new();
    private double _limit;

    public LyricScrollViewer()
    {
        ClipToBounds = true;
        IsManipulationEnabled = true;
    }

    internal double CurrentOffset => -_scroll.Y;
    internal double VisibleHeight => RenderSize.Height;
    internal event Action<double>? OffsetRequested;

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is not { } child) return new Size();
        child.Measure(new Size(constraint.Width, double.PositiveInfinity));
        return new Size(Math.Min(constraint.Width, child.DesiredSize.Width),
            Math.Min(constraint.Height, child.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not { } child) return finalSize;
        if (child.RenderTransform != _scroll) child.RenderTransform = _scroll;
        child.Arrange(new Rect(0, 0, finalSize.Width, Math.Max(finalSize.Height, child.DesiredSize.Height)));
        _limit = Math.Max(0, child.DesiredSize.Height - finalSize.Height);
        if (CurrentOffset > _limit) MoveTo(_limit, animate: false);
        return finalSize;
    }

    internal void MoveTo(double offset, bool animate)
    {
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;
        var destination = Math.Clamp(Math.Round(offset * dpi) / dpi, 0, _limit);
        var start = CurrentOffset;
        if (animate && destination == -(double)_scroll.GetAnimationBaseValue(TranslateTransform.YProperty)) return;
        _scroll.Y = -destination;
        var transition = animate && SystemParameters.ClientAreaAnimation && Math.Abs(destination - start) > 1
            ? new DoubleAnimation(-start, -destination, TimeSpan.FromMilliseconds(370))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop,
            } : null;
        _scroll.BeginAnimation(TranslateTransform.YProperty, transition, HandoffBehavior.SnapshotAndReplace);
        OffsetRequested?.Invoke(destination);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (_limit <= 0)
        {
            base.OnMouseWheel(e);
            return;
        }

        var pending = -(double)_scroll.GetAnimationBaseValue(TranslateTransform.YProperty);
        MoveTo(pending - e.Delta * 0.52, animate: PageMotion.GetEnabled(this));
        e.Handled = true;
    }

    protected override void OnManipulationStarting(ManipulationStartingEventArgs e)
    {
        e.ManipulationContainer = this;
        e.Mode = ManipulationModes.TranslateY;
        base.OnManipulationStarting(e);
    }

    protected override void OnManipulationDelta(ManipulationDeltaEventArgs e)
    {
        MoveTo(CurrentOffset - e.DeltaManipulation.Translation.Y, animate: false);
        e.Handled = true;
    }
}
