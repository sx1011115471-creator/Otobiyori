// @daoko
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
        var signal = PubgSignal.Unavailable;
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
                    if (running && !gameRunning)
                    {
                        log.Reset(GameStarted(now));
                        gameRunning = true;
                    }
                    if (running && log.Update(now, match.StartedUtc)) match.End();
                    if (window == IntPtr.Zero)
                    {
                        capture.Dispose();
                        missingFrames = 0;
                        match.NoFrame(running);
                        if (match.GameExited)
                        {
                            gameRunning = false;
                            lastPicture = "";
                            log.Finish();
                        }
                        status = lastPicture.Length > 0 ? lastPicture : "等待 PUBG 对局";
                    }
                    else
                    {
                        using var frame = capture.Capture(window, match.Active);
                        signal = frame is null ? PubgSignal.Unavailable : PubgHud.Read(frame, match.Active, log);
                        if (signal == PubgSignal.Unavailable)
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
                            match.Observe(signal, log.IsBattleRoyale, now);
                            if (!match.Active && wasActive) log.Finish();
                        }

                        delay = match.Active ? (match.Confirming ? 650 : 1500) : match.Confirming ? 180 :
                            signal is PubgSignal.Countdown or PubgSignal.FinalSecond or PubgSignal.TeamWarmup ? 250 : 500;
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
                if (active) status = match.StartSignal switch
                {
                    PubgSignal.TeamPlaying => "死斗进行中 · 等待结算或离局",
                    PubgSignal.BoardingTransition => "开局倒计时已结束 · 等待结算或离局",
                    _ => "已识别运输机 · 等待结算或离局",
                };
                else if (gameRunning && lastPicture.Length > 0 && missingFrames < 4)
                {
                    var phase = signal is PubgSignal.Countdown or PubgSignal.FinalSecond ? "开局倒计时中" :
                        log.IsDeathmatch || signal == PubgSignal.TeamWarmup ? "等待死斗开打" :
                        log.IsBattleRoyale ? $"{log.ModeLabel} · 等待上飞机" : "等待开局";
                    status = $"{lastPicture} · {phase}";
                }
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
    private int _missingGamePolls;
    private PubgSignal _pending;
    private int _endFrames;
    private long _endFirstSeen;
    private int _finalFrames;
    private long _lastOne;
    internal PubgSignal StartSignal { get; private set; }
    internal DateTime? StartedUtc { get; private set; }
    internal bool GameExited => _missingGamePolls >= 4;
    internal bool Active => StartSignal != PubgSignal.Unavailable;
    internal bool Confirming => _pending != PubgSignal.Unavailable;

    internal void Observe(PubgSignal signal, bool battleRoyale, DateTime now)
    {
        _missingGamePolls = 0;
        if (Active)
        {
            ObserveEnd(signal);
            return;
        }

        // Some short IBR flights have very few occupied seats. Only use the countdown
        // transition after seeing the final digit twice and then two clear frames.
        if (battleRoyale && signal == PubgSignal.FinalSecond)
        {
            _finalFrames++;
            _lastOne = Environment.TickCount64;
        }
        else if (battleRoyale && signal == PubgSignal.Waiting &&
                 _finalFrames >= 2 && Environment.TickCount64 - _lastOne < 1500)
        {
            signal = PubgSignal.BoardingTransition;
        }
        else _finalFrames = 0;

        if (signal is not (PubgSignal.Aircraft or PubgSignal.BoardingTransition or PubgSignal.TeamPlaying))
        {
            _pending = PubgSignal.Unavailable;
            return;
        }
        if (_pending != signal)
        {
            _pending = signal;
            return;
        }
        StartSignal = signal;
        StartedUtc = now;
        _pending = PubgSignal.Unavailable;
        _finalFrames = 0;
    }

    private void ObserveEnd(PubgSignal signal)
    {
        // Evidence from different modes or different pages cannot accumulate.
        var valid = signal == PubgSignal.Lobby || (StartSignal == PubgSignal.TeamPlaying
            ? signal == PubgSignal.DeathmatchResults
            : signal is PubgSignal.BattleResults or PubgSignal.SquadReport);
        if (!valid)
        {
            _pending = PubgSignal.Unavailable;
            return;
        }

        if (_pending != signal)
        {
            _pending = signal;
            _endFirstSeen = Environment.TickCount64;
            _endFrames = 1;
            return;
        }
        if (++_endFrames >= 4 && Environment.TickCount64 - _endFirstSeen >= 1800) End();
    }

    internal void NoFrame(bool gameRunning)
    {
        _pending = PubgSignal.Unavailable;
        _finalFrames = 0;
        _missingGamePolls = gameRunning ? 0 : Math.Min(4, _missingGamePolls + 1);
        if (GameExited) End();
    }

    internal void End()
    {
        StartSignal = _pending = PubgSignal.Unavailable;
        StartedUtc = null;
        _finalFrames = 0;
    }
}
