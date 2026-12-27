// BY @YUZUCREATION
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Otobiyori;

public partial class SettingsPage : UserControl
{
    private string _audioFolder = "";
    private PlayerPreferences _saved = new();
    private PlayerPreferences _current = new();
    private readonly DispatcherTimer _saveDelay = new() { Interval = TimeSpan.FromMilliseconds(220) };
    private readonly DispatcherTimer _deviceRefresh = new() { Interval = TimeSpan.FromSeconds(2) };
    private IReadOnlyList<AudioOutputDevice> _devices = [];
    private bool _loading;
    internal bool MotionEnabled { get; set; } = true;
    internal event Action<PlayerPreferences>? Changed;

    public SettingsPage()
    {
        InitializeComponent();
        Categories.SelectedIndex = 0;
        VersionLabel.Text = $"版本 {typeof(App).Assembly.GetName().Version?.ToString(3)}";
        _saveDelay.Tick += (_, _) => Flush();
        _deviceRefresh.Tick += (_, _) => RefreshDevices();
        IsVisibleChanged += (_, _) => WatchDevices();
        Unloaded += (_, _) => _deviceRefresh.Stop();
        foreach (var toggle in new[]
        {
            MotionSetting, DownloadSetting, LyricsSetting, SystemScaleSetting, StartupSetting, PreventSleepSetting,
            RememberPositionSetting, FadeSetting, SystemVolumeSetting, AdaptiveVolumeSetting, StereoSetting, AutoFillSetting, RoundCoverSetting,
            EqualizerSetting, HigherQualitySetting, PauseDuringPubgSetting,
        })
        {
            toggle.Checked += OnPreferenceChanged;
            toggle.Unchecked += OnPreferenceChanged;
        }
        foreach (var choice in new[]
        {
            ModeSetting, CloseActionSetting, DoubleClickSetting, DownloadFailureSetting, NoSourceSetting, OutputDeviceSetting,
        })
            choice.SelectionChanged += OnPreferenceChanged;
        foreach (var slider in new[] { VolumeSetting, BassSetting, LowMidSetting, MidSetting, PresenceSetting, TrebleSetting })
            slider.ValueChanged += OnPreferenceChanged;
    }

    internal void Load(PlayerPreferences preferences)
    {
        _saveDelay.Stop();
        _saved = _current = preferences;
        _loading = true;
        MotionSetting.IsChecked = preferences.Animations;
        VolumeSetting.Value = preferences.Volume;
        ModeSetting.SelectedIndex = (int)preferences.Mode;
        DownloadSetting.IsChecked = preferences.DownloadMissing;
        LyricsSetting.IsChecked = preferences.ShowLyrics;
        CloseActionSetting.SelectedIndex = (int)preferences.CloseAction;
        SystemScaleSetting.IsChecked = preferences.IgnoreSystemScale;
        StartupSetting.IsChecked = preferences.RunAtStartup;
        PreventSleepSetting.IsChecked = preferences.PreventSleep;
        RememberPositionSetting.IsChecked = preferences.RememberPosition;
        FadeSetting.IsChecked = preferences.FadeMusic;
        PauseDuringPubgSetting.IsChecked = preferences.PauseDuringPubgMatch;
        SystemVolumeSetting.IsChecked = preferences.FollowSystemVolume;
        AdaptiveVolumeSetting.IsChecked = preferences.AdaptiveVolumeBalance;
        StereoSetting.IsChecked = preferences.StereoEffect;
        HigherQualitySetting.IsChecked = preferences.HigherAudioQuality;
        EqualizerSetting.IsChecked = preferences.EqualizerProfile.Enabled;
        SetEqualizerSliders(preferences.EqualizerProfile);
        RoundCoverSetting.IsChecked = preferences.RoundPlaybackCover;
        DoubleClickSetting.SelectedIndex = (int)preferences.DoubleClick;
        AutoFillSetting.IsChecked = preferences.AutoFillSources;
        DownloadFailureSetting.SelectedIndex = (int)preferences.DownloadFailure;
        NoSourceSetting.SelectedIndex = (int)preferences.NoSource;
        OutputDeviceSetting.SelectedValue = preferences.OutputDeviceId;
        SetFolder(preferences.AudioFolder);
        _loading = false;
        SaveStatus.Text = "";
    }

