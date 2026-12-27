// BY @YUZUCREATION
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Otobiyori;

internal sealed record OnlineAudioFile(Uri Address, string Extension, long Bytes, string License);

internal sealed record OnlineTrack(Song Song, string Provider, Uri Page, Uri? Preview = null, OnlineAudioFile? File = null,
    Uri? Stream = null, KugouTrack? Kugou = null)
{
    public string Title => Song.Title;
    public string Artist => Song.Artist;
    public string Duration => Song.DurationText;
}

internal sealed record OnlineSearchRow(OnlineTrack Track, Song? Target)
{
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Provider => Track.Provider;
    public string Duration => Track.Duration;
    public bool CanDownload => Track.File is not null || ExternalMusic.TryGetNetEaseId(Track.Song, out _);
    public bool CanPlay => CanDownload || Track.Preview is not null || Track.Stream is not null || Track.Kugou is not null;
    public string PlayLabel => Track.Preview is not null ? "在线播放试听" : "在线播放";
    public string PlayHint => Track.Preview is not null ? $"播放{Track.Provider}提供的试听片段" :
        Track.Kugou is not null ? "检查酷狗是否提供可在线播放的音源" :
        CanPlay ? "在音日和中播放" : "此结果请在来源页播放";
    public string DownloadHint => Track.File is { } file ? $"下载公开音频（{file.License}）" :
        CanDownload ? "保存到下载目录并加入下载歌单" :
        "此来源未提供文件下载，请打开来源页";
    public bool CanFill => Target is { HasAudio: false } && IsExactMatch && CanDownload;
    public bool IsExactMatch => Target is { } song && OnlineMusicSearch.IsSameRecording(song, Track.Song);
    public string MatchLabel => Target is null ? "" : IsExactMatch ? "曲名、歌手匹配" : "其他版本";
}

