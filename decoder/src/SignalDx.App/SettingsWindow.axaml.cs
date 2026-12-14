using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using SignalDx.Cat;
using SignalDx.Models;
using SignalDx.Services;

namespace SignalDx;

public partial class SettingsWindow : Window
{
    static readonly (CatBackend Backend, string Label)[] Backends =
    [
        (CatBackend.HamlibTcp, "Hamlib TCP"),
        (CatBackend.SerialKenwood, "Serial Kenwood"),
        (CatBackend.SerialYaesu, "Serial Yaesu"),
        (CatBackend.HamRadioDeluxe, "Ham Radio Deluxe"),
        (CatBackend.None, "None")
    ];

    static readonly string[] Modes =
    [
        "DATA-U", "PKTUSB", "DIGU", "USB-D", "USB", "LSB", "PKTLSB", "DATA-L", "FM", "AM", "CW"
    ];

    readonly StationSettings _settings;
    readonly CatService _cat;
    List<HamlibModel> _models = [];
    bool _filling;

    public SettingsWindow() : this(new StationSettings(), new CatService())
    {
    }

    public SettingsWindow(StationSettings settings, CatService cat)
    {
        _settings = settings;
        _cat = cat;
        InitializeComponent();
        _cat.StatusChanged += OnCatStatus;
        Closed += (_, _) => _cat.StatusChanged -= OnCatStatus;
        LoadForm();
    }

    void LoadForm()
    {
        _filling = true;
        BackendBox.Items.Clear();
        foreach (var (_, label) in Backends)
            BackendBox.Items.Add(label);
        int backend = Array.FindIndex(Backends, b => b.Backend == _settings.CatBackend);
        BackendBox.SelectedIndex = backend >= 0 ? backend : 0;

        ModeBox.Items.Clear();
        foreach (string mode in Modes)
            ModeBox.Items.Add(mode);
        ModeBox.SelectedItem = Modes.Contains(_settings.HamlibMode) ? _settings.HamlibMode : "DATA-U";

        HostBox.Text = _settings.CatHost;
        PortBox.Text = _settings.CatPort.ToString();
        BaudBox.Text = _settings.CatBaud.ToString();
        SerialBox.Text = string.IsNullOrWhiteSpace(_settings.CatComPort) ? _settings.HamlibDevice : _settings.CatComPort;
        RigctldBox.Text = _settings.HamlibRigctldPath;
        FillLineBox(DtrBox, _settings.CatDtr);
        FillLineBox(RtsBox, _settings.CatRts);
        AutoStartBox.IsChecked = _settings.HamlibAutoStart;
        PttBox.IsChecked = _settings.CatPttEnabled;
        FollowBox.IsChecked = _settings.CatFollowDial;
        _filling = false;

        FillPorts();
        FillModels();
        StatusText.Text = _cat.IsConnected ? $"CAT connected: {_cat.BackendName}" : "CAT not connected";
    }

    static void FillLineBox(ComboBox box, string? current)
    {
        box.Items.Clear();
        box.Items.Add("Low");
        box.Items.Add("High");
        string pick = string.Equals(current, "High", StringComparison.OrdinalIgnoreCase) ? "High" : "Low";
        box.SelectedItem = pick;
    }

    void FillPorts()
    {
        DeviceBox.Items.Clear();
        foreach (CatDevice device in CatDeviceEnumerator.ListDevices())
            DeviceBox.Items.Add(device.Port);
        if (string.IsNullOrWhiteSpace(DevicePath.Text))
            DevicePath.Text = _settings.HamlibDevice;
    }

    void OnDevicePicked(object? sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        if (DeviceBox.SelectedItem is string port)
            DevicePath.Text = port;
    }

    void FillModels()
    {
        string filter = ModelFilter.Text ?? "";
        _models = HamlibCatalog.Filter(filter, _settings.HamlibRigctldPath).ToList();
        int keep = SelectedModelId();
        _filling = true;
        ModelBox.Items.Clear();
        foreach (HamlibModel model in _models)
            ModelBox.Items.Add(model.DisplayName);
        int index = _models.FindIndex(m => m.Id == (keep > 0 ? keep : _settings.HamlibModelId));
        ModelBox.SelectedIndex = index >= 0 ? index : (_models.Count > 0 ? 0 : -1);
        _filling = false;
    }

