// @daoko
using System.Globalization;
using System.IO;
using System.Text;

namespace Otobiyori;

internal sealed class PubgSessionLog
{
    private static readonly string LogPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "TslGame", "Saved", "Logs", "TslGame.log");
    private const int MaxRead = 1024 * 1024;
    private long _position;
    private DateTime _earliest;
    private string? _mode;

    internal bool IsDeathmatch => _mode is "TDM" or "TEAMDEATHMATCH";
    internal bool IsBattleRoyale => _mode is "IBR" or "RANKED" or "COMPETITIVE" or "SOLO" or "DUO" or "SQUAD" ||
        _mode?.StartsWith("BATTLEROYALE", StringComparison.Ordinal) == true;
    internal string ModeLabel => _mode switch
    {
        "IBR" => "激战大逃杀",
        _ when IsDeathmatch => "团队死斗",
        "MOD" => "MOD 对局",
        _ when IsBattleRoyale => "大逃杀",
        _ => "PUBG 对局",
    };

    internal void Reset(DateTime earliest)
    {
        _position = 0;
        _earliest = earliest;
        Finish();
    }

    internal void Finish() => _mode = null;

    internal bool Update(DateTime now, DateTime? startedUtc)
    {
        try
        {
            using var stream = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var length = stream.Length;
            if (length < _position) Reset(now.AddSeconds(-30));
            if (length == _position) return false;
            var offset = Math.Max(_position, length - MaxRead);
            stream.Position = offset;
            var bytes = new byte[length - offset];
            stream.ReadExactly(bytes);
            var lastLine = bytes.AsSpan().LastIndexOf((byte)'\n');
            if (lastLine < 0) return false;
            // Leave a partly written line for the next poll.
            _position = offset + lastLine + 1;
            return ReadEvents(bytes.AsSpan(0, lastLine + 1), now, startedUtc);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private bool ReadEvents(ReadOnlySpan<byte> bytes, DateTime now, DateTime? startedUtc)
    {
        var ended = false;
        foreach (var range in bytes.Split((byte)'\n'))
        {
            var line = bytes[range];
            if (line.Length < 26 || line[0] != '[') continue;
            var joining = line.IndexOf("UTslGameInstance::JoinToDedicatedServer()"u8) >= 0;
            var leaving = line.TrimEnd((byte)'\r').EndsWith("Command not recognized: Stat DumpHitches -stop"u8);
            if (!joining && !leaving) continue;
            if (!DateTime.TryParseExact(Encoding.ASCII.GetString(line.Slice(1, 23)), "yyyy.MM.dd-HH.mm.ss:fff",
                    CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time) ||
                time < _earliest || time > now.AddSeconds(1)) continue;

            if (leaving)
            {
                // Late writes and log rotation can replay an earlier round after we paused.
                if (startedUtc is { } start && time <= start) continue;
                ended |= _mode is not null && startedUtc.HasValue;
                Finish();
            }
            else if (joining)
            {
                _mode = ReadMode(line);
            }
        }
        return ended;
    }

    private static string ReadMode(ReadOnlySpan<byte> line)
    {
        var key = line.IndexOf("GameModeAlias"u8);
        if (key < 0) return "";
        var field = line[key..];
        var start = field.IndexOf((byte)'=');
        var end = field.IndexOf((byte)']');
        if (start < 0 || end <= start + 1 || end > 80) return "";
        return Encoding.ASCII.GetString(field[(start + 1)..end]).Trim().ToUpperInvariant();
    }
}
