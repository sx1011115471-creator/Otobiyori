// BY @YUZUCREATION
namespace Otobiyori;

internal enum PlaybackMode
{
    Sequential,
    Shuffle,
    RepeatOne,
    RepeatPlaylist,
}

internal sealed class PlaybackQueue(string name, IReadOnlyList<Song> songs)
{
    private readonly Queue<Song> _upcoming = new();
    private readonly List<Song> _history = [];
    private int _historyIndex = -1;

    public string Name { get; private set; } = name;
    public IReadOnlyList<Song> Songs { get; private set; } = songs;
    public PlaybackMode Mode { get; private set; }

    public void Replace(string name, IReadOnlyList<Song> songs, Song current)
    {
        Name = name;
        Songs = songs;
        SetCurrent(current);
    }

    public void Append(Song song)
    {
        if (Songs.Contains(song)) return;
        Songs = [.. Songs, song];
        if (Mode == PlaybackMode.Shuffle && _upcoming.Count > 0) _upcoming.Enqueue(song);
    }

    public void CycleMode(Song? current)
    {
        SetMode(Mode switch
        {
            PlaybackMode.Sequential => PlaybackMode.Shuffle,
            PlaybackMode.Shuffle => PlaybackMode.RepeatOne,
            PlaybackMode.RepeatOne => PlaybackMode.RepeatPlaylist,
            _ => PlaybackMode.Sequential,
        }, current);
    }

    public void SetMode(PlaybackMode mode, Song? current)
    {
        if (mode == Mode) return;
        Mode = mode;
        SetCurrent(current);
    }

    public void SetCurrent(Song? current)
    {
        _history.Clear();
        _upcoming.Clear();
        _historyIndex = -1;
        if (Mode == PlaybackMode.Shuffle && current is not null && Songs.Contains(current))
        {
            _history.Add(current);
            _historyIndex = 0;
        }
    }

    public Song? Move(Song? current, int step, bool automatic)
    {
        if (Songs.Count == 0 || (automatic && Songs.Count == 1 && Mode != PlaybackMode.RepeatPlaylist))
        {
            return null;
        }

        if (Mode == PlaybackMode.Shuffle)
        {
            return MoveShuffled(current, step);
        }

        var index = Songs.ToList().IndexOf(current!);
        var next = index < 0 ? 0 : index + step;
        if (automatic && next >= Songs.Count && Mode != PlaybackMode.RepeatPlaylist)
        {
            return null;
        }

        return Songs[(next + Songs.Count) % Songs.Count];
    }

    internal bool CanSwitchTrack(int step) => Songs.Count > 1 &&
        (Mode != PlaybackMode.Shuffle || step > 0 || _historyIndex > 0);

    private Song? MoveShuffled(Song? current, int step)
    {
        if (step < 0)
        {
            return _historyIndex > 0 ? _history[--_historyIndex] : null;
        }

        if (_historyIndex + 1 < _history.Count)
        {
            return _history[++_historyIndex];
        }

        if (_upcoming.Count == 0)
        {
            var choices = Songs.Where(song => song != current).ToArray();
            Random.Shared.Shuffle(choices);
            foreach (var song in choices)
            {
                _upcoming.Enqueue(song);
            }
        }

        if (!_upcoming.TryDequeue(out var next))
        {
            return null;
        }

        _history.Add(next);
        _historyIndex++;
        return next;
    }
}
