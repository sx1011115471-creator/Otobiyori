// BY @YUZUCREATION
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace Otobiyori;

internal sealed class BufferedAudioReader : MediaFoundationReader
{
    private readonly byte[] _audio;

    internal BufferedAudioReader(byte[] audio)
    {
        _audio = audio;
        // NAudio opens a reader in the render thread's COM apartment after probing the format.
        Init(new MediaFoundationReaderSettings { RepositionInRead = true });
    }

    protected override IMFSourceReader CreateReader(MediaFoundationReaderSettings settings)
    {
        var handle = SHCreateMemStream(_audio, (uint)_audio.Length);
        if (handle == IntPtr.Zero) throw new IOException("Could not open the audio buffer.");
        try
        {
            var stream = (IStream)Marshal.GetObjectForIUnknown(handle);
            try
            {
                MediaFoundationInterop.MFCreateMFByteStreamOnStream(stream, out var source);
                try { return OpenAudioStream(source); }
                finally { Marshal.ReleaseComObject(source); }
            }
            finally { Marshal.ReleaseComObject(stream); }
        }
        finally { Marshal.Release(handle); }
    }

    private static IMFSourceReader OpenAudioStream(IMFByteStream source)
    {
        MediaFoundationInterop.MFCreateSourceReaderFromByteStream(source, null, out var reader);
        try
        {
            const int allStreams = -2;
            const int firstAudio = -3;
            reader.SetStreamSelection(allStreams, false);
            reader.SetStreamSelection(firstAudio, true);
            var format = new MediaType { MajorType = MediaTypes.MFMediaType_Audio, SubType = AudioSubtypes.MFAudioFormat_PCM };
            try { reader.SetCurrentMediaType(firstAudio, IntPtr.Zero, format.MediaFoundationObject); }
            finally { Marshal.ReleaseComObject(format.MediaFoundationObject); }
            return reader;
        }
        catch
        {
            Marshal.ReleaseComObject(reader);
            throw;
        }
    }

    [DllImport("shlwapi.dll", ExactSpelling = true)]
    private static extern IntPtr SHCreateMemStream(byte[] data, uint length);
}