internal static partial class OnlineMusicSearch
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private static readonly char[] ArtistSeparators = ['/', '／', '、', ',', '，', '&', '＆', ';', '；'];

    internal static async Task<(OnlineTrack[] Tracks, string[] Unavailable)> Find(string query, Song? target, CancellationToken token,
        string artist = "", IReadOnlyList<OnlineTrack>? original = null)
    {
        var keywords = artist.Length == 0 ? query : $"{query} {artist}";
        var results = await Task.WhenAll(Query("网易云音乐", cancel => NetEase(keywords, cancel), token),
            Query("QQ 音乐", cancel => Qq(keywords, cancel), token), Query("Apple Music", cancel => Apple(keywords, cancel), token),
            Query(KugouName, cancel => Kugou(keywords, cancel), token), Query(KuwoName, cancel => Kuwo(keywords, cancel), token),
            Query(DeezerName, cancel => Deezer(keywords, cancel), token), Query(AudiusName, cancel => Audius(keywords, cancel), token),
            Query("维基共享资源", cancel => Wikimedia(keywords, cancel), token),
            Query("互联网档案馆", cancel => InternetArchive(keywords, cancel), token)).ConfigureAwait(false);
        var tracks = results.SelectMany(result => result.Tracks ?? []).ToList();
        if (original is not null) tracks.AddRange(original);
        const string qqPrefix = "qq:track:";
        if (target?.ExternalId is { } key && key.StartsWith(qqPrefix, StringComparison.Ordinal) &&
            QqMusicPlaylists.IsMusicId(key[qqPrefix.Length..]))
        {
            tracks.Add(new OnlineTrack(target, "QQ 音乐", new Uri($"https://y.qq.com/n/ryqq/songDetail/{key[qqPrefix.Length..]}")));
        }
        return (Rank(tracks, query, artist, target),
            results.Where(result => result.Tracks is null).Select(result => result.Provider).ToArray());
    }

    internal static OnlineTrack[] Rank(IEnumerable<OnlineTrack> tracks, string title, string artist, Song? target)
    {
        var query = SearchKey(title);
        var singer = SearchKey(artist);
        var terms = title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(SearchKey).Where(term => term.Length > 0).ToArray();

        return tracks.DistinctBy(track => track.Page)
            .OrderByDescending(track => target is not null && IsSameRecording(target, track.Song))
            .ThenByDescending(Score)
            .ThenByDescending(track => track.File is not null || track.Stream is not null || track.Preview is not null ||
                ExternalMusic.TryGetNetEaseId(track.Song, out _))
            .ToArray();

        int Score(OnlineTrack track)
        {
            if (query.Length == 0) return 0;
            var song = SearchKey(track.Title);
            var credits = SearchKey(track.Artist);
            var titleScore = song == query ? 600 :
                singer.Length == 0 && (song + credits == query || credits + song == query) ? 570 :
                song.StartsWith(query, StringComparison.Ordinal) ? 370 :
                song.Contains(query, StringComparison.Ordinal) ? 300 :
                singer.Length == 0 && credits == query ? 270 :
                terms.All(term => song.Contains(term, StringComparison.Ordinal) || credits.Contains(term, StringComparison.Ordinal)) ? 170 : 0;
            if (singer.Length == 0) return titleScore;

            var match = credits == singer || track.Artist.Split(ArtistSeparators,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Any(name => SearchKey(name) == singer);
            return titleScore + (match ? 470 : singer.Length > 1 && credits.Contains(singer, StringComparison.Ordinal) ? 230 : 0);
        }
    }

    private static string SearchKey(string text) => string.Concat(Simplified(text).Normalize(NormalizationForm.FormKC)
        .Where(char.IsLetterOrDigit)).ToUpperInvariant();

    internal static bool IsSameRecording(Song requested, Song candidate) =>
        requested.Artist != "未知歌手" && candidate.Artist != "未知歌手" &&
        ExternalMusic.SongKey(requested.Title, requested.Artist) == ExternalMusic.SongKey(candidate.Title, candidate.Artist) &&
        (requested.Duration <= TimeSpan.Zero || candidate.Duration <= TimeSpan.Zero ||
         Math.Abs((requested.Duration - candidate.Duration).TotalSeconds) <= Math.Max(6, requested.Duration.TotalSeconds * 0.035));

    internal static async Task<Song?> MatchLyrics(Song song, CancellationToken token)
    {
        var duration = song.IsPreview ? song.CatalogDuration : song.Duration;
        if (duration <= TimeSpan.Zero || song.Artist is "" or "未知歌手") return null;

        var title = Simplified(song.Title);
        var artist = Simplified(song.Artist);
        var candidates = await NetEase($"{title} {artist}", token).ConfigureAwait(false);
        var signature = ExternalMusic.SongKey(title, artist);
        var tolerance = Math.Clamp(duration.TotalSeconds * 0.02, 3, 6);
        return candidates.Select(track => track.Song)
            .Where(candidate => candidate.Duration > TimeSpan.Zero &&
                Math.Abs((duration - candidate.Duration).TotalSeconds) <= tolerance &&
                signature == ExternalMusic.SongKey(Simplified(candidate.Title), Simplified(candidate.Artist)))
            .MinBy(candidate => Math.Abs((candidate.Duration - duration).Ticks));
    }

    private static string Simplified(string text)
    {
        if (!text.Any(character => character is >= '\u3400' and <= '\u9FFF')) return text;
        const uint simplifiedChinese = 0x02000000;
        var output = new char[text.Length];
        var length = LCMapStringEx("zh-CN", simplifiedChinese, text, text.Length, output, output.Length,
            IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return length > 0 ? new string(output, 0, length) : text;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int LCMapStringEx(string locale, uint flags, string source, int sourceLength,
        [Out] char[] target, int targetLength, IntPtr version, IntPtr reserved, IntPtr sortHandle);

    private static async Task<(string Provider, OnlineTrack[]? Tracks)> Query(string provider, Func<CancellationToken, Task<OnlineTrack[]>> search,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(9));
        try { return (provider, await search(timeout.Token).ConfigureAwait(false)); }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException ||
                                      error is OperationCanceledException && !token.IsCancellationRequested) { return (provider, null); }
    }

    private static async Task<OnlineTrack[]> NetEase(string query, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://music.163.com/api/search/get/web?type=1&limit=25&offset=0&s={Uri.EscapeDataString(query)}");
        request.Headers.Referrer = new Uri("https://music.163.com/");
        using var data = await Request(request, token).ConfigureAwait(false);
        if (Number(data.RootElement, "code") != 200) throw new JsonException("NetEase search rejected the request.");

        return Items(Property(data.RootElement, "result"), "songs").Select(track =>
        {
            var id = Number(track, "id");
            var title = Text(track, "name");
            return id > 0 && title.Length > 0
                ? new OnlineTrack(new Song(title, ArtistNames(track, "artists"), "", Duration(Number(track, "duration")), $"netease:{id}"),
                    "网易云音乐", new Uri($"https://music.163.com/#/song?id={id}")) : null;
        }).OfType<OnlineTrack>().ToArray();
    }

    private static async Task<OnlineTrack[]> Qq(string query, CancellationToken token)
    {
        var body = new
        {
            comm = new { ct = 24, cv = 0 },
            req = new
            {
                module = "music.search.SearchCgiService", method = "DoSearchForQQMusicDesktop",
                param = new { query, page_num = 1, num_per_page = 20, search_type = 0 },
            },
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://u.y.qq.com/cgi-bin/musicu.fcg")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        request.Headers.Referrer = new Uri("https://y.qq.com/");
        using var data = await Request(request, token).ConfigureAwait(false);
        var response = Property(data.RootElement, "req");
        if (response.ValueKind != JsonValueKind.Object || Number(response, "code") != 0) throw new JsonException("QQ search rejected the request.");
        var list = Property(Property(Property(response, "data"), "body"), "song");

        return Items(list, "list").Select(track =>
        {
            var id = Text(track, "mid");
            var title = Text(track, "name");
            return QqMusicPlaylists.IsMusicId(id) && title.Length > 0
                ? new OnlineTrack(new Song(title, ArtistNames(track, "singer"), "", Duration(Number(track, "interval") * 1000), $"qq:track:{id}"),
                    "QQ 音乐", new Uri($"https://y.qq.com/n/ryqq/songDetail/{id}")) : null;
        }).OfType<OnlineTrack>().ToArray();
    }

    private static async Task<OnlineTrack[]> Apple(string query, CancellationToken token)
    {
        var mainland = await AppleStore(query, "CN", token).ConfigureAwait(false);
        return mainland.Length > 0 ? mainland : await AppleStore(query, "HK", token).ConfigureAwait(false);
    }

    private static async Task<OnlineTrack[]> AppleStore(string query, string country, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://itunes.apple.com/search?entity=song&country={country}&limit=20&term={Uri.EscapeDataString(query)}");
        using var data = await Request(request, token).ConfigureAwait(false);
        return Items(data.RootElement, "results").Select(track =>
        {
            var title = Text(track, "trackName");
            if (title.Length == 0 || !Uri.TryCreate(Text(track, "trackViewUrl"), UriKind.Absolute, out var page) ||
                !page.IsDefaultPort || page.UserInfo.Length != 0 || page.IdnHost is not ("music.apple.com" or "itunes.apple.com") ||
                page.Scheme is not ("http" or "https")) return null;

            var artist = Text(track, "artistName");
            var id = Number(track, "trackId");
            var preview = Uri.TryCreate(Text(track, "previewUrl"), UriKind.Absolute, out var clip) &&
                clip.Scheme == Uri.UriSchemeHttps && clip.IsDefaultPort && clip.UserInfo.Length == 0 &&
                clip.IdnHost.EndsWith(".itunes.apple.com", StringComparison.OrdinalIgnoreCase) ? clip : null;
            return new OnlineTrack(new Song(title, artist.Length == 0 ? "未知歌手" : artist, "", Duration(Number(track, "trackTimeMillis")),
                id > 0 ? $"apple:track:{id}" : null),
                "Apple Music", new UriBuilder(page) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri, preview);
        }).OfType<OnlineTrack>().ToArray();
    }

    private static async Task<JsonDocument> Request(HttpRequestMessage request, CancellationToken token, bool singleQuotedJson = false)
    {
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(2 * 1024 * 1024, token).ConfigureAwait(false);
        if (singleQuotedJson)
            return JsonDocument.Parse(QuoteJsonStrings(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)));
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: token).ConfigureAwait(false);
    }

    private static string ArtistNames(JsonElement node, string key)
    {
        var names = string.Join(" / ", Items(node, key).Select(artist => Text(artist, "name")).Where(name => name.Length != 0));
        return names.Length == 0 ? "未知歌手" : names;
    }

    private static TimeSpan Duration(long milliseconds) => TimeSpan.FromMilliseconds(Math.Clamp(milliseconds, 0, 86_400_000));

    private static IEnumerable<JsonElement> Items(JsonElement node, string key) =>
        Property(node, key) is { ValueKind: JsonValueKind.Array } items ? items.EnumerateArray() : [];

    private static JsonElement Property(JsonElement node, string key) =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) ? value : default;

    private static string Text(JsonElement node, string key) =>
        Property(node, key) is { ValueKind: JsonValueKind.String } text ? text.GetString()?.Trim() ?? "" : "";

    private static long Number(JsonElement node, string key) =>
        Property(node, key) is { ValueKind: JsonValueKind.Number } number && number.TryGetInt64(out var value) ? value : 0;
}
