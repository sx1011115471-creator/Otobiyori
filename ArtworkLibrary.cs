// BY @YUZUCREATION
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Otobiyori;

internal static class ArtworkLibrary
{
    private const int MaxImageBytes = 5 * 1024 * 1024;
    internal const int MaxCustomCoverBytes = 4 * 1024 * 1024;
    private const int CustomCoverEdge = 768;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private static readonly SemaphoreSlim NetworkSlots = new(4);

    internal static ImageSource Default => (ImageSource)Application.Current.FindResource("DefaultCover");

    internal static (byte[] Png, ImageSource Image) PrepareCustomCover(string path)
    {
        using var source = File.OpenRead(path);
        if (source.Length > 48 * 1024 * 1024) throw new InvalidDataException("The selected image is too large.");
        var decoder = BitmapDecoder.Create(source, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.PreservePixelFormat,
            BitmapCacheOption.None);
        BitmapSource bitmap = decoder is IconBitmapDecoder
            ? decoder.Frames.MaxBy(frame => (long)frame.PixelWidth * frame.PixelHeight) ?? throw new InvalidDataException("The icon has no image.")
            : decoder.Frames[0];
        if ((long)bitmap.PixelWidth * bitmap.PixelHeight > 64_000_000 || bitmap.PixelWidth <= 0 || bitmap.PixelHeight <= 0)
            throw new InvalidDataException("The selected image has unsupported dimensions.");

        var scale = Math.Min(1d, (double)CustomCoverEdge / Math.Max(bitmap.PixelWidth, bitmap.PixelHeight));
        if (scale < 1)
        {
            bitmap = new TransformedBitmap(bitmap, new ScaleTransform(Math.Max(scale, 1d / bitmap.PixelWidth),
                Math.Max(scale, 1d / bitmap.PixelHeight)));
        }
        if (bitmap.Format != PixelFormats.Bgra32)
            bitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = new MemoryStream();
        encoder.Save(output);
        if (output.Length > MaxCustomCoverBytes) throw new InvalidDataException("The stored cover would be too large.");
        var png = output.ToArray();
        return (png, DecodeCustomCover(png));
    }

