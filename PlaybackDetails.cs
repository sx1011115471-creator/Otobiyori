// BY @YUZUCREATION
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media.Imaging;

namespace Otobiyori;

internal sealed record LyricCue(TimeSpan Start, string Text);

internal sealed record PlaybackDetails(BitmapSource? Cover, IReadOnlyList<LyricCue> Cues, IReadOnlyList<string> PlainLyrics,
    bool IsInstrumental = false, string? Composer = null)
{
    internal const string InstrumentalMarker = "纯音乐，请欣赏";
    private static readonly Regex TimeTag = new(@"\[(?<minutes>[0-9]{1,5}):(?<seconds>[0-5]?[0-9])(?:[.:](?<fraction>[0-9]{1,3}))?\]",
        RegexOptions.CultureInvariant);
    private static readonly Regex OffsetTag = new(@"^\[offset\s*:\s*(?<value>[+-]?[0-9]+)\s*\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex MetadataTag = new(@"^\[[a-z]+\s*:.*\]$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ComposerTag = new(@"^\[(?:composer|作曲)\s*[:：]\s*(?<name>[^\]]+)\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex ComposerCredit = new(@"^(?:作曲|谱曲|composer|composed by)\s*[:：]\s*(?<name>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal bool HasLyrics => Cues.Count > 0 || PlainLyrics.Count > 0;

    public static PlaybackDetails Read(string path, string? linkedLyrics = null)
    {
        var details = new PlaybackDetails(null, [], []).WithLyrics(LyricLibrary.ReadFile(linkedLyrics));
        if (!details.HasLyrics && !details.IsInstrumental)
            details = details.WithLyrics(LyricLibrary.ReadFile(Path.ChangeExtension(path, ".lrc")));
        return ReadTags(details, () => TagLib.File.Create(path, TagLib.ReadStyle.None));
    }

    internal static PlaybackDetails ReadBuffered(byte[] audio, string sourcePath)
    {
        var extension = audio.AsSpan().StartsWith("OggS"u8) ? ".ogg" : audio.AsSpan().StartsWith("fLaC"u8) ? ".flac" :
            AudioFileStreams.IsMp3Header(audio) ? ".mp3" : Path.GetExtension(sourcePath).ToLowerInvariant();
        if (extension == ".m4p") extension = ".m4a";
        return ReadTags(new PlaybackDetails(null, [], []), () =>
            TagLib.File.Create(new BufferedMedia(audio, $"audio{extension}"), TagLib.ReadStyle.None));
    }

    private static PlaybackDetails ReadTags(PlaybackDetails details, Func<TagLib.File> open)
    {
        try
        {
            using var media = open();
            if (!details.HasLyrics && !details.IsInstrumental) details = details.WithLyrics(media.Tag.Lyrics);
            var composers = string.Join(" / ", media.Tag.Composers.Select(name => name.Trim())
                .Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
            details = details with { Cover = ReadCover(media.Tag), Composer = composers.Length > 0 ? composers : details.Composer };
        }
        catch (Exception error) when (error is TagLib.CorruptFileException or TagLib.UnsupportedFormatException
                                      or IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Optional tags do not affect playback.
        }

        return details;
    }

    internal PlaybackDetails AsPreviewReference() => Cues.Count == 0 ? this :
        this with { Cues = [], PlainLyrics = Cues.Select(cue => cue.Text).ToArray() };

    private sealed class BufferedMedia(byte[] audio, string name) : TagLib.File.IFileAbstraction
    {
        public string Name { get; } = name;
        public Stream ReadStream => new MemoryStream(audio, writable: false);
        public Stream WriteStream => throw new NotSupportedException();
        public void CloseStream(Stream stream) => stream.Dispose();
    }

    internal PlaybackDetails WithLyrics(string? text)
    {
        if (ContainsInstrumentalMarker(text)) return this with { Cues = [], PlainLyrics = [], IsInstrumental = true };
        var (cues, plain) = ParseLyrics(text);
        return this with { Cues = cues, PlainLyrics = plain, IsInstrumental = false, Composer = Composer ?? ReadComposer(text) };
    }

    private static string? ReadComposer(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } line)
        {
            var match = ComposerTag.Match(line.Trim());
            if (!match.Success) match = ComposerCredit.Match(TimeTag.Replace(line, "").Trim());
            if (match.Success && match.Groups["name"].Value.Trim() is { Length: > 0 } composer) return composer;
        }
        return null;
    }

    internal static bool ContainsInstrumentalMarker(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        var markers = 0;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } line)
        {
            var label = TimeTag.Replace(line.Trim(), "").Trim();
            if (label.Length == 0 || MetadataTag.IsMatch(label)) continue;
            var key = string.Concat(label.Where(ch => !char.IsWhiteSpace(ch) && ch is not (',' or '，' or '。' or '.' or '!' or '！')));
            if (key is not ("纯音乐请欣赏" or "纯享音乐请欣赏" or "此歌曲为纯音乐请欣赏" or "此歌曲为没有填词的纯音乐请您欣赏"))
                return false;
            markers++;
        }
        return markers > 0;
    }

    internal static bool ContainsLyrics(string text)
    {
        var (cues, plain) = ParseLyrics(text);
        return cues.Count > 0 || plain.Count > 0;
    }

    public static BitmapSource? ReadCover(string path)
    {
        try
        {
            using var media = TagLib.File.Create(path, TagLib.ReadStyle.None);
            return ReadCover(media.Tag);
        }
        catch (Exception error) when (error is TagLib.CorruptFileException or TagLib.UnsupportedFormatException
                                      or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static BitmapSource? ReadCover(TagLib.Tag tag)
    {
        var pictures = tag.Pictures;
        var picture = pictures.FirstOrDefault(item => item.Type == TagLib.PictureType.FrontCover)
                      ?? pictures.FirstOrDefault();
        return picture is null ? null : DecodeCover(picture.Data.Data);
    }

    internal static BitmapSource? DecodeCover(byte[] data)
    {
        try
        {
            using var stream = new MemoryStream(data, writable: false);
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.DecodePixelWidth = 800;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or NotSupportedException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private static (IReadOnlyList<LyricCue> Cues, IReadOnlyList<string> Plain) ParseLyrics(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return ([], []);
        }

        var timed = new List<LyricCue>();
        var plain = new List<string>();
        var offset = 0;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            var offsetMatch = OffsetTag.Match(line);
            if (offsetMatch.Success)
            {
                int.TryParse(offsetMatch.Groups["value"].Value, CultureInfo.InvariantCulture, out offset);
                continue;
            }

            var matches = TimeTag.Matches(line);
            if (matches.Count > 0 && matches[0].Index == 0)
            {
                var tags = matches.Cast<Match>().TakeWhile((match, index) =>
                    index == 0 || match.Index == matches[index - 1].Index + matches[index - 1].Length).ToArray();
                var lastTag = tags[^1];
                var lyric = line[(lastTag.Index + lastTag.Length)..].Trim();
                foreach (var tag in tags)
                {
                    var minutes = int.Parse(tag.Groups["minutes"].Value, CultureInfo.InvariantCulture);
                    var seconds = int.Parse(tag.Groups["seconds"].Value, CultureInfo.InvariantCulture);
                    var milliseconds = int.Parse(tag.Groups["fraction"].Value.PadRight(3, '0'), CultureInfo.InvariantCulture);
                    timed.Add(new LyricCue(TimeSpan.FromMilliseconds((minutes * 60L + seconds) * 1000 + milliseconds), lyric));
                }
            }
            else if (line.Length > 0 && !MetadataTag.IsMatch(line) && !ComposerTag.IsMatch(line))
            {
                plain.Add(line);
            }
        }

        if (timed.Any(cue => cue.Text.Length > 0))
        {
            var cues = timed.OrderBy(cue => cue.Start)
                .Select(cue => cue with { Start = TimeSpan.FromMilliseconds(Math.Max(0, cue.Start.TotalMilliseconds - offset)) })
                .GroupBy(cue => cue.Start)
                .Select(group => new LyricCue(group.Key, string.Join("\n", group.Select(cue => cue.Text)
                    .Where(line => line.Length > 0).Distinct())))
                .ToArray();
            return (cues, []);
        }

        return ([], plain);
    }
}
