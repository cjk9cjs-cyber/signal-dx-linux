using System.Buffers;
using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Enums;
using SoundFlow.Structs;

namespace SignalDx.Audio;

public sealed record AudioInput(int Index, string Name, bool IsDefault);

/// <summary>
/// Cross-platform capture through miniaudio (WASAPI on Windows, ALSA or PulseAudio on Linux).
/// Samples are stored as 48 kHz mono so the slot decoder can read the same ring the Windows build uses.
/// </summary>
public sealed class AudioCaptureService : IDisposable
{
    public const int SampleRate = 48000;

    const int RingCapacity = SampleRate * 130;

    readonly object _gate = new();
    readonly float[] _ring = new float[RingCapacity];
    readonly List<float> _pending = new(4096);
    MiniAudioEngine? _engine;
    AudioCaptureDevice? _capture;
    int _ringWrite;
    int _ringCount;
    long _totalWritten;
    DateTime _anchorUtc = DateTime.UtcNow;
    long _anchorSample;
    int _channels = 1;
    int _sourceRate = SampleRate;
    double _resamplePos;

    public bool IsRunning => _capture is { IsRunning: true };
    public string DeviceName { get; private set; } = "";

    public static IReadOnlyList<AudioInput> ListDevices()
    {
        using var engine = new MiniAudioEngine();
        var list = new List<AudioInput>(engine.CaptureDevices.Length);
        for (int i = 0; i < engine.CaptureDevices.Length; i++)
        {
            var info = engine.CaptureDevices[i];
            string name = string.IsNullOrWhiteSpace(info.Name) ? $"Input {i + 1}" : info.Name;
            list.Add(new AudioInput(i, name, info.IsDefault));
        }

        return list;
    }

    public static IReadOnlyList<AudioInput> ListPlayback()
    {
        using var engine = new MiniAudioEngine();
        var list = new List<AudioInput>(engine.PlaybackDevices.Length);
        for (int i = 0; i < engine.PlaybackDevices.Length; i++)
        {
            var info = engine.PlaybackDevices[i];
            string name = string.IsNullOrWhiteSpace(info.Name) ? $"Output {i + 1}" : info.Name;
            list.Add(new AudioInput(i, name, info.IsDefault));
        }

        return list;
    }

    public void Start(int deviceIndex)
    {
        Stop();
        _engine = new MiniAudioEngine();
        if (_engine.CaptureDevices.Length == 0)
            throw new InvalidOperationException("No capture devices found.");

        int index = deviceIndex < 0 ? 0 : Math.Min(deviceIndex, _engine.CaptureDevices.Length - 1);
        var info = _engine.CaptureDevices[index];
        DeviceName = string.IsNullOrWhiteSpace(info.Name) ? $"Input {index + 1}" : info.Name;

        _capture = OpenCapture(info);
        _channels = Math.Max(1, _capture.Format.Channels);
        _sourceRate = _capture.Format.SampleRate > 0 ? _capture.Format.SampleRate : SampleRate;

        lock (_gate)
        {
            Array.Clear(_ring);
            _ringWrite = 0;
            _ringCount = 0;
            _totalWritten = 0;
            _anchorUtc = DateTime.UtcNow;
            _anchorSample = 0;
            _pending.Clear();
            _resamplePos = 0;
        }

        _capture.OnAudioProcessed += OnAudio;
        _capture.Start();
    }

    AudioCaptureDevice OpenCapture(DeviceInfo info)
    {
        try
        {
            return _engine!.InitializeCaptureDevice(info, Mono48k());
        }
        catch
        {
            return _engine!.InitializeCaptureDevice(info, Stereo48k());
        }
    }

    public void Stop()
    {
        if (_capture is not null)
        {
            _capture.OnAudioProcessed -= OnAudio;
            try { _capture.Stop(); } catch { /* already stopped */ }
            _capture.Dispose();
            _capture = null;
        }

        _engine?.Dispose();
        _engine = null;
    }

