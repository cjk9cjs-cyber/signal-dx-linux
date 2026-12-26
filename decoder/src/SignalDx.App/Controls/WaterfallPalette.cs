namespace SignalDx.Controls;

enum WaterfallPaletteKind
{
    Classic,
    Amber,
    Ice,
    Green,
    Magenta,
    Gray,
    Heat
}

static class WaterfallPalette
{
    public static IReadOnlyList<string> Names { get; } =
        Enum.GetNames<WaterfallPaletteKind>();

    public static WaterfallPaletteKind Parse(string? name) =>
        Enum.TryParse(name, ignoreCase: true, out WaterfallPaletteKind kind)
            ? kind
            : WaterfallPaletteKind.Classic;

    public static uint Background(WaterfallPaletteKind kind) => kind switch
    {
        WaterfallPaletteKind.Amber => Pack(4, 3, 1),
        WaterfallPaletteKind.Ice => Pack(1, 4, 12),
        WaterfallPaletteKind.Green => Pack(1, 6, 3),
        WaterfallPaletteKind.Magenta => Pack(6, 1, 10),
        WaterfallPaletteKind.Gray => Pack(4, 4, 6),
        WaterfallPaletteKind.Heat => Pack(0, 0, 0),
        _ => Pack(5, 8, 14)
    };

    public static uint Map(WaterfallPaletteKind kind, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return kind switch
        {
            WaterfallPaletteKind.Amber => Multi(t, Background(kind), Pack(60, 30, 4), Pack(160, 90, 10), Pack(230, 170, 40), Pack(255, 245, 200)),
            WaterfallPaletteKind.Ice => Multi(t, Background(kind), Pack(10, 40, 90), Pack(20, 110, 180), Pack(120, 210, 255), Pack(235, 250, 255)),
            WaterfallPaletteKind.Green => Multi(t, Background(kind), Pack(8, 40, 16), Pack(20, 110, 40), Pack(90, 210, 80), Pack(230, 255, 210)),
            WaterfallPaletteKind.Magenta => Multi(t, Background(kind), Pack(50, 10, 70), Pack(130, 30, 150), Pack(230, 90, 180), Pack(255, 230, 250)),
            WaterfallPaletteKind.Gray => Multi(t, Background(kind), Pack(40, 42, 48), Pack(100, 104, 112), Pack(180, 184, 190), Pack(245, 246, 248)),
            WaterfallPaletteKind.Heat => Multi(t, Background(kind), Pack(80, 0, 90), Pack(200, 20, 20), Pack(255, 160, 0), Pack(255, 255, 220)),
            _ => Multi(t, Background(kind), Pack(18, 55, 95), Pack(35, 140, 115), Pack(210, 165, 40), Pack(255, 250, 230))
        };
    }

    static uint Multi(float t, params uint[] stops)
    {
        if (stops.Length < 2) return stops[0];
        float scaled = t * (stops.Length - 1);
        int i = Math.Clamp((int)scaled, 0, stops.Length - 2);
        float local = scaled - i;
        return Lerp(stops[i], stops[i + 1], local);
    }

    static uint Lerp(uint a, uint b, float t)
    {
        byte ar = (byte)(a >> 16), ag = (byte)(a >> 8), ab = (byte)a;
        byte br = (byte)(b >> 16), bg = (byte)(b >> 8), bb = (byte)b;
        return Pack(
            (byte)(ar + (br - ar) * t),
            (byte)(ag + (bg - ag) * t),
            (byte)(ab + (bb - ab) * t));
    }

    static uint Pack(byte r, byte g, byte b) =>
        (uint)(b | (g << 8) | (r << 16) | (255 << 24));
}
