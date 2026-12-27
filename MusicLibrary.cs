// BY @YUZUCREATION
using System.Globalization;
using System.IO;
using System.Text;
using System.ComponentModel;

namespace Otobiyori;

internal enum AudioIssue
{
    Unknown, None, LocalOnly, LocalMissing, LocalUnreadable, ConversionFailed, DownloadDisabled,
    NoPublicAudio, PreviewOnly, NetworkError, RateLimited, InvalidDownload, MembershipRequired, ClientNotInstalled,
    AuthorizationExpired, AccountAudioUnavailable, DownloadServerRejected,
}

internal static class AudioIssues
{
    internal static string Describe(this AudioIssue issue) => issue switch
    {
        AudioIssue.LocalOnly => "本机找不到可播放文件",
        AudioIssue.LocalMissing => "原音频文件已移动或删除",
        AudioIssue.LocalUnreadable => "本地音频读取或保存失败",
        AudioIssue.ConversionFailed => "本地音频转换失败",
        AudioIssue.DownloadDisabled => "本机无音频，在线补齐已关闭",
        AudioIssue.NoPublicAudio => "网易云未返回完整公开音源",
        AudioIssue.PreviewOnly => "网易云仅提供试听片段",
        AudioIssue.NetworkError => "网易云下载连接失败或超时",
        AudioIssue.RateLimited => "网易云暂时限制下载请求",
        AudioIssue.InvalidDownload => "下载文件不完整或格式不符",
        AudioIssue.MembershipRequired => "会员曲目，可到「网易云授权」登录",
        AudioIssue.ClientNotInstalled => "未安装网易云客户端，已跳过下载",
        AudioIssue.AuthorizationExpired => "网易云授权已失效，请重新登录",
        AudioIssue.AccountAudioUnavailable => "当前网易云账号暂无该曲目的完整音源",
        AudioIssue.DownloadServerRejected => "已取得音频地址，下载服务器拒绝请求",
        _ => "暂无可播放文件，重新导入可检查原因",
    };
}

internal sealed class Song(string title, string artist, string path, TimeSpan duration, string? externalId = null,
    AudioIssue audioIssue = AudioIssue.Unknown, string? coverUrl = null, Uri? streamUri = null, bool isPreview = false,
    string? streamQuality = null) : INotifyPropertyChanged
{
    private TimeSpan _duration = isPreview ? TimeSpan.Zero : duration;

    public string Title { get; } = title;
    public string Artist { get; } = artist;
    public string Path { get; private set; } = path;
    public Uri? StreamUri { get; } = streamUri;
    internal bool IsPreview { get; } = isPreview;
    internal TimeSpan CatalogDuration { get; } = duration;
    internal string? StreamQuality { get; } = streamQuality;
    public string? ExternalId { get; } = externalId;
    public string? CoverUrl { get; internal set; } = coverUrl;
    public bool HasAudio => Path.Length > 0;
    public AudioIssue AudioIssue { get; internal set; } = path.Length > 0 ? AudioIssue.None : audioIssue;

    public void AttachAudio(string localPath)
    {
        Path = localPath;
        AudioIssue = AudioIssue.None;
    }
    public TimeSpan Duration
    {
        get => _duration;
        set
        {
            if (_duration != value)
            {
                _duration = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DurationText)));
            }
        }
    }

    public string DurationText => Duration > TimeSpan.Zero ? FormatTime(Duration) : "--:--";
    public event PropertyChangedEventHandler? PropertyChanged;

    public static string FormatTime(TimeSpan time) => time.TotalHours >= 1
        ? time.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
        : time.ToString(@"mm\:ss", CultureInfo.InvariantCulture);
}

internal sealed record Playlist(string Name, string Source, IReadOnlyList<Song> Songs);

