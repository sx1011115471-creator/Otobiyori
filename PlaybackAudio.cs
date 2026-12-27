// BY @YUZUCREATION
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Otobiyori;

internal sealed class PlaybackAudio(bool stereo, Dispatcher dispatcher, string deviceId = "", EqualizerSettings? equalizer = null)
{
    private MediaPlayer? _native;
    private CancellationTokenSource? _remoteOpen;
    private WaveStream? _reader;
    private VolumeSampleProvider? _samples;
    private EqualizerSamples? _equalizerSamples;
    private EqualizerSettings _equalizer = equalizer ?? EqualizerSettings.Flat;
    private WasapiOut? _output;
    private MMDevice? _device;
    private TimeSpan _seekOrigin;
    private double _volume = 1;
    private bool _closed;
    private bool _playing;

    internal bool Stereo => stereo;
    internal string DeviceId => deviceId;
    internal bool HasCustomOutput => stereo || deviceId.Length > 0 || _equalizer.Enabled;
    internal bool UsesNativeOutput => _native is not null;
    internal Task<PlaybackDetails?>? RemoteDetails { get; private set; }
    internal event EventHandler? MediaOpened;
    internal event EventHandler? MediaEnded;
    internal event Action<PlaybackAudio, Exception>? MediaFailed;

    internal TimeSpan Duration => _native?.NaturalDuration is { HasTimeSpan: true } duration ? duration.TimeSpan :
        _reader?.TotalTime ?? TimeSpan.Zero;

    internal double Volume
    {
        set
        {
            _volume = Math.Clamp(value, 0, 1);
            if (_native is not null) _native.Volume = _volume;
            if (_samples is not null) _samples.Volume = (float)_volume;
        }
    }

    internal TimeSpan Position
    {
        get
        {
            if (_native is { } media) return media.Position;
            if (_output is not { } output) return _seekOrigin;
            try
            {
                var seconds = (double)output.GetPosition() / output.OutputWaveFormat.AverageBytesPerSecond;
                return TimeSpan.FromSeconds(Math.Min(Duration.TotalSeconds, _seekOrigin.TotalSeconds + seconds));
            }
            catch (COMException) { return _reader?.CurrentTime ?? _seekOrigin; }
        }
        set
        {
            if (_native is { } media) media.Position = value;
            else if (_reader is { } reader)
            {
                try
                {
                    DisposeOutput();
                    reader.CurrentTime = value;
                    _seekOrigin = reader.CurrentTime;
                    CreateOutput();
                    if (_playing) _output!.Play();
                }
                catch (Exception error) when (IsAudioError(error)) { Fail(error); }
            }
        }
    }

