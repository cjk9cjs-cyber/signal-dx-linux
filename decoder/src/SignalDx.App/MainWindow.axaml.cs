using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SignalDx.Audio;
using SignalDx.Band;
using SignalDx.Cat;
using SignalDx.Dsp;
using SignalDx.Ft8;
using SignalDx.Geo;
using SignalDx.Logging;
using SignalDx.Models;
using SignalDx.Services;

namespace SignalDx;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    const int MaxDecodeRows = 300;
    const string TxLater = "WSPR transmit is not in this Linux build yet.";

    readonly AudioCaptureService _audio = new();
    readonly AudioPlaybackService _playback = new();
    readonly SpectrumAnalyzer _spectrum = new(2048);
    readonly JtdxDecoderService _decoder = new();
    readonly CatService _cat = new();
    readonly List<BandPreset> _bandPresets = [];
    readonly SlotTiming _timing = new();
    readonly DispatcherTimer _timer;
    readonly StationSettings _settings;
    IReadOnlyList<AudioInput> _inputs = [];
    SettingsWindow? _settingsWindow;
    string _tools = "Looking for jtdxjt9, ft8code, and rigctld…";
    string _catStatus = "";
    string _status = "Starting…";
    string _utcClock = "";
    string _slotLabel = "";
    string _rxLevelText = "off";
    string _freeText = "";
    string _dxCall = "";
    string _dxGrid = "";
    string _report = "+00";
    double _slotProgress;
    double _rxLevel;
    double _rxLevelSmoothDb = -80;
    RxLevelZone _rxZone = RxLevelZone.Off;
    IBrush _rxLevelBrush = RxLevelBrushes.Off;
    int _decodeSeq;
    long _lastRadioHz;
    bool _uiReady;
    bool _fillingBands;
    readonly AutoSequencer _seq = new();
    readonly DxFoxQueue _fox = new();
    int _houndCallHz = 1500;
    string _appliedDxMode = DxExpedition.None;
    bool _tuning;
    bool _transmitting;
    bool _holdCq;
    bool _manualTxOverride;
    bool _deferTx;
    int _tuneGen;
    int _txGen;
    string _phase = "Idle";
    CancellationTokenSource? _tuneCts;

    public ObservableCollection<DecodeRow> BandActivity { get; } = new();
    public ObservableCollection<DecodeRow> RxActivity { get; } = new();
    public ObservableCollection<MacroLine> Macros { get; } = new();

    PropertyChangedEventHandler? _notify;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => _notify += value;
        remove => _notify -= value;
    }

    public MainWindow()
    {
        _settings = new SettingsStore().Load();
        if (string.IsNullOrWhiteSpace(_settings.Mode))
            _settings.Mode = "FT8";
        _dxCall = "";
        _timing.SetMode(_settings.Mode);
        InitializeComponent();
        RefreshMacros();
        _freeText = Macros.Count > 0 ? Macros[0].Preview : "";
        DataContext = this;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => OnTick();
        Opened += (_, _) => OnOpened();
        Closing += (_, _) => SaveSettings();
        Closed += (_, _) =>
        {
            _timer.Stop();
            try { _tuneCts?.Cancel(); } catch { /* window is closing */ }
            _txGen++;
            _transmitting = false;
            _cat.FrequencyChanged -= OnRadioFrequency;
            _playback.Dispose();
            _decoder.Dispose();
            _audio.Dispose();
            _ = _cat.DisposeAsync();
        };
    }

    void SaveSettings()
    {
        bool armed = _settings.EnableTx;
        _settings.EnableTx = false;
        try
        {
            new SettingsStore().Save(_settings);
        }
        finally
        {
            _settings.EnableTx = armed;
        }
    }

    public string MyCall
    {
        get => _settings.MyCall;
        set
        {
            _settings.MyCall = (value ?? "").Trim().ToUpperInvariant();
            Raise();
            RefreshMacros();
        }
    }

    public string MyGrid
    {
        get => _settings.MyGrid;
        set
        {
            _settings.MyGrid = (value ?? "").Trim().ToUpperInvariant();
            Raise();
            RefreshMacros();
        }
    }

    public string Band
    {
        get => _settings.Band;
        set
        {
            _settings.Band = (value ?? "").Trim();
            Raise();
        }
    }

    public string DialText
    {
        get => _settings.DialMhz.ToString("0.###", CultureInfo.InvariantCulture);
        set
        {
            if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double mhz) ||
                double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out mhz))
                _settings.DialMhz = mhz;
            Raise();
            Raise(nameof(FreqText));
        }
    }

    public string DxCall
    {
        get => _dxCall;
        set
        {
            _dxCall = (value ?? "").Trim().ToUpperInvariant();
            Raise();
            RefreshMacros();
        }
    }

    public string DxGrid
    {
        get => _dxGrid;
        set
        {
            _dxGrid = (value ?? "").Trim().ToUpperInvariant();
            Raise();
        }
    }

    public string Report
    {
        get => _report;
        set
        {
            _report = string.IsNullOrWhiteSpace(value) ? "+00" : value.Trim();
            Raise();
            RefreshMacros();
        }
    }

    public string FreeText
    {
        get => _freeText;
        set => Set(ref _freeText, value ?? "");
    }

    public string PhaseLabel => _phase;
    public string UtcClock => _utcClock;
    public string SlotLabel => _slotLabel;
    public string Status => _status;
    public string RxLevelText => _rxLevelText;
    public double SlotProgress => _slotProgress;
    public double RxLevel => _rxLevel;
    public IBrush RxLevelBrush => _rxLevelBrush;

    public string FreqText
    {
        get
        {
            double mhz = _settings.DialMhz + _settings.RxHz / 1_000_000.0;
            return mhz.ToString("0.000000", CultureInfo.InvariantCulture) + " MHz";
        }
    }

    public bool AutoSequence
    {
        get => _settings.AutoSequence;
        set
        {
            if (_settings.AutoSequence == value) return;
            _settings.AutoSequence = value;
            Raise();
            ApplyArmButtons();
        }
    }

    public bool TxEven
    {
        get => _settings.TxEven;
        set
        {
            _settings.TxEven = value;
            Raise();
        }
    }

    public bool LockTxToRx
    {
        get => _settings.LockTxToRx;
        set
        {
            _settings.LockTxToRx = value;
            if (value)
                SetTxHz(_settings.RxHz);
            Raise();
            Raise(nameof(TxHzText));
        }
    }

    public string RxHzText
    {
        get => _settings.RxHz.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz))
            {
                _settings.RxHz = Math.Clamp(hz, 0, 5000);
                if (_settings.LockTxToRx)
                    SetTxHz(_settings.RxHz);
            }

            Raise();
            Raise(nameof(TxHzText));
            Raise(nameof(FreqText));
        }
    }

    public string TxHzText
    {
        get => _settings.TxHz.ToString(CultureInfo.InvariantCulture);
        set
        {
            if (_settings.LockTxToRx)
            {
                Raise();
                return;
            }

            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz))
                SetTxHz(hz);
            else
                Raise();
        }
    }

    void OnOpened()
    {
        TryLoadIcon();
        ModeBox.SelectedIndex = _settings.Mode.ToUpperInvariant() switch
        {
            "FT4" => 1,
            "WSPR" or "WSPR2" => 2,
            _ => 0
        };
        LoadDevices();
        FillBands();
        FillWaterfallControls();
        _cat.StatusChanged += OnCatStatus;
        _ = Task.Run(FindTools);
        _timing.Tick(DateTime.UtcNow);
        _settings.EnableTx = false;
        _settings.BlockedContinents ??= [];
        _settings.DxExpeditionMode = DxExpedition.Normalize(_settings.DxExpeditionMode);
        _settings.FoxStreamCount = DxExpedition.ClampFoxStreams(
            _settings.FoxStreamCount <= 0 ? DxExpedition.MaxFoxStreams : _settings.FoxStreamCount);
        _uiReady = true;
        if (_settings.DxExpeditionMode != DxExpedition.None)
            SetDxExpeditionMode(_settings.DxExpeditionMode, announce: false);
        ApplyArmButtons();
        _timer.Start();
        UpdateStatus();
        _cat.FrequencyChanged += OnRadioFrequency;
        _ = ReadRadioBandAsync();
    }

    async Task ReadRadioBandAsync()
    {
        if (_settings.CatBackend == CatBackend.None)
            return;

        try
        {
            if (!_cat.IsConnected)
            {
                if (_settings.CatBackend == CatBackend.HamlibTcp && !_cat.IsRigctldManaged)
                    _cat.StartRigctld(_settings);
                await _cat.ApplySettingsAsync(_settings);
            }

            if (!_cat.IsConnected)
                return;

            if (_cat.LastFrequencyHz is not long)
                await _cat.RefreshAsync();
        }
        catch (Exception ex)
        {
            OnCatStatus("Could not read the radio band: " + ex.Message);
        }
    }

    void OnRadioFrequency(long hz)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnRadioFrequency(hz));
            return;
        }

        if (_transmitting || _tuning) return;
        if (hz <= 0 || (_lastRadioHz > 0 && Math.Abs(hz - _lastRadioHz) < 50))
            return;

        double mhz = hz / 1_000_000d;
        if (mhz is < 0.1 or > 2000) return;
        _lastRadioHz = hz;

        string band = BandPlan.BandFromMhz(mhz);
        _settings.DialMhz = mhz;
        if (band.EndsWith('m'))
            _settings.Band = band;
        Raise(nameof(DialText));
        Raise(nameof(FreqText));
        FillBands();
        OnCatStatus($"Band from radio: {_settings.Band} @ {mhz:0.0000} MHz");
    }

    void TryLoadIcon()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "SignalDx.png");
            if (!File.Exists(path)) return;
            var bitmap = new Bitmap(path);
            Icon = new WindowIcon(bitmap);
            LogoImage.Source = bitmap;
        }
        catch
        {
            // The window still opens without the logo.
        }
    }

    void LoadDevices()
    {
        try
        {
            _inputs = AudioCaptureService.ListDevices();
        }
        catch (Exception ex)
        {
            _inputs = [];
            _tools = "Audio: " + ex.Message;
        }

        DeviceBox.Items.Clear();
        if (_inputs.Count == 0)
        {
            DeviceBox.Items.Add("No capture devices");
            DeviceBox.SelectedIndex = 0;
            MonitorButton.IsEnabled = false;
            return;
        }

        foreach (var input in _inputs)
            DeviceBox.Items.Add(input.Name);

        int selected = IndexOfSavedInput();
        DeviceBox.SelectedIndex = selected;
        MonitorButton.IsEnabled = true;
    }

    int IndexOfSavedInput()
    {
        string saved = _settings.InputDeviceName ?? "";
        for (int i = 0; i < _inputs.Count; i++)
        {
            if (saved.Length > 0 && string.Equals(_inputs[i].Name, saved, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        if (_settings.InputDeviceIndex >= 0)
        {
            for (int i = 0; i < _inputs.Count; i++)
            {
                if (_inputs[i].Index == _settings.InputDeviceIndex)
                    return i;
            }
        }

        for (int i = 0; i < _inputs.Count; i++)
        {
            if (_inputs[i].IsDefault) return i;
        }

        return 0;
    }

    void OnInputPicked(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        int index = DeviceBox.SelectedIndex;
        if (index < 0 || index >= _inputs.Count) return;
        _settings.InputDeviceName = _inputs[index].Name;
        _settings.InputDeviceIndex = _inputs[index].Index;
    }

    void FindTools()
    {
        if (string.IsNullOrWhiteSpace(_settings.JtdxJt9Path))
            _settings.JtdxJt9Path = JtdxPaths.FindJt9() ?? "";
        if (string.IsNullOrWhiteSpace(_settings.HamlibRigctldPath))
            _settings.HamlibRigctldPath = HamlibPaths.FindRigctld() ?? "";

        string jt9 = NameOf(string.IsNullOrWhiteSpace(_settings.JtdxJt9Path) ? null : _settings.JtdxJt9Path);
        string ft8 = NameOf(Ft8CodePaths.FindFt8Code());
        string rig = NameOf(HamlibPaths.FindRigctld());
        string text = $"jtdxjt9: {jt9}    ft8code: {ft8}    rigctld: {rig}";
        if (jt9.EndsWith("/jt9", StringComparison.Ordinal) || jt9.EndsWith("\\jt9.exe", StringComparison.OrdinalIgnoreCase))
            text += "    System jt9 is not the bundled JTDX decoder (Tools/JTDX/jtdxjt9).";
        Dispatcher.UIThread.Post(() =>
        {
            _tools = text;
            UpdateStatus();
        });
    }

    static string NameOf(string? path) =>
        string.IsNullOrWhiteSpace(path) ? "not found" : path;

    void OnModeChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        string mode = ModeBox.SelectedIndex switch
        {
            1 => "FT4",
            2 => "WSPR2",
            _ => "FT8"
        };
        BandPreset? preset = BandPlan.Find(_settings.Band, mode);
        _settings.Mode = mode;
        _timing.SetMode(mode);
        if (DxExpedition.IsActive(_settings) && !mode.Equals("FT8", StringComparison.OrdinalIgnoreCase))
            SetDxExpeditionMode(DxExpedition.None, announce: false);
        if (preset is not null)
        {
            _settings.Band = preset.Band;
            _settings.DialMhz = preset.DialMhz;
            Raise(nameof(DialText));
            Raise(nameof(FreqText));
            _ = PushDialAsync();
        }

        FillBands();
        StartBox.Text = WaterfallStartHz().ToString(CultureInfo.InvariantCulture);
        ApplyWaterfallView();
        UpdateStatus();
    }

    void OnBandChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        int index = BandBox.SelectedIndex;
        if (index < 0 || index >= _bandPresets.Count) return;

        BandPreset preset = _bandPresets[index];
        bool modeChanged = !preset.Mode.Equals(_settings.Mode, StringComparison.OrdinalIgnoreCase);
        _fillingBands = true;
        _settings.Band = preset.Band;
        _settings.DialMhz = preset.DialMhz;
        _settings.Mode = preset.Mode;
        _timing.SetMode(preset.Mode);
        if (DxExpedition.IsActive(_settings) &&
            !preset.Mode.Equals("FT8", StringComparison.OrdinalIgnoreCase))
            SetDxExpeditionMode(DxExpedition.None, announce: false);
        if (modeChanged)
        {
            ModeBox.SelectedIndex = preset.Mode.ToUpperInvariant() switch
            {
                "FT4" => 1,
                "WSPR" or "WSPR2" => 2,
                _ => 0
            };
        }

        _fillingBands = false;
        Raise(nameof(DialText));
        Raise(nameof(FreqText));
        if (modeChanged)
            FillBands();
        StartBox.Text = WaterfallStartHz().ToString(CultureInfo.InvariantCulture);
        ApplyWaterfallView();
        UpdateStatus();
        _ = PushDialAsync();
    }

    void FillBands()
    {
        string mode = string.IsNullOrWhiteSpace(_settings.Mode) ? "FT8" : _settings.Mode;
        var items = BandPlan.ForMode(mode)
            .OrderByDescending(p => p.Primary)
            .ThenBy(p => p.DialMhz)
            .Concat(BandPlan.Presets.Where(p => !p.Mode.Equals(mode, StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => p.Mode)
                .ThenByDescending(p => p.Primary)
                .ThenBy(p => p.DialMhz))
            .ToList();

        _bandPresets.Clear();
        _bandPresets.AddRange(items);
        _fillingBands = true;
        BandBox.Items.Clear();
        foreach (BandPreset preset in _bandPresets)
            BandBox.Items.Add(BandPlan.FormatPreset(preset));

        int match = _bandPresets.FindIndex(p =>
            p.Mode.Equals(mode, StringComparison.OrdinalIgnoreCase) &&
            Math.Abs(p.DialMhz - _settings.DialMhz) < 0.00005);
        if (match < 0)
            match = _bandPresets.FindIndex(p =>
                p.Primary &&
                p.Mode.Equals(mode, StringComparison.OrdinalIgnoreCase) &&
                p.Band.Equals(_settings.Band, StringComparison.OrdinalIgnoreCase));
        BandBox.SelectedIndex = match;
        _fillingBands = false;
    }

    void FillWaterfallControls()
    {
        _fillingBands = true;
        StartBox.Text = WaterfallStartHz().ToString(CultureInfo.InvariantCulture);
        FillIntCombo(BinsBox, 1, 6, WaterfallBins());
        FillIntCombo(AvgBox, 1, 8, Math.Clamp(_settings.WaterfallAvg <= 0 ? 1 : _settings.WaterfallAvg, 1, 8));
        int[] rates = [1, 2, 3, 5, 8, 12, 25];
        RateBox.Items.Clear();
        foreach (int rate in rates)
            RateBox.Items.Add(rate);
        int rateIndex = Array.IndexOf(rates, _settings.WaterfallRowsPerSecond);
        RateBox.SelectedIndex = rateIndex >= 0 ? rateIndex : rates.Length - 1;
        FlattenBox.IsChecked = _settings.WaterfallFlatten;
        GainSlider.Value = Math.Clamp(_settings.WaterfallGain, 0, 80);
        ZeroSlider.Value = Math.Clamp(_settings.WaterfallZero, 0, 30);
        GainText.Text = ((int)GainSlider.Value).ToString(CultureInfo.InvariantCulture);
        ZeroText.Text = ((int)ZeroSlider.Value).ToString(CultureInfo.InvariantCulture);
        _fillingBands = false;
        ApplyWaterfallView();
    }

    static void FillIntCombo(ComboBox box, int from, int to, int selected)
    {
        box.Items.Clear();
        for (int n = from; n <= to; n++)
            box.Items.Add(n);
        box.SelectedItem = selected;
    }

    int WaterfallBins() => Math.Clamp(_settings.WaterfallBinsPerPixel <= 0 ? 4 : _settings.WaterfallBinsPerPixel, 1, 6);

    int WaterfallStartHz()
    {
        bool wspr = _settings.Mode is "WSPR" or "WSPR2";
        int raw = wspr ? _settings.WsprWaterfallStartHz : _settings.DigiWaterfallStartHz;
        (double min, double max, double unit) = WaterfallRange();
        double span = Math.Min(max - min, unit * WaterfallBins());
        return (int)Math.Clamp(raw, min, Math.Max(min, max - span));
    }

    (double Min, double Max, double Unit) WaterfallRange() =>
        _settings.Mode is "WSPR" or "WSPR2" ? (1400, 1600, 50) : (0, 4500, 750);

    void ApplyWaterfallView()
    {
        (double min, double max, double unit) = WaterfallRange();
        double span = Math.Min(max - min, unit * WaterfallBins());
        double start = WaterfallStartHz();
        if (start + span > max)
            start = Math.Max(min, max - span);
        Waterfall.SetSpan(start, start + span);
        Waterfall.Gain = (int)Math.Round(GainSlider.Value);
        Waterfall.Zero = (int)Math.Round(ZeroSlider.Value);
        Waterfall.Flatten = FlattenBox.IsChecked == true;
        Waterfall.AverageCount = AvgBox.SelectedItem is int avg ? avg : 1;
        Waterfall.RowsPerSecond = RateBox.SelectedItem is int rate ? rate : 25;
    }

    void OnWaterfallStart(object? sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        if (!int.TryParse(StartBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int hz))
            return;
        if (_settings.Mode is "WSPR" or "WSPR2")
            _settings.WsprWaterfallStartHz = hz;
        else
            _settings.DigiWaterfallStartHz = hz;
        StartBox.Text = WaterfallStartHz().ToString(CultureInfo.InvariantCulture);
        ApplyWaterfallView();
    }

    void OnWaterfallBins(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        if (BinsBox.SelectedItem is not int bins) return;
        _settings.WaterfallBinsPerPixel = bins;
        StartBox.Text = WaterfallStartHz().ToString(CultureInfo.InvariantCulture);
        ApplyWaterfallView();
    }

    void OnWaterfallAvg(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        if (AvgBox.SelectedItem is int avg)
            _settings.WaterfallAvg = avg;
        ApplyWaterfallView();
    }

    void OnWaterfallRate(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        if (RateBox.SelectedItem is int rate)
            _settings.WaterfallRowsPerSecond = rate;
        ApplyWaterfallView();
    }

    void OnWaterfallFlatten(object? sender, RoutedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        _settings.WaterfallFlatten = FlattenBox.IsChecked == true;
        ApplyWaterfallView();
    }

    void OnWaterfallGain(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        int gain = (int)Math.Round(e.NewValue);
        GainText.Text = gain.ToString(CultureInfo.InvariantCulture);
        if (!_uiReady || _fillingBands) return;
        _settings.WaterfallGain = gain;
        Waterfall.Gain = gain;
    }

    void OnWaterfallZero(object? sender, Avalonia.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        int zero = (int)Math.Round(e.NewValue);
        ZeroText.Text = zero.ToString(CultureInfo.InvariantCulture);
        if (!_uiReady || _fillingBands) return;
        _settings.WaterfallZero = zero;
        Waterfall.Zero = zero;
    }

    void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _cat);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            LoadDevices();
            Raise(nameof(LockTxToRx));
            SyncDxExpeditionFromSettings();
        };
        _settingsWindow.Show(this);
    }

    void OnCatStatus(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnCatStatus(message));
            return;
        }

        _catStatus = message;
        UpdateStatus();
    }

    async Task PushDialAsync()
    {
        string band = _settings.Band;
        double mhz = _settings.DialMhz;
        string mode = string.IsNullOrWhiteSpace(_settings.HamlibMode) ? "DATA-U" : _settings.HamlibMode;
        try
        {
            if (!_cat.IsConnected)
            {
                if (_settings.CatBackend == CatBackend.None)
                {
                    OnCatStatus($"Band {band} {mhz:0.000} MHz. CAT is off.");
                    return;
                }

                if (!_cat.IsRigctldManaged && _settings.CatBackend == CatBackend.HamlibTcp)
                    _cat.StartRigctld(_settings);
                await _cat.ApplySettingsAsync(_settings);
            }

            if (!_cat.IsConnected)
            {
                OnCatStatus($"Band {band} {mhz:0.000} MHz on screen. Radio was not connected.");
                return;
            }

            await _cat.SetDialMhzAsync(mhz);
            try
            {
                await _cat.SetModeAsync(mode);
                OnCatStatus($"Radio {band} {mhz:0.000} MHz {mode}");
            }
            catch (Exception ex)
            {
                OnCatStatus($"Radio {band} {mhz:0.000} MHz. Mode {mode} failed: {ex.Message}");
            }
        }
        catch (Exception ex)
        {
            OnCatStatus($"Band {band} stayed on the radio: {ex.Message}");
        }
    }

    void OnMonitorClick(object? sender, RoutedEventArgs e)
    {
        if (_audio.IsRunning) return;
        int index = DeviceBox.SelectedIndex;
        if (index < 0 || index >= _inputs.Count) return;

        try
        {
            _audio.Start(_inputs[index].Index);
        }
        catch (Exception ex)
        {
            _tools = "Audio: " + ex.Message;
        }

        UpdateStatus();
    }

    void OnStopClick(object? sender, RoutedEventArgs e)
    {
        _audio.Stop();
        UpdateStatus();
    }

    void OnEnableTxClick(object? sender, RoutedEventArgs e)
    {
        if (IsWspr())
        {
            SetTools(TxLater);
            return;
        }

        if (_tuning)
        {
            SetTools("Tune is running. Stop it before enabling TX.");
            return;
        }

        _settings.EnableTx = !_settings.EnableTx;
        ApplyArmButtons();
        if (!_settings.EnableTx)
        {
            _holdCq = false;
            SetPhase("Idle");
            SetTools("TX disabled.");
            return;
        }

        if (DxExpedition.IsFox(_settings))
        {
            _holdCq = true;
            _manualTxOverride = false;
            TxEven = true;
            SetTxHz(DxExpedition.ClampFoxTxHz(_settings.TxHz));
            FreeText = BuildCqMessage();
            SetPhase("Fox");
            if (TryStartTxNow()) return;
            SetTools($"Fox TX armed ({TxPeriod()}) → {FreeText}");
            return;
        }

        if (DxExpedition.IsHound(_settings))
        {
            _holdCq = false;
            if (_seq.Phase is QsoPhase.Idle or QsoPhase.Complete or QsoPhase.CallingCq)
            {
                _settings.EnableTx = false;
                ApplyArmButtons();
                SetTools("Hound mode — call the Fox, do not call CQ. Double-click the Fox to answer.");
                return;
            }

            if (TryStartTxNow()) return;
            SetTools($"TX armed ({TxPeriod()}) → {MessageToSend()}");
            return;
        }

        string armed = ArmedMessage();
        if (armed.StartsWith("CQ ", StringComparison.OrdinalIgnoreCase))
        {
            _holdCq = true;
            _manualTxOverride = false;
            _seq.StartCq();
            SetPhase(_seq.Phase.ToString());
        }
        else
        {
            SetPhase(_seq.Phase == QsoPhase.Idle ? "Armed" : _seq.Phase.ToString());
        }

        if (TryStartTxNow()) return;
        SetTools($"TX armed ({TxPeriod()}) → {ArmedMessage()}");
    }

    async void OnTuneClick(object? sender, RoutedEventArgs e)
    {
        if (_transmitting)
        {
            SetTools("TX is on. Halt Tx before Tune.");
            return;
        }

        if (_tuning)
        {
            await StopTuneAsync("Tune stopped.");
            return;
        }

        int gen = ++_tuneGen;
        _tuning = true;
        ApplyArmButtons();
        _tuneCts?.Cancel();
        _tuneCts?.Dispose();
        _tuneCts = new CancellationTokenSource();
        CancellationToken ct = _tuneCts.Token;

        try
        {
            int hz = Math.Clamp(_settings.TxHz, 200, 3000);
            float drive = (float)Math.Clamp(_settings.TxDrivePercent / 100.0, 0, 1);
            float[] audio = await Task.Run(() => Ft8ToneGenerator.GenerateConstantTone(hz, seconds: 60, drive01: 1.0), ct);
            if (gen != _tuneGen) return;

            _playback.PlayMono(audio, AudioCaptureService.SampleRate, _settings.OutputDeviceName, drive);
            await Task.Delay(80, ct);
            if (!_playback.IsPlaying)
                throw new InvalidOperationException("Tune audio did not start. Check the output device under Settings, Audio.");

            string catNote = await KeyRadioAsync();
            if (gen != _tuneGen)
            {
                _playback.Stop();
                try { await _cat.SetPttAsync(false, true); } catch { /* Halt already ran */ }
                return;
            }

            SetTools($"TUNE {hz} Hz on {_playback.DeviceName} — max 60s (Tune or Halt to stop).{catNote}");
            await Task.Delay(TimeSpan.FromSeconds(60), ct);
            if (gen != _tuneGen) return;
            await StopTuneAsync("Tune ended (60s).");
        }
        catch (OperationCanceledException)
        {
            // Tune or Halt already stopped the carrier.
        }
        catch (Exception ex)
        {
            if (gen != _tuneGen) return;
            SetTools("Tune failed: " + ex.Message);
            await StopTuneAsync(null);
        }
    }

    async void OnHaltClick(object? sender, RoutedEventArgs e)
    {
        if (_tuning)
            await StopTuneAsync("Tune halted.");
        else if (_transmitting)
            await StopTxAsync(_settings.EnableTx
                ? "TX halted. Still armed — click Enable TX to turn it off."
                : "TX halted.");
        else
            SetTools("Transmit is idle.");
    }

    async Task<string> KeyRadioAsync()
    {
        if (_settings.CatBackend == CatBackend.None)
            return " CAT is off, so the radio was not keyed.";

        if (!_cat.IsConnected)
        {
            if (!_cat.IsRigctldManaged && _settings.CatBackend == CatBackend.HamlibTcp)
                _cat.StartRigctld(_settings);
            await _cat.ApplySettingsAsync(_settings);
        }

        if (!_cat.IsConnected)
            return " CAT is not connected, so the radio was not keyed.";

        string mode = string.IsNullOrWhiteSpace(_settings.HamlibMode) ? "DATA-U" : _settings.HamlibMode;
        string modeNote = "";
        try
        {
            await _cat.SetModeAsync(mode);
        }
        catch (Exception ex)
        {
            modeNote = " Mode " + mode + " failed: " + ex.Message + ".";
        }

        if (!_settings.CatPttEnabled)
            return modeNote + " PTT on TX is off, so the radio was not keyed.";

        await _cat.SetPttAsync(true, true);
        return modeNote;
    }

    async Task StopTuneAsync(string? status)
    {
        _tuneGen++;
        try { _tuneCts?.Cancel(); } catch { /* already cancelled */ }
        try { _tuneCts?.Dispose(); } catch { /* ignore */ }
        _tuneCts = null;
        _playback.Stop();
        try { await _cat.SetPttAsync(false, true); } catch { /* drop the carrier anyway */ }
        _tuning = false;
        ApplyArmButtons();
        if (status is not null)
            SetTools(status);
    }

    void OnAutoReplyClick(object? sender, RoutedEventArgs e)
    {
        AutoSequence = !AutoSequence;
        SetTools(AutoSequence
            ? "Auto reply ON"
            : "Auto reply OFF — macros stay until you pick them");
    }

    void ApplyArmButtons()
    {
        EnableTxButton.Content = _settings.EnableTx ? "TX ON" : "Enable TX";
        TuneButton.Content = _tuning ? "TUNE ON" : "Tune";
        AutoReplyButton.Content = _settings.AutoSequence ? "Auto reply ON" : "Auto reply";
        HoundButton.Content = DxExpedition.IsHound(_settings) ? "Hound ON" : "Hound";
        FoxButton.Content = DxExpedition.IsFox(_settings) ? "Fox ON" : "Fox";
        SetArmed(EnableTxButton, _settings.EnableTx);
        SetArmed(TuneButton, _tuning);
        SetArmed(AutoReplyButton, _settings.AutoSequence);
        SetArmed(HoundButton, DxExpedition.IsHound(_settings));
        SetArmed(FoxButton, DxExpedition.IsFox(_settings));
    }

    static void SetArmed(Button button, bool on)
    {
        if (on) button.Classes.Add("on");
        else button.Classes.Remove("on");
    }

    void OnHoundClick(object? sender, RoutedEventArgs e) =>
        SetDxExpeditionMode(DxExpedition.IsHound(_settings) ? DxExpedition.None : DxExpedition.Hound);

    void OnFoxClick(object? sender, RoutedEventArgs e) =>
        SetDxExpeditionMode(DxExpedition.IsFox(_settings) ? DxExpedition.None : DxExpedition.Fox);

    void SyncDxExpeditionFromSettings()
    {
        string mode = DxExpedition.Normalize(_settings.DxExpeditionMode);
        _settings.FoxStreamCount = DxExpedition.ClampFoxStreams(
            _settings.FoxStreamCount <= 0 ? DxExpedition.MaxFoxStreams : _settings.FoxStreamCount);
        if (mode != _appliedDxMode)
            SetDxExpeditionMode(mode, announce: true);
        else if (DxExpedition.IsHound(_settings) && _settings.HoundTxFrequencyControl &&
                 _seq.Phase is not QsoPhase.SentRogerReport)
            SetTxHz(_houndCallHz);
        else if (DxExpedition.IsFox(_settings))
            SetTxHz(_settings.TxHz);
        ApplyArmButtons();
    }

    void SetDxExpeditionMode(string? mode, bool announce = true)
    {
        string next = DxExpedition.Normalize(mode);
        string prev = _appliedDxMode;
        _settings.DxExpeditionMode = next;
        if (prev == next)
        {
            ApplyArmButtons();
            return;
        }

        _fox.Clear();
        _appliedDxMode = next;

        if (next != DxExpedition.None &&
            !_settings.Mode.Equals("FT8", StringComparison.OrdinalIgnoreCase))
        {
            ModeBox.SelectedIndex = 0;
        }

        if (next == DxExpedition.Hound)
        {
            _holdCq = false;
            AutoSequence = true;
            TxEven = false;
            RememberHoundCallFrequency();
            if (_settings.HoundTxFrequencyControl)
                SetTxHz(_houndCallHz);
            if (_seq.Phase == QsoPhase.CallingCq)
            {
                _seq.Reset();
                SetPhase("Idle");
                FreeText = "";
            }
        }
        else if (next == DxExpedition.Fox)
        {
            AutoSequence = true;
            TxEven = true;
            int hz = _settings.TxHz is >= 300 and <= 900 ? _settings.TxHz : 600;
            SetTxHz(hz);
            FreeText = BuildCqMessage();
            SetPhase("Fox");
        }

        ApplyArmButtons();
        SaveSettings();
        if (announce)
        {
            SetTools(next switch
            {
                DxExpedition.Hound =>
                    "Hound ON — call the Fox at 1000+ Hz. After their report, R+report on the Fox frequency, then 73.",
                DxExpedition.Fox =>
                    $"Fox ON — TX {_settings.TxHz} Hz, up to {_settings.FoxStreamCount} streams 60 Hz apart. CQ on even periods.",
                _ => "DX Expedition off"
            });
        }
    }

    void SetTxHz(int hz)
    {
        if (!IsWspr())
        {
            if (DxExpedition.IsFox(_settings))
                hz = DxExpedition.ClampFoxTxHz(hz);
            else if (DxExpedition.IsHound(_settings) && _settings.HoundTxFrequencyControl &&
                     _seq.Phase is not QsoPhase.SentRogerReport)
                hz = DxExpedition.ClampHoundCallHz(hz);
        }

        _settings.TxHz = Math.Clamp(hz, 0, 5000);
        if (DxExpedition.IsHound(_settings) && _settings.TxHz >= DxExpedition.HoundCallMinHz)
            _houndCallHz = _settings.TxHz;
        Raise(nameof(TxHzText));
    }

    string BuildCqMessage() => Ft8MessageBuilder.Build(
        string.IsNullOrWhiteSpace(_settings.CqTemplate) ? "CQ {mycall} {mygrid}" : _settings.CqTemplate,
        _settings, "", _report);

    void RememberHoundCallFrequency()
    {
        int hz = _settings.TxHz;
        if (hz < DxExpedition.HoundCallMinHz)
            hz = 1500;
        _houndCallHz = DxExpedition.ClampHoundCallHz(hz);
    }

    void RestoreHoundCallFrequency()
    {
        if (!DxExpedition.IsHound(_settings) || !_settings.HoundTxFrequencyControl) return;
        SetTxHz(_houndCallHz);
    }

    void ApplyHoundFrequencies(DecodeHit hit)
    {
        if (!DxExpedition.IsHound(_settings) || !_settings.HoundTxFrequencyControl) return;
        if (_seq.Phase == QsoPhase.SentRogerReport)
            SetTxHz(hit.Hz);
        else if (_seq.Phase is QsoPhase.SendingSeventyThree or QsoPhase.Complete)
            RestoreHoundCallFrequency();
        else if (_seq.Phase is QsoPhase.CallingDx or QsoPhase.SentReport)
            SetTxHz(_houndCallHz);
    }

    bool TryFoxObserve(DecodeHit hit)
    {
        if (!DxExpedition.IsFox(_settings) || !hit.IsToMe || IsIgnored(hit))
            return false;
        if (!_fox.TryObserve(hit, _settings, out string? logCall))
            return false;

        _settings.EnableTx = true;
        TxEven = true;
        _holdCq = true;
        _manualTxOverride = false;
        if (!string.IsNullOrWhiteSpace(logCall))
        {
            DxCall = logCall;
            SetTools($"{logCall} sent 73 — QSO complete.");
        }
        else if (!string.IsNullOrWhiteSpace(hit.DxCall))
        {
            DxCall = hit.DxCall;
            if (!string.IsNullOrWhiteSpace(hit.DxGrid))
                DxGrid = hit.DxGrid;
        }

        var streams = _fox.BuildStreams(_settings, _settings.TxHz, _settings.FoxStreamCount, BuildCqMessage());
        if (streams.Count > 0)
            FreeText = string.Join(" | ", streams.Select(s => s.Message));
        SetPhase(_fox.ActiveCount > 0 ? "Fox" : "CallingCq");
        ApplyArmButtons();
        if (string.IsNullOrWhiteSpace(logCall))
        {
            SetTools(_fox.ActiveCount > 0
                ? $"Fox pile-up {_fox.ActiveCount} → {FreeText}"
                : $"Fox CQ → {FreeText}");
        }
        return true;
    }

    async Task TransmitFoxAsync()
    {
        if (_transmitting || _tuning || !_settings.EnableTx) return;
        _timing.Tick(DateTime.UtcNow);
        if (_settings.TxEven != _timing.IsEvenSlot) return;

        SetTxHz(DxExpedition.ClampFoxTxHz(_settings.TxHz));
        var streams = _fox.BuildStreams(_settings, _settings.TxHz, _settings.FoxStreamCount, BuildCqMessage());
        if (streams.Count == 0)
        {
            SetTools("Fox TX skipped — nothing to send.");
            return;
        }

        double remaining = Math.Max(0, _timing.SlotSeconds - _timing.SecondsIntoSlot - 0.05);
        if (remaining < 1.0)
        {
            SetTools("TX skipped — too late in this period (armed for the next one).");
            return;
        }

        string summary = string.Join(" | ", streams.Select(s => s.Message));
        FreeText = summary;
        int gen = ++_txGen;
        _transmitting = true;
        SetPhase("TX");
        int startSlot = _timing.SlotIndex;
        try
        {
            string? encoder = Ft8CodePaths.FindFt8Code();
            float drive = (float)Math.Clamp(_settings.TxDrivePercent / 100.0, 0, 1);
            float[] audio = await Task.Run(
                () => Ft8ToneGenerator.Mix(streams, 12.64, drive01: 1.0, mode: "FT8", codeExeHint: encoder));
            if (gen != _txGen || !_settings.EnableTx) return;

            _fox.RecordTransmitted(streams);
            _playback.PlayMono(audio, AudioCaptureService.SampleRate, _settings.OutputDeviceName, drive);
            await Task.Delay(80);
            if (gen != _txGen) return;
            if (!_playback.IsPlaying)
                throw new InvalidOperationException("TX audio did not start. Check the output device under Settings, Audio.");

            string catNote = await KeyRadioAsync();
            if (gen != _txGen)
            {
                _playback.Stop();
                try { await _cat.SetPttAsync(false, true); } catch { /* Halt already ran */ }
                return;
            }

            string hzList = string.Join("/", streams.Select(s => s.Hz));
            SetTools($"Fox TX: {summary} @ {hzList} Hz → {_playback.DeviceName}.{catNote}");
            var end = DateTime.UtcNow.AddSeconds(12.64 + 0.15);
            while (_transmitting && gen == _txGen && DateTime.UtcNow < end)
            {
                _timing.Tick(DateTime.UtcNow);
                if (_timing.SlotIndex != startSlot) break;
                await Task.Delay(40);
            }
        }
        catch (Exception ex)
        {
            if (gen == _txGen)
                SetTools("Fox TX failed: " + ex.Message);
        }
        finally
        {
            if (gen == _txGen)
                await StopTxAsync(null);
        }
    }

    public void IgnoreContinentChanged(string code, bool blocked)
    {
        if (blocked)
            HideIgnoredDecodes();
        SetTools(blocked
            ? $"Ignoring {ContinentMap.DisplayName(code)}"
            : $"Allowing {ContinentMap.DisplayName(code)}");
    }

    void HideIgnoredDecodes()
    {
        for (int i = BandActivity.Count - 1; i >= 0; i--)
        {
            if (IsIgnored(BandActivity[i].Hit))
                BandActivity.RemoveAt(i);
        }

        for (int i = RxActivity.Count - 1; i >= 0; i--)
        {
            if (IsIgnored(RxActivity[i].Hit))
                RxActivity.RemoveAt(i);
        }

        EmptyBand.IsVisible = BandActivity.Count == 0;
        EmptyRx.IsVisible = RxActivity.Count == 0;
    }

    bool IsIgnored(DecodeHit hit) =>
        CallBlockList.IsBlocked(_settings.BlockedCalls, hit.DxCall) ||
        ContinentMap.IsBlocked(_settings.BlockedContinents, hit.Country);

    void OnMacroClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MacroLine line }) return;
        if (IsWspr())
        {
            FreeText = line.Preview;
            SetTools(TxLater);
            return;
        }

        if (_tuning)
        {
            SetTools("Tune is running. Stop it before a macro.");
            return;
        }

        TxMacro macro = line.Macro;
        string msg = Ft8MessageBuilder.Build(macro.Template, _settings, _dxCall, _report);
        bool isCq = (macro.Kind is TxMacroKind.Cq or TxMacroKind.Custom) &&
                    msg.StartsWith("CQ ", StringComparison.OrdinalIgnoreCase);
        if (isCq && DxExpedition.IsHound(_settings))
        {
            SetTools("Hound mode — call the Fox, do not call CQ.");
            return;
        }

        if (isCq && DxExpedition.IsFox(_settings))
        {
            TxEven = true;
            SetTxHz(DxExpedition.ClampFoxTxHz(_settings.TxHz));
        }

        if (isCq)
        {
            _settings.CqTemplate = string.IsNullOrWhiteSpace(macro.Template)
                ? "CQ {mycall} {mygrid}"
                : macro.Template.Trim();
            _holdCq = true;
            _manualTxOverride = false;
            _seq.StartCq();
            DxCall = "";
            DxGrid = "";
            msg = Ft8MessageBuilder.Build(_settings.CqTemplate, _settings, "", _report);
            FreeText = msg;
            SetPhase(_seq.Phase.ToString());
        }
        else
        {
            _holdCq = false;
            QsoPhase? phase = macro.Kind switch
            {
                TxMacroKind.Report => QsoPhase.CallingDx,
                TxMacroKind.RReport => QsoPhase.SentReport,
                TxMacroKind.Rrr => QsoPhase.SentRogerReport,
                TxMacroKind.SeventyThree => QsoPhase.Sent73,
                TxMacroKind.FreeText when AutoSequencer.ExtractQsoToken(msg) == Ft8QsoToken.SeventyThree
                    => QsoPhase.SendingSeventyThree,
                _ => null
            };
            if (phase is QsoPhase chosen)
            {
                _manualTxOverride = false;
                _seq.SetManualPhase(chosen, DxCall, DxGrid, _report);
                SetPhase(_seq.Phase.ToString());
                msg = _seq.NextTxMessage(_settings) ?? msg;
            }
            else
            {
                _manualTxOverride = true;
            }

            FreeText = msg;
        }

        _settings.EnableTx = true;
        ApplyArmButtons();
        if (_transmitting || TryStartTxNow()) return;
        SetTools($"TX armed ({TxPeriod()}) → {msg}");
    }

    void OnAnswerDoubleTap(object? sender, TappedEventArgs e)
    {
        DecodeRow? row = (e.Source as Control)?.DataContext as DecodeRow
            ?? (sender as ListBox)?.SelectedItem as DecodeRow;
        if (row is null) return;
        AnswerStation(row.Hit);
    }

    void OnClearBand(object? sender, RoutedEventArgs e)
    {
        BandActivity.Clear();
        EmptyBand.IsVisible = true;
    }

    void OnClearRx(object? sender, RoutedEventArgs e)
    {
        RxActivity.Clear();
        EmptyRx.IsVisible = true;
    }

    void OnTick()
    {
        _timing.Tick(DateTime.UtcNow);
        PaintWaterfall();
        if (_timing.JustRolled)
        {
            bool ourSlot = _settings.EnableTx && !_transmitting && !_tuning && !IsWspr() &&
                           _settings.TxEven == _timing.IsEvenSlot;
            if (_audio.IsRunning)
            {
                if (ourSlot && _settings.AutoSequence)
                    _deferTx = true;
                _ = DecodePreviousSlotAsync();
            }

            if (ourSlot && !_deferTx)
                TryStartTxNow();
        }

        UpdateStatus();
    }

    bool IsWspr() =>
        _settings.Mode.Equals("WSPR", StringComparison.OrdinalIgnoreCase) ||
        _settings.Mode.Equals("WSPR2", StringComparison.OrdinalIgnoreCase);

    string TxPeriod() => _settings.TxEven ? "even" : "odd";

    string ArmedMessage()
    {
        string message = (_freeText ?? "").Trim();
        if (message.StartsWith('→'))
            message = message.TrimStart('→', ' ').Trim();
        if (message.Length == 0)
            message = Ft8MessageBuilder.Build(
                string.IsNullOrWhiteSpace(_settings.CqTemplate) ? "CQ {mycall} {mygrid}" : _settings.CqTemplate,
                _settings, _dxCall, _report);
        return message.Trim();
    }

    string MessageToSend()
    {
        if (_holdCq)
        {
            return Ft8MessageBuilder.Build(
                string.IsNullOrWhiteSpace(_settings.CqTemplate) ? "CQ {mycall} {mygrid}" : _settings.CqTemplate,
                _settings, "", _report);
        }

        if (_settings.AutoSequence && !_manualTxOverride)
        {
            string? next = _seq.NextTxMessage(_settings);
            if (!string.IsNullOrWhiteSpace(next))
                return next;
        }

        return ArmedMessage();
    }

    string IdleOrSeqPhase()
    {
        if (!_settings.EnableTx) return "Idle";
        if (_seq.Phase is QsoPhase.Idle or QsoPhase.Complete)
            return _holdCq ? "CallingCq" : "Armed";
        return _seq.Phase.ToString();
    }

    void SetPhase(string phase) => Set(ref _phase, phase, nameof(PhaseLabel));

    bool TryStartTxNow()
    {
        if (!_settings.EnableTx || _transmitting || _tuning || IsWspr()) return false;
        _timing.Tick(DateTime.UtcNow);
        if (_settings.TxEven != _timing.IsEvenSlot) return false;
        if (DxExpedition.IsFox(_settings))
            _ = TransmitFoxAsync();
        else
            _ = TransmitArmedAsync();
        return true;
    }

    async Task TransmitArmedAsync()
    {
        if (_transmitting || _tuning || !_settings.EnableTx || IsWspr()) return;
        _timing.Tick(DateTime.UtcNow);
        if (_settings.TxEven != _timing.IsEvenSlot) return;

        string message = MessageToSend();
        if (!string.IsNullOrWhiteSpace(message))
            FreeText = message;
        if (message.Length == 0)
        {
            SetTools("TX armed, but the message is empty.");
            return;
        }

        if (DxExpedition.IsHound(_settings) && message.StartsWith("CQ ", StringComparison.OrdinalIgnoreCase))
        {
            SetTools("Hound mode — call the Fox, do not call CQ.");
            return;
        }

        bool ft4 = _settings.Mode.Equals("FT4", StringComparison.OrdinalIgnoreCase);
        double seconds = ft4 ? Ft4ChannelEncoder.TxDurationSec : 12.64;
        double remaining = Math.Max(0, _timing.SlotSeconds - _timing.SecondsIntoSlot - 0.05);
        if (remaining < 1.0)
        {
            SetTools("TX skipped — too late in this period (armed for the next one).");
            return;
        }

        int gen = ++_txGen;
        _transmitting = true;
        SetPhase("TX");
        int startSlot = _timing.SlotIndex;
        try
        {
            string? encoder = ft4
                ? Ft8CodePaths.FindFt4Code() ?? Ft8CodePaths.FindFt8Code()
                : Ft8CodePaths.FindFt8Code();
            int hz = Math.Clamp(_settings.TxHz, 200, 4000);
            float drive = (float)Math.Clamp(_settings.TxDrivePercent / 100.0, 0, 1);
            float[] audio = await Task.Run(
                () => Ft8ToneGenerator.Generate(message, hz, seconds, drive01: 1.0, mode: _settings.Mode, codeExeHint: encoder));
            if (gen != _txGen || !_settings.EnableTx) return;

            _playback.PlayMono(audio, AudioCaptureService.SampleRate, _settings.OutputDeviceName, drive);
            await Task.Delay(80);
            if (gen != _txGen) return;
            if (!_playback.IsPlaying)
                throw new InvalidOperationException("TX audio did not start. Check the output device under Settings, Audio.");

            string catNote = await KeyRadioAsync();
            if (gen != _txGen)
            {
                _playback.Stop();
                try { await _cat.SetPttAsync(false, true); } catch { /* Halt already ran */ }
                return;
            }

            SetTools($"TX: {message} @ {hz} Hz → {_playback.DeviceName}.{catNote}");
            var end = DateTime.UtcNow.AddSeconds(seconds + 0.15);
            while (_transmitting && gen == _txGen && DateTime.UtcNow < end)
            {
                _timing.Tick(DateTime.UtcNow);
                if (_timing.SlotIndex != startSlot) break;
                await Task.Delay(40);
            }

            if (gen == _txGen &&
                DxExpedition.IsHound(_settings) &&
                _seq.Phase == QsoPhase.SendingSeventyThree &&
                message.EndsWith(" 73", StringComparison.OrdinalIgnoreCase))
                RestoreHoundCallFrequency();
        }
        catch (Exception ex)
        {
            if (gen == _txGen)
                SetTools("TX failed: " + ex.Message);
        }
        finally
        {
            if (gen == _txGen)
                await StopTxAsync(null);
        }
    }

    async Task StopTxAsync(string? status)
    {
        _txGen++;
        _playback.Stop();
        try { await _cat.SetPttAsync(false, true); } catch { /* drop the carrier anyway */ }
        _transmitting = false;
        SetPhase(IdleOrSeqPhase());
        if (status is not null)
            SetTools(status);
    }

    void PaintWaterfall()
    {
        if (!_audio.IsRunning)
        {
            _rxLevelSmoothDb = -80;
            SetRxMeter(0, "off", RxLevelZone.Off);
            return;
        }

        float[] samples = _audio.CopyRecent(2048.0 / AudioCaptureService.SampleRate);
        if (samples.Length < 256) return;

        double sumSq = 0;
        double peak = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double s = samples[i];
            sumSq += s * s;
            double a = Math.Abs(s);
            if (a > peak) peak = a;
        }

        double rms = Math.Sqrt(sumSq / samples.Length);
        double db = rms <= 1e-10 ? -80 : 20.0 * Math.Log10(rms);
        db = Math.Clamp(db, -80, 0);
        _rxLevelSmoothDb = db >= _rxLevelSmoothDb ? db : Math.Max(db, _rxLevelSmoothDb - 0.6);
        db = _rxLevelSmoothDb;
        bool clipping = peak >= 0.99;
        var zone = clipping || db > -12 ? RxLevelZone.Hot
            : db < -45 ? RxLevelZone.Low
            : RxLevelZone.Good;
        string text = clipping ? $"IN {db:0} dB CLIP" : $"IN {db:0} dB";
        SetRxMeter(Math.Clamp((db + 70.0) / 60.0, 0, 1), text, zone);
        _spectrum.Analyze(samples);
        Waterfall.Push(_spectrum.MagnitudesDb);
    }

    async Task DecodePreviousSlotAsync()
    {
        int seq = ++_decodeSeq;
        double slotSec = _timing.SlotSeconds > 0 ? _timing.SlotSeconds : 15;
        DateTime slotUtc = _timing.UtcNow.AddSeconds(-slotSec);

        if (_timing.IsWspr)
        {
            SetTools("WSPR decode is not in this Linux build yet.");
            FinishDeferredTx(false);
            return;
        }

        if (!_decoder.IsAvailable(_settings.JtdxJt9Path))
        {
            SetTools("jtdxjt9 was not found next to the app or on PATH.");
            FinishDeferredTx(false);
            return;
        }

        if (_decoder.IsBusy)
        {
            SetTools("Still decoding the previous slot.");
            FinishDeferredTx(false);
            return;
        }

        float[] audio = _audio.CopyRecent(slotSec + 0.4);
        double gotSec = audio.Length / (double)AudioCaptureService.SampleRate;
        if (audio.Length < AudioCaptureService.SampleRate * 5)
        {
            SetTools($"Only {gotSec:0.0}s buffered. Leave Monitor running through a full {_settings.Mode} period.");
            FinishDeferredTx(false);
            return;
        }

        SetTools($"{_settings.Mode} decoding {gotSec:0.0}s…");
        try
        {
            var hits = await _decoder.DecodeSlotAsync(audio, _settings, slotUtc).ConfigureAwait(false);
            if (seq != _decodeSeq) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (seq != _decodeSeq) return;
                int blocked = 0;
                if (_settings.BlockedCalls.Count > 0 || _settings.BlockedContinents.Count > 0)
                {
                    var visible = hits.Where(h => !IsIgnored(h)).ToList();
                    blocked = hits.Count - visible.Count;
                    hits = visible;
                }

                AddHits(hits);
                bool replied;
                if (DxExpedition.IsFox(_settings))
                {
                    replied = false;
                    foreach (DecodeHit hit in hits)
                    {
                        if (TryFoxObserve(hit))
                            replied = true;
                    }
                }
                else
                {
                    replied = _settings.AutoSequence && ReplyToCalls(hits);
                }
                if (!replied)
                {
                    string hidden = blocked > 0 ? $" · {blocked} blocked" : "";
                    _tools = hits.Count == 0
                        ? $"{_settings.Mode} — no decodes. Check the input level and device.{hidden}"
                        : $"{hits.Count} decode{(hits.Count == 1 ? "" : "s")} from {slotUtc:HH:mm:ss}.{hidden}";
                    UpdateStatus();
                }

                FinishDeferredTx(replied);
            });
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("busy", StringComparison.OrdinalIgnoreCase))
        {
            SetTools("Still decoding the previous slot.");
            FinishDeferredTx(false);
        }
        catch (OperationCanceledException)
        {
            _deferTx = false;
        }
        catch (Exception ex)
        {
            if (seq != _decodeSeq) return;
            SetTools("Decode failed: " + ex.Message);
            FinishDeferredTx(false);
        }
    }

    void AddHits(IReadOnlyList<DecodeHit> hits)
    {
        for (int i = hits.Count - 1; i >= 0; i--)
        {
            if (IsIgnored(hits[i]))
                continue;
            DecodeRow row = DecodeRow.From(hits[i]);
            BandActivity.Insert(0, row);
            if (Math.Abs(hits[i].Hz - _settings.RxHz) <= 50)
                RxActivity.Insert(0, row);
        }

        while (BandActivity.Count > MaxDecodeRows)
            BandActivity.RemoveAt(BandActivity.Count - 1);
        while (RxActivity.Count > MaxDecodeRows)
            RxActivity.RemoveAt(RxActivity.Count - 1);

        EmptyBand.IsVisible = BandActivity.Count == 0;
        EmptyRx.IsVisible = RxActivity.Count == 0;
    }

    bool ReplyToCalls(IReadOnlyList<DecodeHit> hits)
    {
        bool any = false;
        foreach (DecodeHit hit in hits)
        {
            if (TryAutoReply(hit))
                any = true;
        }

        return any;
    }

    void FinishDeferredTx(bool replied)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => FinishDeferredTx(replied));
            return;
        }

        bool pending = _deferTx || replied;
        _deferTx = false;
        if (!pending || !_settings.EnableTx || _transmitting || _tuning)
            return;
        TryStartTxNow();
    }

    void AnswerStation(DecodeHit hit)
    {
        if (IsWspr())
        {
            SetTools(TxLater);
            return;
        }

        if (_tuning)
        {
            SetTools("Tune is running. Stop it before answering.");
            return;
        }

        string? call = string.IsNullOrWhiteSpace(hit.DxCall)
            ? Ft8MessageBuilder.Parse(hit.Message).DxCall
            : hit.DxCall;
        if (string.IsNullOrWhiteSpace(call))
        {
            SetTools("No callsign on that decode.");
            return;
        }

        DxCall = call;
        if (!string.IsNullOrWhiteSpace(hit.DxGrid))
            DxGrid = hit.DxGrid;
        _settings.RxHz = hit.Hz;
        Raise(nameof(RxHzText));
        Raise(nameof(FreqText));
        _holdCq = false;
        _manualTxOverride = false;

        if (DxExpedition.IsFox(_settings))
        {
            if (TryFoxObserve(hit))
            {
                if (!TryStartTxNow())
                    SetTools($"Fox pile-up → {FreeText}");
            }
            else
            {
                SetTools("Fox mode answers stations that call you.");
            }
            return;
        }

        if (DxExpedition.IsHound(_settings))
        {
            RememberHoundCallFrequency();
            if (_settings.HoundTxFrequencyControl)
                SetTxHz(_houndCallHz);
        }

        string report = FormatSnr(hit.SnrDb);
        bool continuing = _seq.DxCall.Equals(DxCall, StringComparison.OrdinalIgnoreCase) && IsMidQso();
        if (continuing)
            _seq.TryAdvanceFromDecode(hit.Message, _settings);
        else
        {
            _seq.ArmFromDecode(hit.Message, _settings, report);
            if (!string.Equals(_seq.DxCall, DxCall, StringComparison.OrdinalIgnoreCase))
                _seq.StartWorking(DxCall, DxGrid, report);
        }

        if (!string.IsNullOrWhiteSpace(_seq.DxCall))
            DxCall = _seq.DxCall;
        if (!string.IsNullOrWhiteSpace(_seq.DxGrid))
            DxGrid = _seq.DxGrid;
        Report = report;
        _seq.Report = report;
        TxEven = !SlotTiming.IsEvenPeriodAt(hit.Utc, SlotSeconds());
        ApplyHoundFrequencies(hit);
        ApplySeq(hit, $"Answer {DxCall} → {_seq.NextTxMessage(_settings)}");
        if (!TryStartTxNow())
            SetTools($"TX armed → {DxCall} ({TxPeriod()})  {FreeText}");
    }

    bool TryAutoReply(DecodeHit hit)
    {
        if (!_settings.EnableTx || !hit.IsToMe || IsWspr() || IsIgnored(hit))
            return false;

        var token = AutoSequencer.ExtractQsoToken(CleanMessage(hit.Message));
        if ((_holdCq || _seq.Phase == QsoPhase.CallingCq) && !IsMidQso())
        {
            Report = FormatSnr(hit.SnrDb);
            _seq.Report = Report;
            _seq.StartCq();
            _holdCq = false;
            if (!_seq.TryAdvanceFromDecode(hit.Message, _settings))
                return false;
            TxEven = !SlotTiming.IsEvenPeriodAt(hit.Utc, SlotSeconds());
            ApplyHoundFrequencies(hit);
            ApplySeq(hit, $"CQ answered by {_seq.DxCall} → {_seq.NextTxMessage(_settings)}");
            return true;
        }

        if (IsFromWorkingStation(hit) && IsMidQso())
        {
            if (!_seq.TryAdvanceFromDecode(hit.Message, _settings))
            {
                if (token is not (Ft8QsoToken.RogerReport or Ft8QsoToken.Rrr or Ft8QsoToken.SeventyThree or Ft8QsoToken.Rr73))
                    return false;
                _seq.QueueRr73(DxCall, DxGrid, _report);
            }

            if (_seq.Phase is QsoPhase.SentReport or QsoPhase.SentRogerReport)
            {
                Report = FormatSnr(hit.SnrDb);
                _seq.Report = Report;
            }

            if (_seq.Phase == QsoPhase.Complete)
            {
                _settings.EnableTx = false;
                ApplyArmButtons();
                _holdCq = false;
                SetPhase("Complete");
                SetTools($"QSO complete with {_seq.DxCall}");
                return true;
            }

            TxEven = !SlotTiming.IsEvenPeriodAt(hit.Utc, SlotSeconds());
            ApplyHoundFrequencies(hit);
            ApplySeq(hit, $"{_seq.DxCall} → {_seq.Phase}: {_seq.NextTxMessage(_settings)}");
            return true;
        }

        if (!IsMidQso() && _seq.Phase is QsoPhase.Idle or QsoPhase.Complete && LooksLikeIncomingCall(hit))
        {
            Report = FormatSnr(hit.SnrDb);
            _seq.ArmFromDecode(hit.Message, _settings, Report);
            if (string.IsNullOrWhiteSpace(_seq.DxCall))
                return false;
            TxEven = !SlotTiming.IsEvenPeriodAt(hit.Utc, SlotSeconds());
            ApplyHoundFrequencies(hit);
            ApplySeq(hit, $"Auto-reply {_seq.DxCall} → {_seq.NextTxMessage(_settings)}");
            return true;
        }

        return false;
    }

    void ApplySeq(DecodeHit hit, string status)
    {
        _manualTxOverride = false;
        if (!string.IsNullOrWhiteSpace(_seq.DxCall))
            DxCall = _seq.DxCall;
        if (!string.IsNullOrWhiteSpace(_seq.DxGrid))
            DxGrid = _seq.DxGrid;
        _settings.RxHz = hit.Hz;
        Raise(nameof(RxHzText));
        Raise(nameof(FreqText));
        string? next = _seq.NextTxMessage(_settings);
        if (!string.IsNullOrWhiteSpace(next))
            FreeText = next;
        SetPhase(_seq.Phase.ToString());
        _settings.EnableTx = true;
        ApplyArmButtons();
        SetTools(status ?? "");
    }

    bool IsMidQso() =>
        _seq.Phase is QsoPhase.CallingDx or QsoPhase.SentReport
            or QsoPhase.SentRogerReport or QsoPhase.Sent73
            or QsoPhase.SendingSeventyThree;

    bool IsFromWorkingStation(DecodeHit hit)
    {
        string work = !string.IsNullOrWhiteSpace(_seq.DxCall) ? _seq.DxCall : _dxCall;
        if (string.IsNullOrWhiteSpace(work)) return false;
        string clean = CleanMessage(hit.Message);
        var parts = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        string first = (Ft8MessageBuilder.UnwrapHashed(parts[0]) ?? parts[0]).Trim();
        string their = (Ft8MessageBuilder.UnwrapHashed(parts[1]) ?? parts[1]).Trim();
        if (!first.Equals(_settings.MyCall.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        if (their.StartsWith('<') || their is "..." or "<...>")
            return false;
        return their.Equals(work, StringComparison.OrdinalIgnoreCase) ||
               (!string.IsNullOrWhiteSpace(hit.DxCall) &&
                hit.DxCall.Equals(work, StringComparison.OrdinalIgnoreCase));
    }

    bool LooksLikeIncomingCall(DecodeHit hit)
    {
        string clean = CleanMessage(hit.Message);
        var parts = clean.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) return false;
        string my = _settings.MyCall.Trim();
        if (!parts[0].Equals(my, StringComparison.OrdinalIgnoreCase))
            return false;
        if (parts[1].Equals(my, StringComparison.OrdinalIgnoreCase) || parts[1].StartsWith('<'))
            return false;
        if (parts.Length == 2)
            return Ft8MessageBuilder.LooksLikeCall(parts[1]);
        var token = AutoSequencer.ExtractQsoToken(clean);
        return token is Ft8QsoToken.Grid or Ft8QsoToken.Report or Ft8QsoToken.RogerReport;
    }

    static string CleanMessage(string message) =>
        Ft8MessageBuilder.UnwrapHashedTokens(Ft8MessageBuilder.StripDecodeDecorations(message));

    double SlotSeconds() => _timing.SlotSeconds > 0 ? _timing.SlotSeconds : 15;

    static string FormatSnr(double snr)
    {
        int v = (int)Math.Round(snr);
        return v >= 0 ? $"+{v:00}" : $"{v:00}";
    }

    void RefreshMacros()
    {
        string report = string.IsNullOrWhiteSpace(_report) ? "+00" : _report;
        Macros.Clear();
        foreach (TxMacro macro in Ft8MessageBuilder.DefaultMacros)
            Macros.Add(new MacroLine(macro, Ft8MessageBuilder.Build(macro.Template, _settings, _dxCall, report)));
        foreach (CustomMacroEntry custom in Ft8MessageBuilder.DefaultCustomMacros)
        {
            TxMacro macro = Ft8MessageBuilder.ToTxMacro(custom);
            Macros.Add(new MacroLine(macro, Ft8MessageBuilder.Build(macro.Template, _settings, _dxCall, report)));
        }
    }

    void SetTools(string text)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            _tools = text;
            UpdateStatus();
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _tools = text;
            UpdateStatus();
        });
    }

    void UpdateStatus()
    {
        string slot = $"{_timing.Mode}  {_timing.SecondsIntoSlot:00.0}/{_timing.SlotSeconds:0.#}s  {(_timing.IsEvenSlot ? "even" : "odd")}";
        Set(ref _slotLabel, slot, nameof(SlotLabel));
        Set(ref _slotProgress, _timing.Progress, nameof(SlotProgress));
        Set(ref _utcClock, DateTime.UtcNow.ToString("HH:mm:ss", CultureInfo.InvariantCulture), nameof(UtcClock));
        Raise(nameof(FreqText));
        string audio = _audio.IsRunning ? $"Monitoring {_audio.DeviceName}" : "Monitor off";
        string cat = string.IsNullOrWhiteSpace(_catStatus) ? "" : "    " + _catStatus;
        Set(ref _status, audio + cat + "    " + _tools, nameof(Status));
    }

    void SetRxMeter(double level, string text, RxLevelZone zone)
    {
        Set(ref _rxLevel, level, nameof(RxLevel));
        Set(ref _rxLevelText, text, nameof(RxLevelText));
        if (RxLevelFill is not null)
            RxLevelFill.Width = Math.Clamp(level, 0, 1) * 140;
        if (_rxZone == zone) return;
        _rxZone = zone;
        _rxLevelBrush = zone switch
        {
            RxLevelZone.Low => RxLevelBrushes.Low,
            RxLevelZone.Good => RxLevelBrushes.Good,
            RxLevelZone.Hot => RxLevelBrushes.Hot,
            _ => RxLevelBrushes.Off
        };
        Raise(nameof(RxLevelBrush));
    }

    void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Raise(name);
    }

    void Raise([CallerMemberName] string? name = null) =>
        _notify?.Invoke(this, new PropertyChangedEventArgs(name));
}

enum RxLevelZone
{
    Off,
    Low,
    Good,
    Hot
}

static class RxLevelBrushes
{
    public static readonly IBrush Off = Brush("#8FA3BF");
    public static readonly IBrush Low = Brush("#E3B341");
    public static readonly IBrush Good = Brush("#4FCF8A");
    public static readonly IBrush Hot = Brush("#E04F3F");

    static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
}
