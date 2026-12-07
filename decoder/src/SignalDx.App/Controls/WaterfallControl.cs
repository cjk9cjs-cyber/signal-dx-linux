using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace SignalDx.Controls;

public class WaterfallControl : Control
{
    const double MinHz = 200;
    const double MaxHz = 3000;
    const float DbFloor = -100f;
    const float DbCeil = -25f;

    WriteableBitmap? _bitmap;
    byte[] _pixels = [];
    int _width;
    int _height;
    readonly Pen _gridPen = new(new SolidColorBrush(Color.FromArgb(70, 180, 196, 214)), 1);
    readonly IBrush _labelBrush = new SolidColorBrush(Color.FromRgb(214, 222, 232));
    readonly Typeface _typeface = new("Inter");

    public WaterfallControl()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => ResetBitmap();
    }

    public void Push(IReadOnlyList<float> magnitudesDb)
    {
        if (_bitmap is null || _width < 2 || _height < 2 || magnitudesDb.Count < 2)
            return;

        int stride = _width * 4;
        if (_pixels.Length >= stride * 2)
            Buffer.BlockCopy(_pixels, 0, _pixels, stride, stride * (_height - 1));

        int fft = (magnitudesDb.Count - 1) * 2;
        for (int x = 0; x < _width; x++)
        {
            double hz0 = MinHz + (MaxHz - MinHz) * x / _width;
            double hz1 = MinHz + (MaxHz - MinHz) * (x + 1) / _width;
            int b0 = Math.Clamp((int)Math.Round(hz0 * fft / 48000.0), 0, magnitudesDb.Count - 1);
            int b1 = Math.Clamp((int)Math.Round(hz1 * fft / 48000.0), b0 + 1, magnitudesDb.Count);
            float db = magnitudesDb[b0];
            for (int b = b0 + 1; b < b1; b++)
            {
                if (magnitudesDb[b] > db)
                    db = magnitudesDb[b];
            }

            float t = (db - DbFloor) / (DbCeil - DbFloor);
            uint pixel = t < 0.04f ? WaterfallPalette.Background : WaterfallPalette.Map(t);
            int o = x * 4;
            _pixels[o] = (byte)pixel;
            _pixels[o + 1] = (byte)(pixel >> 8);
            _pixels[o + 2] = (byte)(pixel >> 16);
            _pixels[o + 3] = 255;
        }

        Blit();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap is not null)
            context.DrawImage(_bitmap, new Rect(Bounds.Size));

        for (int hz = 500; hz <= 3000; hz += 500)
        {
            double x = (hz - MinHz) / (MaxHz - MinHz) * Bounds.Width;
            context.DrawLine(_gridPen, new Point(x, 0), new Point(x, Bounds.Height));
            var text = new FormattedText(
                hz.ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                11,
                _labelBrush);
            context.DrawText(text, new Point(Math.Max(2, x - text.Width - 4), Bounds.Height - text.Height - 4));
        }
    }

    void ResetBitmap()
    {
        double scale = VisualRoot?.RenderScaling ?? 1;
        int width = Math.Max(2, (int)Math.Floor(Bounds.Width * scale));
        int height = Math.Max(2, (int)Math.Floor(Bounds.Height * scale));
        if (width == _width && height == _height && _bitmap is not null)
            return;

        _width = width;
        _height = height;
        _pixels = new byte[width * height * 4];
        Fill(_pixels, WaterfallPalette.Background);
        _bitmap?.Dispose();
        _bitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        Blit();
        InvalidateVisual();
    }

    void Blit()
    {
        if (_bitmap is null) return;
        using var frame = _bitmap.Lock();
        int rowBytes = frame.RowBytes;
        int packed = _width * 4;
        for (int y = 0; y < _height; y++)
            Marshal.Copy(_pixels, y * packed, frame.Address + y * rowBytes, packed);
    }

    static void Fill(byte[] pixels, uint color)
    {
        byte b = (byte)color;
        byte g = (byte)(color >> 8);
        byte r = (byte)(color >> 16);
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = b;
            pixels[i + 1] = g;
            pixels[i + 2] = r;
            pixels[i + 3] = 255;
        }
    }
}
