// BY @YUZUCREATION
using NAudio.Dsp;
using NAudio.Wave;

namespace Otobiyori;

internal sealed record EqualizerSettings(bool Enabled = false, int Bass = 0, int LowMid = 0, int Mid = 0, int Presence = 0, int Treble = 0)
{
    internal static EqualizerSettings Flat { get; } = new();

    internal EqualizerSettings ClampGains() => this with
    {
        Bass = Math.Clamp(Bass, -12, 12),
        LowMid = Math.Clamp(LowMid, -12, 12),
        Mid = Math.Clamp(Mid, -12, 12),
        Presence = Math.Clamp(Presence, -12, 12),
        Treble = Math.Clamp(Treble, -12, 12),
    };
}

internal sealed class EqualizerSamples : ISampleProvider
{
    private static readonly float[] Frequencies = [60, 250, 1_000, 4_000, 12_000];
    private readonly ISampleProvider _source;
    private readonly BiQuadFilter[][] _filters;
    private readonly float _ramp;
    private EqualizerSettings _requested;
    private EqualizerSettings? _applied;
    private float _mix;
    private float _headroom = 1;
    private float _targetHeadroom = 1;
    private bool _enabled;

    public WaveFormat WaveFormat => _source.WaveFormat;

    internal EqualizerSamples(ISampleProvider source, EqualizerSettings settings)
    {
        _source = source;
        _requested = settings;
        _ramp = 1f / Math.Max(1, WaveFormat.SampleRate * 0.025f);
        _filters = new BiQuadFilter[WaveFormat.Channels][];
        for (var channel = 0; channel < _filters.Length; channel++)
            _filters[channel] = Frequencies.Select(frequency =>
                BiQuadFilter.PeakingEQ(WaveFormat.SampleRate, Math.Min(frequency, WaveFormat.SampleRate * 0.45f), 0.9f, 0)).ToArray();
    }

    internal void SetBands(EqualizerSettings settings) => Volatile.Write(ref _requested, settings);

    public int Read(float[] buffer, int offset, int count)
    {
        var read = _source.Read(buffer, offset, count);
        var settings = Volatile.Read(ref _requested);
        if (_applied != settings) Apply(settings);
        if (!_enabled && _mix == 0) return read;

        var sample = offset;
        while (sample < offset + read)
        {
            _mix = Math.Clamp(_mix + (_enabled ? _ramp : -_ramp), 0, 1);
            _headroom += Math.Clamp(_targetHeadroom - _headroom, -_ramp, _ramp);
            for (var channel = 0; channel < _filters.Length && sample < offset + read; channel++, sample++)
            {
                var input = buffer[sample];
                var filtered = input;
                foreach (var filter in _filters[channel]) filtered = filter.Transform(filtered);
                buffer[sample] = Math.Clamp(input + (filtered * _headroom - input) * _mix, -1f, 1f);
            }
        }
        return read;
    }

    private void Apply(EqualizerSettings settings)
    {
        _applied = settings;
        if (!settings.Enabled)
        {
            _enabled = false;
            return;
        }
        int[] gains = [settings.Bass, settings.LowMid, settings.Mid, settings.Presence, settings.Treble];
        var peakBoost = 0;
        var hasGain = false;
        for (var band = 0; band < gains.Length; band++)
        {
            var frequency = Frequencies[band];
            var limit = WaveFormat.SampleRate * 0.45f;
            var gain = frequency <= limit ? gains[band] : 0;
            peakBoost = Math.Max(peakBoost, gain);
            hasGain |= gain != 0;
            foreach (var channel in _filters)
                channel[band].SetPeakingEq(WaveFormat.SampleRate, Math.Min(frequency, limit), 0.9f, gain);
        }
        _enabled = hasGain;
        _targetHeadroom = peakBoost > 0 ? MathF.Pow(10, -(peakBoost + 1f) / 20f) : 1f;
    }
}
