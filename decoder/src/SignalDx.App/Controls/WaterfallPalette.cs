namespace SignalDx.Controls;

static class WaterfallPalette
{
    public static uint Background { get; } = Pack(5, 8, 14);

    static readonly uint[] Lut = Build();

    public static uint Map(float t)
    {
        int i = (int)(Math.Clamp(t, 0f, 1f) * (Lut.Length - 1));
        if (i >= Lut.Length) i = Lut.Length - 1;
        return Lut[i];
    }

    static uint[] Build()
    {
        var stops = new (byte R, byte G, byte B)[]
        {
            (5, 8, 14),
            (18, 55, 95),
            (35, 140, 115),
            (210, 165, 40),
            (255, 250, 230)
        };
        var lut = new uint[256];
        for (int i = 0; i < lut.Length; i++)
        {
            float scaled = i / 255f * (stops.Length - 1);
            int stop = Math.Min((int)scaled, stops.Length - 2);
            float local = scaled - stop;
            var a = stops[stop];
            var b = stops[stop + 1];
            lut[i] = Pack(
                (byte)(a.R + (b.R - a.R) * local),
                (byte)(a.G + (b.G - a.G) * local),
                (byte)(a.B + (b.B - a.B) * local));
        }

        return lut;
    }

    static uint Pack(byte r, byte g, byte b) =>
        (uint)(b | (g << 8) | (r << 16) | (255 << 24));
}
