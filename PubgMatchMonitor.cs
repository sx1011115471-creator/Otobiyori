// BY @YUZUCREATION
using System.ComponentModel;
using System.Diagnostics;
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
        showStatus("等待 PUBG 对局");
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
        var gameRunning = false;
        var reason = "";
        try
        {
            while (!token.IsCancellationRequested)
            {
                var delay = 1600;
                string status;
                try
                {
                    var now = DateTime.UtcNow;
                    var window = ForegroundGame(out var running);
                    if (running && !gameRunning) log.Reset(GameStarted(now));
                    gameRunning = running;
                    var justEnded = running && log.Update(now) && match.Active;
                    if (justEnded) match.End();
                    if (running && !match.Active && !justEnded && log.ShouldPause(now))
                    {
                        reason = log.ModeLabel + " · 已通过对局日志识别";
                        match.Start();
                    }
                    if (window == IntPtr.Zero)
                    {
                        capture.Dispose();
                        missingFrames = 0;
                        match.NoFrame(running);
                        if (!running) lastPicture = "";
                        status = lastPicture.Length > 0 ? lastPicture : "等待 PUBG 对局";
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
                            if (match.Active && !wasActive)
                                reason = "已识别运输机座位图";
                            else if (!match.Active && wasActive)
                                log.Finish();
                        }

                        delay = match.Confirming ? 350 : match.Active ? 2000 : 800;
                        status = missingFrames >= 4 ? lastPicture : "正在识别 PUBG 对局";
                    }
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or ExternalException or
                                              ArgumentException or NotSupportedException or UnauthorizedAccessException or
                                              System.Security.SecurityException or SharpGen.Runtime.SharpGenException)
                {
                    capture.Dispose();
                    match.NoFrame(gameRunning: true);
                    status = "暂时无法读取 PUBG 画面，正在重试";
                }

                var active = match.Active;
                if (active) status = reason + "，等待结算或离局";
                else if (gameRunning && log.WaitingForPlane)
                    status = lastPicture.Length > 0 ? $"{lastPicture} · 等待上飞机" : "大逃杀地图已载入 · 等待上飞机";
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

    private static DateTime GameStarted(DateTime now)
    {
        DateTime? earliest = null;
        foreach (var game in Process.GetProcessesByName("TslGame"))
        {
            using (game)
            {
                try
                {
                    var started = game.StartTime.ToUniversalTime();
                    if (earliest is null || started < earliest) earliest = started;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException or NotSupportedException or
                                              UnauthorizedAccessException or System.Security.SecurityException) { }
            }
        }
        return earliest ?? now.AddSeconds(-30);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}

internal sealed class PubgMatchState
{
    private bool _missingGame;
    internal bool Active { get; private set; }
    internal bool Confirming { get; private set; }

    internal void Start()
    {
        Active = true;
        Confirming = false;
        _missingGame = false;
    }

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
