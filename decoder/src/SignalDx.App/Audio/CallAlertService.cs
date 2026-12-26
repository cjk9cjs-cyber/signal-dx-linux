using System.Diagnostics;

namespace SignalDx.Audio;

/// <summary>Plays a short alert WAV on the default desktop audio device (Mint: paplay / aplay / pw-play).</summary>
public sealed class CallAlertService : IDisposable
{
    readonly string _defaultFileName;
    DateTime _lastPlayUtc = DateTime.MinValue;
    bool _disposed;

    public CallAlertService(string defaultFileName = "call-alert.wav")
    {
        _defaultFileName = string.IsNullOrWhiteSpace(defaultFileName) ? "call-alert.wav" : defaultFileName;
    }

    public void Play(string? customPath = null, bool bypassCooldown = false)
    {
        if (_disposed) return;

        var now = DateTime.UtcNow;
        if (!bypassCooldown && (now - _lastPlayUtc).TotalMilliseconds < 400)
            return;
        _lastPlayUtc = now;

        try
        {
            string path = ResolvePath(customPath);
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                return;

            _ = Task.Run(() => PlayFile(path));
        }
        catch
        {
            // Alert must never break decoding.
        }
    }

    static void PlayFile(string path)
    {
        foreach (string player in new[] { "paplay", "pw-play", "aplay" })
        {
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = player,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                psi.ArgumentList.Add(path);
                using var proc = Process.Start(psi);
                if (proc is null) continue;
                if (!proc.WaitForExit(8000))
                {
                    try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                    return;
                }

                if (proc.ExitCode == 0)
                    return;
            }
            catch
            {
                // Try the next player.
            }
        }
    }

    string ResolvePath(string? customPath)
    {
        if (!string.IsNullOrWhiteSpace(customPath) && File.Exists(customPath))
            return customPath;

        string besideExe = Path.Combine(AppContext.BaseDirectory, "Assets", _defaultFileName);
        if (File.Exists(besideExe))
            return besideExe;

        return besideExe;
    }

    public void Dispose() => _disposed = true;
}