    public float[] CopyRecent(double seconds)
    {
        if (seconds <= 0) return [];
        int want = (int)Math.Round(seconds * SampleRate);
        lock (_gate)
        {
            int n = Math.Min(want, _ringCount);
            if (n <= 0) return [];
            var dst = new float[n];
            int start = (_ringWrite - n + RingCapacity) % RingCapacity;
            CopyFromRing(start, dst, n);
            return dst;
        }
    }

    public float[] CopySince(DateTime utcStart)
    {
        lock (_gate)
        {
            long oldest = _totalWritten - _ringCount;
            long startSample = _anchorSample + (long)Math.Round((utcStart - _anchorUtc).TotalSeconds * SampleRate);
            if (startSample < oldest) startSample = oldest;
            if (startSample >= _totalWritten) return [];

            int n = (int)(_totalWritten - startSample);
            if (n > _ringCount) n = _ringCount;
            if (n <= 0) return [];

            var dst = new float[n];
            int fromOldest = (int)(startSample - oldest);
            int start = (_ringWrite - _ringCount + fromOldest + RingCapacity) % RingCapacity;
            CopyFromRing(start, dst, n);
            return dst;
        }
    }

    public void Dispose() => Stop();

    void OnAudio(Span<float> samples, Capability _)
    {
        int channels = Math.Max(1, _channels);
        int frames = samples.Length / channels;
        if (frames <= 0) return;

        float[] rented = ArrayPool<float>.Shared.Rent(frames);
        try
        {
            for (int i = 0; i < frames; i++)
            {
                int off = i * channels;
                float sum = 0;
                for (int ch = 0; ch < channels; ch++)
                    sum += samples[off + ch];
                rented[i] = sum / channels;
            }

            float[] at48k = Resample(rented.AsSpan(0, frames));
            lock (_gate)
            {
                if (_totalWritten == 0)
                {
                    _anchorUtc = DateTime.UtcNow;
                    _anchorSample = 0;
                }

                for (int i = 0; i < at48k.Length; i++)
                {
                    _ring[_ringWrite] = at48k[i];
                    _ringWrite = (_ringWrite + 1) % RingCapacity;
                }

                _ringCount = Math.Min(RingCapacity, _ringCount + at48k.Length);
                _totalWritten += at48k.Length;
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(rented);
        }
    }

    float[] Resample(ReadOnlySpan<float> mono)
    {
        if (_sourceRate == SampleRate)
            return mono.ToArray();
        if (_sourceRate <= 0 || mono.Length == 0)
            return [];

        _pending.AddRange(mono);
        double step = (double)_sourceRate / SampleRate;
        var list = new List<float>(mono.Length * SampleRate / _sourceRate + 8);
        while (_resamplePos + 1 < _pending.Count)
        {
            int i0 = (int)_resamplePos;
            double frac = _resamplePos - i0;
            float a = _pending[i0];
            float b = _pending[i0 + 1];
            list.Add((float)(a + (b - a) * frac));
            _resamplePos += step;
        }

        int consumed = Math.Max(0, (int)_resamplePos);
        if (consumed > 0 && consumed < _pending.Count)
        {
            _pending.RemoveRange(0, consumed);
            _resamplePos -= consumed;
        }
        else if (consumed >= _pending.Count)
        {
            _pending.Clear();
            _resamplePos = 0;
        }

        if (_pending.Count > _sourceRate * 2)
        {
            int keep = _sourceRate / 2;
            _pending.RemoveRange(0, _pending.Count - keep);
            _resamplePos = Math.Min(_resamplePos, _pending.Count - 1);
        }

        return list.ToArray();
    }

    void CopyFromRing(int start, float[] dst, int n)
    {
        int first = Math.Min(n, RingCapacity - start);
        Array.Copy(_ring, start, dst, 0, first);
        if (first < n)
            Array.Copy(_ring, 0, dst, first, n - first);
    }

    static AudioFormat Mono48k() => new()
    {
        Format = SampleFormat.F32,
        Channels = 1,
        Layout = ChannelLayout.Mono,
        SampleRate = SampleRate
    };

    static AudioFormat Stereo48k() => new()
    {
        Format = SampleFormat.F32,
        Channels = 2,
        Layout = ChannelLayout.Stereo,
        SampleRate = SampleRate
    };
}