    private void OnCategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Panels is null || Categories.SelectedIndex < 0) return;
        SettingsScroll.ResetToTop();
        for (var i = 0; i < Panels.Children.Count; i++)
            Panels.Children[i].Visibility = i == Categories.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
        if (IsVisible) PageMotion.Fade((FrameworkElement)Panels.Children[Categories.SelectedIndex], MotionEnabled);
        WatchDevices();
    }

    private void WatchDevices()
    {
        if (Categories.SelectedIndex == 1 && IsVisible && IsLoaded)
        {
            RefreshDevices();
            _deviceRefresh.Start();
        }
        else _deviceRefresh.Stop();
    }

    private void RefreshDevices()
    {
        IReadOnlyList<AudioOutputDevice> available = DesktopPlayback.AvailableOutputs();
        var chosenId = _current.OutputDeviceId;
        if (chosenId.Length > 0 && available.All(device => device.Id != chosenId))
        {
            var name = _devices.FirstOrDefault(device => device.Id == chosenId)?.Name ?? "已保存的设备";
            if (!name.EndsWith("（未连接）", StringComparison.Ordinal)) name += "（未连接）";
            available = [.. available, new AudioOutputDevice(chosenId, name)];
        }
        if (_devices.SequenceEqual(available) && Equals(OutputDeviceSetting.SelectedValue, chosenId)) return;

        var loading = _loading;
        _loading = true;
        try
        {
            _devices = available;
            OutputDeviceSetting.ItemsSource = available;
            OutputDeviceSetting.SelectedValue = chosenId;
        }
        finally { _loading = loading; }
    }

    private void OnChooseFolder(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择音频保存位置" };
        if (Directory.Exists(FolderSetting.Text)) dialog.InitialDirectory = FolderSetting.Text;
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) SetFolder(dialog.FolderName);
    }

    private void OnRestoreFolder(object sender, RoutedEventArgs e) => SetFolder("");

    private void SetFolder(string folder)
    {
        _audioFolder = folder;
        FolderSetting.Text = folder.Length == 0 ? ImportedMusicLibrary.DefaultAudioFolder : folder;
        ApplyChange();
    }

    private void OnPreferenceChanged(object sender, RoutedEventArgs e) => ApplyChange();

    private void SetEqualizerSliders(EqualizerSettings bands)
    {
        BassSetting.Value = bands.Bass;
        LowMidSetting.Value = bands.LowMid;
        MidSetting.Value = bands.Mid;
        PresenceSetting.Value = bands.Presence;
        TrebleSetting.Value = bands.Treble;
    }

    private void OnResetEqualizer(object sender, RoutedEventArgs e)
    {
        _loading = true;
        SetEqualizerSliders(EqualizerSettings.Flat);
        _loading = false;
        ApplyChange();
    }

    internal PlayerPreferences RememberVolume(int volume)
    {
        if (_current.Volume == volume) return _current;

        var loading = _loading;
        _loading = true;
        try { VolumeSetting.Value = volume; }
        finally { _loading = loading; }
        QueueSave(WithVolume(volume));
        return _current;
    }

    private PlayerPreferences WithVolume(int volume) => _current with
    {
        Volume = volume,
        LastAudibleVolume = volume > 0 ? volume : _current.LastAudibleVolume,
    };

    private void ApplyChange()
    {
        if (_loading) return;
        var next = WithVolume((int)VolumeSetting.Value) with
        {
            Animations = MotionSetting.IsChecked == true,
            Mode = (PlaybackMode)ModeSetting.SelectedIndex, DownloadMissing = DownloadSetting.IsChecked == true,
            AudioFolder = _audioFolder, ShowLyrics = LyricsSetting.IsChecked == true,
            CloseAction = (CloseButtonAction)CloseActionSetting.SelectedIndex,
            IgnoreSystemScale = SystemScaleSetting.IsChecked == true, RunAtStartup = StartupSetting.IsChecked == true,
            PreventSleep = PreventSleepSetting.IsChecked == true, RememberPosition = RememberPositionSetting.IsChecked == true,
            FadeMusic = FadeSetting.IsChecked == true, FollowSystemVolume = SystemVolumeSetting.IsChecked == true,
            AdaptiveVolumeBalance = AdaptiveVolumeSetting.IsChecked == true,
            StereoEffect = StereoSetting.IsChecked == true, DoubleClick = (TrackDoubleClick)DoubleClickSetting.SelectedIndex,
            HigherAudioQuality = HigherQualitySetting.IsChecked == true,
            PauseDuringPubgMatch = PauseDuringPubgSetting.IsChecked == true,
            Equalizer = new EqualizerSettings(EqualizerSetting.IsChecked == true, (int)BassSetting.Value,
                (int)LowMidSetting.Value, (int)MidSetting.Value, (int)PresenceSetting.Value, (int)TrebleSetting.Value),
            AutoFillSources = AutoFillSetting.IsChecked == true,
            DownloadFailure = (MissingTrackAction)DownloadFailureSetting.SelectedIndex,
            NoSource = (MissingTrackAction)NoSourceSetting.SelectedIndex,
            RoundPlaybackCover = RoundCoverSetting.IsChecked == true,
            OutputDeviceId = OutputDeviceSetting.SelectedValue as string ?? _current.OutputDeviceId,
        };
        if (next == _current) return;
        QueueSave(next);
        Changed?.Invoke(next);
    }

    private void QueueSave(PlayerPreferences next)
    {
        _current = next;
        _saveDelay.Stop();
        _saveDelay.Start();
    }

    internal void Flush()
    {
        _saveDelay.Stop();
        var pending = _current;
        if (pending == _saved) return;
        try
        {
            var startupChanged = pending.RunAtStartup != _saved.RunAtStartup;
            if (startupChanged) DesktopPlayback.SetStartup(pending.RunAtStartup);
            try { pending.Save(); }
            catch
            {
                if (startupChanged) DesktopPlayback.SetStartup(_saved.RunAtStartup);
                throw;
            }
            _saved = pending;
            SaveStatus.Text = "";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            SaveStatus.Text = "无法保存设置";
        }
    }
}
