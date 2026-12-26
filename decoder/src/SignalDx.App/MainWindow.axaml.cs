using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using SignalDx.Audio;
using SignalDx.Band;
using SignalDx.Cat;
using SignalDx.Controls;
using SignalDx.Dsp;
using SignalDx.Ft8;
using SignalDx.Geo;
using SignalDx.Logging;
using SignalDx.Models;
using SignalDx.Services;
using SignalDx.Wspr;

namespace SignalDx;

public partial class MainWindow : Window, INotifyPropertyChanged
{
    const int MaxDecodeRows = 300;

    readonly AudioCaptureService _audio = new();
    readonly AudioPlaybackService _playback = new();
    readonly SpectrumAnalyzer _spectrum = new(2048);
    readonly JtdxDecoderService _decoder = new();
    readonly WsprdDecoderService _wsprd = new();
    readonly CallAlertService _callAlert = new("call-alert.wav");
    readonly CallAlertService _wantedAlert = new("wanted-alert.wav");
    readonly WantedStore _wanted = new();
    readonly WorkedCallStore _workedCalls = new();
    readonly QrzLookupClient _qrzLookup = new();
    readonly UpdateCheckService _updates = new();
    readonly WsprNetClient _wsprNet = new();
    readonly QsoLogStore _logStore = new();
    readonly Dictionary<string, DateTime> _wantedAlertedUtc = new(StringComparer.OrdinalIgnoreCase);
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
    string _alcText = "ALC —";
    double _alcLevel;
    string _rfPowerText = "";
    string _qrzInfoText = "";
    string _catStatusText = "";
    string _rigFreqText = "";
    string _rigPttText = "";
    string _wsprScheduleText = "";
    string _updateBadgeText = "Update";
    string _updateUrl = "https://github.com/cjk9cjs-cyber/signal-dx-linux/releases";
    bool _updateAvailable;
    int _qrzLookupSeq;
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
    readonly ExternalLogRouter _external = new();
    bool _signedOff;
    DateTime _lastHeartbeatUtc;
    int _houndCallHz = 1500;
    string _appliedDxMode = DxExpedition.None;
    bool _tuning;
    bool _transmitting;
    bool _holdCq;
    bool _manualTxOverride;
    bool _deferTx;
    bool _wsprTxNextArmed;
    bool _wsprScheduleThisSlot;
    DateTime _lastTxStartUtc = DateTime.MinValue;
    DateTime _lastTxEndUtc = DateTime.MinValue;
    DateTime? _qsoStartUtc;
    bool _qsoLogPrompted;
    bool _logPromptOpen;
    int _tuneGen;
    int _txGen;
    string _phase = "Idle";
    CancellationTokenSource? _tuneCts;

