// BY @YUZUCREATION
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace Otobiyori;

internal sealed record KugouTrack(string Hash, long AlbumId);

internal static partial class OnlineMusicSearch
{
    private const string KugouName = "酷狗音乐";
    private const string KuwoName = "酷我音乐";
    private const string DeezerName = "Deezer";
    private const string AudiusName = "Audius";
    private static readonly Uri AudiusSite = new("https://audius.co/");

    private static async Task<OnlineTrack[]> Kugou(string query, CancellationToken token)
    {
        using var request = CatalogRequest("https://mobiles.kugou.com/api/v3/search/song?format=json&page=1&pagesize=15&showtype=1&keyword=" +
            Uri.EscapeDataString(query));
        using var data = await Request(request, token).ConfigureAwait(false);
        if (Number(data.RootElement, "status") != 1) throw new JsonException("Kugou search failed.");

        return Items(Property(data.RootElement, "data"), "info").Select(track =>
        {
            var hash = Text(track, "hash");
            var title = PlainText(Text(track, "songname"));
            if (hash.Length != 32 || !hash.All(char.IsAsciiHexDigit) || title.Length == 0) return null;
            hash = hash.ToLowerInvariant();
            var album = long.TryParse(TextOrNumber(track, "album_id"), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
                ? id : 0;
            var fragment = album > 0 ? $"hash={hash}&album_id={album}" : $"hash={hash}";
            var artist = KnownArtist(PlainText(Text(track, "singername")));
            return new OnlineTrack(new Song(title, artist, "", Seconds(track, "duration"), $"kugou:track:{hash}"),
                KugouName, new Uri($"https://www.kugou.com/song/#{fragment}"), Kugou: new KugouTrack(hash, album));
        }).OfType<OnlineTrack>().ToArray();
    }

    internal static async Task<(Uri? Address, AudioIssue Issue)> ResolveKugou(KugouTrack track, TimeSpan catalogDuration,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        var album = track.AlbumId > 0 ? $"&album_id={track.AlbumId}" : "";
        using var request = CatalogRequest($"https://m.kugou.com/app/i/getSongInfo.php?cmd=playInfo&hash={track.Hash}{album}");
        try
        {
            using var data = await Request(request, timeout.Token).ConfigureAwait(false);
            var song = data.RootElement;
            var payment = TextOrNumber(song, "pay_type");
            if (Text(song, "error").Contains("付费", StringComparison.Ordinal) ||
                long.TryParse(payment, NumberStyles.None, CultureInfo.InvariantCulture, out var priceType) && priceType > 0)
                return (null, AudioIssue.MembershipRequired);

            var duration = Seconds(song, "timeLength");
            if (Number(song, "status") != 1 || payment != "0" ||
                !string.Equals(Text(song, "hash"), track.Hash, StringComparison.OrdinalIgnoreCase) ||
                duration <= TimeSpan.Zero ||
                catalogDuration > TimeSpan.Zero && Math.Abs((duration - catalogDuration).TotalSeconds) > 2 ||
                Number(song, "fileSize") is <= 0 or > OnlineAudioTransfer.MaximumBytes ||
                !Uri.TryCreate(Text(song, "url"), UriKind.Absolute, out var address) ||
                !OnlineAudioTransfer.IsKugouMedia(address))
                return (null, AudioIssue.NoPublicAudio);

            return (address, AudioIssue.None);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
                                      error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return (null, AudioIssue.NetworkError);
        }
    }

    internal static async Task<OnlineTrack?> FindKugouAlternative(OnlineTrack original, OnlineTrack[] results, CancellationToken token)
    {
        if (original.Kugou is not { } kugou || original.Song.Duration <= TimeSpan.Zero || original.Artist == "未知歌手")
            return null;

        var title = SearchKey(original.Title);
        var artists = ArtistKeys(original.Artist);
        if (title.Length == 0 || artists.Length == 0) return null;

        var duration = original.Song.Duration.TotalSeconds;
        var tolerance = Math.Min(15, duration * 0.1);
        var checkedHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { kugou.Hash };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            var alternative = await FindAvailable(results).ConfigureAwait(false);
            if (alternative is not null) return alternative;

            var credits = string.Join(" ", original.Artist.Split(ArtistSeparators, StringSplitOptions.TrimEntries |
                StringSplitOptions.RemoveEmptyEntries));
            var (_, targeted) = await Query(KugouName, cancel => Kugou($"{original.Title} {credits}", cancel), timeout.Token)
                .ConfigureAwait(false);
            return targeted is null ? null : await FindAvailable(targeted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }

        async Task<OnlineTrack?> FindAvailable(IEnumerable<OnlineTrack> tracks)
        {
            var candidates = tracks.Where(candidate => candidate.Kugou is not null && candidate.Song.Duration > TimeSpan.Zero &&
                    Math.Abs(candidate.Song.Duration.TotalSeconds - duration) <= tolerance && SearchKey(candidate.Title) == title &&
                    ArtistKeys(candidate.Artist).SequenceEqual(artists))
                .OrderBy(candidate => Math.Abs(candidate.Song.Duration.TotalSeconds - duration))
                .Where(candidate => checkedHashes.Add(candidate.Kugou!.Hash))
                .Take(2);
            foreach (var candidate in candidates)
            {
                var (address, _) = await ResolveKugou(candidate.Kugou!, candidate.Song.Duration, timeout.Token).ConfigureAwait(false);
                if (address is not null) return candidate;
            }
            return null;
        }

        static string[] ArtistKeys(string artist) => artist.Split(ArtistSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Select(SearchKey).Where(name => name.Length > 0).Distinct().Order(StringComparer.Ordinal).ToArray();
    }

    private static async Task<OnlineTrack[]> Kuwo(string query, CancellationToken token)
    {
        using var request = CatalogRequest("https://search.kuwo.cn/r.s?ft=music&itemset=web_2013&client=kt&pn=0&rn=15&rformat=json&encoding=utf8&all=" +
            Uri.EscapeDataString(query));
        using var data = await Request(request, token, singleQuotedJson: true).ConfigureAwait(false);
        if (Property(data.RootElement, "TOTAL").ValueKind is not (JsonValueKind.Number or JsonValueKind.String))
            throw new JsonException("Kuwo search failed.");

        return Items(data.RootElement, "abslist").Select(track =>
        {
            const string prefix = "MUSIC_";
            var key = Text(track, "MUSICRID");
            var title = PlainText(Text(track, "SONGNAME"));
            if (!key.StartsWith(prefix, StringComparison.Ordinal) || title.Length == 0 ||
                !long.TryParse(key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) return null;
            var artist = KnownArtist(PlainText(Text(track, "ARTIST")));
            return new OnlineTrack(new Song(title, artist, "", Seconds(track, "DURATION"), $"kuwo:track:{id}"),
                KuwoName, new Uri($"https://www.kuwo.cn/play_detail/{id}"));
        }).OfType<OnlineTrack>().ToArray();
    }

    private static string QuoteJsonStrings(string body)
    {
        var json = new StringBuilder(body.Length);
        var quote = '\0';
        for (var index = 0; index < body.Length; index++)
        {
            var character = body[index];
            if (quote == '\0' && character is '\'' or '"')
            {
                quote = character;
                json.Append('"');
            }
            else if (character == quote)
            {
                quote = '\0';
                json.Append('"');
            }
            else if (quote != '\0' && character == '\\' && index + 1 < body.Length)
            {
                var escaped = body[++index];
                if (quote != '\'' || escaped != '\'') json.Append('\\');
                json.Append(escaped);
            }
            else
            {
                if (quote == '\'' && character == '"') json.Append('\\');
                json.Append(character);
            }
        }
        return json.ToString();
    }

    private static async Task<OnlineTrack[]> Deezer(string query, CancellationToken token)
    {
        using var request = CatalogRequest("https://api.deezer.com/search/track?limit=15&q=" + Uri.EscapeDataString(query));
        using var data = await Request(request, token).ConfigureAwait(false);
        if (Property(data.RootElement, "error").ValueKind == JsonValueKind.Object) throw new JsonException("Deezer search failed.");

        return Items(data.RootElement, "data").Select(track =>
        {
            var id = Number(track, "id");
            var title = Text(track, "title");
            if (id <= 0 || title.Length == 0) return null;
            var artist = KnownArtist(Text(Property(track, "artist"), "name"));
            var preview = Uri.TryCreate(Text(track, "preview"), UriKind.Absolute, out var clip) &&
                OnlineAudioTransfer.IsMediaAddress(clip) && OnlineAudioTransfer.IsDeezerPreview(clip.IdnHost) ? clip : null;
            return new OnlineTrack(new Song(title, artist, "", Seconds(track, "duration"), $"deezer:track:{id}"),
                DeezerName, new Uri($"https://www.deezer.com/track/{id}"), Preview: preview);
        }).OfType<OnlineTrack>().ToArray();
    }

    private static async Task<OnlineTrack[]> Audius(string query, CancellationToken token)
    {
        using var request = CatalogRequest("https://api.audius.co/v1/tracks/search?limit=12&app_name=Otobiyori&query=" +
            Uri.EscapeDataString(query));
        using var data = await Request(request, token).ConfigureAwait(false);
        if (Property(data.RootElement, "data").ValueKind != JsonValueKind.Array) throw new JsonException("Audius search failed.");

        return Items(data.RootElement, "data").Select(track =>
        {
            var id = Text(track, "id");
            var title = Text(track, "title");
            var permalink = Text(track, "permalink");
            if (id.Length is 0 or > 32 || !id.All(char.IsAsciiLetterOrDigit) || title.Length == 0 ||
                !permalink.StartsWith('/') || !Uri.TryCreate(AudiusSite, permalink, out var page) ||
                page.IdnHost != AudiusSite.IdnHost || page.Scheme != Uri.UriSchemeHttps || !page.IsDefaultPort || page.UserInfo.Length != 0) return null;
            var artist = KnownArtist(Text(Property(track, "user"), "name"));
            var stream = Property(track, "is_streamable").ValueKind == JsonValueKind.True && !True(track, "is_stream_gated") &&
                Property(Property(track, "access"), "stream").ValueKind != JsonValueKind.False
                ? new Uri($"https://api.audius.co/v1/tracks/{id}/stream?app_name=Otobiyori") : null;
            return new OnlineTrack(new Song(title, artist, "", Seconds(track, "duration"), $"audius:track:{id}"),
                AudiusName, page, Stream: stream);
        }).OfType<OnlineTrack>().ToArray();
    }
}
