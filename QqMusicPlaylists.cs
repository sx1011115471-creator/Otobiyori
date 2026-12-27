// BY @YUZUCREATION
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Otobiyori;

internal static class QqMusicPlaylists
{
    private const int PageSize = 200;
    private const string PlaylistPrefix = "qq:playlist:";
    private static readonly Regex ShareLinks = new(@"https?://[^\s<>,，。；]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static bool IsQqPlaylist(ExternalPlaylist? playlist) => playlist?.Id.StartsWith("qq:", StringComparison.Ordinal) == true;

    internal static Uri? Page(ExternalPlaylist? playlist) => IdOf(playlist) is { } id
        ? new Uri($"https://y.qq.com/n/ryqq/playlist/{id}") : null;

    internal static async Task<(ExternalPlaylist[] Playlists, int Failed)> ReadBatch(string input, CancellationToken token)
    {
        var entries = new List<string>();
        foreach (var line in input.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var links = ShareLinks.Matches(line);
            if (links.Count > 0) entries.AddRange(links.Select(link => link.Value.TrimEnd(')', '）', '"', '”', ']')));
            else
            {
                var words = line.Split([' ', '\t', ',', '，', ';', '；'], StringSplitOptions.RemoveEmptyEntries);
                if (words.Length > 0 && words.All(word => PositiveId(word).HasValue)) entries.AddRange(words);
            }
        }

        var unique = entries.Distinct(StringComparer.Ordinal).ToArray();
        var found = new ExternalPlaylist?[unique.Length];
        await Parallel.ForEachAsync(Enumerable.Range(0, unique.Length), new ParallelOptions
        {
            CancellationToken = token,
            MaxDegreeOfParallelism = 3,
        }, async (index, cancel) => found[index] = await Read(unique[index], cancel).ConfigureAwait(false)).ConfigureAwait(false);
        return (found.OfType<ExternalPlaylist>().DistinctBy(list => list.Id, StringComparer.Ordinal).ToArray(),
            found.Count(list => list is null));
    }

    internal static (ExternalPlaylist[] Playlists, int Failed) ReadExports(IEnumerable<string> paths, CancellationToken token)
    {
        var lists = new List<ExternalPlaylist>();
        var failed = 0;
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (new FileInfo(path).Length > 16 * 1024 * 1024) { failed++; continue; }
                using var json = JsonDocument.Parse(MusicLibrary.ReadLocalText(path));
                if (json.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in json.RootElement.EnumerateArray()) Add(item);
                }
                else Add(json.RootElement);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { failed++; }
        }
        return (lists.DistinctBy(list => list.Id, StringComparer.Ordinal).ToArray(), failed);

