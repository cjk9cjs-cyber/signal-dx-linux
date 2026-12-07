using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using SignalDx.Services;

namespace SignalDx.Ft8;

/// <summary>
/// Encodes FT8/FT4 free-text into the 79 (or FT4 105) channel symbols using WSJT-X
/// <c>ft8code</c>/<c>ft4code</c>. When <c>ft4code.exe</c> is missing (common), FT4 falls
/// back to packing via <c>ft8code</c> plus a managed FT4 channel encoder.
/// </summary>
public static class Ft8CodeEncoder
{
    static readonly Regex ChannelDigits = new(@"[0-7]+", RegexOptions.Compiled);
    static readonly Regex Packed77Bits = new(
        @"Source-encoded message(?:,\s*77 bits)?\s*:\s*([01\s\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static int[] EncodeSymbols(string message, string mode = "FT8", string? codeExeHint = null)
    {
        string msg = (message ?? "").Trim();
        if (string.IsNullOrEmpty(msg))
            throw new InvalidOperationException("Empty TX message — nothing to encode.");

        bool ft4 = mode.Equals("FT4", StringComparison.OrdinalIgnoreCase);
        if (ft4)
            return EncodeFt4Symbols(msg, codeExeHint);

        string? exe = Ft8CodePaths.FindFt8Code(codeExeHint);
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            throw new InvalidOperationException(
                "ft8code was not found. Install WSJT-X and leave ft8code on PATH so Signal DX can encode real FT8.");

        string stdout = RunCode(exe, msg);
        int[] symbols = ParseChannelSymbols(stdout);
        if (symbols.Length != Ft8Timing.SymbolCount)
            throw new InvalidOperationException(
                $"Encoder returned {symbols.Length} symbols (expected {Ft8Timing.SymbolCount}) for \"{msg}\".");

        return symbols;
    }

    static int[] EncodeFt4Symbols(string msg, string? codeExeHint)
    {
        // Prefer real ft4code when a WSJT-X build ships it.
        string? ft4Exe = Ft8CodePaths.FindFt4Code(codeExeHint);
        if (!string.IsNullOrWhiteSpace(ft4Exe) && File.Exists(ft4Exe))
        {
            string stdout = RunCode(ft4Exe, msg);
            int[] symbols = ParseChannelSymbols(stdout);
            if (symbols.Length != Ft4ChannelEncoder.SymbolCount)
                throw new InvalidOperationException(
                    $"ft4code returned {symbols.Length} symbols (expected {Ft4ChannelEncoder.SymbolCount}) for \"{msg}\".");
            return symbols;
        }

        // Current WSJT-X / WSJT-X-improved installs often omit ft4code.exe.
        // FT4 uses the same 77-bit pack77 payload as FT8 — pull it from ft8code, then
        // build FT4 channel symbols in-process so TX/PTT can still key.
        string? ft8Exe = Ft8CodePaths.FindFt8Code(codeExeHint);
        if (string.IsNullOrWhiteSpace(ft8Exe) || !File.Exists(ft8Exe))
            throw new InvalidOperationException(
                "ft8code was not found. Install WSJT-X so Signal DX can pack FT4 messages.");

        string ft8Out = RunCode(ft8Exe, msg);
        byte[] payload = ParsePacked77(ft8Out);
        return Ft4ChannelEncoder.EncodeFromPacked77(payload);
    }

    static string RunCode(string exe, string message)
    {
        using var proc = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "\"" + message.Replace("\"", "") + "\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? Environment.CurrentDirectory
            }
        };
        NativeToolLaunch.ApplySearchPath(proc.StartInfo, exe);

        if (!proc.Start())
            throw new InvalidOperationException("Failed to start " + Path.GetFileName(exe));

        // Avoid deadlock: read both streams.
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();
        if (!proc.WaitForExit(8000))
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new InvalidOperationException(Path.GetFileName(exe) + " timed out.");
        }

        string stdout = stdoutTask.GetAwaiter().GetResult();
        string stderr = stderrTask.GetAwaiter().GetResult();
        if (proc.ExitCode != 0 && string.IsNullOrWhiteSpace(stdout))
            throw new InvalidOperationException(
                $"{Path.GetFileName(exe)} failed (exit {proc.ExitCode}): {stderr}".Trim());

        return stdout;
    }

    /// <summary>Parse the "Channel symbols (N tones):" digit groups from ft8code/ft4code output.</summary>
    public static int[] ParseChannelSymbols(string stdout)
    {
        var lines = stdout.Replace("\r\n", "\n").Split('\n');
        int start = -1;
        for (int i = 0; i < lines.Length; i++)
        {
            if (lines[i].Contains("Channel symbols", StringComparison.OrdinalIgnoreCase))
            {
                start = i + 1;
                break;
            }
        }

        if (start < 0)
            throw new InvalidOperationException("ft8code output missing 'Channel symbols' section.");

        var digits = new StringBuilder();
        for (int i = start; i < lines.Length; i++)
        {
            string line = lines[i];
            if (string.IsNullOrWhiteSpace(line))
            {
                if (digits.Length > 0) break;
                continue;
            }
            // Stop if we leave the symbol block (e.g. next section header).
            if (line.Contains("bits:", StringComparison.OrdinalIgnoreCase) && digits.Length > 40)
                break;

            foreach (Match m in ChannelDigits.Matches(line))
                digits.Append(m.Value);
        }

        if (digits.Length == 0)
            throw new InvalidOperationException("Could not parse channel symbols from ft8code output.");

        var symbols = new int[digits.Length];
        for (int i = 0; i < digits.Length; i++)
            symbols[i] = digits[i] - '0';
        return symbols;
    }

    /// <summary>Parse the 77-bit source-encoded payload printed by ft8code/ft4code.</summary>
    public static byte[] ParsePacked77(string stdout)
    {
        Match m = Packed77Bits.Match(stdout ?? "");
        if (!m.Success)
            throw new InvalidOperationException("ft8code output missing 'Source-encoded message' 77-bit block.");

        // Prefer the first 77-bit block (before scrambling notes on ft4code).
        return Ft4ChannelEncoder.Packed77FromBitString(m.Groups[1].Value);
    }
}
