using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace SignalDx.Controls;

public sealed class FrequencyPickEventArgs : EventArgs
{
    public required int Hz { get; init; }
    public required bool SetRx { get; init; }
    public required bool SetTx { get; init; }
    public bool Dragging { get; init; }
}

public enum CallSignTone
{
    Normal,
    Active,
    Wanted
}

public enum SpectrumTrace
{
    Current,
    Cumulative,
    LinearAverage
}

public class WaterfallControl : Control
{
    const int RingSize = 8;
    const double DragSnapSlopPx = 4;
    const double ScaleBarHeight = 22;
    const int MaxCallSignMarks = 80;

    double _minHz = 200;
    double _maxHz = 3000;
    int _gain = 20;
    int _zero;
    bool _flatten;
    int _averageCount = 1;
    int _rowsPerSecond = 25;
    int _rxHz = 1500;
    int _txHz = 1500;
    bool _lockTxToRx = true;
    bool _dragging;
    bool _dragSetsTx;
    bool _dragMoved;
    Point _dragStart;
    int? _hoverHz;
    bool _showSpectrum = true;
    bool _showCallSigns = true;
    bool _wsprDisplay;
    double _slotSeconds = 15;
    SpectrumTrace _spectrumMode = SpectrumTrace.Current;
    int _spectrumSmooth = 1;
    WaterfallPaletteKind _palette = WaterfallPaletteKind.Classic;

