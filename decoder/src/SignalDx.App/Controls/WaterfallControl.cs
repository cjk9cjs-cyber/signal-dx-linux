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
    const int RingSize = 8;

    double _minHz = 200;
    double _maxHz = 3000;
    int _gain = 20;
    int _zero;
    bool _flatten;
    int _averageCount = 1;
    int _rowsPerSecond = 25;

    WriteableBitmap? _bitmap;
    byte[] _pixels = [];
    int _width;
    int _height;
    readonly float[][] _ring = new float[RingSize][];
    readonly float[] _scratch = new float[4096];
    int _ringCount;
    int _ringPos;
    DateTime _lastRowUtc = DateTime.MinValue;
    readonly Pen _gridPen = new(new SolidColorBrush(Color.FromArgb(70, 180, 196, 214)), 1);
    readonly IBrush _labelBrush = new SolidColorBrush(Color.FromRgb(214, 222, 232));
    readonly Typeface _typeface = new("Inter");

    public WaterfallControl()
    {
        ClipToBounds = true;
        SizeChanged += (_, _) => ResetBitmap();
    }

    public double MinHz => _minHz;
    public double MaxHz => _maxHz;

    public int Gain
    {
        get => _gain;
        set => _gain = Math.Clamp(value, 0, 80);
    }

    public int Zero
    {
        get => _zero;
        set => _zero = Math.Clamp(value, 0, 30);
    }

    public bool Flatten
    {
        get => _flatten;
        set => _flatten = value;
    }

    public int AverageCount
    {
        get => _averageCount;
        set => _averageCount = Math.Clamp(value, 1, RingSize);
    }

    public int RowsPerSecond
    {
        get => _rowsPerSecond;
        set => _rowsPerSecond = Math.Clamp(value, 1, 25);
    }

    public void SetSpan(double minHz, double maxHz)
    {
        minHz = Math.Clamp(minHz, 0, 6000);
        maxHz = Math.Clamp(maxHz, minHz + 50, 8000);
        if (Math.Abs(_minHz - minHz) < 0.5 && Math.Abs(_maxHz - maxHz) < 0.5)
            return;
        _minHz = minHz;
        _maxHz = maxHz;
        if (_pixels.Length > 0)
            Fill(_pixels, WaterfallPalette.Background);
        Blit();
        InvalidateVisual();
    }

    public void Push(IReadOnlyList<float> magnitudesDb)
    {
        if (_bitmap is null || _width < 2 || _height < 2 || magnitudesDb.Count < 2)
            return;

        Remember(magnitudesDb);
        double interval = 1.0 / _rowsPerSecond;
        DateTime now = DateTime.UtcNow;
        if ((now - _lastRowUtc).TotalSeconds < interval)
            return;
        _lastRowUtc = now;

        int stride = _width * 4;
        if (_pixels.Length >= stride * 2)
            Buffer.BlockCopy(_pixels, 0, _pixels, stride, stride * (_height - 1));

        int count = magnitudesDb.Count;
        int fft = (count - 1) * 2;
        int used = Math.Min(_averageCount, _ringCount);
        float baseline = 0;
        float[] sample = _scratch;
        if (sample.Length < _width)
            return;

        for (int x = 0; x < _width; x++)
        {
            double hz0 = _minHz + (_maxHz - _minHz) * x / _width;
            double hz1 = _minHz + (_maxHz - _minHz) * (x + 1) / _width;
            int b0 = Math.Clamp((int)Math.Round(hz0 * fft / 48000.0), 0, count - 1);
            int b1 = Math.Clamp((int)Math.Round(hz1 * fft / 48000.0), b0 + 1, count);
            float db = PeakAverage(b0, b1, used);
            sample[x] = db;
        }

        if (_flatten)
            FlattenRow(sample, _width);

        baseline = Percentile(sample, _width, _flatten ? 0.40f : 0.30f) + _zero;
        float fullScale = Math.Max(16f, 40f - _gain * 0.30f);
        float gate = baseline + Math.Max(3.5f, 8f - _gain * 0.12f);

        for (int x = 0; x < _width; x++)
        {
            float db = sample[x];
            uint pixel;
            if (db < gate)
            {
                pixel = WaterfallPalette.Background;
            }
            else
            {
                float t = Math.Clamp((db - baseline) / fullScale, 0f, 1f);
                pixel = WaterfallPalette.Map(t);
            }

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

        double span = Math.Max(1, _maxHz - _minHz);
        double step = span <= 250 ? 50 : span <= 900 ? 100 : 500;
        double first = Math.Ceiling(_minHz / step) * step;
        for (double hz = first; hz <= _maxHz + 0.1; hz += step)
        {
            double x = (hz - _minHz) / span * Bounds.Width;
            context.DrawLine(_gridPen, new Point(x, 0), new Point(x, Bounds.Height));
            var text = new FormattedText(
                ((int)hz).ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                11,
                _labelBrush);
            context.DrawText(text, new Point(Math.Max(2, x - text.Width - 4), Bounds.Height - text.Height - 4));
        }
    }

    void Remember(IReadOnlyList<float> src)
    {
        int n = src.Count;
        if (_ring[0] is null || _ring[0].Length != n)
        {
            for (int i = 0; i < _ring.Length; i++)
                _ring[i] = new float[n];
            _ringCount = 0;
            _ringPos = 0;
        }

        float[] dest = _ring[_ringPos];
        for (int i = 0; i < n; i++)
            dest[i] = src[i];
        _ringPos = (_ringPos + 1) % _ring.Length;
        if (_ringCount < _ring.Length)
            _ringCount++;
    }

    float PeakAverage(int b0, int b1, int used)
    {
        float sum = 0;
        for (int k = 0; k < used; k++)
        {
            int slot = (_ringPos - 1 - k + _ring.Length * 2) % _ring.Length;
            float[] row = _ring[slot];
            float peak = row[b0];
            for (int b = b0 + 1; b < b1 && b < row.Length; b++)
            {
                if (row[b] > peak)
                    peak = row[b];
            }

            sum += peak;
        }

        return used <= 0 ? -120f : sum / used;
    }

    static void FlattenRow(float[] row, int width)
    {
        int window = Math.Clamp(width / 8, 8, 64);
        int half = window / 2;
        Span<float> copy = stackalloc float[Math.Min(width, 4096)];
        if (width > copy.Length)
            return;
        for (int i = 0; i < width; i++)
            copy[i] = row[i];
        for (int i = 0; i < width; i++)
        {
            int a = Math.Max(0, i - half);
            int b = Math.Min(width - 1, i + half);
            float sum = 0;
            for (int k = a; k <= b; k++)
                sum += copy[k];
            row[i] = copy[i] - sum / (b - a + 1);
        }
    }

    static float Percentile(float[] row, int width, float p)
    {
        int n = Math.Min(width, 256);
        Span<float> sample = stackalloc float[256];
        if (n <= 1) return row[0];
        for (int i = 0; i < n; i++)
            sample[i] = row[i * (width - 1) / (n - 1)];
        sample[..n].Sort();
        int index = Math.Clamp((int)(p * (n - 1)), 0, n - 1);
        return sample[index];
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
