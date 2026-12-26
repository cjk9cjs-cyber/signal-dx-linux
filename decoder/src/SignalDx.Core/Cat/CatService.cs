using SignalDx.Models;

namespace SignalDx.Cat;

public sealed class CatService : IAsyncDisposable
{
    readonly Func<StationSettings, ICatController> _controllerFactory;
    ICatController _controller = new NullCatController();
    CancellationTokenSource? _pollCts;
    Task? _pollTask;
    readonly HamlibRigctldLauncher _launcher = new();
    bool _pttEnabled;
    long _freqEpoch;

    public CatService(Func<StationSettings, ICatController>? controllerFactory = null)
    {
        _controllerFactory = controllerFactory ?? Create;
    }

    public event Action<RigSnapshot>? SnapshotChanged;
    public event Action<long>? FrequencyChanged;
    public event Action<string>? StatusChanged;

    public bool IsConnected => _controller.IsConnected;
    public string BackendName => _controller.Name;
    public long? LastFrequencyHz { get; private set; }
    public RigSnapshot LastSnapshot { get; private set; } = new();
    public bool IsRigctldManaged => _launcher.IsRunning;
    public HamlibRigctldLauncher Launcher => _launcher;

    public async Task ApplySettingsAsync(StationSettings settings, CancellationToken ct = default)
    {
        await StopAsync(stopLauncher: false).ConfigureAwait(false);
        _pttEnabled = settings.CatPttEnabled;
        _controller = _controllerFactory(settings);
        if (settings.CatBackend == CatBackend.None)
        {
            StatusChanged?.Invoke("CAT disabled");
            return;
        }

        try
        {
            await _controller.ConnectAsync(ct).ConfigureAwait(false);
            StatusChanged?.Invoke($"CAT connected: {_controller.Name}");

            // Always ensure PTT is off on connect so a crash or restart mid-TX cannot leave the radio keyed.
            if (_pttEnabled)
                await TryForcePttOffAsync(ct).ConfigureAwait(false);

            // Do NOT push DialMhz or Mode here. Writing the saved dial forced 20m onto the VFO
            // before we could read the operator's band; SetMode can also bump Yaesu band-stacks.
            // Dial follows the radio on connect/poll; Mode is set only via the Set mode control.

            if (settings.CatPollEnabled)
                StartPolling();

            var snap = await _controller.GetSnapshotAsync(ct).ConfigureAwait(false);
            PublishSnapshot(snap);
        }
        catch (Exception ex)
        {
            StatusChanged?.Invoke($"CAT connect failed: {ex.Message}");
            await _controller.DisconnectAsync().ConfigureAwait(false);
            _controller = new NullCatController();
        }
    }

    public (bool Ok, string Message) StartRigctld(StationSettings settings)
    {
        var result = _launcher.Start(
            settings.HamlibModelId,
            string.IsNullOrWhiteSpace(settings.HamlibDevice) ? settings.CatComPort : settings.HamlibDevice,
            settings.CatBaud,
            settings.CatPort,
            string.IsNullOrWhiteSpace(settings.HamlibRigctldPath) ? null : settings.HamlibRigctldPath,
            settings.CatDtr,
            settings.CatRts);
        StatusChanged?.Invoke(result.Message);
        return result;
    }

    public void StopRigctld()
    {
        _launcher.Stop();
        StatusChanged?.Invoke("rigctld stopped");
    }

    public async Task SetDialMhzAsync(double mhz, CancellationToken ct = default)
    {
        if (!_controller.IsConnected) return;
        long hz = (long)Math.Round(mhz * 1_000_000d);
        Interlocked.Increment(ref _freqEpoch);
        try
        {
            await _controller.SetFrequencyHzAsync(hz, ct).ConfigureAwait(false);
        }
        finally
        {
            Interlocked.Increment(ref _freqEpoch);
        }
        LastFrequencyHz = hz;
        FrequencyChanged?.Invoke(hz);
    }

    public async Task SetModeAsync(string mode, CancellationToken ct = default)
    {
        if (!_controller.IsConnected) return;
        await _controller.SetModeAsync(mode, 0, ct).ConfigureAwait(false);
        StatusChanged?.Invoke($"CAT mode {mode}");
    }

    public async Task SetRfPowerAsync(double level01, CancellationToken ct = default)
    {
        if (!_controller.IsConnected) return;
        await _controller.SetRfPowerAsync(level01, ct).ConfigureAwait(false);
        StatusChanged?.Invoke($"CAT RFPOWER {Math.Clamp(level01, 0, 1):0.##}");
        LastSnapshot = new RigSnapshot
        {
            FrequencyHz = LastSnapshot.FrequencyHz,
            Mode = LastSnapshot.Mode,
            PassbandHz = LastSnapshot.PassbandHz,
            Ptt = LastSnapshot.Ptt,
            Vfo = LastSnapshot.Vfo,
            RigInfo = LastSnapshot.RigInfo,
            RfPower = Math.Clamp(level01, 0, 1),
            Alc = LastSnapshot.Alc
        };
        SnapshotChanged?.Invoke(LastSnapshot);
    }

