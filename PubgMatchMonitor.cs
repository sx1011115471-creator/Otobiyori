// BY @YUZUCREATION
using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Threading;

namespace Otobiyori;

internal sealed class PubgMatchMonitor : IDisposable
{
    private readonly DispatcherTimer _timer;
    private readonly Action<bool> _matchChanged;
    private readonly string _path = Path.Combine(ImportedMusicLibrary.DefaultFolder, "pubg-match.json");
    private bool _inMatch;

    internal PubgMatchMonitor(Dispatcher dispatcher, Action<bool> matchChanged)
    {
        _matchChanged = matchChanged;
        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(700) };
        _timer.Tick += (_, _) => ReadMatch();
    }

    internal void SetEnabled(bool enabled)
    {
        if (enabled)
        {
            ReadMatch();
            _timer.Start();
        }
        else
        {
            _timer.Stop();
            SetMatch(false);
        }
    }

    public void Dispose() => _timer.Stop();

    private void ReadMatch()
    {
        var snapshot = ReadSnapshot();
        if (snapshot is { Version: 1, InMatch: { } active })
        {
            var age = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - (double)snapshot.UpdatedAt;
            if (age is >= -2000 and <= 10000)
            {
                SetMatch(active);
                return;
            }
        }

        // A missing event during a match must not resume music while the game is still running.
        if (!_inMatch) return;
        var games = Process.GetProcessesByName("TslGame");
        try
        {
            if (games.Length == 0) SetMatch(false);
        }
        finally
        {
            foreach (var game in games) game.Dispose();
        }
    }

    private Snapshot? ReadSnapshot()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            using var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (file.Length is <= 0 or > 512) return null;
            using var reader = new StreamReader(file);
            return JsonSerializer.Deserialize<Snapshot>(reader.ReadToEnd());
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void SetMatch(bool active)
    {
        if (_inMatch == active) return;
        _inMatch = active;
        _matchChanged(active);
    }

    private sealed record Snapshot(int Version, bool? InMatch, long UpdatedAt);
}
