// BY @YUZUCREATION
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace Otobiyori;

internal sealed class NetEaseBrowserTransport(Dispatcher dispatcher, Func<Task<CoreWebView2>> getBrowser)
{
    internal async Task<HttpResponseMessage> GetAsync(Uri address, bool useAccount, CancellationToken token)
    {
        if (!address.IsAbsoluteUri || !address.IsDefaultPort ||
            address.UserInfo.Length != 0 ||
            (useAccount ? address.Scheme != Uri.UriSchemeHttps || address.IdnHost != NetEaseSession.Site.IdnHost :
                (address.Scheme != Uri.UriSchemeHttps && address.Scheme != Uri.UriSchemeHttp) ||
                !address.IdnHost.EndsWith(".music.126.net", StringComparison.Ordinal)))
            throw new HttpRequestException("The address is outside the NetEase download service.");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(24));
        try
        {
            var operation = await dispatcher.InvokeAsync(() => FetchAsync(address, useAccount, timeout.Token),
                DispatcherPriority.Normal, timeout.Token);
            return await operation.ConfigureAwait(false);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            throw new HttpRequestException("The authorization browser could not load the response.", error);
        }
    }

    private async Task<HttpResponseMessage> FetchAsync(Uri address, bool useAccount, CancellationToken token)
    {
        var browser = await getBrowser().WaitAsync(token);
        var result = new TaskCompletionSource<HttpResponseMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var canceled = token.Register(() => result.TrySetCanceled(token));
        var receiving = false;

        async void Received(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            if (receiving || result.Task.IsCompleted || e.Request.Method != "GET" ||
                !Uri.TryCreate(e.Request.Uri, UriKind.Absolute, out var issued) || !Matches(address, issued)) return;
            receiving = true;
            try
            {
                var received = e.Response;
                var status = (HttpStatusCode)received.StatusCode;
                var type = Header(received.Headers, "Content-Type");
                var length = Header(received.Headers, "Content-Length");
                var redirect = Header(received.Headers, "Location");
                var stream = status == HttpStatusCode.OK ? await received.GetContentAsync().WaitAsync(token) : null;
                var response = new HttpResponseMessage(status) { Content = new StreamContent(stream ?? Stream.Null) };
                if (type is not null) response.Content.Headers.TryAddWithoutValidation("Content-Type", type);
                if (length is not null) response.Content.Headers.TryAddWithoutValidation("Content-Length", length);
                if (redirect is not null) response.Headers.TryAddWithoutValidation("Location", redirect);
                if (!result.TrySetResult(response)) response.Dispose();
            }
            catch (Exception error) when (error is COMException or InvalidOperationException or IOException or OperationCanceledException)
            {
                result.TrySetException(error);
            }
        }

        browser.WebResourceResponseReceived += Received;
        try
        {
            var url = JsonSerializer.Serialize(address.OriginalString);
            var mode = useAccount ? "same-origin" : "no-cors";
            var credentials = useAccount ? "same-origin" : "omit";
            var redirect = useAccount ? "error" : "follow";
            await browser.ExecuteScriptAsync(
                $"void fetch({url}, {{mode:'{mode}', credentials:'{credentials}', cache:'no-store', redirect:'{redirect}'}}).catch(() => {{}});")
                .WaitAsync(token);
            return await result.Task;
        }
        finally { browser.WebResourceResponseReceived -= Received; }
    }

    private static string? Header(CoreWebView2HttpResponseHeaders headers, string name) =>
        headers.Contains(name) ? headers.GetHeader(name) : null;

    private static bool Matches(Uri expected, Uri actual) => expected == actual ||
        (expected.Scheme == Uri.UriSchemeHttp && actual.Scheme == Uri.UriSchemeHttps && actual.IsDefaultPort &&
         expected.IdnHost == actual.IdnHost && string.Equals(expected.PathAndQuery, actual.PathAndQuery, StringComparison.Ordinal));
}
