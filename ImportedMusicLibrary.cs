// BY @YUZUCREATION
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Otobiyori;

internal enum ImportPhase { Copying, FindingAudio, Downloading, Ready, Missing }

internal sealed record ImportTrackUpdate(int Index, string Title, ImportPhase Phase,
    long Bytes = 0, long TotalBytes = 0, AudioIssue Issue = AudioIssue.None);

internal sealed class ImportedMusicLibrary(string dataFolder)
{
    internal static string DefaultFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Otobiyori");
    internal static string DefaultAudioFolder { get; } = Path.Combine(DefaultFolder, "Audio");

    private string DatabasePath => Path.Combine(dataFolder, "library.db");

    internal IReadOnlyList<ExternalPlaylist> Read()
    {
        if (!File.Exists(DatabasePath)) return [];
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadOnly);
        using var command = database.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'playlists'";
        if (command.ExecuteScalar() is null) return [];
        var coverColumn = HasCoverColumn(command) ? "cover" : "NULL";
        command.CommandText = $"SELECT id, name, source, songs, {coverColumn} FROM playlists ORDER BY rowid";
        using var rows = command.ExecuteReader();
        var lists = new List<ExternalPlaylist>();
        while (rows.Read())
        {
            if (ReadTracks(rows.GetString(3)) is not { } tracks) continue;
            lists.Add(new ExternalPlaylist(rows.GetString(0), rows.GetString(1), rows.GetString(2), tracks,
                rows.IsDBNull(4) ? null : rows.GetString(4)));
        }
        return lists;
    }

    internal IReadOnlyList<Song> ReadFavorites()
    {
        if (!File.Exists(DatabasePath)) return [];
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadOnly);
        using var command = database.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'favorites'";
        if (command.ExecuteScalar() is null) return [];
        command.CommandText = "SELECT songs FROM favorites WHERE id = 1";
        return command.ExecuteScalar() is string json ? ReadTracks(json) ?? [] : [];
    }

    internal string[] ReadCustomCoverIds()
    {
        if (!File.Exists(DatabasePath)) return [];
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadOnly);
        using var command = database.CreateCommand();
        if (!HasCustomCoverTable(command)) return [];
        command.CommandText = """
            SELECT playlist_id FROM playlist_custom_covers
            JOIN playlists ON playlists.id = playlist_custom_covers.playlist_id
            """;
        using var rows = command.ExecuteReader();
        var ids = new List<string>();
        while (rows.Read()) ids.Add(rows.GetString(0));
        return ids.ToArray();
    }

    internal byte[]? ReadCustomCover(string id)
    {
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadOnly);
        using var command = database.CreateCommand();
        command.CommandText = """
            SELECT png FROM playlist_custom_covers WHERE playlist_id = $id AND length(png) <= $maxBytes
            """;
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$maxBytes", ArtworkLibrary.MaxCustomCoverBytes);
        return command.ExecuteScalar() as byte[];
    }

    internal void SaveCustomCover(string id, byte[]? png)
    {
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadWrite);
        using var transaction = database.BeginTransaction();
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        if (png is null)
        {
            if (HasCustomCoverTable(command)) RemoveCustomCover(command, id);
        }
        else
        {
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS playlist_custom_covers (playlist_id TEXT PRIMARY KEY, png BLOB NOT NULL);
                """;
            command.ExecuteNonQuery();
            command.CommandText = """
                INSERT INTO playlist_custom_covers (playlist_id, png)
                SELECT id, $png FROM playlists WHERE id = $id
                ON CONFLICT(playlist_id) DO UPDATE SET png = excluded.png
                """;
            command.Parameters.Add("$png", SqliteType.Blob).Value = png;
            command.Parameters.AddWithValue("$id", id);
            if (command.ExecuteNonQuery() == 0) throw new InvalidOperationException("The playlist is no longer in the library.");
        }
        transaction.Commit();
    }

    private static bool HasCustomCoverTable(SqliteCommand command)
    {
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'playlist_custom_covers'";
        return command.ExecuteScalar() is not null;
    }

    private static void RemoveCustomCover(SqliteCommand command, string id)
    {
        command.CommandText = "DELETE FROM playlist_custom_covers WHERE playlist_id = $id";
        command.Parameters.AddWithValue("$id", id);
        command.ExecuteNonQuery();
        command.Parameters.Clear();
    }

    internal IReadOnlyList<Song> ReadRetainedSongs()
    {
        if (!File.Exists(DatabasePath)) return [];
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadOnly);
        using var command = database.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'library_tracks'";
        if (command.ExecuteScalar() is null) return [];
        command.CommandText = "SELECT song FROM library_tracks ORDER BY rowid";
        using var rows = command.ExecuteReader();
        var songs = new List<Song>();
        while (rows.Read())
        {
            try
            {
                if (JsonSerializer.Deserialize<StoredTrack>(rows.GetString(0)) is { } track) songs.Add(RestoreTrack(track));
            }
            catch (JsonException) { }
        }
        return songs;
    }

    internal void SaveFavorites(IReadOnlyList<Song> songs)
    {
        Directory.CreateDirectory(dataFolder);
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadWriteCreate);
        using var command = database.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS favorites (id INTEGER PRIMARY KEY CHECK (id = 1), songs TEXT NOT NULL);
            INSERT INTO favorites (id, songs) VALUES (1, $songs) ON CONFLICT(id) DO UPDATE SET songs = excluded.songs;
            """;
        command.Parameters.AddWithValue("$songs", WriteTracks(songs));
        command.ExecuteNonQuery();
    }

    private static Song[]? ReadTracks(string json)
    {
        StoredTrack[]? tracks;
        try { tracks = JsonSerializer.Deserialize<StoredTrack[]>(json); }
        catch (JsonException) { return null; }
        return tracks?.Select(RestoreTrack).ToArray();
    }

    private static Song RestoreTrack(StoredTrack track)
    {
        var exists = File.Exists(track.Path);
        var issue = !exists && track.Path.Length > 0 ? AudioIssue.LocalMissing : track.Issue;
        return new Song(track.Title, track.Artist, exists ? track.Path : "",
            TimeSpan.FromTicks(track.Duration), track.ExternalId, issue, track.CoverUrl);
    }

    private static StoredTrack StoreTrack(Song song) =>
        new(song.Title, song.Artist, song.Path, song.Duration.Ticks, song.ExternalId, song.AudioIssue, song.CoverUrl);

    private static string WriteTracks(IEnumerable<Song> songs) => JsonSerializer.Serialize(songs.Select(StoreTrack));

    internal void Save(IReadOnlyList<ExternalPlaylist> lists, IReadOnlyList<Song>? retain = null)
    {
        Directory.CreateDirectory(dataFolder);
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadWriteCreate);
        using var transaction = database.BeginTransaction();
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS playlists (
                id TEXT PRIMARY KEY, name TEXT NOT NULL, source TEXT NOT NULL, songs TEXT NOT NULL, cover TEXT
            );
            """;
        command.ExecuteNonQuery();
        if (!HasCoverColumn(command))
        {
            command.CommandText = "ALTER TABLE playlists ADD COLUMN cover TEXT";
            command.ExecuteNonQuery();
        }
        command.CommandText = """
            INSERT INTO playlists (id, name, source, songs, cover) VALUES ($id, $name, $source, $songs, $cover)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, source = excluded.source, songs = excluded.songs,
                cover = COALESCE(excluded.cover, playlists.cover);
            """;
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var name = command.Parameters.Add("$name", SqliteType.Text);
        var source = command.Parameters.Add("$source", SqliteType.Text);
        var songs = command.Parameters.Add("$songs", SqliteType.Text);
        var cover = command.Parameters.Add("$cover", SqliteType.Text);
        foreach (var list in lists)
        {
            id.Value = list.Id;
            name.Value = list.Name;
            source.Value = list.Source;
            songs.Value = WriteTracks(list.Songs);
            cover.Value = string.IsNullOrWhiteSpace(list.CoverUrl) ? DBNull.Value : list.CoverUrl;
            command.ExecuteNonQuery();
        }
        if (retain is { Count: > 0 }) RetainTracks(database, transaction, retain);
        transaction.Commit();
    }

    internal void DeletePlaylist(ExternalPlaylist playlist)
    {
        using var database = ExternalMusic.OpenDatabase(DatabasePath, SqliteOpenMode.ReadWrite);
        using var transaction = database.BeginTransaction();
        if (playlist.Songs.Count > 0) RetainTracks(database, transaction, playlist.Songs);
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        if (HasCustomCoverTable(command)) RemoveCustomCover(command, playlist.Id);
        command.CommandText = "DELETE FROM playlists WHERE id = $id";
        command.Parameters.AddWithValue("$id", playlist.Id);
        command.ExecuteNonQuery();
        transaction.Commit();
    }

    private static void RetainTracks(SqliteConnection database, SqliteTransaction transaction, IReadOnlyList<Song> tracks)
    {
        using var command = database.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "CREATE TABLE IF NOT EXISTS library_tracks (id TEXT PRIMARY KEY, song TEXT NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "INSERT INTO library_tracks (id, song) VALUES ($id, $song) ON CONFLICT(id) DO UPDATE SET song = excluded.song";
        var id = command.Parameters.Add("$id", SqliteType.Text);
        var song = command.Parameters.Add("$song", SqliteType.Text);
        foreach (var track in tracks)
        {
            id.Value = Key(track);
            song.Value = JsonSerializer.Serialize(StoreTrack(track));
            command.ExecuteNonQuery();
        }
    }

    private static bool HasCoverColumn(SqliteCommand command)
    {
        command.CommandText = "SELECT 1 FROM pragma_table_info('playlists') WHERE name = 'cover'";
        return command.ExecuteScalar() is not null;
    }

    internal async Task<IReadOnlyList<ExternalPlaylist>> Import(
        IReadOnlyList<ExternalPlaylist> lists, string audioFolder, bool downloadMissing,
        IProgress<ImportTrackUpdate> progress, CancellationToken cancellationToken,
        MissingTrackAction downloadFailure = MissingTrackAction.Keep, MissingTrackAction noSource = MissingTrackAction.Keep,
        Func<NetEaseSession?>? authorization = null)
    {
        var tracks = lists.SelectMany(list => list.Songs).GroupBy(Key, StringComparer.OrdinalIgnoreCase).ToArray();
        var existing = Read().SelectMany(list => list.Songs).Where(song => song.HasAudio)
            .GroupBy(Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var processed = new Song[tracks.Length];
        var downloads = new NetEaseDownload(authorization);
        var shouldDownload = downloadMissing && tracks.Any(group => group.Any(song => ExternalMusic.TryGetNetEaseId(song, out _)));
        var hasNetEaseClient = shouldDownload && ExternalMusic.Detect().Any(source => source.Id == "netease");
        var options = new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken };
        await Parallel.ForEachAsync(Enumerable.Range(0, tracks.Length), options, async (index, token) =>
        {
            var group = tracks[index];
            var song = group.FirstOrDefault(track => track.HasAudio) ?? group.First();
            void Report(ImportPhase phase, long bytes = 0, long total = 0, AudioIssue issue = AudioIssue.None) =>
                progress.Report(new ImportTrackUpdate(index, song.Title, phase, bytes, total, issue));

            if (existing.TryGetValue(group.Key, out var saved))
            {
                processed[index] = CopyTrack(song, saved.Path, saved.Duration);
                Report(ImportPhase.Ready);
                return;
            }

            Song? ready = null;
            var issue = AudioIssue.Unknown;
            if (song.HasAudio)
            {
                Report(ImportPhase.Copying);
                try
                {
                    ready = StoreAudio(song, song, audioFolder);
                }
                catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
                {
                    issue = AudioIssue.LocalMissing;
                }
                catch (Exception error) when (IsAudioError(error))
                {
                    issue = AudioIssue.LocalUnreadable;
                }
            }

            if (ready is null && ExternalMusic.TryGetNetEaseId(song, out _))
            {
                if (downloadMissing && hasNetEaseClient)
                {
                    Report(ImportPhase.FindingAudio);
                    AudioIssue downloadIssue;
                    try
                    {
                        (ready, downloadIssue) = await StoreDownload(song, audioFolder, downloads,
                            (bytes, total) => Report(ImportPhase.Downloading, bytes, total), token);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        downloadIssue = AudioIssue.LocalUnreadable;
                    }
                    if (issue == AudioIssue.Unknown) issue = downloadIssue;
                }
                else if (downloadMissing && issue == AudioIssue.Unknown)
                    issue = AudioIssue.ClientNotInstalled;
                else if (issue == AudioIssue.Unknown)
                    issue = song.AudioIssue is not (AudioIssue.None or AudioIssue.Unknown) ? song.AudioIssue : AudioIssue.DownloadDisabled;
            }

            if (issue == AudioIssue.Unknown) issue = AudioIssue.LocalOnly;
            processed[index] = ready ?? CopyTrack(song, "", song.Duration, issue);
            if (ready is null) Report(ImportPhase.Missing, issue: issue);
            else Report(ImportPhase.Ready);
        });

        var lookup = tracks.Select((group, index) => (group.Key, Track: processed[index]))
            .ToDictionary(entry => entry.Key, entry => entry.Track, StringComparer.OrdinalIgnoreCase);
        var result = lists.Select(list => list with
        {
            Songs = list.Songs.Select(song => lookup[Key(song)]).Distinct().Where(song =>
                song.HasAudio || (FailedToTransfer(song.AudioIssue) ? downloadFailure : noSource) == MissingTrackAction.Keep).ToArray(),
        }).ToArray();
        cancellationToken.ThrowIfCancellationRequested();
        Save(result);
        return result;
    }

    private static bool FailedToTransfer(AudioIssue issue) => issue is AudioIssue.NetworkError or AudioIssue.RateLimited or
        AudioIssue.InvalidDownload or AudioIssue.ConversionFailed or AudioIssue.LocalUnreadable or AudioIssue.DownloadServerRejected;

    internal static int CountTracks(IReadOnlyList<ExternalPlaylist> lists) => lists.SelectMany(list => list.Songs)
        .Select(Key).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private static bool IsAudioError(Exception error) => error is IOException or UnauthorizedAccessException or
        CryptographicException or System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or NotSupportedException;

    internal static Song StoreAudio(Song track, Song audio, string folder)
    {
        var info = new FileInfo(audio.Path);
        if (!MusicLibrary.IsAudioPath(info.FullName)) throw new NotSupportedException("此音频格式不受支持。");
        var extension = info.Extension.ToLowerInvariant();
        var directory = Directory.CreateDirectory(folder).FullName;
        var destination = Path.Combine(directory, Filename($"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}") + extension);
        var staging = StagingPath(directory, extension);
        try
        {
            if (!File.Exists(destination))
            {
                File.Copy(info.FullName, staging);
                PublishAudio(staging, destination);
            }

            var lyrics = Path.ChangeExtension(info.FullName, ".lrc");
            if (File.Exists(lyrics)) CopyLyrics(lyrics, Path.ChangeExtension(destination, ".lrc"));
            return CopyTrack(track, destination, audio.Duration > TimeSpan.Zero ? audio.Duration : track.Duration);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    internal static async Task<(Song? Song, AudioIssue Issue)> StoreDownload(Song song, string folder, NetEaseDownload downloads,
        Action<long, long> report, CancellationToken cancellationToken)
    {
        var directory = Directory.CreateDirectory(folder).FullName;
        var destination = Path.Combine(directory, Filename(song.ExternalId!) + ".mp3");
        if (File.Exists(destination)) return (CopyTrack(song, destination, song.Duration), AudioIssue.None);
        var staging = StagingPath(directory, ".mp3");
        try
        {
            var issue = await downloads.Download(song, staging, report, cancellationToken);
            if (issue != AudioIssue.None) return (null, issue);
            PublishAudio(staging, destination);
            return (CopyTrack(song, destination, song.Duration), AudioIssue.None);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    internal static async Task<(Song? Song, AudioIssue Issue)> StorePublicAudio(Song song, string folder,
        OnlineAudioFile file, Action<long, long> report, CancellationToken token)
    {
        var directory = Directory.CreateDirectory(folder).FullName;
        var destination = Path.Combine(directory, Filename(song.ExternalId!) + file.Extension);
        if (File.Exists(destination) && new FileInfo(destination).Length == file.Bytes)
        {
            var savedLength = ReadPublicAudioDuration(destination);
            if (savedLength > TimeSpan.Zero) return (CopyTrack(song, destination, savedLength), AudioIssue.None);
        }
        var staging = StagingPath(directory, file.Extension);
        try
        {
            var issue = await OnlineAudioTransfer.Download(file, staging, report, token).ConfigureAwait(false);
            if (issue != AudioIssue.None) return (null, issue);
            var duration = ReadPublicAudioDuration(staging);
            if (duration <= TimeSpan.Zero) return (null, AudioIssue.InvalidDownload);
            token.ThrowIfCancellationRequested();
            File.Move(staging, destination, overwrite: true);
            return (CopyTrack(song, destination, duration), AudioIssue.None);
        }
        finally { File.Delete(staging); }
    }

    private static TimeSpan ReadPublicAudioDuration(string path)
    {
        try
        {
            using var audio = AudioFileStreams.Open(path);
            return audio.TotalTime;
        }
        catch (Exception error) when (IsAudioError(error) || error is InvalidCastException) { return TimeSpan.Zero; }
    }

    private static void PublishAudio(string staging, string destination)
    {
        try { File.Move(staging, destination); }
        catch (IOException) when (File.Exists(destination)) { }
    }

    private static void CopyLyrics(string source, string destination)
    {
        try
        {
            if (!File.Exists(destination)) File.Copy(source, destination);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static Song CopyTrack(Song song, string path, TimeSpan duration, AudioIssue issue = AudioIssue.None) =>
        new(song.Title, song.Artist, path, duration, song.ExternalId, issue, song.CoverUrl);

    private static string StagingPath(string folder, string extension) => Path.Combine(folder, $".{Guid.NewGuid():N}{extension}");
    private static string Filename(string input) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    private static string Key(Song song) => song.ExternalId ?? (song.HasAudio ? $"file:{song.Path}" : ExternalMusic.SongKey(song.Title, song.Artist));

    private sealed record StoredTrack(string Title, string Artist, string Path, long Duration, string? ExternalId,
        AudioIssue Issue = AudioIssue.Unknown, string? CoverUrl = null);
}
