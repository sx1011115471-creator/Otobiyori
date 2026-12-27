// BY @YUZUCREATION
using System.Net.Http;
using System.Text.Json;

namespace Otobiyori;

internal sealed class NetEaseSession
{
    internal static readonly Uri Site = new("https://music.163.com/");
    internal static readonly Uri LoginPage = new(Site, "#/login");
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
    private readonly string _authorization;
    private readonly string _userAgent;
    private volatile bool _valid = true;

    private NetEaseSession(string authorization, string name, string userAgent)
    {
        _authorization = authorization;
        _userAgent = userAgent;
        Name = name;
    }

    internal string Name { get; }
    internal bool IsValid => _valid;
    internal NetEaseBrowserTransport? Browser { get; set; }

    internal bool Matches(string authorization) => string.Equals(_authorization, authorization, StringComparison.Ordinal);
    internal bool SameAuthorization(NetEaseSession other) => Matches(other._authorization) && Name == other.Name;

    internal void Revoke() => _valid = false;

    internal bool Authorize(HttpRequestMessage request)
    {
        if (!_valid || !CanSendAuthorization(request.RequestUri)) return false;
        if (_userAgent.Length > 0) request.Headers.TryAddWithoutValidation("User-Agent", _userAgent);
        return request.Headers.TryAddWithoutValidation("Cookie", _authorization);
    }

    internal static string? CreateAuthorization(IEnumerable<(string Name, string Value)> cookies)
    {
        var selected = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, value) in cookies)
        {
            if (name is "MUSIC_U" or "__csrf" && value.Length is > 0 and <= 4096 &&
                value.All(ch => ch is >= '\x21' and <= '\x7e' and not (';' or ',' or '"' or '\\')))
                selected.TryAdd(name, value);
        }
        if (!selected.TryGetValue("MUSIC_U", out var token)) return null;
        return selected.TryGetValue("__csrf", out var csrf) ? $"MUSIC_U={token}; __csrf={csrf}" : $"MUSIC_U={token}";
    }

    internal static async Task<NetEaseSession?> VerifyAsync(string authorization, string userAgent, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Site, "api/nuser/account/get"));
        request.Headers.Referrer = Site;
        request.Headers.TryAddWithoutValidation("Cookie", authorization);
        if (userAgent.Length > 0) request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var contents = await response.Content.ReadAsStreamAsync(timeout.Token);
        var buffer = new byte[64 * 1024];
        var length = await contents.ReadAtLeastAsync(buffer, buffer.Length, false, timeout.Token);
        if (length <= 0 || length == buffer.Length) return null;
        var nickname = ReadAccountName(buffer.AsMemory(0, length));
        return nickname is null ? null : new NetEaseSession(authorization, nickname, userAgent);
    }

    internal static string? ReadAccountName(ReadOnlyMemory<byte> bytes)
    {
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (Number(root, "code") != 200 || !root.TryGetProperty("account", out var account) ||
            Number(account, "id") <= 0) return null;
        if (root.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object &&
            profile.TryGetProperty("nickname", out var nickname) && nickname.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(nickname.GetString()))
            return nickname.GetString();
        return "网易云账号";
    }

    private static bool CanSendAuthorization(Uri? address) =>
        address is { IsAbsoluteUri: true, IsDefaultPort: true } &&
        address.Scheme == Uri.UriSchemeHttps && address.IdnHost == Site.IdnHost && address.UserInfo.Length == 0;

    private static long Number(JsonElement root, string key) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var number) &&
        number.ValueKind == JsonValueKind.Number && number.TryGetInt64(out var value) ? value : 0;
}
