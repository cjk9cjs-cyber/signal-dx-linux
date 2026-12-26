using Avalonia.Media.Imaging;

namespace SignalDx;

static class FlagImages
{
    static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Bitmap? Get(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;

        lock (Cache)
        {
            if (Cache.TryGetValue(key, out Bitmap? cached))
                return cached;

            Bitmap? bmp = null;
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Flags", key + ".png");
                if (File.Exists(path))
                    bmp = new Bitmap(path);
            }
            catch
            {
                bmp = null;
            }

            Cache[key] = bmp;
            return bmp;
        }
    }
}