    public async Task SetAudioDriveAsync(double level01, CancellationToken ct = default)
    {
        if (!_controller.IsConnected) return;
        await _controller.SetAudioDriveAsync(level01, ct).ConfigureAwait(false);
    }

    public async Task SetPttAsync(bool on, bool enabled, CancellationToken ct = default)
    {
        if (!enabled || !_controller.IsConnected) return;
        _pttEnabled = true;
        await _controller.SetPttAsync(on, ct).ConfigureAwait(false);
        StatusChanged?.Invoke(on ? "CAT PTT ON" : "CAT PTT OFF");
        LastSnapshot = new RigSnapshot
        {
            FrequencyHz = LastSnapshot.FrequencyHz,
            Mode = LastSnapshot.Mode,
            PassbandHz = LastSnapshot.PassbandHz,
            Ptt = on,
            Vfo = LastSnapshot.Vfo,
            RigInfo = LastSnapshot.RigInfo,
            RfPower = LastSnapshot.RfPower,
            Alc = LastSnapshot.Alc
        };
        SnapshotChanged?.Invoke(LastSnapshot);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        if (!_controller.IsConnected) return;
        var snap = await _controller.GetSnapshotAsync(ct).ConfigureAwait(false);
        PublishSnapshot(snap);
    }

    public async Task StopAsync(bool stopLauncher = true)
    {
        if (_pollCts is not null)
            _pollCts.Cancel();

        if (_pttEnabled && _controller.IsConnected)
            await TryForcePttOffAsync(CancellationToken.None).ConfigureAwait(false);

        await _controller.DisconnectAsync().ConfigureAwait(false);
        await _controller.DisposeAsync().ConfigureAwait(false);
        _controller = new NullCatController();

        // Kill rigctld before waiting on the poll loop. A blocked CAT read must not
        // keep the daemon alive after the window closes.
        if (stopLauncher)
            _launcher.Stop();

        if (_pollCts is not null)
        {
            try
            {
                if (_pollTask is not null)
                    await _pollTask.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch { /* ignore */ }
            _pollCts.Dispose();
            _pollCts = null;
            _pollTask = null;
        }
    }

    async Task TryForcePttOffAsync(CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(1500);
            await _controller.SetPttAsync(false, cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // best-effort safety unkey
        }
    }

    void StartPolling()
    {
        _pollCts = new CancellationTokenSource();
        var ct = _pollCts.Token;
        _pollTask = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    long epoch = Interlocked.Read(ref _freqEpoch);
                    var snap = await _controller.GetSnapshotAsync(ct).ConfigureAwait(false);
                    if (Interlocked.Read(ref _freqEpoch) == epoch)
                        PublishSnapshot(snap);
                }
                catch (OperationCanceledException) { break; }
                catch
                {
                    // keep polling
                }

                try { await Task.Delay(750, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }, ct);
    }

    void PublishSnapshot(RigSnapshot snap)
    {
        LastSnapshot = snap;
        if (snap.FrequencyHz is long hz && hz != LastFrequencyHz)
        {
            LastFrequencyHz = hz;
            FrequencyChanged?.Invoke(hz);
        }
        SnapshotChanged?.Invoke(snap);
    }

    static ICatController Create(StationSettings s)
    {
        // Selecting the virtual HRD model forces the HRD backend.
        if (s.HamlibModelId == HrdCatController.ModelId)
            s.CatBackend = CatBackend.HamRadioDeluxe;

        string port = HamlibRigctldLauncher.ExtractPort(
            string.IsNullOrWhiteSpace(s.CatComPort) ? s.HamlibDevice : s.CatComPort);
        return s.CatBackend switch
        {
            CatBackend.HamlibTcp => new HamlibTcpCatController(s.CatHost, s.CatPort),
            CatBackend.SerialKenwood => new SerialCatController(port, s.CatBaud, SerialCatDialect.Kenwood),
            CatBackend.SerialYaesu => new SerialCatController(port, s.CatBaud, SerialCatDialect.Yaesu),
            CatBackend.HamRadioDeluxe => new HrdCatController(
                string.IsNullOrWhiteSpace(s.CatHost) ? "127.0.0.1" : s.CatHost,
                s.HrdPort > 0 ? s.HrdPort : HrdCatController.DefaultPort),
            _ => new NullCatController()
        };
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(stopLauncher: true).ConfigureAwait(false);
    }
}
