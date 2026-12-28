// BY @YUZUCREATION
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace Otobiyori;

internal sealed class PubgMatchMonitor(Dispatcher dispatcher, Action<bool> matchChanged, Action<string> showStatus) : IDisposable
{
    private CancellationTokenSource? _session;
    private bool _inMatch;

    internal void SetEnabled(bool enabled)
    {
        if (enabled == (_session is not null)) return;
        if (!enabled)
        {
            Dispose();
            SetMatch(false);
            return;
        }

        var session = new CancellationTokenSource();
        _session = session;
        showStatus("等待 PUBG 进入前台");
        _ = Task.Run(() => Watch(session));
    }

    public void Dispose()
    {
        var session = _session;
        _session = null;
        session?.Cancel();
    }

    private void SetMatch(bool active)
    {
        if (_inMatch == active) return;
        _inMatch = active;
        matchChanged(active);
    }

    private async Task Watch(CancellationTokenSource session)
    {
        var token = session.Token;
        using var capture = new PubgFrameCapture();
        var match = new PubgMatchState();
        var log = new PubgSessionLog();
        var lastStatus = "";
        var previousMatch = false;
        var missingFrames = 0;
        var lastPicture = "";
        try
        {
            while (!token.IsCancellationRequested)
            {
                var delay = 1600;
                string status;
                try
                {
                    var window = ForegroundGame(out var running);
                    if (match.Active && log.HasLeftMatch()) match.End();
                    if (window == IntPtr.Zero)
                    {
                        capture.Dispose();
                        missingFrames = 0;
                        match.NoFrame(running);
                        if (!running) lastPicture = "";
                        status = match.Active ? "对局中 · 等待游戏返回前台或离局" :
                            lastPicture.Length > 0 ? lastPicture : "等待 PUBG 进入前台";
                    }
                    else
                    {
                        using var frame = capture.Capture(window, match.Active);
                        var detection = frame is null ? null : PubgHud.Matches(frame, match.Active);
                        if (detection is null)
                        {
                            match.NoFrame(gameRunning: true);
                            missingFrames++;
                            if (missingFrames >= 4) lastPicture = "暂时读不到 PUBG 画面，可尝试无边框窗口模式";
                        }
                        else
                        {
                            missingFrames = 0;
                            lastPicture = $"已读取 PUBG 画面（{capture.ClientSize.Width} × {capture.ClientSize.Height}）";
                            var wasActive = match.Active;
                            match.Observe(detection.Value);
                            if (match.Active && !wasActive) log.MarkStart();
                        }

                        delay = match.Confirming ? 350 : match.Active ? 2000 : 800;
                        status = missingFrames >= 4 ? lastPicture :
                            match.Active ? "已识别对局 · 等待结算或返回大厅" : "正在识别 PUBG 运输机座位图";
                    }
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or ExternalException or
                                              ArgumentException or NotSupportedException)
                {
                    capture.Dispose();
                    match.NoFrame(gameRunning: true);
                    status = "暂时无法读取 PUBG 画面，正在重试";
                }

                var active = match.Active;
                if (lastStatus != status || previousMatch != active)
                {
                    lastStatus = status;
                    previousMatch = active;
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (!ReferenceEquals(_session, session)) return;
                        showStatus(status);
                        SetMatch(active);
                    }, DispatcherPriority.Background, token);
                }
                await Task.Delay(delay, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || dispatcher.HasShutdownStarted) { }
        finally { session.Dispose(); }
    }

    private static IntPtr ForegroundGame(out bool running)
    {
        var window = GetForegroundWindow();
        GetWindowThreadProcessId(window, out var foregroundId);
        var games = Process.GetProcessesByName("TslGame");
        try
        {
            running = games.Length > 0;
            return games.Any(game => game.Id == foregroundId) ? window : IntPtr.Zero;
        }
        finally
        {
            foreach (var game in games) game.Dispose();
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}

internal sealed class PubgMatchState
{
    private bool _missingGame;
    internal bool Active { get; private set; }
    internal bool Confirming { get; private set; }

    // Require a second frame of the same HUD before changing playback.
    internal void Observe(bool matched)
    {
        _missingGame = false;
        if (matched && Confirming)
        {
            Active = !Active;
            Confirming = false;
        }
        else Confirming = matched;
    }

    internal void NoFrame(bool gameRunning)
    {
        Confirming = false;
        if (!gameRunning && _missingGame) End();
        _missingGame = !gameRunning;
    }

    internal void End()
    {
        Active = false;
        Confirming = false;
    }
}

internal sealed class PubgSessionLog
{
    private static readonly string LogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TslGame", "Saved", "Logs", "TslGame.log");
    private long _position = -1;

    // Only follow new output after the plane was actually seen. Old sessions cannot end this one.
    internal void MarkStart()
    {
        _position = -1;
        HasLeftMatch();
    }

    internal bool HasLeftMatch()
    {
        ReadOnlySpan<byte> marker = "Command not recognized: Stat DumpHitches -stop"u8;
        try
        {
            using var log = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = log.Length;
            if (_position < 0 || length <= _position)
            {
                _position = length;
                return false;
            }

            // Include a partial final line from the previous read, including split markers.
            var start = Math.Max(0, _position - marker.Length + 1);
            log.Position = Math.Max(start, length - 65536);
            var bytes = new byte[length - log.Position];
            log.ReadExactly(bytes);
            _position = length;
            var stop = bytes.AsSpan().LastIndexOf(marker);
            return stop >= 0 && stop > bytes.AsSpan().LastIndexOf("JoinToDedicatedServer()"u8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
