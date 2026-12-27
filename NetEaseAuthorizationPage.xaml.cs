// BY @YUZUCREATION
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;

namespace Otobiyori;

public partial class NetEaseAuthorizationPage : UserControl
{
    private readonly DispatcherTimer _poller = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly CancellationTokenSource _lifetime = new();
    private static string DataFolder => Path.Combine(ImportedMusicLibrary.DefaultFolder, "NetEaseWeb");

    private WebView2? _browser;
    private Task? _initializing;
    private Task<CoreWebView2Environment>? _environment;
    private HwndSource? _backgroundHost;
    private CoreWebView2Controller? _background;
    private Task<CoreWebView2Controller>? _initializingBackground;
    private Task<CoreWebView2>? _downloadPage;
    private volatile NetEaseSession? _session;
    private bool _checking;
    private bool _signingOut;
    private bool _disposed;
    private bool _windowPresent;
    private bool _navigated;
    private bool _downloadReady;
    private int _authorizationVersion;
    private DateTimeOffset _nextCheck;

    public NetEaseAuthorizationPage()
    {
        InitializeComponent();
        _transfer = new NetEaseBrowserTransport(Dispatcher, GetDownloadBrowserAsync);
        _poller.Tick += (_, _) => _ = CheckAuthorizationAsync();
        Loaded += (_, _) => UpdateBrowserVisibility();
    }

    private readonly NetEaseBrowserTransport _transfer;

    internal event Action? AuthorizationChanged;
    internal event Action? AudioRetryRequested;
    internal NetEaseSession? Session => _session is { IsValid: true } session ? session : null;

    internal async Task RestoreAsync()
    {
        if (_disposed || !Directory.Exists(DataFolder)) return;
        try
        {
            var browser = await GetBackgroundBrowserAsync();
            await CheckAuthorizationAsync(force: true, core: browser);
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (!_disposed && Session is null) AuthorizationStatus.Text = "暂时无法恢复授权，可以打开登录页重试。";
        }
    }