        void Add(JsonElement item)
        {
            if (ReadExport(item) is { } list) lists.Add(list);
            else failed++;
        }
    }

    private static ExternalPlaylist? ReadExport(JsonElement item)
    {
        if (!Text(item, "platform").Equals("qqmusic", StringComparison.OrdinalIgnoreCase) ||
            PositiveId(IdText(item, "id")) is not { } id || Property(item, "tracks") is not { ValueKind: JsonValueKind.Array } tracks)
            return null;

        var songs = new List<Song>();
        foreach (var track in tracks.EnumerateArray())
        {
            var title = Text(track, "title");
            if (title.Length == 0) continue;
            var artist = string.Join(" / ", Text(track, "artist").Split([',', '，'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (artist.Length == 0) artist = "未知歌手";
            var mid = IdText(track, "id");
            var key = IsMusicId(mid) ? $"qq:track:{mid}" : $"qq:metadata:{ExternalMusic.SongKey(title, artist)}";
            songs.Add(new Song(title, artist, "", TimeSpan.FromMilliseconds(Math.Max(0, Number(track, "durationMs") ?? 0)),
                key, AudioIssue.LocalOnly, Text(track, "coverUrl")));
        }
        var name = Text(item, "name");
        return songs.Count == 0 ? null : new ExternalPlaylist($"{PlaylistPrefix}{id}", name.Length == 0 ? $"QQ 音乐歌单 {id}" : name,
            "QQ 音乐", songs, Text(item, "coverUrl"));
    }

    internal static void WriteExport(string path, ExternalPlaylist playlist)
    {
        var id = IdOf(playlist) ?? throw new ArgumentException("Expected a QQ Music playlist.", nameof(playlist));
        var tracks = playlist.Songs.Select((song, index) => new
        {
            index = index + 1,
            title = song.Title,
            artist = song.Artist.Replace(" / ", ", ", StringComparison.Ordinal),
            id = song.ExternalId is { } key && key.StartsWith("qq:track:", StringComparison.Ordinal) ? key["qq:track:".Length..] : null,
            durationMs = song.Duration > TimeSpan.Zero ? (long?)song.Duration.TotalMilliseconds : null,
            coverUrl = string.IsNullOrWhiteSpace(song.CoverUrl) ? null : song.CoverUrl,
        }).ToArray();
        var document = new
        {
            generator = "PlaylistOut", exportedFrom = "Otobiyori", name = playlist.Name, platform = "qqmusic",
            id = id.ToString(CultureInfo.InvariantCulture), sourceUrl = Page(playlist)!.AbsoluteUri,
            coverUrl = string.IsNullOrWhiteSpace(playlist.CoverUrl) ? null : playlist.CoverUrl,
            trackCount = tracks.Length, tracks,
        };
        var options = new JsonSerializerOptions { WriteIndented = true, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
        var staging = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(staging, JsonSerializer.Serialize(document, options));
            File.Move(staging, path, overwrite: true);
        }
        finally { File.Delete(staging); }
    }

    internal static async Task<ExternalPlaylist?> Read(string input, CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var token = deadline.Token;
        try
        {
            if (await ResolveId(input, token) is not { } id) return null;

            var songs = new List<Song>();
            var title = "";
            var cover = "";
            var offset = 0;
            while (offset < 20_000)
            {
                var url = $"https://c.y.qq.com/qzone/fcg-bin/fcg_ucc_getcdinfo_byids_cp.fcg?disstid={id}&type=1&json=1&utf8=1&format=json&onlysong=0&song_begin={offset}&song_num={PageSize}";
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Referrer = new Uri($"https://y.qq.com/n/ryqq/playlist/{id}");
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                await response.Content.LoadIntoBufferAsync(6 * 1024 * 1024, token).ConfigureAwait(false);
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false), cancellationToken: token).ConfigureAwait(false);
                var page = Property(json.RootElement, "cdlist");
                if (Number(json.RootElement, "code") != 0 || page.ValueKind != JsonValueKind.Array || page.GetArrayLength() == 0) return null;
                var list = page[0];
                if (offset == 0)
                {
                    title = Text(list, "dissname");
                    cover = Text(list, "logo");
                }

                var tracks = Property(list, "songlist");
                var total = Number(list, "total_song_num") ?? Number(list, "songnum");
                if (tracks.ValueKind != JsonValueKind.Array || Number(list, "song_begin") is { } start && start != offset) return null;
                foreach (var track in tracks.EnumerateArray())
                    if (ReadSong(track) is { } song) songs.Add(song);

                var count = tracks.GetArrayLength();
                offset += count;
                if (offset >= total || total is null && count < PageSize)
                    return songs.Count == 0 ? null : new ExternalPlaylist($"qq:playlist:{id}",
                        title.Length > 0 ? title : $"QQ 音乐歌单 {id}", "QQ 音乐", songs, cover.Length > 0 ? cover : null);
                if (count == 0) return null;
            }
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
                                      error is OperationCanceledException && !cancellationToken.IsCancellationRequested) { }
        return null;
    }

    private static Song? ReadSong(JsonElement data)
    {
        var title = Text(data, "songname");
        var mid = Text(data, "songmid");
        if (title.Length == 0 || !IsMusicId(mid)) return null;

        var singers = Property(data, "singer");
        var artist = singers.ValueKind == JsonValueKind.Array
            ? string.Join(" / ", singers.EnumerateArray().Select(item => Text(item, "name")).Where(name => name.Length > 0)) : "";
        var album = Text(data, "albummid");
        var cover = IsMusicId(album) ? $"https://y.gtimg.cn/music/photo_new/T002R800x800M000{album}.jpg" : null;
        var duration = TimeSpan.FromSeconds(Math.Max(0, Number(data, "interval") ?? 0));
        return new Song(title, artist.Length == 0 ? "未知歌手" : artist, "", duration, $"qq:track:{mid}", AudioIssue.LocalOnly, cover);
    }

    private static async Task<long?> ResolveId(string input, CancellationToken token)
    {
        if (PositiveId(input.Trim()) is { } direct) return direct;
        var link = ShareLinks.Match(input).Value;
        if (!Uri.TryCreate(link, UriKind.Absolute, out var address)) return null;

        for (var redirects = 0; redirects <= 4 && IsShareHost(address); redirects++)
        {
            var parts = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[^2] is "playlist" or "playsquare" &&
                PositiveId(Path.GetFileNameWithoutExtension(parts[^1])) is { } pathId) return pathId;
            if (address.AbsolutePath.Contains("taoge", StringComparison.OrdinalIgnoreCase) ||
                address.AbsolutePath.EndsWith("/playlist.html", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var field in address.Query.TrimStart('?').Split('&'))
                {
                    var pair = field.Split('=', 2);
                    if (pair.Length == 2 && pair[0] is "id" or "disstid" or "tid" && PositiveId(pair[1]) is { } queryId)
                        return queryId;
                }
            }

            if (redirects == 4 || !address.AbsolutePath.Contains("/fcgi-bin/u", StringComparison.OrdinalIgnoreCase)) return null;
            using var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } next) return null;
            address = next.IsAbsoluteUri ? next : new Uri(address, next);
        }
        return null;
    }

    private static bool IsShareHost(Uri address) => address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort &&
        address.UserInfo.Length == 0 && address.IdnHost is "y.qq.com" or "i.y.qq.com" or "c.y.qq.com" or "c6.y.qq.com";

    internal static bool IsMusicId(string value) => value.Length is > 0 and <= 32 && value.All(char.IsAsciiLetterOrDigit);

    private static long? PositiveId(string value) => long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;

    private static long? IdOf(ExternalPlaylist? playlist) => playlist?.Id.StartsWith(PlaylistPrefix, StringComparison.Ordinal) == true
        ? PositiveId(playlist.Id[PlaylistPrefix.Length..]) : null;

    private static JsonElement Property(JsonElement node, string name) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;

    private static int? Number(JsonElement node, string name) =>
        Property(node, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var number) ? number : null;

    private static string Text(JsonElement node, string name) =>
        Property(node, name) is { ValueKind: JsonValueKind.String } value ? value.GetString()?.Trim() ?? "" : "";

    private static string IdText(JsonElement node, string name) => Property(node, name) is { ValueKind: JsonValueKind.Number } value
        ? value.GetRawText() : Text(node, name);
}
