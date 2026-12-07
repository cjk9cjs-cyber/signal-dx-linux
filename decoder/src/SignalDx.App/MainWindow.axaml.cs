using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Threading;
using SignalDx.Audio;
using SignalDx.Cat;
using SignalDx.Dsp;
using SignalDx.Ft8;
using SignalDx.Models;
using SignalDx.Services;

namespace SignalDx;

public partial class MainWindow : Window
{
    const int MaxDecodeRows = 300;

    readonly AudioCaptureService _audio = new();
    readonly SpectrumAnalyzer _spectrum = new(2048);
    readonly JtdxDecoderService _decoder = new();
    readonly SlotTiming _timing = new();
    readonly DispatcherTimer _timer;
    readonly StationSettings _settings;
    IReadOnlyList<AudioInput> _inputs = [];
    string _tools = "Looking for jtdxjt9, ft8code, and rigctld…";
    int _decodeSeq;
    bool _uiReady;

    public ObservableCollection<DecodeRow> Decodes { get; } = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;
        _settings = new SettingsStore().Load();
        if (string.IsNullOrWhiteSpace(_settings.Mode))
            _settings.Mode = "FT8";
        _timing.SetMode(_settings.Mode);
        _uiReady = true;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _timer.Tick += (_, _) => OnTick();
        Opened += (_, _) => OnOpened();
        Closed += (_, _) =>
        {
            _timer.Stop();
            _decoder.Dispose();
            _audio.Dispose();
        };
    }

    void OnOpened()
    {
        TryLoadIcon();
        ModeBox.SelectedIndex = _settings.Mode.Equals("FT4", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        LoadDevices();
        _ = Task.Run(FindTools);
        _timing.Tick(DateTime.UtcNow);
        _timer.Start();
        UpdateStatus();
    }

    void TryLoadIcon()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Assets", "SignalDx.png");
            if (File.Exists(path))
                Icon = new WindowIcon(path);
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

        int selected = 0;
        for (int i = 0; i < _inputs.Count; i++)
        {
            if (!_inputs[i].IsDefault) continue;
            selected = i;
            break;
        }

        DeviceBox.SelectedIndex = selected;
        MonitorButton.IsEnabled = true;
    }

    void FindTools()
    {
        if (string.IsNullOrWhiteSpace(_settings.JtdxJt9Path))
            _settings.JtdxJt9Path = JtdxPaths.FindJt9() ?? "";

        string jt9 = NameOf(string.IsNullOrWhiteSpace(_settings.JtdxJt9Path) ? null : _settings.JtdxJt9Path);
        string ft8 = NameOf(Ft8CodePaths.FindFt8Code());
        string rig = NameOf(HamlibPaths.FindRigctld());
        string text = $"jtdxjt9: {jt9}    ft8code: {ft8}    rigctld: {rig}";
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
        if (!_uiReady) return;
        string mode = ModeBox.SelectedIndex == 1 ? "FT4" : "FT8";
        _settings.Mode = mode;
        _timing.SetMode(mode);
        UpdateStatus();
    }

    void OnMonitorClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_audio.IsRunning)
        {
            _audio.Stop();
            MonitorButton.Content = "Monitor";
            UpdateStatus();
            return;
        }

        int index = DeviceBox.SelectedIndex;
        if (index < 0 || index >= _inputs.Count) return;

        try
        {
            _audio.Start(_inputs[index].Index);
            MonitorButton.Content = "Stop";
        }
        catch (Exception ex)
        {
            _tools = "Audio: " + ex.Message;
        }

        UpdateStatus();
    }

    void OnTick()
    {
        _timing.Tick(DateTime.UtcNow);
        PaintWaterfall();
        if (_timing.JustRolled && _audio.IsRunning)
            _ = DecodePreviousSlotAsync();
        UpdateStatus();
    }

    void PaintWaterfall()
    {
        if (!_audio.IsRunning) return;
        float[] samples = _audio.CopyRecent(2048.0 / AudioCaptureService.SampleRate);
        if (samples.Length < 256) return;
        _spectrum.Analyze(samples);
        Waterfall.Push(_spectrum.MagnitudesDb);
    }

    async Task DecodePreviousSlotAsync()
    {
        int seq = ++_decodeSeq;
        double slotSec = _timing.SlotSeconds > 0 ? _timing.SlotSeconds : 15;
        DateTime slotUtc = _timing.UtcNow.AddSeconds(-slotSec);

        if (!_decoder.IsAvailable(_settings.JtdxJt9Path))
        {
            SetTools("jtdxjt9 was not found. Install JTDX and leave jtdxjt9 on PATH.");
            return;
        }

        if (_decoder.IsBusy)
        {
            SetTools("Still decoding the previous slot.");
            return;
        }

        float[] audio = _audio.CopyRecent(slotSec + 0.4);
        double gotSec = audio.Length / (double)AudioCaptureService.SampleRate;
        if (audio.Length < AudioCaptureService.SampleRate * 5)
        {
            SetTools($"Only {gotSec:0.0}s buffered. Leave Monitor running through a full {_settings.Mode} period.");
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
                AddHits(hits);
                _tools = hits.Count == 0
                    ? $"{_settings.Mode} — no decodes. Check the input level and device."
                    : $"{hits.Count} decode{(hits.Count == 1 ? "" : "s")} from {slotUtc:HH:mm:ss}.";
                UpdateStatus();
            });
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("busy", StringComparison.OrdinalIgnoreCase))
        {
            SetTools("Still decoding the previous slot.");
        }
        catch (OperationCanceledException)
        {
            // Window closed while jtdxjt9 was running.
        }
        catch (Exception ex)
        {
            if (seq != _decodeSeq) return;
            SetTools("Decode failed: " + ex.Message);
        }
    }

    void AddHits(IReadOnlyList<DecodeHit> hits)
    {
        for (int i = hits.Count - 1; i >= 0; i--)
            Decodes.Insert(0, DecodeRow.From(hits[i]));

        while (Decodes.Count > MaxDecodeRows)
            Decodes.RemoveAt(Decodes.Count - 1);

        EmptyDecodes.IsVisible = Decodes.Count == 0;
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
        SlotText.Text = slot;
        string audio = _audio.IsRunning
            ? $"Monitoring {_audio.DeviceName}"
            : "Monitor off";
        StatusText.Text = audio + "    " + _tools;
    }
}
