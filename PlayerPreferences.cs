// BY @YUZUCREATION
using System.IO;
using System.Text.Json;

namespace Otobiyori;

internal enum CloseButtonAction { Close, Minimize }
internal enum TrackDoubleClick { ReplaceQueue, AppendToQueue }
internal enum MissingTrackAction { Keep, Skip }

internal sealed record PlayerPreferences(
    bool Animations = true, int Volume = 52, PlaybackMode Mode = PlaybackMode.Sequential,
    bool DownloadMissing = true, string AudioFolder = "", bool ShowLyrics = true,
    CloseButtonAction CloseAction = CloseButtonAction.Close, bool IgnoreSystemScale = false, bool RunAtStartup = false,
    bool PreventSleep = false, bool RememberPosition = false, bool FadeMusic = false, bool FollowSystemVolume = false,
    bool StereoEffect = false, TrackDoubleClick DoubleClick = TrackDoubleClick.ReplaceQueue,
    bool AutoFillSources = true, MissingTrackAction DownloadFailure = MissingTrackAction.Keep,
    MissingTrackAction NoSource = MissingTrackAction.Keep, bool RoundPlaybackCover = true, string OutputDeviceId = "",
    bool AdaptiveVolumeBalance = false, int LastAudibleVolume = 52, EqualizerSettings? Equalizer = null, bool HigherAudioQuality = false,
    bool PauseDuringPubgMatch = false)
{
    private static string SettingsPath => Path.Combine(ImportedMusicLibrary.DefaultFolder, "settings.json");
    internal string DownloadFolder => Path.IsPathFullyQualified(AudioFolder) ? AudioFolder : ImportedMusicLibrary.DefaultAudioFolder;
    internal EqualizerSettings EqualizerProfile => Equalizer ?? EqualizerSettings.Flat;

    internal static PlayerPreferences Read()
    {
        try
        {
            if (File.Exists(SettingsPath) && JsonSerializer.Deserialize<PlayerPreferences>(File.ReadAllText(SettingsPath)) is { } saved)
            {
                return saved with
                {
                    Volume = Math.Clamp(saved.Volume, 0, 100),
                    LastAudibleVolume = Math.Clamp(saved.Volume > 0 ? saved.Volume : saved.LastAudibleVolume, 1, 100),
                    Mode = Enum.IsDefined(saved.Mode) ? saved.Mode : PlaybackMode.Sequential,
                    AudioFolder = saved.AudioFolder ?? "",
                    CloseAction = Enum.IsDefined(saved.CloseAction) ? saved.CloseAction : CloseButtonAction.Close,
                    DoubleClick = Enum.IsDefined(saved.DoubleClick) ? saved.DoubleClick : TrackDoubleClick.ReplaceQueue,
                    DownloadFailure = Enum.IsDefined(saved.DownloadFailure) ? saved.DownloadFailure : MissingTrackAction.Keep,
                    NoSource = Enum.IsDefined(saved.NoSource) ? saved.NoSource : MissingTrackAction.Keep,
                    OutputDeviceId = saved.OutputDeviceId ?? "",
                    Equalizer = saved.Equalizer?.ClampGains(),
                };
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { }
        return new();
    }

    internal void Save()
    {
        Directory.CreateDirectory(ImportedMusicLibrary.DefaultFolder);
        var temp = SettingsPath + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(this));
            File.Move(temp, SettingsPath, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }
}
