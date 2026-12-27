// BY @YUZUCREATION
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;

namespace Otobiyori;

internal sealed class NetEaseDownload(Func<NetEaseSession?>? authorization = null, HttpClient? transport = null)
{
    private const int MaximumBytes = 50 * 1024 * 1024;
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly HttpClient _client = transport ?? DefaultClient;
    private volatile bool _rateLimited;

    internal async Task<(Uri? Stream, AudioIssue Issue, string? Quality)> PlaybackUri(Song song, bool higherQuality, CancellationToken cancellationToken)
    {
        if (!ExternalMusic.TryGetNetEaseId(song, out var trackId)) return (null, AudioIssue.LocalOnly, null);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            int[] bitrates = higherQuality ? [999_000, 320_000, 128_000] : [128_000];
            var source = new DownloadSource(AudioIssue.NoPublicAudio);
            foreach (var bitrate in bitrates)
            {
                source = await ResolveSource(trackId, timeout.Token, playback: true, bitrate: bitrate);
                if (source.Uri is not null || source.Issue is AudioIssue.RateLimited or AudioIssue.AuthorizationExpired) break;
            }
            var quality = source.Format switch
            {
                "flac" => "无损 FLAC",
                "mp3" when source.Bitrate > 0 => $"{source.Bitrate / 1000} kbps MP3",
                "mp3" => "MP3",
                _ => null,
            };
            return (source.Uri, source.Issue, quality);
        }
        catch (Exception error) when (error is HttpRequestException or HttpIOException ||
                                      error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return (null, AudioIssue.NetworkError, null);
        }
    }

    public async Task<AudioIssue> Download(Song song, string destination, Action<long, long> report, CancellationToken cancellationToken)
    {
        if (!ExternalMusic.TryGetNetEaseId(song, out var trackId)) return AudioIssue.LocalOnly;
        if (_rateLimited) return AudioIssue.RateLimited;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var source = await ResolveSource(trackId, timeout.Token);
                if (source.Issue != AudioIssue.None || source.Uri is null) return source.Issue;
                var result = await DownloadFile(source, song, destination, report, timeout.Token);
                if (result != AudioIssue.DownloadServerRejected || attempt == 1) return result;
            }
        }
        catch (Exception error) when (error is HttpRequestException or HttpIOException ||
                                      error is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return AudioIssue.NetworkError;
        }
        catch (Exception error) when (error is NotImplementedException or NotSupportedException)
        {
            return AudioIssue.InvalidDownload;
        }

        return AudioIssue.InvalidDownload;
    }

    private async Task<AudioIssue> DownloadFile(DownloadSource source, Song song, string destination,
        Action<long, long> report, CancellationToken token)
    {
        var uri = source.Uri!;
        var expectedBytes = source.Bytes;
        var expectedDuration = source.Duration > TimeSpan.Zero ? source.Duration : song.Duration;
        if (expectedDuration <= TimeSpan.Zero) return AudioIssue.InvalidDownload;
        report(0, expectedBytes);

        for (var hop = 0; hop < 3; hop++)
        {
            using var response = source.Browser is { } browser
                ? await browser.GetAsync(uri, useAccount: false, token)
                : await _client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (response.Headers.Location is not { } location) return AudioIssue.InvalidDownload;
                uri = new Uri(uri, location);
                if (!IsNetEaseMedia(uri, source.Browser is not null)) return AudioIssue.InvalidDownload;
                continue;
            }

            if (response.StatusCode != HttpStatusCode.OK)
                return response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Gone
                    ? AudioIssue.DownloadServerRejected : ReadStatus(response.StatusCode);

            var contentType = response.Content.Headers.ContentType?.MediaType;
            if (contentType is not ("audio/mpeg" or "audio/mp3" or "application/octet-stream") ||
                (response.Content.Headers.ContentLength is { } announcedBytes && announcedBytes != expectedBytes))
                return AudioIssue.InvalidDownload;

            await using var input = await response.Content.ReadAsStreamAsync(token);
            var buffer = new byte[64 * 1024];
            var signature = new byte[4];
            var total = 0;
            while (total < signature.Length)
            {
                var read = await input.ReadAsync(buffer.AsMemory(0, signature.Length - total), token);
                if (read == 0) return AudioIssue.InvalidDownload;
                buffer.AsSpan(0, read).CopyTo(signature.AsSpan(total));
                total += read;
            }
            if (!AudioFileStreams.IsMp3Header(signature)) return AudioIssue.InvalidDownload;
            var lastReport = Environment.TickCount64;
            await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write))
            {
                await output.WriteAsync(signature, token);
                var length = await input.ReadAsync(buffer, token);
                while (length > 0)
                {
                    total += length;
                    if (total > expectedBytes) return AudioIssue.InvalidDownload;
                    await output.WriteAsync(buffer.AsMemory(0, length), token);
                    var now = Environment.TickCount64;
                    if (now - lastReport >= 100 || total == expectedBytes)
                    {
                        report(total, expectedBytes);
                        lastReport = now;
                    }
                    length = await input.ReadAsync(buffer, token);
                }
            }
            if (total != expectedBytes) return AudioIssue.InvalidDownload;

            var audio = MusicLibrary.OpenAudio(destination, null, TimeSpan.Zero);
            return audio?.Duration is { } duration && duration > TimeSpan.Zero &&
                   Math.Abs((duration - expectedDuration).TotalSeconds) <= 3
                ? AudioIssue.None : AudioIssue.InvalidDownload;
        }

        return AudioIssue.InvalidDownload;
    }

    private async Task<DownloadSource> ResolveSource(long trackId, CancellationToken cancellationToken, bool playback = false,
        int bitrate = 128_000)
    {
        var session = authorization?.Invoke();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var path = !playback && session is { IsValid: true }
            ? $"api/song/enhance/download/url/v1?id={trackId}&level=standard&encodeType=mp3&timestamp={timestamp}"
            : $"api/song/enhance/player/url?id={trackId}&ids=%5B{trackId}%5D&br={bitrate}&timestamp={timestamp}";
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(NetEaseSession.Site, path));
        request.Headers.Referrer = NetEaseSession.Site;
        request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        var browser = session is { IsValid: true } ? session.Browser : null;
        var authorized = browser is not null || session?.Authorize(request) == true;
        using var response = browser is not null
            ? await browser.GetAsync(request.RequestUri!, useAccount: true, cancellationToken)
            : await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (authorized && response.StatusCode == HttpStatusCode.Unauthorized)
            return ExpireSession(session);
        if (!response.IsSuccessStatusCode) return new(ReadStatus(response.StatusCode));

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using var jsonBytes = new MemoryStream();
        var buffer = new byte[4096];
        // The WebView2 response stream accepts reads into buffers at offset zero.
        while (await stream.ReadAsync(buffer, cancellationToken) is var length && length > 0)
        {
            if (jsonBytes.Length + length >= 32 * 1024) return new(AudioIssue.InvalidDownload);
            jsonBytes.Write(buffer, 0, length);
        }
        if (jsonBytes.Length == 0) return new(AudioIssue.InvalidDownload);

        try
        {
            using var json = JsonDocument.Parse(jsonBytes.GetBuffer().AsMemory(0, (int)jsonBytes.Length));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return new(AudioIssue.InvalidDownload);
            if (GetNumber(root, "code") is 429 or -460) return new(ReadStatus(HttpStatusCode.TooManyRequests));
            if (authorized && GetNumber(root, "code") is 301 or -101) return ExpireSession(session);
            var missing = authorized ? AudioIssue.AccountAudioUnavailable : AudioIssue.NoPublicAudio;
            if (!root.TryGetProperty("data", out var data)) return new(missing);
            var track = data.ValueKind == JsonValueKind.Array && data.GetArrayLength() == 1 ? data[0] : data;
            if (track.ValueKind != JsonValueKind.Object) return new(missing);
            var returnedId = GetNumber(track, "id");
            if (returnedId != trackId && (!authorized || returnedId != 0))
                return new(AudioIssue.InvalidDownload);
            if (track.TryGetProperty("freeTrialInfo", out var trial) && trial.ValueKind == JsonValueKind.Object)
                return new(AudioIssue.PreviewOnly);
            if (GetNumber(track, "code") != 200 ||
                !track.TryGetProperty("url", out var address) || address.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(address.GetString()))
            {
                if (GetNumber(track, "fee") != 1) return new(missing);
                return new(authorized ? AudioIssue.AccountAudioUnavailable : AudioIssue.MembershipRequired);
            }
            var format = track.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String ? type.GetString() : null;
            if (!Uri.TryCreate(address.GetString(), UriKind.Absolute, out var uri) ||
                (!authorized && (!track.TryGetProperty("freeTrialInfo", out trial) || trial.ValueKind != JsonValueKind.Null)) ||
                (format != "mp3" && !(playback && format == "flac")) ||
                GetNumber(track, "size") is not (> 0 and <= MaximumBytes))
                return new(AudioIssue.InvalidDownload);

            // Native playback uses HTTPS. The download browser applies its own HTTPS upgrade.
            if ((playback || browser is null) && uri.Scheme == Uri.UriSchemeHttp && uri.IsDefaultPort)
                uri = new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri;
            var duration = GetNumber(track, "time");
            return IsNetEaseMedia(uri, browser is not null)
                ? new(AudioIssue.None, uri, (int)GetNumber(track, "size"),
                    duration is > 0 and <= int.MaxValue ? TimeSpan.FromMilliseconds(duration) : TimeSpan.Zero, browser, format, GetNumber(track, "br"))
                : new(AudioIssue.InvalidDownload);
        }
        catch (JsonException) { return new(AudioIssue.InvalidDownload); }
    }

    private static DownloadSource ExpireSession(NetEaseSession? session)
    {
        session?.Revoke();
        return new(AudioIssue.AuthorizationExpired);
    }

    private AudioIssue ReadStatus(HttpStatusCode status)
    {
        if (status == HttpStatusCode.TooManyRequests)
        {
            _rateLimited = true;
            return AudioIssue.RateLimited;
        }
        return (int)status >= 500 || status == HttpStatusCode.RequestTimeout
            ? AudioIssue.NetworkError : AudioIssue.NoPublicAudio;
    }

    private static long GetNumber(JsonElement item, string key) =>
        item.TryGetProperty(key, out var number) && number.ValueKind == JsonValueKind.Number &&
        number.TryGetInt64(out var value) ? value : 0;

    private static bool IsNetEaseMedia(Uri uri, bool inBrowser) =>
        (uri.Scheme == Uri.UriSchemeHttps || (inBrowser && uri.Scheme == Uri.UriSchemeHttp)) && uri.IsDefaultPort &&
        uri.UserInfo.Length == 0 && uri.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase);

    private sealed record DownloadSource(AudioIssue Issue, Uri? Uri = null, int Bytes = 0, TimeSpan Duration = default,
        NetEaseBrowserTransport? Browser = null, string? Format = null, long Bitrate = 0);
}
