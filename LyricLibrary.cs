// BY @YUZUCREATION
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Otobiyori;

internal sealed record LyricResult(string? Text, string? Notice = null);

internal static class LyricLibrary
{
    private const int MaxBytes = 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static string ManualPath(Song song) => CachePath(song, "local");

    internal static string? ReadFile(string? path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > MaxBytes) return null;
            var text = MusicLibrary.ReadLocalText(path);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static bool Link(Song song, string lyricPath)
    {
        var text = ReadFile(lyricPath);
        if (text is null || !PlaybackDetails.ContainsLyrics(text)) return false;
        Save(ManualPath(song), text);
        return true;
    }

    internal static async Task<LyricResult> ReadOnline(Song song, CancellationToken cancellationToken)
    {
        if (ExternalMusic.TryGetNetEaseId(song, out _)) return await ReadNetEase(song, cancellationToken);
        var cache = CachePath(song, "matched");
        if (ReadFile(cache) is { } cached) return new(cached);
        if (song.StreamUri is null) return new(null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        try
        {
            var match = await OnlineMusicSearch.MatchLyrics(song, timeout.Token);
            if (match is null) return new(null, "暂无匹配歌词");

            var lyrics = await ReadNetEase(match, timeout.Token);
            if (lyrics.Text is { } text) SaveOnlineLyrics(cache, text);
            return lyrics;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or ArgumentException ||
                                      error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new(null, "暂时无法查询歌词");
        }
    }

    private static async Task<LyricResult> ReadNetEase(Song song, CancellationToken cancellationToken)
    {
        if (!ExternalMusic.TryGetNetEaseId(song, out var id)) return new(null);
        var cache = CachePath(song, "netease");
        if (ReadFile(cache) is { } cached) return new(cached);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            var address = $"https://music.163.com/api/song/lyric?id={id}&lv=1&kv=1&tv=-1";
            using var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (!response.IsSuccessStatusCode) return new(null, "网易云歌词暂时不可用");
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            var bytes = new byte[MaxBytes + 1];
            var length = await stream.ReadAtLeastAsync(bytes, bytes.Length, false, timeout.Token);
            if (length == bytes.Length || length == 0) return new(null, "网易云歌词暂时不可用");

            using var json = JsonDocument.Parse(bytes.AsMemory(0, length));
            var data = json.RootElement;
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("code", out var code) ||
                code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var value) || value != 200)
                return new(null, "网易云歌词暂时不可用");
            if (data.TryGetProperty("nolyric", out var instrumental) && instrumental.ValueKind == JsonValueKind.True)
            {
                SaveOnlineLyrics(cache, PlaybackDetails.InstrumentalMarker);
                return new(PlaybackDetails.InstrumentalMarker);
            }

            if (!data.TryGetProperty("lrc", out var lrc) || lrc.ValueKind != JsonValueKind.Object ||
                !lrc.TryGetProperty("lyric", out var lyric) || lyric.ValueKind != JsonValueKind.String ||
                lyric.GetString() is not { } text || !PlaybackDetails.ContainsLyrics(text))
                return new(null, "网易云暂无歌词");

            SaveOnlineLyrics(cache, text);
            return new(text);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
                                      error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new(null, "网易云歌词暂时不可用");
        }
    }

    private static void SaveOnlineLyrics(string path, string text)
    {
        try { Save(path, text); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static string CachePath(Song song, string source)
    {
        var key = song.ExternalId ?? song.StreamUri?.GetLeftPart(UriPartial.Path) ?? song.Path.ToUpperInvariant();
        var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(ImportedMusicLibrary.DefaultFolder, "Lyrics", $"{name}.{source}.lrc");
    }

    private static void Save(string path, string text)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);
        var staging = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(staging, text);
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
    }
}
