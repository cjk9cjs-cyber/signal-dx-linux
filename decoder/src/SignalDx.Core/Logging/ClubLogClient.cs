using System.Globalization;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SignalDx.Models;

namespace SignalDx.Logging;

/// <summary>
/// Club Log REST API v1 real-time QSO upload.
/// See https://clublog.org/support/knowledgebase/rest-api/uploads-and-adif/how-to-upload-qsos-in-real-time/
/// </summary>
public sealed class ClubLogClient
{
    public const string Endpoint = "https://clublog.org/api/v1/qso";

    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        return http;
    }

    public async Task<(bool Ok, string Message)> UploadAsync(
        QsoEntry qso, string callsign, string apiToken, CancellationToken ct = default)
    {
        string call = (callsign ?? "").Trim().ToUpperInvariant();
        string token = (apiToken ?? "").Trim();
        if (string.IsNullOrWhiteSpace(token))
            return (false, "Club Log API token missing — create one at clublog.org Settings → API");
        if (!token.StartsWith("cl_", StringComparison.Ordinal))
            return (false, "Club Log API token must start with cl_ (Settings → API on clublog.org). Do not use your Club Log password.");
        if (string.IsNullOrWhiteSpace(call))
            return (false, "Club Log needs My Call");

        string json = BuildPayload(qso, call);
        using var req = new HttpRequestMessage(HttpMethod.Post, Endpoint);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent(call));
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");

        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return InterpretResponse((int)resp.StatusCode, body);
    }

    public static string UserAgent(string callsign)
    {
        string ver = ReadProductVersion();
        string call = string.IsNullOrWhiteSpace(callsign) ? "NOCALL" : callsign.Trim().ToUpperInvariant();
        return $"SignalDx/{ver} ({call})";
    }

    public static string BuildPayload(QsoEntry qso, string myCall)
    {
        var start = ToUtc(qso.UtcStart);
        var end = ToUtc(qso.UtcEnd ?? qso.UtcStart);
        var payload = new Dictionary<string, object?>
        {
            ["call"] = myCall.Trim().ToUpperInvariant(),
            ["dxcall"] = (qso.DxCall ?? "").Trim().ToUpperInvariant(),
            ["datetime"] = start.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["band"] = NormalizeBand(qso.Band),
            ["mode"] = string.IsNullOrWhiteSpace(qso.Mode) ? "FT8" : qso.Mode.Trim().ToUpperInvariant()
        };

        if (qso.DialMhz > 0)
            payload["freq"] = Math.Round(qso.DialMhz, 6);
        if (!string.IsNullOrWhiteSpace(qso.SentRst))
            payload["rst_sent"] = qso.SentRst.Trim();
        if (!string.IsNullOrWhiteSpace(qso.RcvdRst))
            payload["rst_rcvd"] = qso.RcvdRst.Trim();
        if (!string.IsNullOrWhiteSpace(qso.DxGrid))
            payload["grid"] = qso.DxGrid.Trim().ToUpperInvariant();
        if (!string.IsNullOrWhiteSpace(qso.MyCall))
            payload["operator"] = qso.MyCall.Trim().ToUpperInvariant();
        if (end != start)
            payload["datetime_off"] = end.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

        return JsonSerializer.Serialize(payload);
    }

    public static (bool Ok, string Message) InterpretResponse(int statusCode, string body)
    {
        string raw = (body ?? "").Trim();
        if (statusCode is 401)
            return (false, "Club Log: token rejected — create a new token at clublog.org Settings → API");
        if (statusCode is 403)
            return (false, "Club Log: callsign is not on the account that owns this token");
        if (statusCode is 429)
            return (false, "Club Log: rate limited — wait before the next upload");

        if (TryReadJson(raw, out var root))
        {
            if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
            {
                string msg = err.TryGetProperty("message", out var m) ? m.GetString() ?? raw : raw;
                return (false, "Club Log: " + msg);
            }

            string status = root.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "";
            string message = root.TryGetProperty("message", out var ms) ? ms.GetString() ?? "" : "";
            string warning = root.TryGetProperty("warning", out var w) ? w.GetString() ?? "" : "";

            if (message.Contains("dropped", StringComparison.OrdinalIgnoreCase))
                return (false, "Club Log: " + message);

            if (statusCode is 200 or 201 &&
                status is "created" or "duplicate" or "updated" or "")
            {
                string note = status switch
                {
                    "duplicate" => "Club Log duplicate",
                    "updated" => "Club Log updated",
                    _ => "Club Log OK"
                };
                if (!string.IsNullOrWhiteSpace(warning))
                    note += " (" + warning + ")";
                return (true, note);
            }

            if (!string.IsNullOrWhiteSpace(message))
                return (false, "Club Log: " + message);
        }

        if (statusCode is 200 or 201)
            return (true, "Club Log OK");
        if (statusCode == 422)
            return (false, "Club Log rejected QSO: " + (string.IsNullOrWhiteSpace(raw) ? "unprocessable" : raw));
        return (false, $"Club Log HTTP {statusCode}: {(string.IsNullOrWhiteSpace(raw) ? "no body" : raw)}");
    }

    static bool TryReadJson(string raw, out JsonElement root)
    {
        root = default;
        if (string.IsNullOrWhiteSpace(raw) || raw[0] is not ('{' or '['))
            return false;
        try
        {
            using var doc = JsonDocument.Parse(raw);
            root = doc.RootElement.Clone();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    static DateTime ToUtc(DateTime value)
    {
        if (value.Kind == DateTimeKind.Utc) return value;
        if (value.Kind == DateTimeKind.Local) return value.ToUniversalTime();
        return DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    static string NormalizeBand(string? band)
    {
        string b = (band ?? "").Trim().ToLowerInvariant();
        if (b.Length == 0) return "20m";
        if (b.EndsWith("cm", StringComparison.Ordinal)) return b;
        if (b.EndsWith('m')) return b;
        return b + "m";
    }

    static string ReadProductVersion()
    {
        foreach (var asm in new[] { Assembly.GetEntryAssembly(), typeof(ClubLogClient).Assembly })
        {
            string? info = asm?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(info))
            {
                int plus = info.IndexOf('+');
                return plus >= 0 ? info[..plus] : info;
            }
            var ver = asm?.GetName().Version;
            if (ver is not null && ver.Major > 0)
                return ver.ToString(3);
        }
        return "3.0.7";
    }
}