    int SelectedModelId()
    {
        int index = ModelBox.SelectedIndex;
        if (index < 0 || index >= _models.Count) return _settings.HamlibModelId;
        return _models[index].Id;
    }

    string DeviceText() => (DevicePath.Text ?? "").Trim();

    void ReadIntoSettings()
    {
        int backend = BackendBox.SelectedIndex;
        if (backend >= 0 && backend < Backends.Length)
            _settings.CatBackend = Backends[backend].Backend;

        _settings.HamlibModelId = SelectedModelId();
        if (_settings.HamlibModelId == HrdCatController.ModelId)
            _settings.CatBackend = CatBackend.HamRadioDeluxe;

        string device = DeviceText();
        if (string.IsNullOrWhiteSpace(device))
            device = (SerialBox.Text ?? "").Trim();
        _settings.HamlibDevice = device;
        _settings.CatComPort = device;
        _settings.CatHost = string.IsNullOrWhiteSpace(HostBox.Text) ? "127.0.0.1" : HostBox.Text.Trim();
        if (int.TryParse(PortBox.Text, out int port) && port > 0)
            _settings.CatPort = port;
        if (int.TryParse(BaudBox.Text, out int baud) && baud > 0)
            _settings.CatBaud = baud;
        _settings.HamlibRigctldPath = (RigctldBox.Text ?? "").Trim();
        _settings.CatDtr = DtrBox.SelectedItem as string ?? "Low";
        _settings.CatRts = RtsBox.SelectedItem as string ?? "Low";
        _settings.HamlibMode = ModeBox.SelectedItem as string ?? "DATA-U";
        _settings.HamlibAutoStart = AutoStartBox.IsChecked == true;
        _settings.CatPttEnabled = PttBox.IsChecked == true;
        _settings.CatFollowDial = FollowBox.IsChecked == true;
    }

    void OnModelFilterChanged(object? sender, TextChangedEventArgs e)
    {
        if (_filling) return;
        FillModels();
    }

    void OnRefreshPorts(object? sender, RoutedEventArgs e) => FillPorts();

    void OnFindRigctld(object? sender, RoutedEventArgs e)
    {
        string? path = HamlibPaths.FindRigctld();
        RigctldBox.Text = path ?? "";
        StatusText.Text = path is null ? "rigctld was not found." : path;
    }

    void OnSave(object? sender, RoutedEventArgs e)
    {
        ReadIntoSettings();
        new SettingsStore().Save(_settings);
        StatusText.Text = "Settings saved.";
    }

    void OnClose(object? sender, RoutedEventArgs e) => Close();

    void OnStartRigctld(object? sender, RoutedEventArgs e)
    {
        ReadIntoSettings();
        var result = _cat.StartRigctld(_settings);
        StatusText.Text = result.Message;
    }

    void OnStopRigctld(object? sender, RoutedEventArgs e)
    {
        _cat.StopRigctld();
        StatusText.Text = "rigctld stopped";
    }

    async void OnConnect(object? sender, RoutedEventArgs e)
    {
        ReadIntoSettings();
        new SettingsStore().Save(_settings);
        if (_settings.CatBackend == CatBackend.HamlibTcp && _settings.HamlibAutoStart)
            _cat.StartRigctld(_settings);
        StatusText.Text = "Connecting…";
        await _cat.ApplySettingsAsync(_settings);
    }

    async void OnDisconnect(object? sender, RoutedEventArgs e)
    {
        await _cat.StopAsync();
        StatusText.Text = "CAT disconnected";
    }

    async void OnSetDial(object? sender, RoutedEventArgs e)
    {
        if (!_cat.IsConnected)
        {
            StatusText.Text = "Connect CAT before setting the dial.";
            return;
        }

        await _cat.SetDialMhzAsync(_settings.DialMhz);
        StatusText.Text = $"Dial set to {_settings.DialMhz:0.000} MHz";
    }

    async void OnSetMode(object? sender, RoutedEventArgs e)
    {
        ReadIntoSettings();
        if (!_cat.IsConnected)
        {
            StatusText.Text = "Connect CAT before setting the mode.";
            return;
        }

        await _cat.SetModeAsync(_settings.HamlibMode);
    }

    void OnCatStatus(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => StatusText.Text = message);
            return;
        }

        StatusText.Text = message;
    }
}
