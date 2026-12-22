using System.Diagnostics;
using System.Reflection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using SignalDx.Audio;
using SignalDx.Cat;
using SignalDx.Ft8;
using SignalDx.Geo;
using SignalDx.Logging;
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

    static readonly string[] Palettes = ["Classic", "Amber", "Ice", "Green", "Magenta", "Gray", "Heat"];

    readonly StationSettings _settings;
    readonly CatService _cat;
    readonly WantedStore _wantedStore = new();
    List<HamlibModel> _models = [];
    List<AudioInput> _inputs = [];
    List<AudioInput> _outputs = [];
    List<WantedEntry> _wanted = [];
    bool _filling;
    bool _loaded;

    public SettingsWindow() : this(new StationSettings(), new CatService())
    {
    }

    public SettingsWindow(StationSettings settings, CatService cat)
    {
        _settings = settings;
        _cat = cat;
        InitializeComponent();
        _cat.StatusChanged += OnCatStatus;
        Closing += (_, _) =>
        {
            if (!_loaded) return;
            Persist();
            _cat.StatusChanged -= OnCatStatus;
        };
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
        HrdPortBox.Text = _settings.HrdPort.ToString();
        FillLineBox(DtrBox, _settings.CatDtr);
        FillLineBox(RtsBox, _settings.CatRts);
        AutoStartBox.IsChecked = _settings.HamlibAutoStart;
        PttBox.IsChecked = _settings.CatPttEnabled;
        FollowBox.IsChecked = _settings.CatFollowDial;

        UdpEnabled.IsChecked = _settings.UdpLogEnabled;
        UdpHost.Text = _settings.UdpLogHost;
        UdpPort.Text = _settings.UdpLogPort.ToString();
        UdpStatus.IsChecked = _settings.UdpStatusDecodeEnabled;
        UdpReply.IsChecked = _settings.UdpReplyEnabled;
        UdpReplyPort.Text = _settings.UdpReplyPort.ToString();
        UdpCompanion.IsChecked = _settings.UdpCompanionEnabled;
        UdpCompanionPort.Text = _settings.UdpCompanionPort.ToString();
        PskEnabled.IsChecked = _settings.PskReporterEnabled;
        PskAntenna.Text = _settings.PskReporterAntenna;
        WsprUpload.IsChecked = _settings.WsprUploadSpots;
        ExportFolder.Text = _settings.ExportFolder;
        AdifEnabled.IsChecked = _settings.AdifAppendEnabled;
        AdifPath.Text = _settings.AdifPath;
        ClubLogEnabled.IsChecked = _settings.ClubLogEnabled;
        ClubLogToken.Text = _settings.ClubLogApiToken;
        QrzEnabled.IsChecked = _settings.QrzEnabled;
        QrzKey.Text = _settings.QrzApiKey;
        QrzLookup.IsChecked = _settings.QrzLookupOnSelect;
        QrzFillGrid.IsChecked = _settings.QrzFillGrid;
        QrzUser.Text = _settings.QrzUsername;
        QrzPassword.Text = _settings.QrzPassword;
        LotwEnabled.IsChecked = _settings.LotwEnabled;
        LotwPath.Text = _settings.LotwTqslPath;
        LotwLocation.Text = _settings.LotwStationLocation;

        JtdxBox.Text = _settings.JtdxJt9Path;
        DepthBox.Text = _settings.JtdxDecodeDepth.ToString();
        IgnoreOwn.IsChecked = _settings.IgnoreOwnSignal;
        DxExpeditionBox.Items.Clear();
        DxExpeditionBox.Items.Add(DxExpedition.None);
        DxExpeditionBox.Items.Add(DxExpedition.Hound);
        DxExpeditionBox.Items.Add(DxExpedition.Fox);
        DxExpeditionBox.SelectedItem = DxExpedition.Normalize(_settings.DxExpeditionMode);
        HoundFreqBox.IsChecked = _settings.HoundTxFrequencyControl;
        FoxStreamsBox.Text = DxExpedition.ClampFoxStreams(
            _settings.FoxStreamCount <= 0 ? DxExpedition.MaxFoxStreams : _settings.FoxStreamCount).ToString();
        DecoderStatus.Text = string.IsNullOrWhiteSpace(_settings.JtdxJt9Path)
            ? "Using the bundled Tools/JTDX/jtdxjt9."
            : _settings.JtdxJt9Path;

        PaletteBox.Items.Clear();
        foreach (string name in Palettes)
            PaletteBox.Items.Add(name);
        SelectName(PaletteBox, string.IsNullOrWhiteSpace(_settings.WaterfallPalette) ? "Classic" : _settings.WaterfallPalette);
        LockTxBox.IsChecked = _settings.LockTxToRx;
        CallSignsBox.IsChecked = _settings.WaterfallCallSigns;
        CallAlertBox.IsChecked = _settings.CallAlertEnabled;
        CallAlertPath.Text = _settings.CallAlertSoundPath;

        WantedAlertBox.IsChecked = _settings.WantedAlertEnabled;
        WantedCqBox.IsChecked = _settings.WantedAlertCqOnly;
        WantedSound.Text = _settings.WantedAlertSoundPath;
        WantedKindBox.Items.Clear();
        WantedKindBox.Items.Add("Call");
        WantedKindBox.Items.Add("State");
        WantedKindBox.Items.Add("Country");
        WantedKindBox.SelectedIndex = 0;
        WantedPath.Text = "Saved to " + _wantedStore.FilePath;

        UpdateCheck.IsChecked = _settings.CheckForUpdatesOnStartup;
        _settings.BlockedContinents ??= [];
        ContinentNa.IsChecked = ContinentOn("NA");
        ContinentSa.IsChecked = ContinentOn("SA");
        ContinentEu.IsChecked = ContinentOn("EU");
        ContinentAf.IsChecked = ContinentOn("AF");
        ContinentAs.IsChecked = ContinentOn("AS");
        ContinentOc.IsChecked = ContinentOn("OC");
        ContinentAn.IsChecked = ContinentOn("AN");
        VersionText.Text = VersionLabel();
        BackupFolder.Text = "Live data folder: " + SettingsBackupService.DataDir;
        _filling = false;

        FillPorts();
        FillModels();
        FillAudio();
        FillWanted();
        FillBlocked();
        StatusText.Text = _cat.IsConnected ? $"CAT connected: {_cat.BackendName}" : "CAT not connected";
        _loaded = true;
    }

    static string VersionLabel()
    {
        var info = Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(info)) return "3.3.0-linux";
        int plus = info.IndexOf('+');
        return plus > 0 ? info[..plus] : info;
    }

    static void FillLineBox(ComboBox box, string? current)
    {
        box.Items.Clear();
        box.Items.Add("Low");
        box.Items.Add("High");
        string pick = string.Equals(current, "High", StringComparison.OrdinalIgnoreCase) ? "High" : "Low";
        box.SelectedItem = pick;
    }

    static void SelectName(ComboBox box, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            box.SelectedIndex = box.ItemCount > 0 ? 0 : -1;
            return;
        }

        for (int i = 0; i < box.ItemCount; i++)
        {
            if (box.Items[i] is string item && string.Equals(item, name, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedIndex = i;
                return;
            }
        }

        box.SelectedIndex = box.ItemCount > 0 ? 0 : -1;
    }

    void FillAudio()
    {
        _filling = true;
        _inputs = [];
        _outputs = [];
        InputBox.Items.Clear();
        OutputBox.Items.Clear();
        try
        {
            _inputs = AudioCaptureService.ListDevices().ToList();
            foreach (AudioInput input in _inputs)
                InputBox.Items.Add(input.Name);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Audio input: " + ex.Message;
        }

        try
        {
            _outputs = AudioCaptureService.ListPlayback().ToList();
            foreach (AudioInput output in _outputs)
                OutputBox.Items.Add(output.Name);
        }
        catch (Exception ex)
        {
            StatusText.Text = "Audio output: " + ex.Message;
        }

        SelectName(InputBox, _settings.InputDeviceName);
        SelectName(OutputBox, _settings.OutputDeviceName);
        _filling = false;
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
        _settings.CatPort = ReadInt(PortBox.Text, _settings.CatPort, 1, 65535);
        _settings.CatBaud = ReadInt(BaudBox.Text, _settings.CatBaud, 1, 1000000);
        _settings.HrdPort = ReadInt(HrdPortBox.Text, _settings.HrdPort, 1, 65535);
        _settings.HamlibRigctldPath = (RigctldBox.Text ?? "").Trim();
        _settings.CatDtr = DtrBox.SelectedItem as string ?? "Low";
        _settings.CatRts = RtsBox.SelectedItem as string ?? "Low";
        _settings.HamlibMode = ModeBox.SelectedItem as string ?? "DATA-U";
        _settings.HamlibAutoStart = AutoStartBox.IsChecked == true;
        _settings.CatPttEnabled = PttBox.IsChecked == true;
        _settings.CatFollowDial = FollowBox.IsChecked == true;

        if (InputBox.SelectedIndex >= 0 && InputBox.SelectedIndex < _inputs.Count)
        {
            _settings.InputDeviceIndex = _inputs[InputBox.SelectedIndex].Index;
            _settings.InputDeviceName = _inputs[InputBox.SelectedIndex].Name;
        }

        if (OutputBox.SelectedIndex >= 0 && OutputBox.SelectedIndex < _outputs.Count)
        {
            _settings.OutputDeviceIndex = _outputs[OutputBox.SelectedIndex].Index;
            _settings.OutputDeviceName = _outputs[OutputBox.SelectedIndex].Name;
        }

        _settings.UdpLogEnabled = UdpEnabled.IsChecked == true;
        _settings.UdpLogHost = string.IsNullOrWhiteSpace(UdpHost.Text) ? "127.0.0.1" : UdpHost.Text.Trim();
        _settings.UdpLogPort = ReadInt(UdpPort.Text, _settings.UdpLogPort, 1, 65535);
        _settings.UdpStatusDecodeEnabled = UdpStatus.IsChecked == true;
        _settings.UdpReplyEnabled = UdpReply.IsChecked == true;
        _settings.UdpReplyPort = ReadInt(UdpReplyPort.Text, _settings.UdpReplyPort, 1, 65535);
        _settings.UdpCompanionEnabled = UdpCompanion.IsChecked == true;
        _settings.UdpCompanionPort = ReadInt(UdpCompanionPort.Text, _settings.UdpCompanionPort, 1, 65535);
        _settings.PskReporterEnabled = PskEnabled.IsChecked == true;
        _settings.PskReporterAntenna = (PskAntenna.Text ?? "").Trim();
        _settings.WsprUploadSpots = WsprUpload.IsChecked == true;
        _settings.ExportFolder = (ExportFolder.Text ?? "").Trim();
        _settings.AdifAppendEnabled = AdifEnabled.IsChecked == true;
        _settings.AdifPath = (AdifPath.Text ?? "").Trim();
        _settings.ClubLogEnabled = ClubLogEnabled.IsChecked == true;
        _settings.ClubLogApiToken = ClubLogToken.Text ?? "";
        _settings.QrzEnabled = QrzEnabled.IsChecked == true;
        _settings.QrzApiKey = QrzKey.Text ?? "";
        _settings.QrzLookupOnSelect = QrzLookup.IsChecked == true;
        _settings.QrzFillGrid = QrzFillGrid.IsChecked == true;
        _settings.QrzUsername = (QrzUser.Text ?? "").Trim();
        _settings.QrzPassword = QrzPassword.Text ?? "";
        _settings.LotwEnabled = LotwEnabled.IsChecked == true;
        _settings.LotwTqslPath = (LotwPath.Text ?? "").Trim();
        _settings.LotwStationLocation = (LotwLocation.Text ?? "").Trim();

        _settings.JtdxJt9Path = (JtdxBox.Text ?? "").Trim();
        _settings.JtdxDecodeDepth = ReadInt(DepthBox.Text, _settings.JtdxDecodeDepth, 1, 3);
        _settings.IgnoreOwnSignal = IgnoreOwn.IsChecked == true;
        _settings.DxExpeditionMode = DxExpedition.Normalize(DxExpeditionBox.SelectedItem as string);
        _settings.HoundTxFrequencyControl = HoundFreqBox.IsChecked == true;
        _settings.FoxStreamCount = DxExpedition.ClampFoxStreams(ReadInt(FoxStreamsBox.Text, _settings.FoxStreamCount, 1, 5));

        _settings.WaterfallPalette = PaletteBox.SelectedItem as string ?? "Classic";
        _settings.LockTxToRx = LockTxBox.IsChecked == true;
        _settings.WaterfallCallSigns = CallSignsBox.IsChecked == true;
        _settings.CallAlertEnabled = CallAlertBox.IsChecked == true;
        _settings.CallAlertSoundPath = (CallAlertPath.Text ?? "").Trim();
        _settings.WantedAlertEnabled = WantedAlertBox.IsChecked == true;
        _settings.WantedAlertCqOnly = WantedCqBox.IsChecked == true;
        _settings.WantedAlertSoundPath = (WantedSound.Text ?? "").Trim();
        _settings.CheckForUpdatesOnStartup = UpdateCheck.IsChecked == true;
        ReadContinents();
    }

    bool ContinentOn(string code) =>
        _settings.BlockedContinents.Any(c => c.Equals(code, StringComparison.OrdinalIgnoreCase));

    void ReadContinents()
    {
        _settings.BlockedContinents =
        [
            ..new (CheckBox Box, string Code)[]
            {
                (ContinentNa, "NA"),
                (ContinentSa, "SA"),
                (ContinentEu, "EU"),
                (ContinentAf, "AF"),
                (ContinentAs, "AS"),
                (ContinentOc, "OC"),
                (ContinentAn, "AN")
            }.Where(item => item.Box.IsChecked == true).Select(item => item.Code)
        ];
    }

    void OnContinentChecked(object? sender, RoutedEventArgs e)
    {
        if (_filling || !_loaded) return;
        ReadContinents();
        Persist();
        if (sender is not CheckBox box || box.Tag is not string code || Owner is not MainWindow main)
            return;
        main.IgnoreContinentChanged(code, box.IsChecked == true);
    }

    static int ReadInt(string? text, int fallback, int min, int max)
    {
        if (!int.TryParse((text ?? "").Trim(), out int value)) return fallback;
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }

    void Persist()
    {
        ReadIntoSettings();
        new SettingsStore().Save(_settings);
    }

    void OnModelFilterChanged(object? sender, TextChangedEventArgs e)
    {
        if (_filling || !_loaded) return;
        FillModels();
    }

    void OnRefreshPorts(object? sender, RoutedEventArgs e) => FillPorts();

    void OnRefreshAudio(object? sender, RoutedEventArgs e)
    {
        FillAudio();
        StatusText.Text = $"Input devices: {_inputs.Count}. Output devices: {_outputs.Count}.";
    }

    void OnFindRigctld(object? sender, RoutedEventArgs e)
    {
        string? path = HamlibPaths.FindRigctld();
        RigctldBox.Text = path ?? "";
        StatusText.Text = path is null ? "rigctld was not found." : path;
    }

    void OnFindJtdx(object? sender, RoutedEventArgs e)
    {
        string? path = JtdxPaths.FindJt9();
        JtdxBox.Text = path ?? "";
        DecoderStatus.Text = path is null ? "jtdxjt9 was not found." : path;
        StatusText.Text = DecoderStatus.Text;
    }

    void OnSave(object? sender, RoutedEventArgs e)
    {
        Persist();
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
        Persist();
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

    void FillWanted()
    {
        _wanted = _wantedStore.Snapshot().ToList();
        WantedList.Items.Clear();
        foreach (WantedEntry entry in _wanted)
            WantedList.Items.Add(entry.Display);
    }

    void OnAddWanted(object? sender, RoutedEventArgs e)
    {
        var kind = (WantedKind)Math.Clamp(WantedKindBox.SelectedIndex, 0, 2);
        WantedEntry? entry = WantedEntry.TryCreate(kind, WantedValue.Text);
        if (entry is null)
        {
            StatusText.Text = "Enter a call, state, or country.";
            return;
        }

        if (!_wantedStore.Add(entry))
        {
            StatusText.Text = "That is already on the Wanted list.";
            return;
        }

        WantedValue.Text = "";
        FillWanted();
        StatusText.Text = "Added " + entry.Display;
    }

    void OnRemoveWanted(object? sender, RoutedEventArgs e)
    {
        int index = WantedList.SelectedIndex;
        if (index < 0 || index >= _wanted.Count) return;
        _wantedStore.Remove(_wanted[index]);
        FillWanted();
    }

    void FillBlocked()
    {
        BlockedList.Items.Clear();
        foreach (string call in _settings.BlockedCalls)
            BlockedList.Items.Add(call);
    }

    void OnAddBlocked(object? sender, RoutedEventArgs e)
    {
        string? call = CallBlockList.NormalizeEntry(BlockedValue.Text);
        if (call is null)
        {
            StatusText.Text = "Enter a call or a wildcard such as K1*.";
            return;
        }

        if (_settings.BlockedCalls.Any(c => string.Equals(c, call, StringComparison.OrdinalIgnoreCase)))
        {
            StatusText.Text = call + " is already blocked.";
            return;
        }

        _settings.BlockedCalls.Add(call);
        BlockedValue.Text = "";
        FillBlocked();
        Persist();
        StatusText.Text = "Blocked " + call;
    }

    void OnRemoveBlocked(object? sender, RoutedEventArgs e)
    {
        if (BlockedList.SelectedItem is not string call) return;
        _settings.BlockedCalls.RemoveAll(c => string.Equals(c, call, StringComparison.OrdinalIgnoreCase));
        FillBlocked();
        Persist();
    }

    async void OnBrowseExport(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Export folder",
            AllowMultiple = false
        });
        if (folders.Count == 0) return;
        ExportFolder.Text = folders[0].TryGetLocalPath() ?? "";
    }

    void OnOpenExport(object? sender, RoutedEventArgs e)
    {
        string path = (ExportFolder.Text ?? "").Trim();
        if (path.Length == 0 || !Directory.Exists(path))
        {
            StatusText.Text = "That export folder does not exist yet.";
            return;
        }

        OpenPath(path);
    }

    async void OnBrowseAdif(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "ADIF file",
            SuggestedFileName = "signal-dx.adi",
            DefaultExtension = "adi",
            FileTypeChoices = [new FilePickerFileType("ADIF") { Patterns = ["*.adi", "*.adif"] }]
        });
        if (file is null) return;
        AdifPath.Text = file.TryGetLocalPath() ?? "";
    }

    async void OnBrowseCallAlert(object? sender, RoutedEventArgs e)
    {
        string? path = await PickSoundAsync("Call alert sound");
        if (path is not null) CallAlertPath.Text = path;
    }

    void OnResetCallAlert(object? sender, RoutedEventArgs e) => CallAlertPath.Text = "";

    async void OnBrowseWantedSound(object? sender, RoutedEventArgs e)
    {
        string? path = await PickSoundAsync("Wanted alert sound");
        if (path is not null) WantedSound.Text = path;
    }

    void OnResetWantedSound(object? sender, RoutedEventArgs e) => WantedSound.Text = "";

    async Task<string?> PickSoundAsync(string title)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Sound") { Patterns = ["*.wav", "*.mp3", "*.ogg"] }]
        });
        if (files.Count == 0) return null;
        return files[0].TryGetLocalPath();
    }

    async void OnBackup(object? sender, RoutedEventArgs e)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Back up Signal DX",
            SuggestedFileName = "signal-dx-backup.zip",
            DefaultExtension = "zip",
            FileTypeChoices = [new FilePickerFileType("Zip") { Patterns = ["*.zip"] }]
        });
        if (file?.TryGetLocalPath() is not string path) return;
        try
        {
            Persist();
            var result = SettingsBackupService.CreateBackup(path, VersionLabel());
            BackupStatus.Text = $"Saved {result.FileCount} files to {result.Path}";
            StatusText.Text = BackupStatus.Text;
        }
        catch (Exception ex)
        {
            BackupStatus.Text = ex.Message;
            StatusText.Text = ex.Message;
        }
    }

    async void OnRestore(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Restore Signal DX",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Zip") { Patterns = ["*.zip"] }]
        });
        if (files.Count == 0 || files[0].TryGetLocalPath() is not string path) return;
        try
        {
            int count = SettingsBackupService.StageRestore(path);
            BackupStatus.Text = $"Restore staged ({count} files). Quit Signal DX and start it again to apply.";
            StatusText.Text = BackupStatus.Text;
        }
        catch (Exception ex)
        {
            BackupStatus.Text = ex.Message;
            StatusText.Text = ex.Message;
        }
    }

    void OnOpenWebsite(object? sender, RoutedEventArgs e) => OpenPath("https://schmitforge.com");

    void OnOpenReleases(object? sender, RoutedEventArgs e) =>
        OpenPath("https://github.com/cjk9cjs-cyber/signal-dx-linux/releases");

    void OnOpenHowto(object? sender, RoutedEventArgs e) =>
        OpenPath("https://github.com/cjk9cjs-cyber/signal-dx/blob/cursor/ft8-operator-console/docs/HOWTO.md");

    static void OpenPath(string path)
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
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