    internal void SetWindowPresent(bool present)
    {
        if (_windowPresent == present) return;
        _windowPresent = present;
        UpdateBrowserVisibility();
    }

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e) => UpdateBrowserVisibility();

    private bool IsBrowserPresented => _windowPresent && IsVisible && IsLoaded && !_disposed;

    private void UpdateBrowserVisibility()
    {
        var present = IsBrowserPresented;
        if (_browser is { } browser) browser.Visibility = present ? Visibility.Visible : Visibility.Hidden;
        if (present)
        {
            _poller.Start();
            _ = OpenLoginPageAsync();
        }
        else _poller.Stop();
    }

    private async void OnOpenLogin(object sender, RoutedEventArgs e) => await OpenLoginPageAsync(reload: true);
    private void OnRetryAudio(object sender, RoutedEventArgs e) => AudioRetryRequested?.Invoke();

    internal void SetDownloadBusy(bool busy) => RetryAudioButton.IsEnabled = !busy;

    private async Task OpenLoginPageAsync(bool reload = false)
    {
        if (!IsBrowserPresented) return;
        if (!await EnsureBrowserAsync() || !IsBrowserPresented) return;
        if (reload || !_navigated)
        {
            WebMessage.Text = "正在打开网易云官方登录页…";
            WebHost.Visibility = Visibility.Hidden;
            try
            {
                _browser!.CoreWebView2.Navigate(NetEaseSession.LoginPage.AbsoluteUri);
                _navigated = true;
            }
            catch (Exception error) when (error is COMException or InvalidOperationException)
            {
                BrowserUnavailable("网易云登录页暂时无法打开，可以重试。");
                return;
            }
        }
        await CheckAuthorizationAsync(force: reload);
    }

    private async Task<bool> EnsureBrowserAsync()
    {
        if (_disposed) return false;
        try
        {
            await (_initializing ??= InitializeBrowserAsync());
            return !_disposed && _browser?.CoreWebView2 is not null;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            BrowserUnavailable("此电脑缺少 Microsoft Edge WebView2 运行库。");
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            BrowserUnavailable("暂时无法打开登录组件，可以重试。");
        }
        return false;
    }

    private async Task InitializeBrowserAsync()
    {
        // Windowed hosting keeps the browser within the main HWND instead of a composition capture window.
        var browser = new WebView2
        {
            Focusable = true,
            AllowExternalDrop = false,
            Visibility = IsBrowserPresented ? Visibility.Visible : Visibility.Hidden,
        };
        KeyboardNavigation.SetIsTabStop(browser, false);
        browser.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Tab) e.Handled = true;
        };
        _browser = browser;
        WebHost.Content = browser;
        var environment = await GetEnvironmentAsync();
        if (_disposed) return;
        await browser.EnsureCoreWebView2Async(environment);
        if (_disposed) return;
        var core = browser.CoreWebView2;
        ConfigureBrowser(core, interactive: true);
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                Dispatcher.BeginInvoke(() =>
                {
                    if (ReferenceEquals(_browser, browser)) BrowserUnavailable("登录组件已退出，可以重试。");
                });
        };
        core.NavigationCompleted += (_, e) =>
        {
            if (_disposed || !ReferenceEquals(_browser, browser)) return;
            WebHost.Visibility = e.IsSuccess ? Visibility.Visible : Visibility.Hidden;
            if (!e.IsSuccess) WebMessage.Text = "网易云登录页加载失败，请重试。";
            _ = CheckAuthorizationAsync(force: true, core: core);
        };
    }

    private Task<CoreWebView2Environment> GetEnvironmentAsync() =>
        _environment ??= CoreWebView2Environment.CreateAsync(userDataFolder: DataFolder);

    private static void ConfigureBrowser(CoreWebView2 core, bool interactive)
    {
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreBrowserAcceleratorKeysEnabled = false;
        core.IsMuted = true;
        core.NavigationStarting += (_, e) =>
        {
            if (!IsAllowedLoginPage(e.Uri)) e.Cancel = true;
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            if (interactive && IsAllowedLoginPage(e.Uri)) core.Navigate(e.Uri);
        };
        core.DownloadStarting += (_, e) => e.Cancel = true;
    }

    private async Task<CoreWebView2> GetBackgroundBrowserAsync()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NetEaseAuthorizationPage));
        var opening = _initializingBackground ??= InitializeBackgroundAsync();
        try { return (await opening).CoreWebView2; }
        catch
        {
            if (ReferenceEquals(_initializingBackground, opening)) ResetBackground();
            throw;
        }
    }

    private async Task<CoreWebView2Controller> InitializeBackgroundAsync()
    {
        var environment = await GetEnvironmentAsync();
        if (_disposed) throw new ObjectDisposedException(nameof(NetEaseAuthorizationPage));
        var window = Window.GetWindow(this) ?? throw new InvalidOperationException("The player window is unavailable.");
        var parent = new WindowInteropHelper(window).Handle;
        if (parent == IntPtr.Zero) throw new InvalidOperationException("The player window is unavailable.");
        // A hidden child host bounds the browser to the player even while it performs requests.
        _backgroundHost = new HwndSource(new HwndSourceParameters("Otobiyori.NetEaseBackground")
        {
            ParentWindow = parent,
            WindowStyle = 0x40000000, // WS_CHILD, without WS_VISIBLE
            Width = 1,
            Height = 1,
        });
        var controller = await environment.CreateCoreWebView2ControllerAsync(_backgroundHost.Handle);
        if (_disposed)
        {
            controller.Close();
            throw new ObjectDisposedException(nameof(NetEaseAuthorizationPage));
        }
        _background = controller;
        controller.IsVisible = false;
        var core = controller.CoreWebView2;
        ConfigureBrowser(core, interactive: false);
        core.NavigationStarting += (_, _) => _downloadReady = false;
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                Dispatcher.BeginInvoke(() =>
                {
                    if (ReferenceEquals(_background, controller)) ResetBackground();
                });
        };
        return controller;
    }

    private void ResetBackground()
    {
        var controller = _background;
        var host = _backgroundHost;
        _background = null;
        _backgroundHost = null;
        _initializingBackground = null;
        _downloadPage = null;
        _downloadReady = false;
        _environment = null;
        try { controller?.Close(); }
        catch (Exception error) when (error is COMException or InvalidOperationException) { }
        finally { host?.Dispose(); }
    }

    private async Task<CoreWebView2> GetDownloadBrowserAsync()
    {
        try
        {
            var core = await GetBackgroundBrowserAsync();
            if (_downloadReady && IsMusicSite(core.Source)) return core;
            if (_downloadPage is null || _downloadPage.IsCompleted) _downloadPage = NavigateForDownloadsAsync(core);
            return await _downloadPage;
        }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            throw new HttpRequestException("The NetEase authorization browser is unavailable.", error);
        }
    }

    private async Task<CoreWebView2> NavigateForDownloadsAsync(CoreWebView2 core)
    {
        var ready = new TaskCompletionSource<CoreWebView2>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Navigated(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.IsSuccess && IsMusicSite(core.Source)) ready.TrySetResult(core);
        }
        core.NavigationCompleted += Navigated;
        try
        {
            core.Navigate(NetEaseSession.Site.AbsoluteUri);
            var browser = await ready.Task.WaitAsync(TimeSpan.FromSeconds(12), _lifetime.Token);
            _downloadReady = true;
            return browser;
        }
        catch (TimeoutException error)
        {
            throw new HttpRequestException("The NetEase download page did not load.", error);
        }
        finally { core.NavigationCompleted -= Navigated; }
    }

    private static bool IsMusicSite(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps &&
        uri.IsDefaultPort && uri.IdnHost == NetEaseSession.Site.IdnHost && uri.UserInfo.Length == 0;

    internal static bool IsAllowedLoginPage(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        var host = uri.IdnHost;
        return host is "music.163.com" or "passport.163.com" or "reg.163.com" or "id.163.com" or "passport.126.net" ||
            host.EndsWith(".music.163.com", StringComparison.Ordinal) || host.EndsWith(".reg.163.com", StringComparison.Ordinal);
    }

    private void BrowserUnavailable(string message)
    {
        if (_disposed) return;
        _browser?.Dispose();
        _browser = null;
        _initializing = null;
        _environment = null;
        _navigated = false;
        WebHost.Content = null;
        WebHost.Visibility = Visibility.Hidden;
        WebMessage.Text = message;
    }

    private async Task CheckAuthorizationAsync(bool force = false, CoreWebView2? core = null)
    {
        core ??= _browser?.CoreWebView2;
        if (_checking || _signingOut || _disposed || core is null) return;
        _checking = true;
        var version = _authorizationVersion;
        try
        {
            var cookies = await core.CookieManager.GetCookiesAsync(NetEaseSession.Site.AbsoluteUri);
            if (_disposed || version != _authorizationVersion) return;
            var header = NetEaseSession.CreateAuthorization(cookies.Select(cookie => (cookie.Name, cookie.Value)));
            if (header is null)
            {
                ApplySession(null);
                _nextCheck = default;
                return;
            }

            if (!force && DateTimeOffset.UtcNow < _nextCheck && (_session is null || _session.Matches(header))) return;
            _nextCheck = DateTimeOffset.UtcNow.AddSeconds(12);
            var session = await NetEaseSession.VerifyAsync(header, core.Settings.UserAgent ?? "", _lifetime.Token);
            if (_disposed || version != _authorizationVersion) return;
            if (session is not null) session.Browser = _transfer;
            ApplySession(session);
            if (session is not null) _nextCheck = DateTimeOffset.UtcNow.AddMinutes(1);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException or
                                      OperationCanceledException or COMException or InvalidOperationException)
        {
            if (!_disposed && version == _authorizationVersion && Session is null)
                AuthorizationStatus.Text = "暂时无法确认授权，稍后会自动重试。";
        }
        finally { _checking = false; }
    }

    private void OnRevoke(object sender, RoutedEventArgs e)
    {
        if (_browser?.CoreWebView2 is not { } core || _signingOut) return;
        _signingOut = true;
        try
        {
            _authorizationVersion++;
            ApplySession(null);
            core.CookieManager.DeleteAllCookies();
            _nextCheck = default;
            core.Navigate(NetEaseSession.LoginPage.AbsoluteUri);
        }
        catch (Exception error) when (error is COMException or InvalidOperationException)
        {
            AuthorizationStatus.Text = "暂时无法清除网页授权，请重试。";
        }
        finally { _signingOut = false; }
    }

    private void ApplySession(NetEaseSession? session)
    {
        if (session is not null && _session is { } existing && existing.IsValid && session.SameAuthorization(existing))
            return;

        var previous = _session;
        var changed = previous is not null || session is not null;
        _session = session;
        previous?.Revoke();
        AuthorizationStatus.Text = session is null ? "尚未授权，请在下方登录网易云音乐。" : $"已授权 · {session.Name}";
        RevokeButton.Visibility = RetryAudioButton.Visibility = session is null ? Visibility.Collapsed : Visibility.Visible;
        if (changed) AuthorizationChanged?.Invoke();
    }

    internal void Close()
    {
        if (_disposed) return;
        _disposed = true;
        _poller.Stop();
        _lifetime.Cancel();
        _session?.Revoke();
        _browser?.Dispose();
        ResetBackground();
    }
}
