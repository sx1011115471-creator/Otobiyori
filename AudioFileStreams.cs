// BY @YUZUCREATION
using System.IO;
using NAudio.Vorbis;
using NAudio.Wave;

namespace Otobiyori;

internal static class AudioFileStreams
{
    internal static bool IsMp3Header(ReadOnlySpan<byte> header) =>
        header.StartsWith("ID3"u8) ||
        (header.Length >= 4 && header[0] == 0xFF && (header[1] & 0xE0) == 0xE0 &&
         (header[1] & 0x18) != 0x08 && (header[1] & 0x06) == 0x02 &&
         (header[2] & 0xF0) != 0xF0 && (header[2] & 0x0C) != 0x0C);

    internal static bool IsOgg(string path) => Path.GetExtension(path).Equals(".ogg", StringComparison.OrdinalIgnoreCase);

    internal static WaveStream Open(string path) => IsOgg(path) ? OpenVorbis(path) : new MediaFoundationReader(path);

    internal static WaveStream OpenBuffered(byte[] audio)
    {
        if (!audio.AsSpan().StartsWith("OggS"u8)) return new BufferedAudioReader(audio);
        var source = new MemoryStream(audio, writable: false);
        try { return new VorbisWaveReader(source, true); }
        catch
        {
            source.Dispose();
            throw;
        }
    }

    private static WaveStream OpenVorbis(string path)
    {
        if (!HasVorbisHeader(path)) throw new InvalidDataException("The Ogg file does not contain Vorbis audio.");
        return new VorbisWaveReader(path);
    }

    internal static bool HasVorbisHeader(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            Span<byte> page = stackalloc byte[27];
            stream.ReadExactly(page);
            if (!page[..4].SequenceEqual("OggS"u8) || page[4] != 0 || page[26] == 0) return false;
            stream.Position += page[26];
            Span<byte> marker = stackalloc byte[7];
            stream.ReadExactly(marker);
            return marker[0] == 1 && marker[1..].SequenceEqual("vorbis"u8);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }
}
