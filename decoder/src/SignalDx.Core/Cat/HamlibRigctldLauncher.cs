using System.Diagnostics;
using SignalDx.Services;

namespace SignalDx.Cat;

public sealed class HamlibRigctldLauncher
{
    Process? _process;

    public bool IsRunning => _process is { HasExited: false };
    public int? ProcessId => IsRunning ? _process!.Id : null;
    public string? ExecutablePath { get; private set; }

    public static string? FindRigctld(string? hintPath = null) => HamlibPaths.FindRigctld(hintPath);

    public (bool Ok, string Message) Start(int modelId, string device, int baud, int tcpPort, string? exePath = null, string? dtr = null, string? rts = null)
    {
        Stop();
        // Prefer explicit path; otherwise search PATH + hamlib-* install folders.
        string? exe = !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath)
            ? exePath
            : FindRigctld(exePath);
        if (exe is null)
            exe = FindRigctld();
        if (exe is null || !File.Exists(exe))
            return (false, "rigctld not found. Install Hamlib (e.g. hamlib-w32) or set the rigctld path in Settings.");

        // Ensure device is the bare COM name when a friendly label was chosen.
        string rigDevice = ExtractPort(device);
        ExecutablePath = exe;
        string args = $"-m {modelId} -r \"{rigDevice}\" -s {baud} -t {tcpPort}{LineConf("dtr_state", dtr)}{LineConf("rts_state", rts)}";
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory
            };

            // Hamlib DLLs live next to the exe — put that folder first on PATH for the child.
            string? bin = Path.GetDirectoryName(exe);
            if (!string.IsNullOrWhiteSpace(bin))
            {
                string path = Environment.GetEnvironmentVariable("PATH") ?? "";
                psi.Environment["PATH"] = bin + Path.PathSeparator + path;
            }
            NativeToolLaunch.ApplySearchPath(psi, exe);

            _process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            if (!_process.Start())
                return (false, "Failed to start rigctld.");

            Thread.Sleep(500);
            if (_process.HasExited)
            {
                string err = "";
                try { err = _process.StandardError.ReadToEnd(); } catch { /* ignore */ }
                return (false, string.IsNullOrWhiteSpace(err)
                    ? $"rigctld exited immediately (code {_process.ExitCode})."
                    : err.Trim());
            }

            // Drain pipes so a long-running rigctld cannot stall when the buffers fill.
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
            return (true, $"rigctld started (pid {_process.Id}): {args}");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    public void Stop()
    {
        Process? proc = _process;
        _process = null;
        if (proc is null) return;
        try
        {
            if (!proc.HasExited)
            {
                proc.Kill(entireProcessTree: true);
                if (!proc.WaitForExit(2000) && !proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(1000);
                }
            }
        }
        catch { /* ignore */ }
        try { proc.Dispose(); } catch { /* ignore */ }
    }

    /// <summary>Hamlib -C dtr_state / rts_state. Low is OFF, High is ON.</summary>
    public static string LineConf(string name, string? level)
    {
        string state = (level ?? "").Trim().ToUpperInvariant() switch
        {
            "LOW" or "OFF" => "OFF",
            "HIGH" or "ON" => "ON",
            _ => ""
        };
        return state.Length == 0 ? "" : $" -C {name}={state}";
    }

    public static string ExtractPort(string deviceOrDisplay)
    {
        if (string.IsNullOrWhiteSpace(deviceOrDisplay)) return "COM1";
        string s = deviceOrDisplay.Trim();
        int sep = s.IndexOf('—');
        if (sep < 0) sep = s.IndexOf('-');
        // Only split on em-dash style friendly labels: "COM7 — Silicon Labs..."
        int em = s.IndexOf(" — ", StringComparison.Ordinal);
        if (em > 0) return s[..em].Trim();
        // "COM7 - something"
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^(COM\d+)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success) return m.Groups[1].Value.ToUpperInvariant();
        return s;
    }
}