    public ObservableCollection<DecodeRow> BandActivity { get; } = new();
    public ObservableCollection<DecodeRow> RxActivity { get; } = new();
    public ObservableCollection<MacroLine> Macros { get; } = new();
    public ObservableCollection<QsoEntry> Log { get; } = new();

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
        if (_settings.CustomMacros is null)
            _settings.CustomMacros = Ft8MessageBuilder.DefaultCustomMacros.Select(m => new CustomMacroEntry { Label = m.Label, Template = m.Template }).ToList();
        foreach (QsoEntry entry in _logStore.Entries)
            Log.Add(entry);
        _workedCalls.MergeFromLog(_logStore.Entries);
        ThemeService.ApplySaved(_settings.UiTheme);
        InitializeComponent();
        RefreshMacros();
        RefreshWsprFreeText();
        _freeText = Macros.Count > 0 ? Macros[0].Preview : "";
        DataContext = this;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => OnTick();
        Opened += (_, _) => OnOpened();
        Closing += (_, _) =>
        {
            CaptureWindowPlacement();
            CapturePaneLayout();
            SaveSettings();
            ShutdownCat();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            try { _tuneCts?.Cancel(); } catch { /* window is closing */ }
            _txGen++;
            _transmitting = false;
            _cat.FrequencyChanged -= OnRadioFrequency;
            _cat.SnapshotChanged -= OnCatSnapshot;
            _playback.Dispose();
            _decoder.Dispose();
            _wsprd.Dispose();
            _callAlert.Dispose();
            _wantedAlert.Dispose();
            _audio.Dispose();
            _external.Dispose();
            try { _wsprNet.DisposeAsync().AsTask().Wait(1000); } catch { /* window is closing */ }
            ShutdownCat();
        };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => ShutdownCat();
    }

    bool _catShutdown;

    void ShutdownCat()
    {
        try { _cat.StopRigctld(); } catch { /* best-effort kill of the daemon we started */ }
        if (_catShutdown) return;
        _catShutdown = true;
        try { Task.Run(async () => await _cat.DisposeAsync().ConfigureAwait(false)).Wait(2000); }
        catch { /* best-effort shutdown unkey */ }
        try { _cat.StopRigctld(); } catch { /* ensure the child is gone even if dispose timed out */ }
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

    public bool CallAlertEnabled
    {
        get => _settings.CallAlertEnabled;
        set
        {
            _settings.CallAlertEnabled = value;
            Raise();
        }
    }

    public bool WantedAlertEnabled
    {
        get => _settings.WantedAlertEnabled;
        set
        {
            _settings.WantedAlertEnabled = value;
            Raise();
        }
    }

    public bool IgnoreOwnSignal
    {
        get => _settings.IgnoreOwnSignal;
        set
        {
            _settings.IgnoreOwnSignal = value;
            Raise();
        }
    }

    public string QrzInfoText => _qrzInfoText;
    public string RfPowerText => _rfPowerText;
    public string CatStatusText => _catStatusText;
    public string RigFreqText => _rigFreqText;
    public string RigPttText => _rigPttText;
    public string WsprScheduleText => _wsprScheduleText;
    public string UpdateBadgeText => _updateBadgeText;
    public bool UpdateAvailable => _updateAvailable;
    public bool IsWsprMode => IsWspr();
    public bool IsFtDigiMode => !IsWspr();

    public string WsprTxPercentText
    {
        get => Math.Clamp(_settings.WsprTxPercent, 0, 100).ToString(CultureInfo.InvariantCulture);
        set
        {
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pct))
                _settings.WsprTxPercent = Math.Clamp(pct, 0, 100);
            Raise();
            RefreshWsprScheduleText();
        }
    }

    public bool WsprUploadSpots
    {
        get => _settings.WsprUploadSpots;
        set
        {
            _settings.WsprUploadSpots = value;
            Raise();
        }
    }

    public string DxCall
    {
        get => _dxCall;
        set
        {
            string raw = (value ?? "").Trim().ToUpperInvariant();
            string next = raw.Length > 2 && raw[0] == '<' && raw[^1] == '>' && raw != "<...>"
                ? raw[1..^1].Trim()
                : raw;
            string previous = _dxCall;
            if (string.Equals(previous, next, StringComparison.OrdinalIgnoreCase))
            {
                _dxCall = next;
                Raise();
                RefreshMacros();
                return;
            }

            _qsoLogPrompted = false;
            _qsoStartUtc = DateTime.UtcNow;
            _dxCall = next;
            string? preferred = CallGridDatabase.PreferredGrid(next, decodedGrid: null);
            DxGrid = preferred ?? "";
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
            double txRf = _settings.DialMhz + _settings.TxHz / 1_000_000.0;
            double rxRf = _settings.DialMhz + _settings.RxHz / 1_000_000.0;
            return _settings.TxHz == _settings.RxHz
                ? $"{txRf:0.000000} MHz"
                : $"TX {txRf:0.000000}  RX {rxRf:0.000000}";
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
            SyncWaterfallOffsets();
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
            SyncWaterfallOffsets();
        }
    }

    /// <summary>TX audio drive 0–100 (Slider binds as double).</summary>
    public double TxDrivePercent
    {
        get => _settings.TxDrivePercent;
        set
        {
            int v = (int)Math.Round(Math.Clamp(value, 0, 100));
            if (_settings.TxDrivePercent == v) return;
            _settings.TxDrivePercent = v;
            Raise();
            Raise(nameof(TxDriveLabel));
            ApplyDriveLevel(v);
        }
    }

    public string TxDriveLabel => $"Drive {_settings.TxDrivePercent}%";

    public string AlcText => _alcText;

    public double AlcLevel => _alcLevel;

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
        RestoreWindowPlacement();
        TryLoadIcon();
        ThemeService.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeService.Changed -= OnThemeChanged;
        ModeBox.SelectedIndex = _settings.Mode.ToUpperInvariant() switch
        {
            "FT4" => 1,
            "WSPR" or "WSPR2" => 2,
            _ => 0
        };
        LoadDevices();
        FillBands();
        FillWaterfallControls();
        FillWsprPower();
        Waterfall.FrequencyPicked += OnWaterfallFrequencyPicked;
        SyncWaterfallOffsets();
        ApplyWaterfallView();
        _cat.StatusChanged += OnCatStatus;
        _ = Task.Run(FindTools);
        _timing.Tick(DateTime.UtcNow);
        _settings.EnableTx = false;
        _settings.BlockedContinents ??= [];
        _settings.DxExpeditionMode = DxExpedition.Normalize(_settings.DxExpeditionMode);
        _settings.FoxStreamCount = DxExpedition.ClampFoxStreams(
            _settings.FoxStreamCount <= 0 ? DxExpedition.MaxFoxStreams : _settings.FoxStreamCount);
        _uiReady = true;
        Dispatcher.UIThread.Post(RestorePaneLayout, DispatcherPriority.Background);
        if (_settings.DxExpeditionMode != DxExpedition.None)
            SetDxExpeditionMode(_settings.DxExpeditionMode, announce: false);
        ApplyArmButtons();
        _timer.Start();
        UpdateStatus();
        ApplyDriveToAlcMeter();
        _cat.FrequencyChanged += OnRadioFrequency;
        _cat.SnapshotChanged += OnCatSnapshot;
        _external.StatusChanged += OnCatStatus;
        _external.ReplyReceived += OnUdpReply;
        _external.Configure(_settings);
        _wsprNet.StatusChanged += OnCatStatus;
        _wsprNet.Configure(_settings);
        _ = ReadRadioBandAsync();
        if (_settings.CheckForUpdatesOnStartup)
            _ = CheckForUpdatesAsync(announce: false);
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

    void OnCatSnapshot(RigSnapshot snap)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnCatSnapshot(snap));
            return;
        }

        if (snap.FrequencyHz is long hz && hz > 0)
            _rigFreqText = $"{hz / 1_000_000d:0.000000} MHz";
        _rigPttText = snap.Ptt is true ? "PTT TX" : snap.Ptt is false ? "PTT RX" : "";
        _catStatusText = _cat.IsConnected ? "CAT" : "";
        if (snap.RfPower is double rf)
            _rfPowerText = $"RF {rf * 100:0}%";
        Raise(nameof(RigFreqText));
        Raise(nameof(RigPttText));
        Raise(nameof(CatStatusText));
        Raise(nameof(RfPowerText));

        if (snap.Alc is double alc)
        {
            _alcLevel = Math.Clamp(alc, 0, 1);
            _alcText = $"ALC {_alcLevel * 100:0}%";
            Raise(nameof(AlcLevel));
            Raise(nameof(AlcText));
            return;
        }

        ApplyDriveToAlcMeter();
    }

    void ApplyDriveLevel(int percent)
    {
        float gain = Math.Clamp(percent / 100f, 0f, 1f);
        _playback.Gain = gain;
        ApplyDriveToAlcMeter();
        if (_cat.IsConnected)
            _ = _cat.SetAudioDriveAsync(gain);
    }

    void ApplyDriveToAlcMeter()
    {
        _alcLevel = Math.Clamp(_settings.TxDrivePercent / 100.0, 0, 1);
        _alcText = $"DRV {_settings.TxDrivePercent}%";
        Raise(nameof(AlcLevel));
        Raise(nameof(AlcText));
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
        string wspr = NameOf(WsprdPaths.Find());
        string rig = NameOf(HamlibPaths.FindRigctld());
        string text = $"jtdxjt9: {jt9}    ft8code: {ft8}    wsprd: {wspr}    rigctld: {rig}";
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
        Raise(nameof(IsWsprMode));
        Raise(nameof(IsFtDigiMode));
        if (IsWspr())
        {
            RefreshWsprFreeText();
            ScheduleNextWsprSlot(announce: false);
        }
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
        PaletteBox.Items.Clear();
        foreach (string name in SignalDx.Controls.WaterfallPalette.Names)
            PaletteBox.Items.Add(name);
        int pal = Array.IndexOf(SignalDx.Controls.WaterfallPalette.Names.ToArray(),
            string.IsNullOrWhiteSpace(_settings.WaterfallPalette) ? "Classic" : _settings.WaterfallPalette);
        PaletteBox.SelectedIndex = pal >= 0 ? pal : 0;
        SpectrumBox.IsChecked = _settings.ShowSpectrumPlot;
        SpectrumModeBox.Items.Clear();
        SpectrumModeBox.Items.Add("Current");
        SpectrumModeBox.Items.Add("Cumulative");
        SpectrumModeBox.Items.Add("Linear Avg");
        SpectrumModeBox.SelectedItem = _settings.SpectrumPlotMode is "Cumulative" or "Linear Avg"
            ? _settings.SpectrumPlotMode
            : "Current";
        FillIntCombo(SpectrumSmoothBox, 1, 9, Math.Clamp(_settings.SpectrumPlotSmooth <= 0 ? 1 : _settings.SpectrumPlotSmooth, 1, 9));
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
        Waterfall.PaletteName = string.IsNullOrWhiteSpace(_settings.WaterfallPalette) ? "Classic" : _settings.WaterfallPalette;
        Waterfall.ShowSpectrum = _settings.ShowSpectrumPlot;
        Waterfall.SpectrumMode = _settings.SpectrumPlotMode switch
        {
            "Cumulative" => SpectrumTrace.Cumulative,
            "Linear Avg" => SpectrumTrace.LinearAverage,
            _ => SpectrumTrace.Current
        };
        Waterfall.SpectrumSmooth = Math.Clamp(_settings.SpectrumPlotSmooth <= 0 ? 1 : _settings.SpectrumPlotSmooth, 1, 9);
        Waterfall.ShowCallSigns = _settings.WaterfallCallSigns;
        Waterfall.SetModeDisplay(_settings.Mode);
        SyncWaterfallOffsets();
    }

    void SyncWaterfallOffsets()
    {
        Waterfall.RxHz = _settings.RxHz;
        Waterfall.TxHz = _settings.TxHz;
        Waterfall.LockTxToRx = _settings.LockTxToRx;
    }

    void OnWaterfallFrequencyPicked(object? sender, SignalDx.Controls.FrequencyPickEventArgs e)
    {
        int hz = e.Hz;
        if (!IsWspr())
            hz = Math.Clamp(hz, 200, 3000);

        if (e.SetRx)
        {
            _settings.RxHz = hz;
            Raise(nameof(RxHzText));
            Raise(nameof(FreqText));
        }

        if (e.SetTx || _settings.LockTxToRx)
            SetTxHz(hz);

        SyncWaterfallOffsets();
        if (e.Dragging)
            return;

        SetTools(_settings.LockTxToRx || (e.SetRx && e.SetTx)
            ? $"Waterfall select {hz} Hz (Rx+Tx)"
            : e.SetTx
                ? $"Waterfall TX {hz} Hz"
                : $"Waterfall RX {hz} Hz");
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

    void OnWaterfallPalette(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        if (PaletteBox.SelectedItem is not string name) return;
        _settings.WaterfallPalette = name;
        Waterfall.PaletteName = name;
    }

    void OnWaterfallSpectrum(object? sender, RoutedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        _settings.ShowSpectrumPlot = SpectrumBox.IsChecked == true;
        Waterfall.ShowSpectrum = _settings.ShowSpectrumPlot;
    }

    void OnSpectrumMode(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        if (SpectrumModeBox.SelectedItem is not string mode) return;
        _settings.SpectrumPlotMode = mode;
        ApplyWaterfallView();
    }

    void OnSpectrumSmooth(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady || _fillingBands) return;
        if (SpectrumSmoothBox.SelectedItem is int smooth)
            _settings.SpectrumPlotSmooth = smooth;
        ApplyWaterfallView();
    }

    void OnDialCommitted(object? sender, RoutedEventArgs e)
    {
        if (!_uiReady) return;
        _ = PushDialAsync();
    }

    void OnDialKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        DialText = DialBox.Text ?? DialText;
        _ = PushDialAsync();
        e.Handled = true;
    }

    void OnSettingsClick(object? sender, RoutedEventArgs e)
    {
        if (_settingsWindow is { IsVisible: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(_settings, _cat, Log);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            LoadDevices();
            Raise(nameof(LockTxToRx));
            Raise(nameof(CallAlertEnabled));
            Raise(nameof(WantedAlertEnabled));
            Raise(nameof(IgnoreOwnSignal));
            Raise(nameof(WsprUploadSpots));
            Raise(nameof(Band));
            SyncDxExpeditionFromSettings();
            _external.Configure(_settings);
            FillWaterfallControls();
            ApplyWaterfallView();
            ThemeService.ApplySaved(_settings.UiTheme);
            RefreshDecodeRowColors();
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

        if (IsWspr())
        {
            RefreshWsprFreeText();
            ScheduleNextWsprSlot(announce: true);
            if (TryStartTxNow()) return;
            SetTools($"WSPR TX armed → {FreeText} @ {_settings.TxHz} Hz");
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
            _signedOff = false;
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

            _lastTxStartUtc = DateTime.UtcNow;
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
        _lastTxEndUtc = DateTime.UtcNow;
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
        SyncWaterfallOffsets();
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
            PromptLogQso($"{logCall} sent 73 — review QSO");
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
        _lastTxStartUtc = DateTime.UtcNow;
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
        ContinentMap.IsBlocked(_settings.BlockedContinents, hit.Country) ||
        (_settings.IgnoreOwnSignal &&
         !string.IsNullOrWhiteSpace(_settings.MyCall) &&
         string.Equals(hit.DxCall?.Trim(), _settings.MyCall.Trim(), StringComparison.OrdinalIgnoreCase));

    void OnMacroClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: MacroLine line }) return;
        if (IsWspr())
        {
            RefreshWsprFreeText();
            SetTools($"WSPR beacon → {FreeText}");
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
            _signedOff = false;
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
            bool ourSlot = _settings.EnableTx && !_transmitting && !_tuning &&
                           (IsWspr() ? ShouldTransmitWsprThisSlot() : _settings.TxEven == _timing.IsEvenSlot);
            if (_audio.IsRunning)
            {
                if (ourSlot && (_settings.AutoSequence || IsWspr()))
                    _deferTx = true;
                _ = DecodePreviousSlotAsync();
            }

            if (ourSlot && !_deferTx)
                TryStartTxNow();
            if (IsWspr())
                ScheduleNextWsprSlot(announce: false);
        }

        PushExternalStatus();
        UpdateStatus();
    }

    void PushExternalStatus()
    {
        if (!_settings.UdpLogEnabled) return;
        if ((DateTime.UtcNow - _lastHeartbeatUtc).TotalSeconds >= 15)
        {
            _lastHeartbeatUtc = DateTime.UtcNow;
            _external.Heartbeat(_settings);
        }

        if (!_settings.UdpStatusDecodeEnabled) return;
        _external.ReportStatus(new WsjtxStatus(
            DialHz: (ulong)Math.Max(0, Math.Round(_settings.DialMhz * 1_000_000d)),
            Mode: _settings.Mode,
            DxCall: _dxCall,
            Report: _report,
            TxMode: _settings.Mode,
            TxEnabled: _settings.EnableTx,
            Transmitting: _transmitting,
            Decoding: _audio.IsRunning,
            RxDf: (uint)Math.Max(0, _settings.RxHz),
            TxDf: (uint)Math.Max(0, _settings.TxHz),
            DeCall: _settings.MyCall,
            DeGrid: _settings.MyGrid,
            DxGrid: _dxGrid,
            TrPeriod: _settings.Mode.Equals("FT4", StringComparison.OrdinalIgnoreCase) ? 7u
                : IsWspr() ? 120u : 15u,
            Config: "Signal DX",
            TxMessage: _freeText), _settings);
    }

    void OnUdpReply(WsjtxReply reply)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnUdpReply(reply));
            return;
        }

        DecodeRow? row = BandActivity.FirstOrDefault(r =>
            r.Hit.Hz == (int)reply.Hz &&
            string.Equals(r.Hit.Message, reply.Message, StringComparison.Ordinal));
        if (row is not null)
        {
            AnswerStation(row.Hit);
            return;
        }

        var parsed = Ft8MessageBuilder.Parse(reply.Message);
        if (string.IsNullOrWhiteSpace(parsed.DxCall))
        {
            SetTools($"Reply from companion app had no callsign: {reply.Message}");
            return;
        }

        var (country, state) = StationLocation.FromCallAndGrid(parsed.DxCall, parsed.DxGrid);
        AnswerStation(new DecodeHit
        {
            Utc = DateTime.UtcNow,
            Mode = reply.Mode switch { "~" => "FT8", "+" => "FT4", _ => _settings.Mode },
            Hz = (int)reply.Hz,
            SnrDb = reply.Snr,
            Dt = reply.Dt,
            Message = reply.Message,
            DxCall = parsed.DxCall,
            DxGrid = parsed.DxGrid,
            Country = country,
            State = state,
            IsCq = parsed.IsCq,
            IsNew = true
        });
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
        if (!_settings.EnableTx || _transmitting || _tuning) return false;
        _timing.Tick(DateTime.UtcNow);
        if (IsWspr())
        {
            if (!ShouldTransmitWsprThisSlot()) return false;
            _ = TransmitWsprAsync();
            return true;
        }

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
        _lastTxStartUtc = DateTime.UtcNow;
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

            if (gen == _txGen && IsSeventyThreeSignOff(message))
            {
                _signedOff = true;
                PromptLogQso("73 sent — review QSO");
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
        _lastTxEndUtc = DateTime.UtcNow;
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

        if (_settings.IgnoreOwnSignal && OverlapsOwnTx(slotUtc, slotSec))
        {
            SetTools("Skipped decode — we transmitted in that slot.");
            FinishDeferredTx(false);
            return;
        }

        if (_timing.IsWspr)
        {
            await DecodeWsprSlotAsync(seq, slotUtc, slotSec);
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

                PrepareHits(hits);
                AddHits(hits);
                _external.ReportDecodes(hits, _settings);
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
            if (!string.IsNullOrWhiteSpace(hits[i].DxCall))
                Waterfall.AddCallSign(hits[i].DxCall!, hits[i].Hz, hits[i].Utc, WaterfallToneFor(hits[i]));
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
            ApplySelectedDecode(hit);
            return;
        }

        if (_tuning)
        {
            SetTools("Tune is running. Stop it before answering.");
            return;
        }

        if (HashedCallHint.IsUnresolved(hit))
        {
            string? resolved = HashedCallHint.ResolveForTx(hit, BandActivity.Select(r => r.Hit), _settings.MyCall, DxCall);
            if (string.IsNullOrWhiteSpace(resolved))
            {
                SetTools(HashedCallStatus(hit));
                return;
            }

            hit = new DecodeHit
            {
                Utc = hit.Utc,
                Mode = hit.Mode,
                Hz = hit.Hz,
                SnrDb = hit.SnrDb,
                Dt = hit.Dt,
                Message = hit.Message,
                DxCall = resolved,
                DxGrid = hit.DxGrid,
                Country = hit.Country,
                State = hit.State,
                IsNew = hit.IsNew,
                IsCq = hit.IsCq,
                DistanceMiles = hit.DistanceMiles,
                IsToMe = hit.IsToMe,
                IsWorking = hit.IsWorking,
                IsPreviouslyWorked = hit.IsPreviouslyWorked,
                IsWanted = hit.IsWanted,
                IsUnverified = hit.IsUnverified
            };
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
        string? preferred = CallGridDatabase.PreferredGrid(call, hit.DxGrid);
        if (!string.IsNullOrWhiteSpace(preferred))
            DxGrid = preferred;
        else if (!string.IsNullOrWhiteSpace(hit.DxGrid))
            DxGrid = hit.DxGrid;
        _settings.RxHz = hit.Hz;
        Raise(nameof(RxHzText));
        Raise(nameof(FreqText));
        SyncWaterfallOffsets();
        _holdCq = false;
        _manualTxOverride = false;
        _signedOff = false;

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
        if (IsFromWorkingStation(hit) &&
            token is Ft8QsoToken.SeventyThree or Ft8QsoToken.Rr73 &&
            AutoSequencer.FarewellAlreadySent(_seq.Phase, _signedOff) &&
            _seq.Phase is not (QsoPhase.Sent73 or QsoPhase.SendingSeventyThree))
        {
            _seq.MarkComplete();
            _settings.EnableTx = false;
            ApplyArmButtons();
            _holdCq = false;
            _deferTx = false;
            SetPhase("Complete");
            SetTools($"QSO complete with {_seq.DxCall}");
            return true;
        }

        if (IsFromWorkingStation(hit) &&
            token is Ft8QsoToken.SeventyThree or Ft8QsoToken.Rr73)
        {
            if (_seq.Phase is QsoPhase.Sent73 or QsoPhase.SendingSeventyThree)
            {
                if (!_seq.TryAdvanceFromDecode(hit.Message, _settings))
                    _seq.MarkComplete();
                _settings.EnableTx = false;
                ApplyArmButtons();
                _holdCq = false;
                SetPhase("Complete");
                SetTools($"QSO complete with {_seq.DxCall}");
                return true;
            }

            if (DxExpedition.IsHound(_settings) && token is Ft8QsoToken.Rr73)
            {
                if (!_seq.TryAdvanceFromDecode(hit.Message, _settings))
                    _seq.SetManualPhase(QsoPhase.SendingSeventyThree, DxCall, DxGrid, Report);
                RestoreHoundCallFrequency();
                ApplySeq(hit, $"{_seq.DxCall} RR73 → Tx {_seq.NextTxMessage(_settings)}");
                PromptLogQso($"{_seq.DxCall} sent RR73 — review QSO");
                return true;
            }

            if (token is Ft8QsoToken.SeventyThree ||
                (token is Ft8QsoToken.Rr73 &&
                 (_seq.Phase is QsoPhase.SentReport or QsoPhase.SentRogerReport or QsoPhase.CallingDx)))
            {
                if (string.IsNullOrWhiteSpace(_seq.DxCall))
                    _seq.StartWorking(
                        string.IsNullOrWhiteSpace(DxCall) ? hit.DxCall ?? "" : DxCall,
                        DxGrid, Report, forceRestart: true);
                _seq.QueueRr73(
                    string.IsNullOrWhiteSpace(_seq.DxCall) ? DxCall : null,
                    DxGrid, Report);
                ApplySeq(hit, $"{_seq.DxCall} sent 73 → Tx4 {_seq.NextTxMessage(_settings)}");
                PromptLogQso($"{_seq.DxCall} sent 73 — review QSO");
                return true;
            }

            if (token is Ft8QsoToken.Rr73)
            {
                _seq.MarkComplete();
                _settings.EnableTx = false;
                ApplyArmButtons();
                _holdCq = false;
                SetPhase("Complete");
                SetTools($"QSO complete with {_seq.DxCall}");
                PromptLogQso($"{_seq.DxCall} sent RR73 — review QSO");
                return true;
            }
        }

        if ((_holdCq || _seq.Phase == QsoPhase.CallingCq) && !IsMidQso())
        {
            _signedOff = false;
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
                PromptLogQso("QSO complete");
                return true;
            }

            TxEven = !SlotTiming.IsEvenPeriodAt(hit.Utc, SlotSeconds());
            ApplyHoundFrequencies(hit);
            ApplySeq(hit, $"{_seq.DxCall} → {_seq.Phase}: {_seq.NextTxMessage(_settings)}");
            if (_seq.Phase == QsoPhase.SendingSeventyThree && DxExpedition.IsHound(_settings))
                PromptLogQso("Fox sent RR73 — review QSO");
            return true;
        }

        if (!IsMidQso() && _seq.Phase is QsoPhase.Idle or QsoPhase.Complete && LooksLikeIncomingCall(hit))
        {
            _signedOff = false;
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
        SyncWaterfallOffsets();
        string? next = _seq.NextTxMessage(_settings);
        if (!string.IsNullOrWhiteSpace(next))
            FreeText = next;
        SetPhase(_seq.Phase.ToString());
        _settings.EnableTx = true;
        ApplyArmButtons();
        SetTools(status ?? "");
    }

    static bool IsSeventyThreeSignOff(string message)
    {
        var parts = message.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 &&
               (parts[^1].Equals("73", StringComparison.OrdinalIgnoreCase) ||
                parts[^1].Equals("RR73", StringComparison.OrdinalIgnoreCase));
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
        foreach (CustomMacroEntry custom in _settings.CustomMacros ?? [])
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

    bool OverlapsOwnTx(DateTime slotStartUtc, double slotSec)
    {
        if (_lastTxStartUtc == DateTime.MinValue) return false;
        DateTime slotEnd = slotStartUtc.AddSeconds(slotSec);
        DateTime txEnd = _transmitting || _tuning || _lastTxEndUtc < _lastTxStartUtc ? DateTime.UtcNow : _lastTxEndUtc;
        DateTime from = _lastTxStartUtc > slotStartUtc ? _lastTxStartUtc : slotStartUtc;
        DateTime to = txEnd < slotEnd ? txEnd : slotEnd;
        return (to - from).TotalSeconds >= 1.0;
    }

    void PrepareHits(IReadOnlyList<DecodeHit> hits)
    {
        bool callAlert = false;
        bool wantedAlert = false;
        string? wantedReason = null;
        foreach (DecodeHit hit in hits)
        {
            MarkWorkingFlags(hit);
            hit.IsWanted = _wanted.Match(hit) is not null;
            if (hit.IsToMe)
                callAlert = true;
            if (TryWantedAlert(hit, out string reason))
            {
                wantedAlert = true;
                wantedReason = $"{hit.DxCall} ({reason})";
            }
        }

        if (callAlert && _settings.CallAlertEnabled)
            _callAlert.Play(_settings.CallAlertSoundPath);
        if (wantedAlert)
        {
            _wantedAlert.Play(_settings.WantedAlertSoundPath);
            if (!string.IsNullOrWhiteSpace(wantedReason))
                SetTools($"Wanted → {wantedReason}");
        }
    }

    void MarkWorkingFlags(DecodeHit hit)
    {
        hit.IsPreviouslyWorked = _workedCalls.Contains(hit.DxCall);
        string work = ActiveQsoCall();
        hit.IsWorking = work.Length > 0 &&
            !string.IsNullOrWhiteSpace(hit.DxCall) &&
            hit.DxCall.Trim().Equals(work, StringComparison.OrdinalIgnoreCase);
    }

    string ActiveQsoCall() =>
        !string.IsNullOrWhiteSpace(_seq.DxCall) &&
        _seq.Phase is QsoPhase.CallingDx or QsoPhase.SentReport or QsoPhase.SentRogerReport
            or QsoPhase.Sent73 or QsoPhase.SendingSeventyThree
            ? _seq.DxCall.Trim()
            : "";

    bool TryWantedAlert(DecodeHit hit, out string reason)
    {
        reason = "";
        if (!_settings.WantedAlertEnabled) return false;
        if (_settings.WantedAlertCqOnly && !hit.IsCq) return false;
        string? match = _wanted.Match(hit);
        if (match is null) return false;

        string key = $"{hit.DxCall}|{match}";
        var now = DateTime.UtcNow;
        if (_wantedAlertedUtc.TryGetValue(key, out var last) && (now - last).TotalMinutes < 3)
            return false;
        _wantedAlertedUtc[key] = now;
        if (_wantedAlertedUtc.Count > 200)
        {
            foreach (var stale in _wantedAlertedUtc.Where(kv => (now - kv.Value).TotalMinutes > 10).Select(kv => kv.Key).ToList())
                _wantedAlertedUtc.Remove(stale);
        }

        reason = match;
        return true;
    }

    static CallSignTone WaterfallToneFor(DecodeHit hit) =>
        hit.IsWanted ? CallSignTone.Wanted
        : hit.IsToMe || hit.IsWorking ? CallSignTone.Active
        : CallSignTone.Normal;

    async Task DecodeWsprSlotAsync(int seq, DateTime slotUtc, double slotSec)
    {
        if (WsprdPaths.Find() is null)
        {
            SetTools("wsprd was not found. Install WSJT-X or use the bundled Tools/WSJT copy.");
            FinishDeferredTx(false);
            return;
        }

        if (_wsprd.IsBusy)
        {
            SetTools("Still decoding the previous WSPR slot.");
            FinishDeferredTx(false);
            return;
        }

        float[] audio = _audio.CopyRecent(slotSec + 0.4);
        double gotSec = audio.Length / (double)AudioCaptureService.SampleRate;
        if (audio.Length < AudioCaptureService.SampleRate * 20)
        {
            SetTools($"Only {gotSec:0.0}s buffered. Leave Monitor running through a full WSPR period.");
            FinishDeferredTx(false);
            return;
        }

        SetTools($"WSPR decoding {gotSec:0.0}s…");
        try
        {
            var hits = await _wsprd.DecodeSlotAsync(audio, _settings, slotUtc).ConfigureAwait(false);
            if (seq != _decodeSeq) return;
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (seq != _decodeSeq) return;
                PrepareHits(hits);
                AddHits(hits);
                _wsprNet.Enqueue(hits, _settings);
                _tools = hits.Count == 0
                    ? "WSPR — no spots. Check the input level and device."
                    : $"{hits.Count} WSPR spot{(hits.Count == 1 ? "" : "s")} from {slotUtc:HH:mm:ss}.";
                UpdateStatus();
                FinishDeferredTx(false);
            });
        }
        catch (Exception ex)
        {
            if (seq != _decodeSeq) return;
            SetTools("WSPR decode failed: " + ex.Message);
            FinishDeferredTx(false);
        }
    }

    void OnDecodeSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        DecodeRow? row = (sender as ListBox)?.SelectedItem as DecodeRow;
        if (row is null) return;
        ApplySelectedDecode(row.Hit);
    }

    void ApplySelectedDecode(DecodeHit hit)
    {
        _settings.RxHz = hit.Hz;
        if (_settings.LockTxToRx)
            SetTxHz(hit.Hz);
        Raise(nameof(RxHzText));
        Raise(nameof(FreqText));
        SyncWaterfallOffsets();
        Report = FormatSnr(hit.SnrDb);

        if (HashedCallHint.IsUnresolved(hit))
        {
            string? resolved = HashedCallHint.ResolveForTx(hit, BandActivity.Select(r => r.Hit), _settings.MyCall, DxCall);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                DxCall = resolved;
                var (_, hashedGrid, _) = Ft8MessageBuilder.Parse(hit.Message);
                string? fromDecode = !string.IsNullOrWhiteSpace(hashedGrid) ? hashedGrid : hit.DxGrid;
                if (!string.IsNullOrWhiteSpace(fromDecode))
                    DxGrid = CallGridDatabase.PreferredGrid(resolved, fromDecode) ?? fromDecode!;
                _qsoStartUtc = DateTime.UtcNow;
                _qsoLogPrompted = false;
                SetTools($"Hashed decode → {resolved} @ {hit.Hz} Hz");
                if (_settings.QrzLookupOnSelect)
                    _ = LookupQrzAsync(resolved, openBrowser: false);
                return;
            }

            SetTools(HashedCallStatus(hit));
            return;
        }

        var (txCall, txGrid, _) = Ft8MessageBuilder.Parse(hit.Message);
        string? call = !string.IsNullOrWhiteSpace(txCall) ? txCall : hit.DxCall;
        if (!string.IsNullOrWhiteSpace(call) &&
            !call.Equals(_settings.MyCall, StringComparison.OrdinalIgnoreCase))
        {
            DxCall = call;
            string? fromDecode = !string.IsNullOrWhiteSpace(txGrid) ? txGrid : hit.DxGrid;
            if (!string.IsNullOrWhiteSpace(fromDecode))
                DxGrid = CallGridDatabase.PreferredGrid(call, fromDecode) ?? fromDecode!;
            else if (string.IsNullOrWhiteSpace(DxGrid))
            {
                string? stored = CallGridDatabase.Lookup(call);
                if (!string.IsNullOrWhiteSpace(stored))
                    DxGrid = stored!;
            }
        }
        else
        {
            string? grid = !string.IsNullOrWhiteSpace(txGrid) ? txGrid : hit.DxGrid;
            if (!string.IsNullOrWhiteSpace(grid))
                DxGrid = grid!;
        }

        _qsoStartUtc = DateTime.UtcNow;
        _qsoLogPrompted = false;
        if (_settings.QrzLookupOnSelect && !string.IsNullOrWhiteSpace(DxCall))
            _ = LookupQrzAsync(DxCall, openBrowser: false);
    }

    void OnBlockDecode(object? sender, RoutedEventArgs e)
    {
        DecodeRow? row = BandList.SelectedItem as DecodeRow ?? RxList.SelectedItem as DecodeRow;
        string? call = row?.Hit.DxCall;
        if (string.IsNullOrWhiteSpace(call))
        {
            SetTools("Select a decode with a callsign to block.");
            return;
        }

        _settings.BlockedCalls ??= [];
        if (!_settings.BlockedCalls.Any(c => c.Equals(call, StringComparison.OrdinalIgnoreCase)))
            _settings.BlockedCalls.Add(call.Trim().ToUpperInvariant());
        SaveSettings();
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
        SetTools($"Blocked {call}");
    }

    void OnResetSeq(object? sender, RoutedEventArgs e)
    {
        _seq.Reset();
        _holdCq = false;
        _manualTxOverride = false;
        _signedOff = false;
        _settings.EnableTx = false;
        ApplyArmButtons();
        SetPhase("Idle");
        SetTools("QSO sequence reset.");
    }

    void OnQrzClick(object? sender, RoutedEventArgs e)
    {
        string? call = ResolveQrzCall();
        if (string.IsNullOrWhiteSpace(call))
        {
            SetTools("Select a decode or set DX call for QRZ");
            return;
        }

        if (string.IsNullOrWhiteSpace(DxCall))
            DxCall = call;
        OpenExternal(QrzLookupClient.BrowserUrl(call));
        SetTools($"QRZ → {call}");
        _ = LookupQrzAsync(call, openBrowser: false);
    }

    string? ResolveQrzCall()
    {
        if (RxList.SelectedItem is DecodeRow rx && !string.IsNullOrWhiteSpace(rx.Hit.DxCall))
            return rx.Hit.DxCall;
        if (BandList.SelectedItem is DecodeRow band && !string.IsNullOrWhiteSpace(band.Hit.DxCall))
            return band.Hit.DxCall;
        return string.IsNullOrWhiteSpace(DxCall) ? null : DxCall;
    }

    async Task LookupQrzAsync(string? callsign, bool openBrowser)
    {
        string call = QrzLookupClient.NormalizeCall(callsign);
        if (string.IsNullOrEmpty(call))
        {
            _qrzInfoText = "";
            Raise(nameof(QrzInfoText));
            return;
        }

        if (openBrowser)
            OpenExternal(QrzLookupClient.BrowserUrl(call));

        int seq = ++_qrzLookupSeq;
        _qrzInfoText = $"QRZ… {call}";
        Raise(nameof(QrzInfoText));
        var (ok, info, msg) = await _qrzLookup.LookupAsync(call, _settings.QrzUsername, _settings.QrzPassword);
        if (seq != _qrzLookupSeq) return;

        if (ok && info is not null)
        {
            _qrzInfoText = info.Summary;
            if (_settings.QrzFillGrid && string.IsNullOrWhiteSpace(DxGrid) && !string.IsNullOrWhiteSpace(info.Grid))
                DxGrid = info.Grid!;
            SetTools($"QRZ: {info.Summary}");
        }
        else
        {
            _qrzInfoText = string.IsNullOrWhiteSpace(msg) ? $"QRZ: {call}" : msg;
            if (msg.Contains("username/password", StringComparison.OrdinalIgnoreCase))
                SetTools("Set QRZ username/password in Settings → External Connections for call lookup");
        }

        Raise(nameof(QrzInfoText));
    }

    void OnHowtoClick(object? sender, RoutedEventArgs e)
    {
        string pdf = Path.Combine(AppContext.BaseDirectory, "Assets", "SignalDx-HOWTO.pdf");
        if (File.Exists(pdf))
        {
            OpenExternal(pdf);
            SetTools("Opened how-to guide");
            return;
        }

        string local = Path.Combine(AppContext.BaseDirectory, "Assets", "HOWTO.md");
        if (File.Exists(local))
        {
            OpenExternal(local);
            SetTools("Opened how-to guide");
            return;
        }

        OpenExternal("https://github.com/cjk9cjs-cyber/signal-dx-linux");
        SetTools("Opened Signal DX Linux on GitHub");
    }

    void OnExportAdif(object? sender, RoutedEventArgs e)
    {
        string dir = ExportPaths.Ensure(_settings.ExportFolder);
        string path = Path.Combine(dir, $"signal-dx-full-log-{DateTime.Now:yyyyMMdd-HHmmss}.adi");
        AdifExporter.WriteAll(path, Log);
        SetTools($"Exported {Log.Count} QSO(s) as ADIF → {path}");
    }

    async void OnAddQso(object? sender, RoutedEventArgs e)
    {
        EnsureManualLogFields();
        if (string.IsNullOrWhiteSpace(DxCall))
        {
            SetTools("Add QSO needs a DX call — select an RX decode or type DX Call first.");
            return;
        }

        await PromptLogQsoAsync("Add QSO (manual)", force: true);
    }

    void PromptLogQso(string reason, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(DxCall)) return;
        if (!force)
        {
            if (_qsoLogPrompted || _logPromptOpen) return;
            _qsoLogPrompted = true;
        }

        Dispatcher.UIThread.Post(() => _ = PromptLogQsoAsync(reason, force));
    }

    async Task PromptLogQsoAsync(string reason, bool force = false)
    {
        if (_logPromptOpen || string.IsNullOrWhiteSpace(DxCall)) return;
        if (!force && !_qsoLogPrompted)
            _qsoLogPrompted = true;
        _logPromptOpen = true;
        try
        {
            var entry = BuildQsoDraft();
            var win = new LogQsoWindow(entry) { Title = $"Log QSO — {entry.DxCall}" };
            SetTools(reason);
            bool ok = await win.ShowDialog<bool>(this);
            if (ok)
                await CommitQsoAsync(win.Entry);
            else
            {
                SetTools($"Skipped log for {entry.DxCall}");
                FinishQsoSession();
            }
        }
        finally
        {
            _logPromptOpen = false;
        }
    }

    QsoEntry BuildQsoDraft()
    {
        string dxCall = DxCall.Trim().ToUpperInvariant();
        string dxGrid = (CallGridDatabase.PreferredGrid(dxCall, DxGrid) ?? DxGrid ?? "")
            .Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(dxGrid) &&
            !string.Equals(dxGrid, DxGrid, StringComparison.OrdinalIgnoreCase))
            DxGrid = dxGrid;

        string comment = "";
        if (Maidenhead.DistanceMiles(MyGrid, dxGrid) is double mi)
            comment = $"Distance: {Math.Round(mi)} mi";

        bool seqIsThisDx = _seq.DxCall.Equals(dxCall, StringComparison.OrdinalIgnoreCase);
        return new QsoEntry
        {
            UtcStart = _qsoStartUtc ?? DateTime.UtcNow.AddSeconds(-30),
            UtcEnd = DateTime.UtcNow,
            Mode = _settings.Mode,
            Band = _settings.Band,
            DialMhz = _settings.DialMhz,
            MyCall = MyCall,
            MyGrid = MyGrid,
            DxCall = dxCall,
            DxGrid = dxGrid,
            SentRst = seqIsThisDx ? _seq.SentReport : "",
            RcvdRst = seqIsThisDx ? _seq.RcvdReport : "",
            Comment = comment
        };
    }

    void EnsureManualLogFields()
    {
        string? call = ResolveManualLogCall();
        if (string.IsNullOrWhiteSpace(call)) return;
        if (string.IsNullOrWhiteSpace(DxCall))
            DxCall = call;

        if (string.IsNullOrWhiteSpace(DxGrid))
        {
            string? fromDecode = null;
            if (RxList.SelectedItem is DecodeRow selected)
            {
                var (_, grid, _) = Ft8MessageBuilder.Parse(selected.Hit.Message);
                fromDecode = !string.IsNullOrWhiteSpace(grid) ? grid : selected.Hit.DxGrid;
            }

            if (string.IsNullOrWhiteSpace(fromDecode) &&
                !string.IsNullOrWhiteSpace(_seq.DxGrid) &&
                _seq.DxCall.Equals(DxCall, StringComparison.OrdinalIgnoreCase))
                fromDecode = _seq.DxGrid;

            string? preferred = CallGridDatabase.PreferredGrid(DxCall, fromDecode);
            if (!string.IsNullOrWhiteSpace(preferred))
                DxGrid = preferred!;
            else if (!string.IsNullOrWhiteSpace(fromDecode))
                DxGrid = fromDecode!;
        }

        _qsoStartUtc ??= DateTime.UtcNow.AddMinutes(-2);
    }

    string? ResolveManualLogCall()
    {
        if (!string.IsNullOrWhiteSpace(DxCall))
            return DxCall.Trim();
        if (!string.IsNullOrWhiteSpace(_seq.DxCall))
            return _seq.DxCall.Trim();
        if (RxList.SelectedItem is DecodeRow selected)
        {
            var (call, _, _) = Ft8MessageBuilder.Parse(selected.Hit.Message);
            if (!string.IsNullOrWhiteSpace(call)) return call;
            if (!string.IsNullOrWhiteSpace(selected.Hit.DxCall))
                return selected.Hit.DxCall.Trim();
        }

        foreach (DecodeRow row in RxActivity)
        {
            if (!row.Hit.IsToMe) continue;
            var (call, _, _) = Ft8MessageBuilder.Parse(row.Hit.Message);
            if (!string.IsNullOrWhiteSpace(call) &&
                !call.Equals(MyCall, StringComparison.OrdinalIgnoreCase))
                return call;
            if (!string.IsNullOrWhiteSpace(row.Hit.DxCall) &&
                !row.Hit.DxCall.Equals(MyCall, StringComparison.OrdinalIgnoreCase))
                return row.Hit.DxCall.Trim();
        }

        return null;
    }

    async Task CommitQsoAsync(QsoEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.DxCall)) return;
        entry.DxCall = entry.DxCall.Trim().ToUpperInvariant();
        entry.DxGrid = entry.DxGrid?.Trim().ToUpperInvariant() ?? "";
        entry.MyCall = entry.MyCall?.Trim().ToUpperInvariant() ?? MyCall;
        entry.MyGrid = entry.MyGrid?.Trim().ToUpperInvariant() ?? MyGrid;
        entry.UtcEnd ??= DateTime.UtcNow;

        _logStore.Add(entry);
        Log.Insert(0, entry);
        _workedCalls.Add(entry.DxCall);
        RefreshWorkedFlagsInActivity();
        await _external.PublishAsync(entry, _settings);
        FinishQsoSession();
        SetTools($"Logged {entry.DxCall}");
    }

    void RefreshWorkedFlagsInActivity()
    {
        for (int i = 0; i < BandActivity.Count; i++)
        {
            BandActivity[i].Hit.IsPreviouslyWorked = _workedCalls.Contains(BandActivity[i].Hit.DxCall);
            BandActivity[i] = DecodeRow.From(BandActivity[i].Hit);
        }

        for (int i = 0; i < RxActivity.Count; i++)
        {
            RxActivity[i].Hit.IsPreviouslyWorked = _workedCalls.Contains(RxActivity[i].Hit.DxCall);
            RxActivity[i] = DecodeRow.From(RxActivity[i].Hit);
        }
    }

    void FinishQsoSession()
    {
        _qsoStartUtc = null;
        if (_seq.Phase is QsoPhase.Complete or QsoPhase.Sent73 or QsoPhase.SendingSeventyThree)
        {
            _seq.Reset();
            SetPhase("Idle");
        }
    }

    string HashedCallStatus(DecodeHit hit)
    {
        var suggestions = HashedCallHint.Suggest(hit, BandActivity.Select(r => r.Hit), MyCall);
        string where = $"Hashed station on {hit.Hz} Hz — full call not decoded yet.";
        return suggestions.Count == 0
            ? $"{where} Type the callsign into DX Call, then double-click to TX."
            : $"{where} Recently heard here: {string.Join(", ", suggestions)}. Type / confirm DX Call, then double-click to TX.";
    }

    void CaptureWindowPlacement()
    {
        _settings.WindowLeft = Position.X;
        _settings.WindowTop = Position.Y;
        _settings.WindowWidth = Width;
        _settings.WindowHeight = Height;
        _settings.WindowMaximized = WindowState == WindowState.Maximized;
    }

    void RestoreWindowPlacement()
    {
        if (_settings.WindowWidth >= 400 && _settings.WindowHeight >= 300)
        {
            Width = _settings.WindowWidth;
            Height = _settings.WindowHeight;
        }

        if (_settings.WindowLeft is double left && _settings.WindowTop is double top)
            Position = new PixelPoint((int)left, (int)top);

        if (_settings.WindowMaximized)
            WindowState = WindowState.Maximized;
    }

    void CapturePaneLayout()
    {
        if (ActivityLayoutGrid.Children.Count < 5) return;

        double waterfall = WaterfallPane.Bounds.Height;
        double activity = ActivityLayoutGrid.Bounds.Height;
        double vSum = waterfall + activity;
        double band = ActivityLayoutGrid.Children[0].Bounds.Width;
        double rx = ActivityLayoutGrid.Children[2].Bounds.Width;
        double macros = ActivityLayoutGrid.Children[4].Bounds.Width;
        double hSum = band + rx + macros;
        if (vSum < 40 || hSum < 40) return;

        _settings.LayoutWaterfallShare = waterfall / vSum;
        _settings.LayoutActivityShare = activity / vSum;
        _settings.LayoutLogShare = 0;
        _settings.LayoutBandShare = band / hSum;
        _settings.LayoutRxShare = rx / hSum;
        _settings.LayoutMacroShare = macros / hSum;
    }

    void RestorePaneLayout()
    {
        double waterfall = _settings.LayoutWaterfallShare;
        double activity = _settings.LayoutActivityShare + Math.Max(0, _settings.LayoutLogShare);
        double band = _settings.LayoutBandShare;
        double rx = _settings.LayoutRxShare;
        double macros = _settings.LayoutMacroShare;
        bool verticalOk = waterfall > 0.02 && activity > 0.02 &&
                          Math.Abs(waterfall + activity - 1.0) < 0.25;
        bool horizontalOk = band > 0.02 && rx > 0.02 && macros > 0.02 &&
                            Math.Abs(band + rx + macros - 1.0) < 0.25;
        if (!verticalOk || !horizontalOk) return;

        MainLayoutGrid.RowDefinitions[2].Height = new GridLength(waterfall, GridUnitType.Star);
        MainLayoutGrid.RowDefinitions[4].Height = new GridLength(activity, GridUnitType.Star);
        ActivityLayoutGrid.ColumnDefinitions[0].Width = new GridLength(band, GridUnitType.Star);
        ActivityLayoutGrid.ColumnDefinitions[2].Width = new GridLength(rx, GridUnitType.Star);
        ActivityLayoutGrid.ColumnDefinitions[4].Width = new GridLength(macros, GridUnitType.Star);
    }

    void OnThemeChanged()
    {
        Dispatcher.UIThread.Post(RefreshDecodeRowColors);
    }

    void RefreshDecodeRowColors()
    {
        for (int i = 0; i < BandActivity.Count; i++)
            BandActivity[i] = DecodeRow.From(BandActivity[i].Hit);
        for (int i = 0; i < RxActivity.Count; i++)
            RxActivity[i] = DecodeRow.From(RxActivity[i].Hit);
    }

    async void OnUpdateClick(object? sender, RoutedEventArgs e) =>
        await DownloadLinuxUpdateAsync();

    async Task DownloadLinuxUpdateAsync()
    {
        if (_transmitting || _tuning)
        {
            SetTools("Finish or Halt TX before installing an update.");
            return;
        }

        var result = await _updates.CheckLatestAsync("3.4.3");
        if (!result.Ok || result.Release is null)
        {
            SetTools(result.Message);
            OpenExternal(_updateUrl);
            return;
        }

        if (!result.UpdateAvailable)
        {
            SetTools(result.Message);
            return;
        }

        var release = result.Release;
        if (string.IsNullOrWhiteSpace(release.InstallerUrl))
        {
            OpenExternal(string.IsNullOrWhiteSpace(release.HtmlUrl) ? _updateUrl : release.HtmlUrl);
            SetTools($"Opened Signal DX {UpdateCheckService.FormatVersion(release.Version)} release page");
            return;
        }

        try
        {
            SetTools($"Downloading Signal DX {UpdateCheckService.FormatVersion(release.Version)}…");
            string zipPath = await _updates.DownloadInstallerAsync(release);
            SetTools($"Verified {Path.GetFileName(zipPath)} → {zipPath}");
            OpenExternal(Path.GetDirectoryName(zipPath) ?? zipPath);
        }
        catch (Exception ex)
        {
            SetTools("Update failed: " + ex.Message);
            OpenExternal(string.IsNullOrWhiteSpace(release.HtmlUrl) ? _updateUrl : release.HtmlUrl);
        }
    }

    async Task CheckForUpdatesAsync(bool announce)
    {
        var result = await _updates.CheckLatestAsync("3.4.3");
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (result.Ok && result.UpdateAvailable && result.Release is not null)
            {
                _updateAvailable = true;
                _updateBadgeText = $"Update {result.Release.Version}";
                _updateUrl = string.IsNullOrWhiteSpace(result.Release.HtmlUrl)
                    ? "https://github.com/cjk9cjs-cyber/signal-dx-linux/releases"
                    : result.Release.HtmlUrl;
                Raise(nameof(UpdateAvailable));
                Raise(nameof(UpdateBadgeText));
                if (announce)
                    SetTools($"Update available: {result.Release.Name}");
            }
            else if (announce)
            {
                SetTools(result.Message);
            }
        });
    }

    void OnResetMacros(object? sender, RoutedEventArgs e)
    {
        _manualTxOverride = false;
        string? next = _seq.NextTxMessage(_settings);
        if (!string.IsNullOrWhiteSpace(next))
        {
            FreeText = next;
            SetPhase(_seq.Phase.ToString());
            SetTools($"TX macros reset → {FreeText}");
            return;
        }

        if (!string.IsNullOrWhiteSpace(DxCall))
        {
            FreeText = Ft8MessageBuilder.Build("{dxcall} {mycall} {mygrid}", _settings, DxCall, Report);
            SetTools($"TX macros reset → {FreeText}");
            return;
        }

        FreeText = BuildCqMessage();
        SetTools($"TX macros reset → {FreeText}");
    }

    void OnApplyManualDx(object? sender, RoutedEventArgs e)
    {
        string call = (DxCall ?? "").Trim().ToUpperInvariant();
        string grid = (DxGrid ?? "").Trim().ToUpperInvariant();
        DxCall = call;
        DxGrid = grid;
        if (string.IsNullOrWhiteSpace(call))
        {
            SetTools("Enter a DX callsign for macros");
            return;
        }

        _holdCq = false;
        _manualTxOverride = false;
        _signedOff = false;
        _seq.StartWorking(call, grid, Report, forceRestart: true);
        SetPhase(_seq.Phase.ToString());
        FreeText = _seq.NextTxMessage(_settings) ??
                   Ft8MessageBuilder.Build("{dxcall} {mycall} {mygrid}", _settings, call, Report);
        RefreshMacros();
        SetTools($"Manual DX → {call}  ({FreeText})");
    }

    void OnAddCustomMacro(object? sender, RoutedEventArgs e)
    {
        string label = (CustomMacroLabel.Text ?? "").Trim();
        string template = (CustomMacroTemplate.Text ?? "").Trim();
        if (string.IsNullOrWhiteSpace(template))
        {
            SetTools("Custom macro needs a template (e.g. CQ DX {mycall} {mygrid})");
            return;
        }

        if (string.IsNullOrWhiteSpace(label))
        {
            label = template
                .Replace("{mycall}", "", StringComparison.OrdinalIgnoreCase)
                .Replace("{mygrid}", "", StringComparison.OrdinalIgnoreCase)
                .Replace("{dxcall}", "", StringComparison.OrdinalIgnoreCase)
                .Replace("{snr}", "", StringComparison.OrdinalIgnoreCase)
                .Trim();
            if (string.IsNullOrWhiteSpace(label)) label = "Custom";
        }

        _settings.CustomMacros ??= [];
        _settings.CustomMacros.Add(new CustomMacroEntry
        {
            Label = label.ToUpperInvariant(),
            Template = template
        });
        RefreshMacros();
        SaveSettings();
        CustomMacroLabel.Text = "CQ DX";
        CustomMacroTemplate.Text = "CQ DX {mycall} {mygrid}";
        SetTools($"Custom macro added → {label}");
    }

    void OnRemoveCustomMacro(object? sender, RoutedEventArgs e)
    {
        MacroLine? line = (sender as MenuItem)?.DataContext as MacroLine;
        if (line is null &&
            (sender as MenuItem)?.Parent is ContextMenu { PlacementTarget: Button { DataContext: MacroLine fromMenu } })
            line = fromMenu;
        if (line is null || !line.IsCustom || string.IsNullOrWhiteSpace(line.CustomId))
        {
            SetTools("Right-click a custom macro to remove it.");
            return;
        }

        _settings.CustomMacros?.RemoveAll(m => m.Id == line.CustomId);
        RefreshMacros();
        SaveSettings();
        CustomMacroLabel.Text = line.Label;
        CustomMacroTemplate.Text = line.Macro.Template;
        SetTools($"Removed custom macro → {line.Label}");
    }

    void FillWsprPower()
    {
        WsprPowerBox.Items.Clear();
        foreach (int dbm in WsprEncoder.ValidPowerDbm)
            WsprPowerBox.Items.Add(WsprEncoder.FormatPowerLabel(dbm));
        int snap = WsprEncoder.SnapPower(_settings.WsprPowerDbm);
        int index = Array.IndexOf(WsprEncoder.ValidPowerDbm, snap);
        WsprPowerBox.SelectedIndex = index >= 0 ? index : 0;
    }

    void OnWsprPowerChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_uiReady) return;
        int index = WsprPowerBox.SelectedIndex;
        if (index < 0 || index >= WsprEncoder.ValidPowerDbm.Length) return;
        _settings.WsprPowerDbm = WsprEncoder.ValidPowerDbm[index];
        RefreshWsprFreeText();
    }

    void OnWsprTxNext(object? sender, RoutedEventArgs e)
    {
        if (!IsWspr()) return;
        RefreshWsprFreeText();
        _settings.EnableTx = true;
        ApplyArmButtons();
        _wsprTxNextArmed = true;
        RefreshWsprScheduleText();
        SetTools($"WSPR Tx next armed → {FreeText} @ {_settings.TxHz} Hz");
        if (!_transmitting)
            TryStartTxNow();
    }

    void RefreshWsprFreeText()
    {
        if (!IsWspr()) return;
        string grid = _settings.MyGrid.Trim().ToUpperInvariant();
        if (grid.Length > 4) grid = grid[..4];
        FreeText = WsprEncoder.FormatMessage(_settings.MyCall, grid, _settings.WsprPowerDbm);
    }

    void ScheduleNextWsprSlot(bool announce)
    {
        int pct = Math.Clamp(_settings.WsprTxPercent, 0, 100);
        if (pct <= 0) _wsprScheduleThisSlot = false;
        else if (pct >= 100) _wsprScheduleThisSlot = true;
        else _wsprScheduleThisSlot = Random.Shared.Next(100) < pct;
        RefreshWsprScheduleText();
        if (announce && IsWspr())
        {
            SetTools(_wsprScheduleThisSlot
                ? $"WSPR next slot: TX scheduled (Tx%={pct})"
                : $"WSPR next slot: RX only (Tx%={pct})");
        }
    }

    void RefreshWsprScheduleText()
    {
        if (!IsWspr())
        {
            _wsprScheduleText = "";
            Raise(nameof(WsprScheduleText));
            return;
        }

        var bits = new List<string>();
        if (_wsprTxNextArmed) bits.Add("Tx next");
        bits.Add(_wsprScheduleThisSlot ? "next=TX" : "next=RX");
        bits.Add($"Tx%{_settings.WsprTxPercent}");
        _wsprScheduleText = string.Join(" · ", bits);
        Raise(nameof(WsprScheduleText));
    }

    bool ShouldTransmitWsprThisSlot()
    {
        if (!_settings.EnableTx || _transmitting) return false;
        if (_wsprTxNextArmed) return true;
        if (_settings.WsprTxPercent <= 0) return false;
        if (_settings.WsprTxPercent >= 100) return true;
        return _wsprScheduleThisSlot;
    }

    async Task TransmitWsprAsync()
    {
        if (_transmitting || _tuning || !_settings.EnableTx || !IsWspr()) return;
        RefreshWsprFreeText();
        double remaining = Math.Max(0, _timing.SlotSeconds - _timing.SecondsIntoSlot - 0.05);
        if (remaining < WsprEncoder.SignalDurationSec)
        {
            SetTools("WSPR TX skipped — too late in this 2-minute slot.");
            return;
        }

        int gen = ++_txGen;
        _transmitting = true;
        _lastTxStartUtc = DateTime.UtcNow;
        SetPhase("TX");
        try
        {
            string grid = _settings.MyGrid.Trim().ToUpperInvariant();
            if (grid.Length > 4) grid = grid[..4];
            int hz = Math.Clamp(_settings.TxHz, 1400, 1600);
            float drive = (float)Math.Clamp(_settings.TxDrivePercent / 100.0, 0, 1);
            float[] audio = await Task.Run(() =>
                WsprToneGenerator.Generate(_settings.MyCall, grid, _settings.WsprPowerDbm, hz, drive01: 1.0));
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

            _wsprTxNextArmed = false;
            RefreshWsprScheduleText();
            SetTools($"WSPR TX: {FreeText} @ {hz} Hz → {_playback.DeviceName}.{catNote}");
            var end = DateTime.UtcNow.AddSeconds(WsprEncoder.LeadInSec + WsprEncoder.SignalDurationSec + 0.2);
            while (_transmitting && gen == _txGen && DateTime.UtcNow < end)
                await Task.Delay(40);
        }
        catch (Exception ex)
        {
            if (gen == _txGen)
                SetTools("WSPR TX failed: " + ex.Message);
        }
        finally
        {
            if (gen == _txGen)
                await StopTxAsync(null);
        }
    }

    static void OpenExternal(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("xdg-open", path) { UseShellExecute = false });
            }
            catch
            {
                // Operator can open the URL by hand.
            }
        }
    }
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