internal static class MusicLibrary
{
    internal const string AudioPatterns = "*.mp3;*.wav;*.wma;*.m4a;*.aac;*.flac;*.ogg";
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg",
    };

    internal static bool IsAudioPath(string path) => AudioExtensions.Contains(Path.GetExtension(path));

    public static (List<Song> Songs, int Skipped) Import(IEnumerable<string> paths)
    {
        var songs = new List<Song>();
        var skipped = 0;
        foreach (var path in paths)
        {
            try
            {
                var extension = Path.GetExtension(path);
                if (extension.Equals(".m3u", StringComparison.OrdinalIgnoreCase) ||
                    extension.Equals(".m3u8", StringComparison.OrdinalIgnoreCase))
                {
                    ImportPlaylist(path, songs, ref skipped);
                }
                else if (OpenAudio(path, null, TimeSpan.Zero) is { } song)
                {
                    songs.Add(song);
                }
                else
                {
                    skipped++;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                skipped++;
            }
        }

        return (songs, skipped);
    }

    private static void ImportPlaylist(string path, List<Song> songs, ref int skipped)
    {
        using var reader = new StringReader(ReadLocalText(path));
        string? metadata = null;
        var duration = TimeSpan.Zero;
        var directory = Path.GetDirectoryName(path) ?? AppContext.BaseDirectory;
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = line.IndexOf(',');
                if (comma >= 8)
                {
                    metadata = line[(comma + 1)..].Trim();
                    duration = int.TryParse(line.AsSpan(8, comma - 8), out var seconds) && seconds > 0
                        ? TimeSpan.FromSeconds(seconds)
                        : TimeSpan.Zero;
                }
            }
            else if (line.Length > 0 && line[0] != '#')
            {
                var entry = line.Trim('"');
                var isFileUri = entry.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
                var isRemote = entry.Contains("://", StringComparison.Ordinal) && !isFileUri;
                try
                {
                    if (isFileUri)
                    {
                        entry = new Uri(entry).LocalPath;
                    }

                    if (!isRemote && OpenAudio(Path.GetFullPath(entry, directory), metadata, duration) is { } song)
                    {
                        songs.Add(song);
                    }
                    else
                    {
                        skipped++;
                    }
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or UriFormatException)
                {
                    skipped++;
                }

                metadata = null;
                duration = TimeSpan.Zero;
            }
        }
    }

    internal static string ReadLocalText(string path)
    {
        try
        {
            using var reader = new StreamReader(path, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return File.ReadAllText(path, Encoding.GetEncoding("GB18030"));
        }
    }

    internal static Song? OpenAudio(string path, string? metadata, TimeSpan duration)
    {
        if (!IsAudioPath(path) || !File.Exists(path) || (AudioFileStreams.IsOgg(path) && !AudioFileStreams.HasVorbisHeader(path)))
        {
            return null;
        }

        var label = string.IsNullOrWhiteSpace(metadata) ? Path.GetFileNameWithoutExtension(path) : metadata;
        var split = label.Split([" - ", " — ", " – ", " － "], 2, StringSplitOptions.TrimEntries);
        var hasArtist = split.Length == 2 && split[0].Length > 0 && split[1].Length > 0;
        var title = hasArtist ? split[1] : label;
        var artist = hasArtist ? split[0] : "未知歌手";

        try
        {
            using var media = TagLib.File.Create(path);
            if (!string.IsNullOrWhiteSpace(media.Tag.Title))
            {
                title = media.Tag.Title.Trim();
            }

            var performers = media.Tag.Performers.Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
            if (performers.Length > 0)
            {
                artist = string.Join(" / ", performers);
            }

            if (media.Properties.Duration > TimeSpan.Zero)
            {
                duration = media.Properties.Duration;
            }
        }
        catch (Exception error) when (error is TagLib.CorruptFileException or TagLib.UnsupportedFormatException
                                      or IOException or UnauthorizedAccessException)
        {
            // The source name is still useful when optional audio tags cannot be read.
        }

        return new Song(title, artist, path, duration);
    }

}
