// BY @YUZUCREATION
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace Otobiyori;

internal sealed class AdaptiveVolumeBalance
{
    private readonly Dispatcher _dispatcher;
    private readonly DispatcherTimer _fade;
    private readonly Action _changed;
    private CancellationTokenSource? _monitor;
    private long _fadeStart;
    private double _from = 1;
    private double _target = 1;

    internal double Gain { get; private set; } = 1;

    internal AdaptiveVolumeBalance(Dispatcher dispatcher, Action changed)
    {
        _dispatcher = dispatcher;
        _changed = changed;
        _fade = new DispatcherTimer(DispatcherPriority.Render, dispatcher) { Interval = TimeSpan.FromMilliseconds(16) };
        _fade.Tick += (_, _) => UpdateGain();
    }

    internal void SetActive(bool active)
    {
        if (active == (_monitor is not null)) return;
        if (active)
        {
            var monitor = new CancellationTokenSource();
            _monitor = monitor;
            var token = monitor.Token;
            _ = Task.Run(() => Monitor(monitor, token));
            return;
        }

        var previous = _monitor;
        _monitor = null;
        previous!.Cancel();
        previous.Dispose();
        _fade.Stop();
        _target = 1;
        if (Gain != 1)
        {
            Gain = 1;
            _changed();
        }
    }

    private async Task Monitor(CancellationTokenSource monitor, CancellationToken token)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(160));
        var foreground = new ForegroundAudio();
        var balance = new VolumeBalanceBands();
        try
        {
            do
            {
                token.ThrowIfCancellationRequested();
                if (balance.Observe(foreground.Peak()) is not { } next) continue;
                _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
                {
                    if (_monitor == monitor) Retarget(next);
                });
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private void Retarget(double target)
    {
        _from = Gain;
        _target = target;
        _fadeStart = Stopwatch.GetTimestamp();
        _fade.Start();
    }

    private void UpdateGain()
    {
        var duration = _target < _from ? 355 : 690;
        var elapsed = Stopwatch.GetElapsedTime(_fadeStart).TotalMilliseconds;
        var fraction = Math.Clamp(elapsed / duration, 0, 1);
        var eased = fraction * fraction * (3 - 2 * fraction);
        Gain = _from + (_target - _from) * eased;
        _changed();
        if (fraction >= 1) _fade.Stop();
    }
}

internal sealed class VolumeBalanceBands
{
    private static readonly float[] EnterLevels = [0.018f, 0.10f, 0.30f];
    private static readonly float[] LeaveLevels = [0.010f, 0.075f, 0.23f];
    private static readonly double[] Gains = [1, 0.72, 0.54, 0.38];
    private int _band;
    private int _candidate;
    private int _observations;

    internal double? Observe(float peak)
    {
        var next = _band;
        while (next < EnterLevels.Length && peak >= EnterLevels[next]) next++;
        while (next > 0 && peak < LeaveLevels[next - 1]) next--;

        if (next == _band)
        {
            _observations = 0;
            return null;
        }

        if (next != _candidate)
        {
            _candidate = next;
            _observations = 0;
        }

        var required = next > _band ? 3 : next == 0 ? 9 : 7;
        if (++_observations < required) return null;

        _band = next;
        _observations = 0;
        return Gains[next];
    }
}

internal sealed class ForegroundAudio
{
    private readonly uint _ownProcess = (uint)Environment.ProcessId;
    private uint _foreground;
    private long _snapshotTime;
    private Dictionary<uint, uint> _parents = [];

    internal float Peak()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var process);
        if (process == 0 || process == _ownProcess) return 0;

        if (process != _foreground || Stopwatch.GetElapsedTime(_snapshotTime).TotalSeconds >= 2)
        {
            _foreground = process;
            _snapshotTime = Stopwatch.GetTimestamp();
            _parents = ReadProcessParents();
        }

        var peak = 0f;
        try
        {
            using var devices = new MMDeviceEnumerator();
            foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                try
                {
                    using (device)
                    {
                        if (device.AudioMeterInformation.MasterPeakValue < 0.010f) continue;
                        if (device.AudioSessionManager.Sessions is not { } sessions) continue;
                        for (var i = 0; i < sessions.Count; i++)
                        {
                            using var session = sessions[i];
                            var owner = session.GetProcessID;
                            if (owner == 0 || owner == _ownProcess || !BelongsToForeground(owner) ||
                                session.State != AudioSessionState.AudioSessionStateActive)
                                continue;
                            var volume = session.SimpleAudioVolume;
                            if (!volume.Mute && volume.Volume > 0)
                                peak = Math.Max(peak, session.AudioMeterInformation.MasterPeakValue);
                        }
                    }
                }
                catch (Exception error) when (error is COMException or InvalidOperationException) { }
            }
        }
        catch (Exception error) when (error is COMException or InvalidOperationException) { }
        return peak;
    }

    private bool BelongsToForeground(uint process)
    {
        for (var depth = 0; depth < 16 && process != 0; depth++)
        {
            if (process == _foreground) return true;
            process = _parents.GetValueOrDefault(process);
        }
        return false;
    }

    private static Dictionary<uint, uint> ReadProcessParents()
    {
        var parents = new Dictionary<uint, uint>();
        using var snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot.IsInvalid) return parents;
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (Process32First(snapshot, ref entry))
        {
            do { parents[entry.Id] = entry.ParentId; }
            while (Process32Next(snapshot, ref entry));
        }
        return parents;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        internal uint Size, Usage, Id;
        internal IntPtr Heap;
        internal uint Module, Threads, ParentId;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Executable;
    }

    [DllImport("kernel32.dll")]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);

    [DllImport("kernel32.dll", EntryPoint = "Process32FirstW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", EntryPoint = "Process32NextW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
}