    internal static ImageSource DecodeCustomCover(byte[] bytes)
    {
        using var input = new MemoryStream(bytes, writable: false);
        var image = BitmapFrame.Create(input, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        image.Freeze();
        return image;
    }

    internal static async Task<ImageSource?> ReadSong(Song song, CancellationToken token)
    {
        if (song.HasAudio && await Task.Run(() => PlaybackDetails.ReadCover(song.Path), token).ConfigureAwait(false) is { } embedded)
            return embedded;
        if (song.ExternalId is { } qq && qq.StartsWith("qq:track:", StringComparison.Ordinal) &&
            QqMusicPlaylists.IsMusicId(qq["qq:track:".Length..]))
            return await ReadQq("qq-song", qq["qq:track:".Length..], song.CoverUrl, token).ConfigureAwait(false);
        if (!ExternalMusic.TryGetNetEaseId(song, out var id)) return null;
        return await ReadOnline("song", id, song.CoverUrl, token).ConfigureAwait(false);
    }

    internal static async Task<ImageSource?> ReadPlaylist(ExternalPlaylist playlist, CancellationToken token)
    {
        const string qqPrefix = "qq:playlist:";
        if (playlist.Id.StartsWith(qqPrefix, StringComparison.Ordinal) && long.TryParse(playlist.Id.AsSpan(qqPrefix.Length), out var qqId) && qqId > 0)
            return await ReadQq("qq-playlist", qqId.ToString(System.Globalization.CultureInfo.InvariantCulture), playlist.CoverUrl, token).ConfigureAwait(false);
        const string prefix = "netease:";
        if (!playlist.Id.StartsWith(prefix, StringComparison.Ordinal) ||
            !long.TryParse(playlist.Id.AsSpan(prefix.Length), out var id) || id < 0) return null;
        return await ReadOnline("playlist", id, playlist.CoverUrl, token).ConfigureAwait(false);
    }

    private static Task<ImageSource?> ReadOnline(string kind, long id, string? address, CancellationToken token) =>
        ReadRemote($"{kind}-{id}", async request => CoverUri(address) ?? CoverUri(await FindAddress(kind, id, request).ConfigureAwait(false)), token);

    private static Task<ImageSource?> ReadQq(string kind, string id, string? address, CancellationToken token)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var candidate) || !candidate.IsDefaultPort || candidate.UserInfo.Length != 0 ||
            candidate.IdnHost is not ("y.gtimg.cn" or "qpic.y.qq.com") || candidate.Scheme is not ("http" or "https"))
            return Task.FromResult<ImageSource?>(null);
        var cover = new UriBuilder(candidate) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
        return ReadRemote($"{kind}-{id}", _ => Task.FromResult<Uri?>(cover), token);
    }

    private static async Task<ImageSource?> ReadRemote(string key, Func<CancellationToken, Task<Uri?>> address, CancellationToken token)
    {
        var directory = Path.Combine(ImportedMusicLibrary.DefaultFolder, "Artwork");
        var cache = Path.Combine(directory, $"{key}.img");
        if (await Task.Run(() => ReadCache(cache), token).ConfigureAwait(false) is { } cached) return cached;

        await NetworkSlots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            var requestToken = timeout.Token;
            var cover = await address(requestToken).ConfigureAwait(false);
            if (cover is null) return null;
            var bytes = await Fetch(cover, MaxImageBytes, requestToken).ConfigureAwait(false);
            if (bytes is null) return null;
            var artwork = PlaybackDetails.DecodeCover(bytes);
            if (artwork is not null)
            {
                try
                {
                    Directory.CreateDirectory(directory);
                    var temporary = cache + $".{Guid.NewGuid():N}.tmp";
                    try
                    {
                        await File.WriteAllBytesAsync(temporary, bytes, requestToken);
                        File.Move(temporary, cache, overwrite: true);
                    }
                    finally { File.Delete(temporary); }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            return artwork;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or JsonException ||
                                      error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
        finally { NetworkSlots.Release(); }
    }

    private static ImageSource? ReadCache(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists && file.Length <= MaxImageBytes ? PlaybackDetails.DecodeCover(File.ReadAllBytes(path)) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static Uri? CoverUri(string? address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var candidate) || !candidate.IsDefaultPort ||
            candidate.UserInfo.Length > 0 || !candidate.IdnHost.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase) ||
            (candidate.Scheme != Uri.UriSchemeHttp && candidate.Scheme != Uri.UriSchemeHttps)) return null;
        return new UriBuilder(candidate)
        {
            Scheme = Uri.UriSchemeHttps,
            Port = -1,
            Query = candidate.Query.Length > 0 ? candidate.Query : "param=700y700",
        }.Uri;
    }

    private static async Task<string?> FindAddress(string kind, long id, CancellationToken token)
    {
        var uri = kind == "song"
            ? new Uri($"https://music.163.com/api/song/detail?ids=%5B{id}%5D")
            : new Uri($"https://music.163.com/api/playlist/detail?id={id}");
        var bytes = await Fetch(uri, 256 * 1024, token);
        if (bytes is null) return null;
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (kind == "song" && Property(root, "songs") is { ValueKind: JsonValueKind.Array } songs && songs.GetArrayLength() > 0)
            return String(Property(songs[0], "album"), "picUrl");

        return String(Property(root, "result"), "coverImgUrl") ?? String(Property(root, "playlist"), "coverImgUrl");
    }

    private static JsonElement Property(JsonElement data, string key) =>
        data.ValueKind == JsonValueKind.Object && data.TryGetProperty(key, out var item) ? item : default;

    private static string? String(JsonElement data, string key) =>
        Property(data, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static async Task<byte[]?> Fetch(Uri address, int maximum, CancellationToken token)
    {
        using var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token);
        if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > maximum) return null;
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (await stream.ReadAsync(buffer, token) is var read && read > 0)
        {
            if (output.Length + read > maximum) return null;
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }
}
