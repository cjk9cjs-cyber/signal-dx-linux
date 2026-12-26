using SoundFlow.Abstracts.Devices;
using SoundFlow.Backends.MiniAudio;
using SoundFlow.Components;
using SoundFlow.Enums;
using SoundFlow.Interfaces;
using SoundFlow.Metadata.Models;
using SoundFlow.Structs;

namespace SignalDx.Audio;

/// <summary>
/// Plays a mono float buffer on a playback device (the radio's TX sound card).
/// </summary>
public sealed class AudioPlaybackService : IDisposable
{
    MiniAudioEngine? _engine;
    AudioPlaybackDevice? _device;
    SoundPlayer? _player;
    BufferProvider? _provider;
    float _gain = 1f;

    public bool IsPlaying => _player?.State == PlaybackState.Playing;
    public string DeviceName { get; private set; } = "";

    /// <summary>Live TX drive 0–1; takes effect immediately while playing.</summary>
    public float Gain
    {
        get => _gain;
        set
        {
            _gain = Math.Clamp(value, 0f, 1f);
            if (_provider is not null)
                _provider.Gain = _gain;
        }
    }

    public void PlayMono(float[] samples, int sampleRate, string? preferredName, float volume01)
    {
        Stop();
        if (samples is null || samples.Length == 0)
            throw new InvalidOperationException("Tune audio buffer is empty.");
        _gain = Math.Clamp(volume01, 0f, 1f);

        _engine = new MiniAudioEngine();
        if (_engine.PlaybackDevices.Length == 0)
            throw new InvalidOperationException("No playback devices found. Pick an output under Settings, Audio.");

        DeviceInfo info = Pick(_engine.PlaybackDevices, preferredName);
        DeviceName = string.IsNullOrWhiteSpace(info.Name) ? "Output" : info.Name;

        try
        {
            Start(info, samples, Mono(sampleRate), volume01);
        }
        catch
        {
            Stop();
            _engine = new MiniAudioEngine();
            info = Pick(_engine.PlaybackDevices, preferredName);
            DeviceName = string.IsNullOrWhiteSpace(info.Name) ? "Output" : info.Name;
            Start(info, ToStereo(samples), Stereo(sampleRate), volume01);
        }
    }

    void Start(DeviceInfo info, float[] samples, AudioFormat format, float volume01)
    {
        _device = _engine!.InitializePlaybackDevice(info, format);
        _provider = new BufferProvider(samples, format) { Gain = _gain };
        _player = new SoundPlayer(_engine, format, _provider)
        {
            Volume = 1f
        };
        _device.MasterMixer.AddComponent(_player);
        _player.Play();
        _device.Start();
    }

    public void Stop()
    {
        try { _player?.Stop(); } catch { /* already stopped */ }
        if (_player is not null && _device is not null)
        {
            try { _device.MasterMixer.RemoveComponent(_player); } catch { /* mixer already gone */ }
        }

        try { _player?.Dispose(); } catch { /* ignore */ }
        _player = null;
        _provider = null;
        try { _device?.Stop(); } catch { /* ignore */ }
        try { _device?.Dispose(); } catch { /* ignore */ }
        _device = null;
        try { _engine?.Dispose(); } catch { /* ignore */ }
        _engine = null;
    }

    public void Dispose() => Stop();

    static DeviceInfo Pick(DeviceInfo[] devices, string? preferredName)
    {
        if (!string.IsNullOrWhiteSpace(preferredName))
        {
            foreach (DeviceInfo device in devices)
            {
                if (device.Name.Equals(preferredName, StringComparison.OrdinalIgnoreCase))
                    return device;
            }

            foreach (DeviceInfo device in devices)
            {
                if (device.Name.Contains(preferredName, StringComparison.OrdinalIgnoreCase))
                    return device;
            }
        }

        foreach (DeviceInfo device in devices)
        {
            if (device.IsDefault) return device;
        }

        return devices[0];
    }

    static float[] ToStereo(float[] mono)
    {
        var stereo = new float[mono.Length * 2];
        for (int i = 0; i < mono.Length; i++)
        {
            stereo[i * 2] = mono[i];
            stereo[i * 2 + 1] = mono[i];
        }

        return stereo;
    }

    static AudioFormat Mono(int sampleRate) => new()
    {
        Format = SampleFormat.F32,
        Channels = 1,
        Layout = ChannelLayout.Mono,
        SampleRate = sampleRate
    };

    static AudioFormat Stereo(int sampleRate) => new()
    {
        Format = SampleFormat.F32,
        Channels = 2,
        Layout = ChannelLayout.Stereo,
        SampleRate = sampleRate
    };

    sealed class BufferProvider : ISoundDataProvider
    {
        readonly float[] _samples;
        int _pos;

        public float Gain { get; set; } = 1f;

        public BufferProvider(float[] samples, AudioFormat format)
        {
            _samples = samples;
            SampleFormat = format.Format;
            SampleRate = format.SampleRate;
        }

        public int Position => _pos;
        public int Length => _samples.Length;
        public bool CanSeek => true;
        public SampleFormat SampleFormat { get; }
        public int SampleRate { get; set; }
        public bool IsDisposed { get; private set; }
        public SoundFormatInfo? FormatInfo => null;
        public event EventHandler<EventArgs>? EndOfStreamReached;
        public event EventHandler<PositionChangedEventArgs>? PositionChanged
        {
            add { }
            remove { }
        }

        public int ReadBytes(Span<float> buffer)
        {
            int n = Math.Min(buffer.Length, _samples.Length - _pos);
            if (n <= 0)
            {
                EndOfStreamReached?.Invoke(this, EventArgs.Empty);
                return 0;
            }

            _samples.AsSpan(_pos, n).CopyTo(buffer);
            float gain = Gain;
            if (Math.Abs(gain - 1f) >= 0.0001f)
            {
                for (int i = 0; i < n; i++)
                    buffer[i] *= gain;
            }

            _pos += n;
            return n;
        }

        public void Seek(int offset) => _pos = Math.Clamp(offset, 0, _samples.Length);

        public void Dispose() => IsDisposed = true;
    }
}
