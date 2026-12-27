// BY @YUZUCREATION
using System.IO;
using System.Net;
using System.Net.Http;

namespace Otobiyori;

internal static class OnlineAudioTransfer
{
    internal const int MaximumBytes = 50 * 1024 * 1024;
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

    internal static bool IsMediaAddress(Uri source)
    {
        if (source.Scheme != Uri.UriSchemeHttps || !source.IsDefaultPort || source.UserInfo.Length != 0) return false;
        var host = source.IdnHost;
        return host is "upload.wikimedia.org" or "archive.org" or "api.audius.co" or "creatornode.audius.co" or "sharefs.kugou.com" ||
            IsDeezerPreview(host) ||
            host.EndsWith(".archive.org", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".itunes.apple.com", StringComparison.OrdinalIgnoreCase) ||
            host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsKugouMedia(Uri address) => address.IdnHost == "sharefs.kugou.com" && IsMediaAddress(address);

    internal static bool IsDeezerPreview(string host) => host == "cdnt-preview.dzcdn.net" ||
        host.StartsWith("cdns-preview-", StringComparison.Ordinal) && host.EndsWith(".dzcdn.net", StringComparison.Ordinal);

    private static bool IsAudiusStorage(Uri address)
    {
        if (address.Scheme != Uri.UriSchemeHttps || !address.IsDefaultPort || address.UserInfo.Length != 0) return false;
        var labels = address.IdnHost.Split('.');
        return labels is ["validator", var account, "r2", "cloudflarestorage", "com"] &&
            account.Length == 32 && account.All(char.IsAsciiHexDigit);
    }

    internal static async Task<byte[]> Buffer(Uri address, CancellationToken token)
    {
        using var response = await Open(address, token).ConfigureAwait(false);
        await response.Content.LoadIntoBufferAsync(MaximumBytes, token).ConfigureAwait(false);
        return await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
    }

    internal static async Task<AudioIssue> Download(OnlineAudioFile file, string destination, Action<long, long> report,
        CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var transfer = timeout.Token;
            using var response = await Open(file.Address, transfer).ConfigureAwait(false);
            if (response.Content.Headers.ContentLength is { } size && size != file.Bytes) return AudioIssue.InvalidDownload;
            report(0, file.Bytes);
            await using var input = await response.Content.ReadAsStreamAsync(transfer).ConfigureAwait(false);
            await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 64 * 1024, useAsync: true);
            var buffer = new byte[64 * 1024];
            var read = await input.ReadAtLeastAsync(buffer, 4, false, transfer).ConfigureAwait(false);
            if (read < 4 || (file.Extension == ".mp3" ? !AudioFileStreams.IsMp3Header(buffer) : !buffer.AsSpan(0, 4).SequenceEqual("OggS"u8)))
                return AudioIssue.InvalidDownload;
            var total = 0L;
            var lastReport = Environment.TickCount64;
            while (read > 0)
            {
                total += read;
                if (total > file.Bytes || total > MaximumBytes) return AudioIssue.InvalidDownload;
                await output.WriteAsync(buffer.AsMemory(0, read), transfer).ConfigureAwait(false);
                var now = Environment.TickCount64;
                if (now - lastReport >= 100 || total == file.Bytes)
                {
                    report(total, file.Bytes);
                    lastReport = now;
                }
                read = await input.ReadAsync(buffer, transfer).ConfigureAwait(false);
            }
            return total == file.Bytes ? AudioIssue.None : AudioIssue.InvalidDownload;
        }
        catch (InvalidDataException) { return AudioIssue.InvalidDownload; }
        catch (Exception error) when (error is HttpRequestException or HttpIOException ||
                                      error is OperationCanceledException && !token.IsCancellationRequested)
        {
            return AudioIssue.NetworkError;
        }
    }

    private static async Task<HttpResponseMessage> Open(Uri source, CancellationToken token)
    {
        var audius = source.IdnHost == "api.audius.co" && source.AbsolutePath.StartsWith("/v1/tracks/", StringComparison.Ordinal);
        var kugou = IsKugouMedia(source);
        for (var redirect = 0; redirect < 4; redirect++)
        {
            var allowed = kugou ? IsKugouMedia(source) : IsMediaAddress(source) || audius && IsAudiusStorage(source);
            if (!allowed)
                throw new InvalidDataException("The audio address is outside the provider's media service.");
            using var request = new HttpRequestMessage(HttpMethod.Get, source);
            request.Headers.CacheControl = new() { NoStore = true };
            request.Headers.UserAgent.ParseAdd($"Otobiyori/{typeof(OnlineAudioTransfer).Assembly.GetName().Version} (desktop audio player)");
            var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect && response.Headers.Location is { } location)
            {
                response.Dispose();
                source = new Uri(source, location);
                continue;
            }
            try
            {
                response.EnsureSuccessStatusCode();
                var type = response.Content.Headers.ContentType?.MediaType;
                if (type is null || (!type.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) &&
                                      type is not ("application/ogg" or "application/octet-stream")))
                    throw new InvalidDataException("The response does not contain audio.");
                if (response.Content.Headers.ContentLength > MaximumBytes) throw new InvalidDataException("The audio file is too large.");
                return response;
            }
            catch
            {
                response.Dispose();
                throw;
            }
        }
        throw new InvalidDataException("The audio address redirected too many times.");
    }
}
