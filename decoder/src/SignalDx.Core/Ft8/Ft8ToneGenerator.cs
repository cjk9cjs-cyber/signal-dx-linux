namespace SignalDx.Ft8;

/// <summary>
/// Synthesizes FT8 (8-FSK) / FT4 (4-FSK) TX audio from real channel symbols
/// (WSJT-X ft8code/ft4code, or managed FT4 channel encode).
/// </summary>
public static class Ft8ToneGenerator
{
    const int SampleRate = 48000;

    /// <summary>
    /// Encode <paramref name="message"/> with WSJT-X tools and synthesize audio at <paramref name="baseHz"/>.
    /// Throws if the encoder is missing or the message cannot be packed.
    /// </summary>
    public static float[] Generate(
        string message,
        int baseHz,
        double seconds = 12.64,
        double drive01 = 1.0,
        string mode = "FT8",
        string? codeExeHint = null)
    {
        bool ft4 = mode.Equals("FT4", StringComparison.OrdinalIgnoreCase);
        if (ft4 && seconds <= 0)
            seconds = Ft4ChannelEncoder.TxDurationSec;
        int[] symbols = Ft8CodeEncoder.EncodeSymbols(message, mode, codeExeHint);
        return Synthesize(symbols, baseHz, seconds, drive01, mode);
    }

    public static float[] Synthesize(
        int[] symbols,
        int baseHz,
        double seconds,
        double drive01 = 1.0,
        string mode = "FT8")
    {
        if (symbols is null || symbols.Length == 0)
            throw new ArgumentException("No channel symbols.", nameof(symbols));

        bool ft4 = mode.Equals("FT4", StringComparison.OrdinalIgnoreCase);
        double toneSpacing = ft4 ? (1.0 / Ft4ChannelEncoder.SymbolPeriodSec) : Ft8Timing.ToneSpacingHz;
        double symbolDur = ft4 ? Ft4ChannelEncoder.SymbolPeriodSec : Ft8Timing.SymbolDurationSec;
        int maxTone = ft4 ? 3 : 7;
        if (ft4 && seconds <= 0)
            seconds = Ft4ChannelEncoder.TxDurationSec;

        int totalSamples = (int)(SampleRate * seconds);
        var audio = new float[totalSamples];
        double samplesPerSymbol = SampleRate * symbolDur;
        double phase = 0;
        double amplitude = Math.Clamp(drive01, 0, 1);

        for (int i = 0; i < totalSamples; i++)
        {
            int symIdx = Math.Min((int)(i / samplesPerSymbol), symbols.Length - 1);
            int tone = Math.Clamp(symbols[symIdx], 0, maxTone);
            double freq = baseHz + tone * toneSpacing;
            phase += 2 * Math.PI * freq / SampleRate;
            if (phase > Math.PI * 2)
                phase %= Math.PI * 2;
            double env = Envelope(i, totalSamples);
            audio[i] = (float)(amplitude * env * Math.Sin(phase));
        }

        return audio;
    }

    /// <summary>
    /// Mix several FT8 messages at spaced audio frequencies (Fox multi-stream).
    /// Peak is scaled by 1/sqrt(N) so the sum stays near a single-stream level.
    /// </summary>
    public static float[] Mix(
        IReadOnlyList<(string Message, int Hz)> streams,
        double seconds = 12.64,
        double drive01 = 1.0,
        string mode = "FT8",
        string? codeExeHint = null)
    {
        if (streams is null || streams.Count == 0)
            throw new ArgumentException("No Fox streams to mix.", nameof(streams));
        if (streams.Count == 1)
            return Generate(streams[0].Message, streams[0].Hz, seconds, drive01, mode, codeExeHint);

        float[]? acc = null;
        double scale = 1.0 / Math.Sqrt(streams.Count);
        foreach (var stream in streams)
        {
            float[] part = Generate(stream.Message, stream.Hz, seconds, drive01: 1.0, mode, codeExeHint);
            acc ??= new float[part.Length];
            int n = Math.Min(acc.Length, part.Length);
            for (int i = 0; i < n; i++)
                acc[i] += (float)(part[i] * scale);
        }

        float peak = 0;
        for (int i = 0; i < acc!.Length; i++)
        {
            float a = Math.Abs(acc[i]);
            if (a > peak) peak = a;
        }
        float clip = peak > 0.98f ? 0.98f / peak : 1f;
        float gain = (float)Math.Clamp(drive01, 0, 1) * clip;
        if (Math.Abs(gain - 1f) > 0.0001f)
        {
            for (int i = 0; i < acc.Length; i++)
                acc[i] *= gain;
        }
        return acc;
    }

    /// <summary>
    /// Continuous single-tone carrier for SWR / ALC tune-up (not a valid FT8 message).
    /// </summary>
    public static float[] GenerateConstantTone(
        int hz,
        double seconds,
        double drive01 = 0.5)
    {
        int totalSamples = Math.Max(1, (int)(SampleRate * seconds));
        var audio = new float[totalSamples];
        double amplitude = Math.Clamp(drive01, 0, 1);
        double phase = 0;
        double step = 2 * Math.PI * Math.Clamp(hz, 200, 3000) / SampleRate;
        const int ramp = 480; // 10 ms

        for (int i = 0; i < totalSamples; i++)
        {
            phase += step;
            if (phase > Math.PI * 2)
                phase %= Math.PI * 2;
            double env = 1.0;
            if (i < ramp) env = i / (double)ramp;
            else if (i > totalSamples - ramp) env = (totalSamples - i) / (double)ramp;
            audio[i] = (float)(amplitude * env * Math.Sin(phase));
        }

        return audio;
    }

    static double Envelope(int i, int n)
    {
        const int ramp = 480; // 10 ms @ 48 kHz
        if (i < ramp) return i / (double)ramp;
        if (i > n - ramp) return (n - i) / (double)ramp;
        return 1.0;
    }
}
