// BY @YUZUCREATION
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.Win32;

namespace Otobiyori;

internal sealed record ExternalPlaylist(string Id, string Name, string Source, IReadOnlyList<Song> Songs, string? CoverUrl = null);
internal sealed record ExternalImport(IReadOnlyList<ExternalPlaylist> Playlists, IReadOnlyList<Song> Downloads);

public sealed record InstalledMusicApp(string Id, string Name, IReadOnlyList<string> DataFolders)
{
    public string ImportLabel => $"从{Name}导入";
}

internal static class ExternalMusic
{
    internal static bool TryGetNetEaseId(Song song, out long trackId)
    {
        trackId = 0;
        return song.ExternalId is { } id && id.StartsWith("netease:", StringComparison.Ordinal) &&
            long.TryParse(id.AsSpan("netease:".Length), out trackId) && trackId > 0;
    }

    static ExternalMusic() => SQLitePCL.raw.SetProvider(new SQLitePCL.SQLite3Provider_winsqlite3());

    private sealed record Provider(string Id, string Name, string Executable, string RegistryPath, string[] Folders);

    private static readonly Provider[] Providers =
    [
        new("netease", "网易云音乐", "cloudmusic.exe", @"Software\NetEase\CloudMusic", [@"NetEase\CloudMusic", "CloudMusic"]),
        new("qq", "QQ 音乐", "QQMusic.exe", @"Software\Tencent\QQMusic", [@"Tencent\QQMusic", @"Tencent\QQMusic\MusicData", "QQMusic", @"Tencent Files\QQMusic"]),
        new("kugou", "酷狗音乐", "KuGou.exe", @"Software\KuGou", ["KuGou8", "KuGou", "KuGouMusic"]),
    ];

    private static readonly string[] MediaFolders = ["Download", "Downloads", "Music", "MusicData", "Playlist", "PlayList", "UserData", "Library"];
    private static readonly HashSet<string> ListFormats = new([".m3u", ".m3u8", ".wpl", ".xspf", ".kgl"], StringComparer.OrdinalIgnoreCase);

    internal static IReadOnlyList<InstalledMusicApp> Detect()
    {
        var installed = new List<InstalledMusicApp>();
        foreach (var provider in Providers)
        {
            var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var executables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var processes = new ProcessCollection(Process.GetProcessesByName(Path.GetFileNameWithoutExtension(provider.Executable))))
            {
                foreach (var process in processes.Items)
                {
                    try { AddExecutable(process.MainModule?.FileName, provider.Executable, executables); }
                    catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException or NotSupportedException) { }
                }
            }

            ReadInstallationRegistry(provider, folders, executables);
            foreach (var folder in provider.Folders)
            {
                foreach (var specialFolder in new[]
                {
                    Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData,
                    Environment.SpecialFolder.MyMusic, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.CommonMusic,
                    Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                })
                {
                    var parent = Environment.GetFolderPath(specialFolder);
                    if (parent.Length == 0) continue;
                    var path = Path.Combine(parent, folder);
                    AddFolder(path, folders);
                    AddExecutable(Path.Combine(path, provider.Executable), provider.Executable, executables);
                }
            }

            foreach (var executable in executables)
            {
                var directory = Path.GetDirectoryName(executable);
                if (directory is null) continue;
                foreach (var child in MediaFolders)
                {
                    AddFolder(Path.Combine(directory, child), folders);
                    var parent = Path.GetDirectoryName(directory);
                    if (parent is not null) AddFolder(Path.Combine(parent, child), folders);
                }
            }

