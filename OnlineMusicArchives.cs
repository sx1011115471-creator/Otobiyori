// BY @YUZUCREATION
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Otobiyori;

internal static partial class OnlineMusicSearch
{
    private const string CommonsName = "维基共享资源";
    private const string ArchiveName = "互联网档案馆";

    private static async Task<OnlineTrack[]> Wikimedia(string query, CancellationToken token)
    {
        var search = Uri.EscapeDataString($"filetype:audio {query}");
        using var request = CatalogRequest(
            $"https://commons.wikimedia.org/w/api.php?action=query&generator=search&gsrnamespace=6&gsrlimit=12&gsrsearch={search}" +
            "&prop=videoinfo&viprop=url%7Csize%7Cmime%7Cmediatype%7Cextmetadata&viextmetadatafilter=Artist%7CLicenseShortName%7CLicenseUrl&format=json&formatversion=2");
        using var data = await Request(request, token).ConfigureAwait(false);
        if (Property(data.RootElement, "error").ValueKind == JsonValueKind.Object)
            throw new JsonException("Wikimedia could not search this query.");

        return Items(Property(data.RootElement, "query"), "pages").OrderBy(page => Number(page, "index")).Select(page =>
        {
            var media = Items(page, "videoinfo").FirstOrDefault();
            var title = Text(page, "title");
            var id = Number(page, "pageid");
            if (id <= 0 || !title.StartsWith("File:", StringComparison.Ordinal)) return null;
            var metadata = Property(media, "extmetadata");
            var artist = PlainText(Text(Property(metadata, "Artist"), "value"));
            var license = PublicLicense(Text(Property(metadata, "LicenseUrl"), "value"));
            var label = Text(Property(metadata, "LicenseShortName"), "value");
            if (license is null && label is "Public domain" or "CC0") license = label;
            if (!Uri.TryCreate(Text(media, "url"), UriKind.Absolute, out var address) ||
                address.IdnHost != "upload.wikimedia.org" || !OnlineAudioTransfer.IsMediaAddress(address) ||
                Path.GetExtension(address.AbsolutePath).ToLowerInvariant() is not (".mp3" or ".ogg" or ".oga") ||
                Text(media, "mediatype") != "AUDIO")
                return null;

            var length = Number(media, "size");
            var extension = address.AbsolutePath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) ? ".mp3" : ".ogg";
            var file = license is not null && length is > 0 and <= OnlineAudioTransfer.MaximumBytes
                ? new OnlineAudioFile(address, extension, length, license) : null;
            var song = new Song(Path.GetFileNameWithoutExtension(title[5..]).Replace('_', ' '), KnownArtist(artist), "",
                Seconds(media, "duration"), $"commons:{id}");
            return new OnlineTrack(song, CommonsName, new Uri($"https://commons.wikimedia.org/?curid={id}"), File: file);
        }).OfType<OnlineTrack>().ToArray();
    }

    private static async Task<OnlineTrack[]> InternetArchive(string query, CancellationToken token)
    {
        var words = query.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var filter = Uri.EscapeDataString($"mediatype:audio AND licenseurl:* AND (title:\"{words}\" OR creator:\"{words}\")");
        using var request = CatalogRequest($"https://archive.org/advancedsearch.php?q={filter}&rows=5&output=json" +
            "&fl%5B%5D=identifier&fl%5B%5D=title&fl%5B%5D=creator");
        using var data = await Request(request, token).ConfigureAwait(false);
        var items = Items(Property(data.RootElement, "response"), "docs").Where(item =>
        {
            var id = Text(item, "identifier");
            return id.Length is > 0 and <= 100 && char.IsAsciiLetterOrDigit(id[0]) &&
                id.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');
        });
        return await Task.WhenAll(items.Select(item => ReadArchiveItem(item, token))).ConfigureAwait(false);
    }

    private static async Task<OnlineTrack> ReadArchiveItem(JsonElement item, CancellationToken token)
    {
        var id = Text(item, "identifier");
        var page = new Uri($"https://archive.org/details/{id}");
        var title = Text(item, "title");
        var artist = KnownArtist(TextOrList(item, "creator"));
        var fallback = new OnlineTrack(new Song(title.Length > 0 ? title : id, artist, "", TimeSpan.Zero, $"archive:{id}"),
            ArchiveName, page);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(4));
        try
        {
            using var request = CatalogRequest($"https://archive.org/metadata/{id}");
            using var data = await Request(request, timeout.Token).ConfigureAwait(false);
            var metadata = Property(data.RootElement, "metadata");
            var license = PublicLicense(TextOrList(metadata, "licenseurl"));
            if (license is null || True(data.RootElement, "is_dark") || True(metadata, "access-restricted-item") || True(metadata, "nodownload"))
                return fallback;

            foreach (var track in Items(data.RootElement, "files"))
            {
                var name = Text(track, "name");
                if (!name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || True(track, "private") ||
                    !long.TryParse(TextOrNumber(track, "size"), CultureInfo.InvariantCulture, out var bytes) ||
                    bytes is <= 0 or > OnlineAudioTransfer.MaximumBytes) continue;
                var segments = name.Split('/');
                if (segments.Any(segment => segment.Length == 0 || segment is "." or "..")) continue;
                var address = new Uri($"https://archive.org/download/{id}/{string.Join('/', segments.Select(Uri.EscapeDataString))}");
                var trackTitle = Text(track, "title");
                var trackArtist = Text(track, "artist");
                var song = new Song(trackTitle.Length > 0 ? trackTitle : Path.GetFileNameWithoutExtension(segments[^1]),
                    trackArtist.Length > 0 ? trackArtist : artist, "", Seconds(track, "length"), $"archive:{id}:{name}");
                return new OnlineTrack(song, ArchiveName, page, File: new OnlineAudioFile(address, ".mp3", bytes, license));
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException) { }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        return fallback;
    }

    private static HttpRequestMessage CatalogRequest(string address)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd($"Otobiyori/{typeof(OnlineMusicSearch).Assembly.GetName().Version} (desktop audio player)");
        return request;
    }

    private static string? PublicLicense(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var link) || link.IdnHost is not ("creativecommons.org" or "www.creativecommons.org") ||
            link.Scheme is not ("http" or "https") || !link.IsDefaultPort || link.UserInfo.Length != 0) return null;
        var path = link.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (path.Length < 2) return null;
        if (path[0] == "publicdomain") return path[1] switch { "mark" => "Public domain", "zero" => "CC0", _ => null };
        if (path[0] != "licenses") return null;
        return path[1] is "by" or "by-sa" or "by-nc" or "by-nc-sa" or "by-nd" or "by-nc-nd"
            ? $"CC {path[1].ToUpperInvariant()}" : null;
    }

    private static string PlainText(string html) => WebUtility.HtmlDecode(Regex.Replace(html[..Math.Min(html.Length, 2048)], "<[^>]+>", "")).Trim();
    private static string KnownArtist(string text) => text.Length > 0 ? text : "未知歌手";
    private static bool True(JsonElement node, string key) =>
        Property(node, key).ValueKind == JsonValueKind.True || TextOrNumber(node, key) is "true" or "1";

    private static string TextOrList(JsonElement node, string key) =>
        Property(node, key).ValueKind == JsonValueKind.Array
            ? string.Join(" / ", Items(node, key).Where(item => item.ValueKind == JsonValueKind.String).Select(item => item.GetString()))
            : Text(node, key);

    private static string TextOrNumber(JsonElement node, string key) =>
        Property(node, key) is { ValueKind: JsonValueKind.Number } value ? value.GetRawText() : Text(node, key);

    private static TimeSpan Seconds(JsonElement node, string key) =>
        double.TryParse(TextOrNumber(node, key), CultureInfo.InvariantCulture, out var number) && number is > 0 and <= 86_400
            ? TimeSpan.FromSeconds(number) : TimeSpan.Zero;
}