    internal void Open(string path)
    {
        if (!HasCustomOutput && !AudioFileStreams.IsOgg(path))
        {
            OpenNative(new Uri(path, UriKind.Absolute));
            return;
        }

        dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            try
            {
                _reader = AudioFileStreams.Open(path);
                OpenOutput();
            }
            catch (Exception error) when (IsAudioError(error)) { Fail(error); }
        });
    }

    internal void OpenRemote(Uri source)
    {
        var request = _remoteOpen = new CancellationTokenSource(TimeSpan.FromSeconds(24));
        var buffer = OnlineAudioTransfer.Buffer(source, request.Token);
        RemoteDetails = ReadRemoteTags(buffer, source.AbsolutePath);
        _ = OpenRemoteAudio(buffer, request);
    }

    private static async Task<PlaybackDetails?> ReadRemoteTags(Task<byte[]> buffer, string path)
    {
        try
        {
            var audio = await buffer.ConfigureAwait(false);
            return await Task.Run(() => PlaybackDetails.ReadBuffered(audio, path)).ConfigureAwait(false);
        }
        catch (Exception error) when (IsAudioError(error) || error is HttpRequestException or OperationCanceledException) { return null; }
    }

    private async Task OpenRemoteAudio(Task<byte[]> buffer, CancellationTokenSource request)
    {
        try
        {
            var audio = await buffer;
            if (_closed) return;
            _reader = AudioFileStreams.OpenBuffered(audio);
            OpenOutput();
        }
        catch (Exception error) when (IsAudioError(error) || error is HttpRequestException or OperationCanceledException) { Fail(error); }
        finally
        {
            if (ReferenceEquals(_remoteOpen, request)) _remoteOpen = null;
            request.Dispose();
        }
    }

    private void OpenNative(Uri source)
    {
        var media = _native = new MediaPlayer { Volume = _volume };
        media.MediaOpened += (_, e) => MediaOpened?.Invoke(this, e);
        media.MediaEnded += (_, e) => MediaEnded?.Invoke(this, e);
        media.MediaFailed += (_, e) => Fail(e.ErrorException);
        try { media.Open(source); }
        catch (Exception error) when (IsAudioError(error)) { Fail(error); }
    }

    private void OpenOutput()
    {
        if (deviceId.Length > 0)
        {
            using var devices = new MMDeviceEnumerator();
            _device = devices.GetDevice(deviceId);
            if (_device.State != DeviceState.Active) throw new InvalidOperationException("The audio output is disconnected.");
        }
        CreateOutput();
        MediaOpened?.Invoke(this, EventArgs.Empty);
    }

    private void CreateOutput()
    {
        var source = _reader as ISampleProvider ?? _reader!.ToSampleProvider();
        _equalizerSamples = new EqualizerSamples(stereo ? new StereoSamples(source) : source, _equalizer);
        _samples = new VolumeSampleProvider(_equalizerSamples) { Volume = (float)_volume };
        _output = _device is { } endpoint ? new WasapiOut(endpoint, AudioClientShareMode.Shared, true, 90)
            : new WasapiOut(AudioClientShareMode.Shared, true, 90);
        _output.Init(_samples.ToWaveProvider());
        _output.PlaybackStopped += OnPlaybackStopped;
    }

    internal void SetEqualizer(EqualizerSettings settings)
    {
        _equalizer = settings;
        _equalizerSamples?.SetBands(settings);
    }

    private void OnPlaybackStopped(object? sender, StoppedEventArgs e)
    {
        dispatcher.BeginInvoke(() =>
        {
            if (_closed || !ReferenceEquals(sender, _output)) return;
            _playing = false;
            if (e.Exception is { } error) Fail(error);
            else MediaEnded?.Invoke(this, EventArgs.Empty);
        });
    }

    internal void Play()
    {
        try
        {
            _playing = true;
            if (_native is { } media) media.Play();
            else _output?.Play();
        }
        catch (Exception error) when (IsAudioError(error)) { Fail(error); }
    }

    internal void Pause()
    {
        try
        {
            _playing = false;
            if (_native is { } media) media.Pause();
            else _output?.Pause();
        }
        catch (Exception error) when (IsAudioError(error)) { Fail(error); }
    }

    internal void Close()
    {
        _closed = true;
        _playing = false;
        _remoteOpen?.Cancel();
        _native?.Close();
        _native = null;
        DisposeOutput();
        _reader?.Dispose();
        _reader = null;
        _device?.Dispose();
        _device = null;
    }

    private void DisposeOutput()
    {
        if (_output is not { } output) return;
        _output = null;
        output.PlaybackStopped -= OnPlaybackStopped;
        output.Dispose();
    }

    private void Fail(Exception exception)
    {
        if (!_closed) MediaFailed?.Invoke(this, exception);
    }

    private static bool IsAudioError(Exception error) =>
        error is COMException or InvalidOperationException or IOException or InvalidDataException or ArgumentException or NotSupportedException;
}

internal sealed class StereoSamples : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly float[] _monoDelay;
    private float[] _input = [];
    private int _delayPosition;
    public WaveFormat WaveFormat { get; }

    internal StereoSamples(ISampleProvider source)
    {
        if (source.WaveFormat.Channels is < 1 or > 2)
            throw new NotSupportedException("Stereo widening requires mono or stereo input.");
        _source = source;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
        _monoDelay = new float[Math.Max(1, source.WaveFormat.SampleRate / 130)];
    }

    public int Read(float[] buffer, int offset, int count)
    {
        var channels = _source.WaveFormat.Channels;
        var length = count / 2 * channels;
        if (_input.Length < length) _input = new float[length];
        var read = _source.Read(_input, 0, length) / channels;
        for (var frame = 0; frame < read; frame++)
        {
            var left = _input[frame * channels];
            var right = channels >= 2 ? _input[frame * channels + 1] : left;
            var mid = (left + right) * 0.5f;
            var side = (left - right) * 0.65f;
            if (channels == 1)
            {
                side = 0.18f * (mid - _monoDelay[_delayPosition]);
                _monoDelay[_delayPosition] = mid;
                _delayPosition = (_delayPosition + 1) % _monoDelay.Length;
            }
            buffer[offset++] = Math.Clamp(mid + side, -1, 1);
            buffer[offset++] = Math.Clamp(mid - side, -1, 1);
        }
        return read * 2;
    }
}