            if (executables.Count > 0)
            {
                if (provider.Id == "netease")
                {
                    foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed))
                        AddFolder(Path.Combine(drive.RootDirectory.FullName, "CloudMusic"), folders);
                }

                installed.Add(new InstalledMusicApp(provider.Id, provider.Name, folders.ToArray()));
            }
        }

        return installed;
    }

    internal static ExternalImport Read(InstalledMusicApp app)
    {
        var paths = FindFiles(app.DataFolders);
        var downloads = ReadAudio(paths);
        var playlists = new List<ExternalPlaylist>();

        if (app.Id == "netease")
        {
            foreach (var path in paths.Where(IsNetEaseDatabase))
            {
                try { playlists.AddRange(ReadNetEase(path, app.Name, downloads, app.DataFolders)); }
                catch (SqliteException) { }
            }
        }

        foreach (var path in paths.Where(path => ListFormats.Contains(Path.GetExtension(path))))
        {
            try
            {
                var extension = Path.GetExtension(path).ToLowerInvariant();
                if (extension is ".m3u" or ".m3u8")
                {
                    var result = MusicLibrary.Import([path]);
                    if (result.Songs.Count > 0)
                        playlists.Add(new ExternalPlaylist($"{app.Id}:{path}", Path.GetFileNameWithoutExtension(path), app.Name, result.Songs));
                }
                else
                {
                    playlists.AddRange(ReadXmlPlaylists(path, app, downloads));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or XmlException or ArgumentException or NotSupportedException) { }
        }

        return new ExternalImport(playlists, downloads);
    }

    internal static IReadOnlyList<Song> ReadLocalDownloads(InstalledMusicApp app) => ReadAudio(FindFiles(app.DataFolders));

    private static Song[] ReadAudio(IEnumerable<string> paths) => paths.Where(MusicLibrary.IsAudioPath)
        .Select(path => MusicLibrary.OpenAudio(path, null, TimeSpan.Zero)).OfType<Song>().ToArray();

    internal static IReadOnlyDictionary<string, Song> FindNetEaseDownloads()
    {
        var app = Detect().FirstOrDefault(source => source.Id == "netease");
        return app is null ? new Dictionary<string, Song>() : FindNetEaseDownloads(app);
    }

    private static IReadOnlyDictionary<string, Song> FindNetEaseDownloads(InstalledMusicApp app)
    {
        var downloads = new Dictionary<string, Song>(StringComparer.Ordinal);
        foreach (var path in FindFiles(app.DataFolders).Where(IsNetEaseDatabase))
        {
            try
            {
                using var database = OpenDatabase(path, SqliteOpenMode.ReadOnly);
                var roots = app.DataFolders.Append(Path.GetDirectoryName(path)!).ToArray();
                foreach (var (id, audio) in ReadNetEaseOffline(database, roots))
                    downloads.TryAdd($"netease:{id}", audio);
            }
            catch (SqliteException) { }
        }
        return downloads;
    }

    internal static ExternalPlaylist[] MatchLocalDownloads(ExternalPlaylist[] lists, IReadOnlyList<Song> library)
    {
        var updated = lists.ToArray();
        var installed = Detect();
        var qqIndexes = Enumerable.Range(0, lists.Length).Where(index => QqMusicPlaylists.IsQqPlaylist(lists[index])).ToArray();
        if (qqIndexes.Length > 0)
        {
            var qq = installed.FirstOrDefault(app => app.Id == "qq");
            var matched = MatchQqDownloads(qqIndexes.Select(index => lists[index]).ToArray(), library, qq);
            for (var position = 0; position < qqIndexes.Length; position++) updated[qqIndexes[position]] = matched[position];
        }
        foreach (var app in installed)
        {
            if (app.Id == "qq") continue;
            var prefix = app.Id + ":";
            var indexes = Enumerable.Range(0, lists.Length).Where(index => lists[index].Id.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            if (indexes.Length == 0) continue;

            if (app.Id == "netease")
            {
                var downloads = FindNetEaseDownloads(app);
                foreach (var index in indexes) updated[index] = MatchNetEaseDownloads(lists[index], downloads);
                continue;
            }

            var local = IndexDownloads(ReadLocalDownloads(app));
            foreach (var index in indexes)
            {
                updated[index] = MatchDownloads(lists[index], local);
            }
        }
        return updated;
    }

    internal static ExternalPlaylist[] MatchQqDownloads(IReadOnlyList<ExternalPlaylist> lists, IReadOnlyList<Song> library,
        InstalledMusicApp? app, string? selectedFolder = null)
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (app is not null)
        {
            foreach (var folder in app.DataFolders) AddFolder(folder, roots);
        }
        AddFolder(selectedFolder, roots);
        var files = FindFiles(roots.ToArray()).AsEnumerable();
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (app is not null && Directory.Exists(music) && !roots.Contains(music)) files = files.Concat(FindFiles([music], depth: 0));
        var available = library.Concat(ReadAudio(files.Distinct(StringComparer.OrdinalIgnoreCase))).Where(song => File.Exists(song.Path))
            .DistinctBy(song => song.Path, StringComparer.OrdinalIgnoreCase).ToArray();
        var tags = IndexDownloads(available);
        var names = available.Select(song => (Song: song, Key: QqFileNameKey(song.Path))).Where(item => item.Key is not null)
            .ToLookup(item => item.Key!, item => item.Song, StringComparer.Ordinal);

        return lists.Select(list => list with
        {
            Songs = list.Songs.Select(song =>
            {
                if (File.Exists(song.Path)) return song;
                var key = SongKey(song.Title, song.Artist);
                if (tags.TryGetValue(key, out var exact) && AllowQqDuration(song, exact)) return WithLocalAudio(song, exact);
                var close = names[key].Where(candidate => AllowQqDuration(song, candidate)).ToArray();
                if (close.Length == 1) return WithLocalAudio(song, close[0]);
                var vorbis = close.Where(candidate => AudioFileStreams.IsOgg(candidate.Path)).ToArray();
                return vorbis.Length == 1 && close.All(candidate => string.Equals(Path.ChangeExtension(candidate.Path, null),
                        Path.ChangeExtension(vorbis[0].Path, null), StringComparison.OrdinalIgnoreCase))
                    ? WithLocalAudio(song, vorbis[0]) : song;
            }).ToArray(),
        }).ToArray();
    }

    private static bool AllowQqDuration(Song requested, Song file) => requested.Duration <= TimeSpan.Zero || file.Duration <= TimeSpan.Zero ||
        Math.Abs((requested.Duration - file.Duration).TotalSeconds) <= Math.Max(6, requested.Duration.TotalSeconds * 0.03);

    private static string? QqFileNameKey(string path)
    {
        var label = Path.GetFileNameWithoutExtension(path);
        var suffix = label.LastIndexOf('_');
        if (suffix > 0 && label[(suffix + 1)..].ToUpperInvariant() is "L" or "M" or "H" or "HQ" or "SQ") label = label[..suffix];
        var entries = label.Split(" - ", 2, StringSplitOptions.TrimEntries);
        return entries.Length == 2 && entries.All(entry => entry.Length > 0) ? SongKey(entries[1], entries[0]) : null;
    }

    private static ExternalPlaylist MatchDownloads(ExternalPlaylist playlist, IReadOnlyDictionary<string, Song> local) =>
        playlist with
        {
            Songs = playlist.Songs.Select(song => !song.HasAudio && local.TryGetValue(SongKey(song.Title, song.Artist), out var match)
                ? WithLocalAudio(song, match) : song).ToArray(),
        };

    internal static ExternalPlaylist MatchNetEaseDownloads(ExternalPlaylist playlist, IReadOnlyDictionary<string, Song>? downloads = null)
    {
        downloads ??= FindNetEaseDownloads();
        return playlist with
        {
            Songs = playlist.Songs.Select(song =>
            {
                if (song.ExternalId is { } id && !File.Exists(song.Path) && downloads.TryGetValue(id, out var audio))
                    return WithLocalAudio(song, audio);

                return song;
            }).ToArray(),
        };
    }

    private static Song WithLocalAudio(Song song, Song audio) => new(song.Title, song.Artist, audio.Path,
        audio.Duration > TimeSpan.Zero ? audio.Duration : song.Duration, song.ExternalId, coverUrl: song.CoverUrl);

    private static bool IsNetEaseDatabase(string path) =>
        Path.GetFileName(path).Equals("webdb.dat", StringComparison.OrdinalIgnoreCase);

    private static void ReadInstallationRegistry(Provider provider, HashSet<string> folders, HashSet<string> executables)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                try
                {
                    using var registry = RegistryKey.OpenBaseKey(hive, view);
                    using var paths = registry.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + provider.Executable);
                    AddExecutable(paths?.GetValue(null) as string, provider.Executable, executables);
                    using var settings = registry.OpenSubKey(provider.RegistryPath);
                    ReadLocation(settings, provider, folders, executables);
                    if (settings is not null)
                    {
                        foreach (var name in new[] { "Setting", "Settings", "Download" })
                        {
                            using var section = settings.OpenSubKey(name);
                            ReadLocation(section, provider, folders, executables);
                        }
                    }
                    using var uninstall = registry.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
                    if (uninstall is null) continue;
                    foreach (var name in uninstall.GetSubKeyNames())
                    {
                        using var entry = uninstall.OpenSubKey(name);
                        var display = entry?.GetValue("DisplayName") as string;
                        if (display?.Replace(" ", "").Contains(provider.Name.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) != true &&
                            !name.Contains(Path.GetFileNameWithoutExtension(provider.Executable), StringComparison.OrdinalIgnoreCase))
                            continue;
                        ReadLocation(entry, provider, folders, executables);
                        AddExecutable(entry?.GetValue("DisplayIcon") as string, provider.Executable, executables);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException) { }
            }
        }
    }

    private static void ReadLocation(RegistryKey? key, Provider provider, HashSet<string> folders, HashSet<string> executables)
    {
        if (key is null) return;
        foreach (var name in new[] { "InstallLocation", "InstallDir", "InstallPath", "InstallFolder", "Path" })
        {
            var value = CleanPath(key.GetValue(name) as string);
            AddExecutable(value, provider.Executable, executables);
            if (Directory.Exists(value))
            {
                AddExecutable(Path.Combine(value!, provider.Executable), provider.Executable, executables);
                AddExecutable(Path.Combine(value!, "bin", provider.Executable), provider.Executable, executables);
            }
        }

        foreach (var name in new[] { "DownloadPath", "DownloadDir", "MusicPath", "SavePath", "DownloadFolder" })
        {
            AddFolder(CleanPath(key.GetValue(name) as string), folders);
        }
    }

    private static string? CleanPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        value = Environment.ExpandEnvironmentVariables(value.Trim());
        if (value.StartsWith('"') && value.IndexOf('"', 1) is var end && end > 1)
            return value[1..end];
        var suffix = value.LastIndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return suffix >= 0 ? value[..(suffix + 4)] : value.Trim('"');
    }

    private static void AddExecutable(string? candidate, string name, HashSet<string> paths)
    {
        candidate = CleanPath(candidate);
        if (candidate is not null && Path.GetFileName(candidate).Equals(name, StringComparison.OrdinalIgnoreCase) && File.Exists(candidate))
            paths.Add(candidate);
    }

    private static void AddFolder(string? path, HashSet<string> folders)
    {
        if (path is not null && Path.IsPathFullyQualified(path) && Directory.Exists(path) &&
            !path.Equals(Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase))
            folders.Add(path);
    }

    private static string[] FindFiles(IReadOnlyList<string> roots, int depth = 4)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<(string Path, int Level)>(roots.Select(path => (path, 0)));
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        while (queue.TryDequeue(out var current))
        {
            if (!visited.Add(current.Path)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(current.Path, "*", options))
                {
                    var extension = Path.GetExtension(file);
                    if (MusicLibrary.IsAudioPath(file) || ListFormats.Contains(extension) ||
                        Path.GetFileName(file).Equals("webdb.dat", StringComparison.OrdinalIgnoreCase))
                        found.Add(file);
                }

                if (current.Level >= depth) continue;
                foreach (var folder in Directory.EnumerateDirectories(current.Path, "*", options))
                {
                    var name = Path.GetFileName(folder);
                    if (name.Contains("cache", StringComparison.OrdinalIgnoreCase) || name is "Network" or "logs" or "Code Cache") continue;
                    queue.Enqueue((folder, current.Level + 1));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }

        return found.Order(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static IReadOnlyList<ExternalPlaylist> ReadNetEase(string path, string source, IReadOnlyList<Song> downloads,
        IReadOnlyList<string>? downloadRoots = null)
    {
        using var database = OpenDatabase(path, SqliteOpenMode.ReadOnly);
        using var schema = database.CreateCommand();
        schema.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
        using var tableReader = schema.ExecuteReader();
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (tableReader.Read()) tables.Add(tableReader.GetString(0));
        tableReader.Close();
        if (!tables.Contains("playlistTrackIds")) return [];

        var named = new Dictionary<string, (string Name, string Cover)>();
        if (tables.Contains("historyPlaylists"))
        {
            foreach (var row in ReadRows(database, "SELECT id,jsonStr FROM historyPlaylists"))
            {
                var name = Text(row.Data, "name");
                if (name.Length > 0) named[Text(row.Data, "id", row.Id)] = (name, Text(row.Data, "coverImgUrl"));
            }
        }

        var indexed = IndexDownloads(downloads);
        var tracks = new Dictionary<string, Song>();
        if (tables.Contains("dbTrack"))
        {
            foreach (var row in ReadRows(database, "SELECT id,jsonStr FROM dbTrack"))
            {
                var id = Text(row.Data, "id", row.Id);
                var title = Text(row.Data, "name", $"网易云曲目 {id}");
                var artist = "未知歌手";
                if (row.Data.TryGetProperty("artists", out var artists) && artists.ValueKind == JsonValueKind.Array)
                {
                    var names = artists.EnumerateArray().Select(artistRow => Text(artistRow, "name")).Where(name => name.Length > 0);
                    var joined = string.Join(" / ", names);
                    if (joined.Length > 0) artist = joined;
                }

                var duration = Milliseconds(row.Data, "duration");
                var audio = indexed.GetValueOrDefault(SongKey(title, artist));
                var cover = row.Data.TryGetProperty("album", out var album) ? Text(album, "picUrl") : null;
                tracks[id] = new Song(title, artist, audio?.Path ?? "", audio?.Duration ?? duration, $"netease:{id}", coverUrl: cover);
            }
        }

        var roots = (downloadRoots ?? []).Append(Path.GetDirectoryName(path)!).ToArray();
        foreach (var (id, audio) in ReadNetEaseOffline(database, roots))
        {
            if (tracks.TryGetValue(id, out var track))
            {
                track.AttachAudio(audio.Path);
                if (audio.Duration > TimeSpan.Zero) track.Duration = audio.Duration;
            }
            else tracks[id] = new Song(audio.Title, audio.Artist, audio.Path, audio.Duration, $"netease:{id}");
        }

        var result = new List<ExternalPlaylist>();
        foreach (var row in ReadRows(database, "SELECT id,jsonStr FROM playlistTrackIds"))
        {
            var id = Text(row.Data, "id", row.Id);
            if (!row.Data.TryGetProperty("trackIds", out var ids) || ids.ValueKind != JsonValueKind.Array) continue;
            var songs = new List<Song>();
            foreach (var item in ids.EnumerateArray())
            {
                var trackId = item.ValueKind == JsonValueKind.Object ? Text(item, "id") : Value(item);
                if (trackId.Length == 0) continue;
                songs.Add(tracks.GetValueOrDefault(trackId) ??
                          new Song($"网易云曲目 {trackId}", "未知歌手", "", TimeSpan.Zero, $"netease:{trackId}"));
            }

            if (songs.Count > 0)
            {
                var info = named.GetValueOrDefault(id);
                result.Add(new ExternalPlaylist($"netease:{id}", info.Name ?? $"网易云歌单 {id}", source, songs, info.Cover));
            }
        }

        return result;
    }

    private static IEnumerable<(string Id, Song Audio)> ReadNetEaseOffline(SqliteConnection database, IReadOnlyList<string> roots)
    {
        using var schema = database.CreateCommand();
        schema.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'offlineTrack' COLLATE NOCASE";
        if (schema.ExecuteScalar() is null) yield break;

        foreach (var row in ReadRows(database, "SELECT id,jsonStr FROM offlineTrack"))
        {
            var audio = ResolveOfflineTrack(Text(row.Data, "newRelativePath"), roots) ??
                        ResolveOfflineTrack(Text(row.Data, "relativePath"), roots);
            if (audio is not null) yield return (Text(row.Data, "trackId", row.Id), audio);
        }
    }

    internal static SqliteConnection OpenDatabase(string path, SqliteOpenMode mode)
    {
        var database = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path, Mode = mode, Pooling = false, DefaultTimeout = 3,
        }.ToString());
        try
        {
            database.Open();
            return database;
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    private static IEnumerable<(string Id, JsonElement Data)> ReadRows(SqliteConnection connection, string query)
    {
        using var command = connection.CreateCommand();
        command.CommandText = query;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(1)) continue;
            JsonDocument json;
            try { json = JsonDocument.Parse(reader.GetString(1)); }
            catch (JsonException) { continue; }
            using (json)
            {
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                    yield return (reader.GetString(0), json.RootElement.Clone());
            }
        }
    }

    private static Song? ResolveOfflineTrack(string reference, IReadOnlyList<string> roots)
    {
        if (!MusicLibrary.IsAudioPath(reference)) return null;
        try
        {
            if (Path.IsPathFullyQualified(reference))
                return MusicLibrary.OpenAudio(reference, null, TimeSpan.Zero);
            if (Path.IsPathRooted(reference)) return null;

            foreach (var root in roots)
            {
                var candidate = Path.GetFullPath(reference, root);
                var relative = Path.GetRelativePath(root, candidate);
                if (relative == ".." || relative.StartsWith(@"..\", StringComparison.Ordinal) || Path.IsPathRooted(relative)) continue;
                if (MusicLibrary.OpenAudio(candidate, null, TimeSpan.Zero) is { } audio) return audio;
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { }
        return null;
    }

    internal static IReadOnlyList<ExternalPlaylist> ReadXmlPlaylists(string path, InstalledMusicApp app, IReadOnlyList<Song>? downloads = null)
    {
        var indexed = IndexDownloads(downloads ?? []);
        using var text = new StringReader(MusicLibrary.ReadLocalText(path));
        using var reader = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
        var xml = XDocument.Load(reader);
        if (xml.Root is null) return [];
        var listNodes = xml.Descendants().Where(node => node.Name.LocalName.Equals("List", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (listNodes.Length == 0) listNodes = [xml.Root];
        var result = new List<ExternalPlaylist>();
        foreach (var list in listNodes)
        {
            var name = (string?)list.Attribute("ListName") ?? Child(list, "title");
            if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(path);
            var songs = new List<Song>();
            foreach (var item in list.Descendants().Where(node => node.Name.LocalName.ToLowerInvariant() is "song" or "file" or "track" or "media"))
            {
                var entry = (string?)item.Attribute("src") ?? Child(item, "location", "FilePath", "FileName", "Path");
                var title = Child(item, "title", "SongName", "FileName", "Name");
                var artist = Child(item, "creator", "Singer", "Artist", "SingerName");
                Song? audio = null;
                if (entry.Length > 0)
                {
                    try
                    {
                        if (entry.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                            entry = new Uri(entry).LocalPath;
                        if (!entry.Contains("://", StringComparison.Ordinal))
                            audio = MusicLibrary.OpenAudio(Path.GetFullPath(entry, Path.GetDirectoryName(path)!), null, TimeSpan.Zero);
                    }
                    catch (Exception error) when (error is ArgumentException or UriFormatException or NotSupportedException) { }
                }

                if (audio is not null) songs.Add(audio);
                else if (title.Length > 0 && !Path.IsPathFullyQualified(title))
                {
                    var key = SongKey(title, artist);
                    var matched = indexed.GetValueOrDefault(key);
                    songs.Add(new Song(title, artist.Length == 0 ? "未知歌手" : artist,
                        matched?.Path ?? "", matched?.Duration ?? TimeSpan.Zero, $"{app.Id}:{key}"));
                }
            }

            if (songs.Count > 0) result.Add(new ExternalPlaylist($"{app.Id}:{path}:{result.Count}", name, app.Name, songs));
        }

        return result;
    }

    private static Dictionary<string, Song> IndexDownloads(IReadOnlyList<Song> downloads) =>
        downloads.Where(song => song.Artist != "未知歌手")
            .GroupBy(song => SongKey(song.Title, song.Artist))
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single());

    internal static string SongKey(string title, string artist)
    {
        var names = artist.Normalize(NormalizationForm.FormKC).Split(['/', ';', '、'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(NormalizeName).Order(StringComparer.Ordinal);
        return $"{NormalizeName(title)}\u001f{string.Join('/', names)}";
    }

    private static string NormalizeName(string value) => string.Join(' ', value.Normalize(NormalizationForm.FormKC)
        .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();

    private static string Child(XElement node, params string[] names) =>
        node.Elements().FirstOrDefault(child => names.Contains(child.Name.LocalName, StringComparer.OrdinalIgnoreCase))?.Value.Trim() ?? "";

    private static string Text(JsonElement node, string key, string fallback = "") =>
        node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out var value) && Value(value) is { Length: > 0 } text ? text : fallback;

    private static string Value(JsonElement node) => node.ValueKind switch
    {
        JsonValueKind.String => node.GetString() ?? "",
        JsonValueKind.Number => node.GetRawText(),
        _ => "",
    };

    private static TimeSpan Milliseconds(JsonElement node, string key) =>
        node.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.Number &&
        value.TryGetInt32(out var number) && number > 0 ? TimeSpan.FromMilliseconds(number) : TimeSpan.Zero;

    private sealed class ProcessCollection(Process[] items) : IDisposable
    {
        public Process[] Items { get; } = items;
        public void Dispose() { foreach (var process in Items) process.Dispose(); }
    }
}