    WriteableBitmap? _bitmap;
    byte[] _pixels = [];
    int _width;
    int _height;
    readonly float[][] _ring = new float[RingSize][];
    readonly float[] _scratch = new float[4096];
    readonly float[] _spec = new float[4096];
    readonly float[] _specSmoothBuf = new float[4096];
    readonly double[] _specAcc = new double[4096];
    readonly List<(int AgeRows, DateTime SlotUtc)> _timeMarks = [];
    readonly List<CallSignMark> _callSigns = [];
    int _ringCount;
    int _ringPos;
    int _specCount;
    long _lastSlotIndex = -1;
    DateTime _lastRowUtc = DateTime.MinValue;
    float _plotFloor = -90;
    float _plotCeil = -30;
    bool _plotScaleInit;
    readonly Pen _gridPen = new(new SolidColorBrush(Color.FromArgb(70, 180, 196, 214)), 1);
    readonly Pen _rxPen = new(new SolidColorBrush(Color.FromRgb(0x3F, 0xC0, 0xE0)), 1.6);
    readonly Pen _txPen = new(new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x3F)), 1.6);
    readonly Pen _hoverPen = new(new SolidColorBrush(Color.FromArgb(180, 0xF0, 0xC1, 0x4A)), 1);
    readonly Pen _timePen = new(new SolidColorBrush(Color.FromArgb(90, 0xD0, 0xDC, 0xEC)), 1);
    readonly IBrush _labelBrush = new SolidColorBrush(Color.FromRgb(214, 222, 232));
    readonly IBrush _rxBrush = new SolidColorBrush(Color.FromRgb(0x3F, 0xC0, 0xE0));
    readonly IBrush _txBrush = new SolidColorBrush(Color.FromRgb(0xE0, 0x6C, 0x3F));
    readonly IBrush _hoverBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xC1, 0x4A));
    readonly IBrush _plotBg = new SolidColorBrush(Color.FromRgb(0x08, 0x10, 0x1C));
    readonly IBrush _scaleBg = new SolidColorBrush(Color.FromRgb(0x12, 0x1A, 0x2B));
    readonly IBrush _timeBrush = new SolidColorBrush(Color.FromArgb(220, 0xD0, 0xDC, 0xEC));
    readonly IBrush _callBrush = new SolidColorBrush(Color.FromRgb(0xE7, 0xEE, 0xF6));
    readonly IBrush _wantedBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
    readonly IBrush _activeBrush = new SolidColorBrush(Color.FromRgb(0xF2, 0xC1, 0x4E));
    readonly Typeface _typeface = new("Inter");

    public event EventHandler<FrequencyPickEventArgs>? FrequencyPicked;

    public WaterfallControl()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = new Cursor(StandardCursorType.Cross);
        ToolTip.SetTip(this, "Left-click: set Rx (+ Tx if locked)\nRight-click / Shift+click: set Tx only\nDrag to slide anywhere (1 Hz)");
        SizeChanged += (_, _) => ResetBitmap();
    }

    public double MinHz => _minHz;
    public double MaxHz => _maxHz;

    public int RxHz
    {
        get => _rxHz;
        set
        {
            int hz = Math.Clamp(value, 0, 5000);
            if (_rxHz == hz) return;
            _rxHz = hz;
            InvalidateVisual();
        }
    }

    public int TxHz
    {
        get => _txHz;
        set
        {
            int hz = Math.Clamp(value, 0, 5000);
            if (_txHz == hz) return;
            _txHz = hz;
            InvalidateVisual();
        }
    }

    public bool LockTxToRx
    {
        get => _lockTxToRx;
        set
        {
            if (_lockTxToRx == value) return;
            _lockTxToRx = value;
            InvalidateVisual();
        }
    }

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

    public bool ShowSpectrum
    {
        get => _showSpectrum;
        set
        {
            if (_showSpectrum == value) return;
            _showSpectrum = value;
            ResetBitmap();
        }
    }

    public SpectrumTrace SpectrumMode
    {
        get => _spectrumMode;
        set
        {
            if (_spectrumMode == value) return;
            _spectrumMode = value;
            _specCount = 0;
            Array.Clear(_specAcc);
            InvalidateVisual();
        }
    }

    public int SpectrumSmooth
    {
        get => _spectrumSmooth;
        set => _spectrumSmooth = Math.Clamp(value, 1, 9);
    }

    public bool ShowCallSigns
    {
        get => _showCallSigns;
        set
        {
            if (_showCallSigns == value) return;
            _showCallSigns = value;
            if (!value) _callSigns.Clear();
            InvalidateVisual();
        }
    }

    public string PaletteName
    {
        get => _palette.ToString();
        set
        {
            var kind = WaterfallPalette.Parse(value);
            if (_palette == kind) return;
            _palette = kind;
            if (_pixels.Length > 0)
                Fill(_pixels, WaterfallPalette.Background(_palette));
            Blit();
            InvalidateVisual();
        }
    }

    public void SetModeDisplay(string? mode)
    {
        bool wspr = mode is "WSPR" or "WSPR2";
        _wsprDisplay = wspr;
        _slotSeconds = wspr ? 120 : mode != null && mode.Equals("FT4", StringComparison.OrdinalIgnoreCase) ? 7.5 : 15;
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
            Fill(_pixels, WaterfallPalette.Background(_palette));
        Blit();
        InvalidateVisual();
    }

    public void AddCallSign(string call, int hz, DateTime slotUtc, CallSignTone tone)
    {
        if (!_showCallSigns || _wsprDisplay || string.IsNullOrWhiteSpace(call))
            return;

        DateTime aligned = AlignToSlot(slotUtc.ToUniversalTime());
        string text = call.Trim().ToUpperInvariant();
        if (_callSigns.Any(c => c.SlotUtc == aligned && c.Call == text))
            return;

        _callSigns.Add(new CallSignMark { Call = text, Hz = hz, SlotUtc = aligned, Tone = tone });
        if (_callSigns.Count > MaxCallSignMarks)
            _callSigns.RemoveAt(0);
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

        UpdateSpectrum(sample, now);

        float baseline = Percentile(sample, _width, _flatten ? 0.40f : 0.30f) + _zero;
        float fullScale = Math.Max(16f, 40f - _gain * 0.30f);
        float gate = baseline + Math.Max(3.5f, 8f - _gain * 0.12f);

        for (int x = 0; x < _width; x++)
        {
            float db = sample[x];
            uint pixel;
            if (db < gate)
            {
                pixel = WaterfallPalette.Background(_palette);
            }
            else
            {
                float t = Math.Clamp((db - baseline) / fullScale, 0f, 1f);
                pixel = WaterfallPalette.Map(_palette, t);
            }

            int o = x * 4;
            _pixels[o] = (byte)pixel;
            _pixels[o + 1] = (byte)(pixel >> 8);
            _pixels[o + 2] = (byte)(pixel >> 16);
            _pixels[o + 3] = 255;
        }

        AgeTimeMarks();
        long slot = SlotIndex(now);
        if (_lastSlotIndex >= 0 && _lastSlotIndex != slot)
        {
            PaintTimeLine(_height - 1);
            _timeMarks.Add((0, AlignToSlot(now)));
        }

        _lastSlotIndex = slot;
        Blit();
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        double plotH = PlotHeight();
        double scaleH = ScaleBarHeight;
        double wfTop = plotH;
        double wfH = Math.Max(1, Bounds.Height - plotH - scaleH);

        if (plotH > 0)
            DrawSpectrum(context, plotH);

        if (_bitmap is not null)
            context.DrawImage(_bitmap, new Rect(0, wfTop, Bounds.Width, wfH));

        DrawTimeMarks(context, wfTop, wfH);
        DrawCallSigns(context, wfTop, wfH);

        double span = Math.Max(1, _maxHz - _minHz);
        double step = span <= 250 ? 50 : span <= 900 ? 100 : 500;
        double first = Math.Ceiling(_minHz / step) * step;
        for (double hz = first; hz <= _maxHz + 0.1; hz += step)
        {
            double x = (hz - _minHz) / span * Bounds.Width;
            context.DrawLine(_gridPen, new Point(x, wfTop), new Point(x, wfTop + wfH));
        }

        DrawOffset(context, _rxHz, _rxPen, _rxBrush, "RX", wfTop + 6, wfTop, wfH);
        if (!_lockTxToRx || Math.Abs(_txHz - _rxHz) > 1)
            DrawOffset(context, _txHz, _txPen, _txBrush, "TX", wfTop + 22, wfTop, wfH);
        if (_hoverHz is int hover)
        {
            double x = HzToX(hover);
            context.DrawLine(_hoverPen, new Point(x, wfTop), new Point(x, wfTop + wfH));
            var label = new FormattedText(
                hover.ToString(CultureInfo.InvariantCulture) + " Hz",
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                11,
                _hoverBrush);
            context.DrawText(label, new Point(Math.Clamp(x + 6, 0, Math.Max(0, Bounds.Width - label.Width - 4)), wfTop + 4));
        }

        DrawScaleBar(context, wfTop + wfH, scaleH);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        bool right = point.Properties.IsRightButtonPressed;
        bool left = point.Properties.IsLeftButtonPressed;
        if (!left && !right)
        {
            base.OnPointerPressed(e);
            return;
        }

        Focus();
        e.Pointer.Capture(this);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        BeginDrag(point.Position, setsTx: right || shift);
        ApplyPointer(point.Position, setRx: !_dragSetsTx, setTx: _dragSetsTx || _lockTxToRx, dragging: true);
        e.Handled = true;
        base.OnPointerPressed(e);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        var pos = e.GetPosition(this);
        _hoverHz = XToHz(pos.X);
        var point = e.GetCurrentPoint(this);
        if (_dragging && point.Properties.IsLeftButtonPressed)
        {
            NoteDragMove(pos);
            ApplyPointer(pos, setRx: !_dragSetsTx, setTx: _dragSetsTx || _lockTxToRx, dragging: true);
        }
        else if (_dragging && point.Properties.IsRightButtonPressed)
        {
            NoteDragMove(pos);
            ApplyPointer(pos, setRx: false, setTx: true, dragging: true);
        }
        else
        {
            InvalidateVisual();
        }

        base.OnPointerMoved(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (_dragging)
        {
            var pos = e.GetPosition(this);
            bool txOnly = _dragSetsTx || e.InitialPressMouseButton == MouseButton.Right;
            ApplyPointer(pos, setRx: !txOnly, setTx: txOnly || _lockTxToRx, dragging: false);
            EndDrag(e.Pointer);
            e.Handled = true;
        }

        base.OnPointerReleased(e);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        if (!_dragging)
        {
            _hoverHz = null;
            InvalidateVisual();
        }

        base.OnPointerExited(e);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        if (_dragging)
            EndDrag(null);
        base.OnPointerCaptureLost(e);
    }

    void BeginDrag(Point start, bool setsTx)
    {
        _dragging = true;
        _dragSetsTx = setsTx;
        _dragMoved = false;
        _dragStart = start;
    }

    void NoteDragMove(Point pos)
    {
        if (_dragMoved) return;
        double dx = pos.X - _dragStart.X;
        double dy = pos.Y - _dragStart.Y;
        if ((dx * dx) + (dy * dy) >= DragSnapSlopPx * DragSnapSlopPx)
            _dragMoved = true;
    }

    void EndDrag(IPointer? pointer)
    {
        _dragging = false;
        _dragMoved = false;
        pointer?.Capture(null);
    }

    void ApplyPointer(Point pos, bool setRx, bool setTx, bool dragging)
    {
        int hz = XToHz(pos.X);
        _hoverHz = hz;
        FrequencyPicked?.Invoke(this, new FrequencyPickEventArgs
        {
            Hz = hz,
            SetRx = setRx,
            SetTx = setTx,
            Dragging = dragging
        });
        InvalidateVisual();
    }

    int XToHz(double x)
    {
        if (Bounds.Width <= 0) return _rxHz;
        double t = Math.Clamp(x / Bounds.Width, 0, 1);
        return (int)Math.Round(_minHz + t * (_maxHz - _minHz));
    }

    double HzToX(double hz)
    {
        double span = _maxHz - _minHz;
        if (span <= 0 || Bounds.Width <= 0) return 0;
        return (hz - _minHz) / span * Bounds.Width;
    }

    double PlotHeight() =>
        _showSpectrum ? Math.Clamp(Bounds.Height * 0.26, 48, 110) : 0;

    void DrawOffset(DrawingContext context, int hz, Pen pen, IBrush brush, string tag, double top, double wfTop, double wfH)
    {
        double x = HzToX(hz);
        context.DrawLine(pen, new Point(x, wfTop), new Point(x, wfTop + wfH));
        var text = new FormattedText(
            $"{tag} {hz}",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            11,
            brush);
        context.DrawText(text, new Point(Math.Clamp(x + 5, 0, Math.Max(0, Bounds.Width - text.Width - 4)), top));
    }

    void DrawSpectrum(DrawingContext context, double plotH)
    {
        context.DrawRectangle(_plotBg, null, new Rect(0, 0, Bounds.Width, plotH));
        if (_width < 2) return;

        float bottom = _plotFloor - 3f;
        float top = Math.Max(_plotCeil + 3f, bottom + 20f);
        const double pad = 4;
        double usable = Math.Max(1, plotH - pad * 2);

        double Y(float db)
        {
            double t = Math.Clamp((db - bottom) / (top - bottom), 0, 1);
            return plotH - pad - t * usable;
        }

        var geo = new StreamGeometry();
        using (var ctx = geo.Open())
        {
            ctx.BeginFigure(new Point(0, plotH - pad), true);
            for (int x = 0; x < _width; x++)
                ctx.LineTo(new Point(x * Bounds.Width / Math.Max(1, _width - 1), Y(_specSmoothBuf[x])));
            ctx.LineTo(new Point(Bounds.Width, plotH - pad));
            ctx.EndFigure(true);
        }

        var fill = new SolidColorBrush(Color.FromArgb(46, 0x3F, 0xC0, 0xE0));
        var linePen = new Pen(new SolidColorBrush(Color.FromRgb(0x7F, 0xD8, 0xF0)), 1.1);
        context.DrawGeometry(fill, null, geo);

        var line = new StreamGeometry();
        using (var ctx = line.Open())
        {
            ctx.BeginFigure(new Point(0, Y(_specSmoothBuf[0])), false);
            for (int x = 1; x < _width; x++)
                ctx.LineTo(new Point(x * Bounds.Width / Math.Max(1, _width - 1), Y(_specSmoothBuf[x])));
            ctx.EndFigure(false);
        }

        context.DrawGeometry(null, linePen, line);
        context.DrawLine(_rxPen, new Point(HzToX(_rxHz), 0), new Point(HzToX(_rxHz), plotH));
        if (!_lockTxToRx || Math.Abs(_txHz - _rxHz) > 1)
            context.DrawLine(_txPen, new Point(HzToX(_txHz), 0), new Point(HzToX(_txHz), plotH));

        string modeText = _spectrumMode switch
        {
            SpectrumTrace.Cumulative => "Cumulative",
            SpectrumTrace.LinearAverage => "Linear Avg",
            _ => "Current"
        };
        var ft = new FormattedText(
            $"SPECTRUM — {modeText}",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            _typeface,
            10,
            _labelBrush);
        context.DrawText(ft, new Point(Math.Max(6, Bounds.Width - ft.Width - 8), 3));
    }

    void DrawScaleBar(DrawingContext context, double top, double height)
    {
        context.DrawRectangle(_scaleBg, null, new Rect(0, top, Bounds.Width, height));
        double span = Math.Max(1, _maxHz - _minHz);
        double step = span <= 250 ? 50 : span <= 900 ? 100 : 500;
        double first = Math.Ceiling(_minHz / step) * step;
        for (double hz = first; hz <= _maxHz + 0.1; hz += step)
        {
            double x = (hz - _minHz) / span * Bounds.Width;
            context.DrawLine(_gridPen, new Point(x, top), new Point(x, top + 6));
            var text = new FormattedText(
                ((int)hz).ToString(CultureInfo.InvariantCulture),
                CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight,
                _typeface,
                11,
                _labelBrush);
            context.DrawText(text, new Point(Math.Max(2, x - text.Width / 2), top + 6));
        }
    }

    void DrawTimeMarks(DrawingContext context, double wfTop, double wfH)
    {
        if (_timeMarks.Count == 0 || _height <= 1) return;
        foreach (var (ageRows, stamp) in _timeMarks)
        {
            int bitmapY = _height - 1 - ageRows;
            if (bitmapY < 0 || bitmapY >= _height) continue;
            double y = wfTop + (bitmapY + 0.5) / _height * wfH;
            context.DrawLine(_timePen, new Point(0, y), new Point(Bounds.Width, y));
            string text = _wsprDisplay ? stamp.ToLocalTime().ToString("HH:mm") : stamp.ToLocalTime().ToString("HH:mm:ss");
            var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 10, _timeBrush);
            double ty = Math.Clamp(y - ft.Height - 1, wfTop + 1, Math.Max(wfTop + 1, wfTop + wfH - ft.Height - 1));
            context.DrawText(ft, new Point(6, ty));
        }
    }

    void DrawCallSigns(DrawingContext context, double wfTop, double wfH)
    {
        if (!_showCallSigns || _callSigns.Count == 0 || wfH < 20) return;
        var recent = _callSigns.Select(m => m.SlotUtc).Distinct().OrderByDescending(s => s).Take(2).ToList();
        if (recent.Count == 0) return;

        foreach (var mark in _callSigns.Where(m => recent.Contains(m.SlotUtc)).OrderByDescending(m => m.Tone))
        {
            IBrush brush = mark.Tone switch
            {
                CallSignTone.Wanted => _wantedBrush,
                CallSignTone.Active => _activeBrush,
                _ => _callBrush
            };
            var ft = new FormattedText(mark.Call, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _typeface, 11, brush);
            double x = Math.Clamp(HzToX(mark.Hz) - ft.Width / 2, 2, Math.Max(2, Bounds.Width - ft.Width - 2));
            double y = wfTop + wfH - ft.Height - 4 - (recent[0] == mark.SlotUtc ? 0 : 14);
            context.DrawRectangle(new SolidColorBrush(Color.FromArgb(140, 5, 8, 16)), null, new Rect(x - 2, y - 1, ft.Width + 4, ft.Height + 2));
            context.DrawText(ft, new Point(x, y));
        }
    }

    void UpdateSpectrum(float[] sample, DateTime now)
    {
        if (!_showSpectrum || _width < 2) return;

        long slot = SlotIndex(now);
        if (_spectrumMode == SpectrumTrace.Cumulative && slot != _lastSlotIndex)
        {
            _specCount = 0;
            Array.Clear(_specAcc);
        }

        switch (_spectrumMode)
        {
            case SpectrumTrace.Cumulative:
                _specCount++;
                for (int x = 0; x < _width; x++)
                {
                    _specAcc[x] += sample[x];
                    _spec[x] = (float)(_specAcc[x] / Math.Max(1, _specCount));
                }
                break;
            case SpectrumTrace.LinearAverage:
                for (int x = 0; x < _width; x++)
                    _spec[x] = _specCount == 0 ? sample[x] : _spec[x] * 0.75f + sample[x] * 0.25f;
                _specCount = Math.Max(1, _specCount);
                break;
            default:
                for (int x = 0; x < _width; x++)
                    _spec[x] = sample[x];
                break;
        }

        int smooth = Math.Clamp(_spectrumSmooth, 1, 9);
        if (smooth <= 1)
        {
            Array.Copy(_spec, _specSmoothBuf, _width);
        }
        else
        {
            int half = smooth;
            for (int x = 0; x < _width; x++)
            {
                int a = Math.Max(0, x - half);
                int b = Math.Min(_width - 1, x + half);
                float sum = 0;
                for (int k = a; k <= b; k++)
                    sum += _spec[k];
                _specSmoothBuf[x] = sum / (b - a + 1);
            }
        }

        float low = Percentile(_specSmoothBuf, _width, 0.20f);
        float high = Percentile(_specSmoothBuf, _width, 0.98f);
        if (!_plotScaleInit)
        {
            _plotFloor = low;
            _plotCeil = high;
            _plotScaleInit = true;
        }
        else
        {
            _plotFloor = _plotFloor * 0.90f + low * 0.10f;
            _plotCeil = high > _plotCeil ? high : _plotCeil * 0.97f + high * 0.03f;
        }
    }

    void AgeTimeMarks()
    {
        for (int i = _timeMarks.Count - 1; i >= 0; i--)
        {
            var (age, stamp) = _timeMarks[i];
            age++;
            if (age >= _height)
                _timeMarks.RemoveAt(i);
            else
                _timeMarks[i] = (age, stamp);
        }
    }

    void PaintTimeLine(int y)
    {
        if (y < 0 || y >= _height || _width < 2) return;
        uint color = WaterfallPalette.Map(_palette, 0.35f);
        int o = y * _width * 4;
        for (int x = 0; x < _width; x += 3)
        {
            int p = o + x * 4;
            _pixels[p] = (byte)color;
            _pixels[p + 1] = (byte)(color >> 8);
            _pixels[p + 2] = (byte)(color >> 16);
            _pixels[p + 3] = 255;
        }
    }

    long SlotIndex(DateTime utc)
    {
        long ticks = Math.Max(1, (long)Math.Round(_slotSeconds * TimeSpan.TicksPerSecond));
        return utc.Ticks / ticks;
    }

    DateTime AlignToSlot(DateTime utc)
    {
        long ticks = Math.Max(1, (long)Math.Round(_slotSeconds * TimeSpan.TicksPerSecond));
        long aligned = utc.Ticks - (utc.Ticks % ticks);
        return new DateTime(aligned, DateTimeKind.Utc);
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
        double plotH = PlotHeight();
        double wfH = Math.Max(40, Bounds.Height - plotH - ScaleBarHeight);
        int width = Math.Max(2, (int)Math.Floor(Bounds.Width * scale));
        int height = Math.Max(2, (int)Math.Floor(wfH * scale));
        if (width == _width && height == _height && _bitmap is not null)
            return;

        _width = width;
        _height = height;
        _pixels = new byte[width * height * 4];
        Fill(_pixels, WaterfallPalette.Background(_palette));
        _bitmap?.Dispose();
        _bitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Opaque);
        _timeMarks.Clear();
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

    sealed class CallSignMark
    {
        public required string Call { get; init; }
        public required int Hz { get; init; }
        public required DateTime SlotUtc { get; init; }
        public required CallSignTone Tone { get; init; }
    }
}
