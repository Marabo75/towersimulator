using System.Globalization;
using System.Net;
using System.Text.Json;

namespace TowerSim;

/// <summary>One aircraft of the live ADS-B picture.</summary>
public sealed record LiveAc(string Hex, string Callsign, string Reg, string Type, double Lat, double Lon, bool Ground, int AltFt, float Gs, float Track, int Rate, string Category);

/// <summary>
/// Live traffic around an airport from the open ADS-B data of adsb.lol (ODbL 1.0, no key needed, 500 requests a day per
/// IP). Polled in the background every two minutes; only the airport position is sent.
/// </summary>
public sealed class LiveTraffic : IDisposable
{
    public const string Attribution = "ADS-B: adsb.lol (ODbL)";
    public readonly double Lat, Lon;
    public readonly float RadiusNm;
    volatile List<LiveAc>? _snap;
    int _version;
    public List<LiveAc>? Snapshot => _snap;
    public int Version => Volatile.Read(ref _version);
    /// <summary>Last fetch worked (false while the service is unreachable or over its limit).</summary>
    public volatile bool Ok;
    public volatile string Status = "verbinde …";
    readonly CancellationTokenSource _cts = new();

    public LiveTraffic(double lat, double lon, float radiusNm = 60, List<LiveAc>? first = null)
    {
        Lat = lat; Lon = lon; RadiusNm = radiusNm;
        if (first != null) Publish(first);
        _ = Task.Run(Loop);
    }

    void Publish(List<LiveAc> list)
    {
        _snap = list;
        Interlocked.Increment(ref _version);
        Ok = true;
        Status = $"{list.Count} Flugzeuge im Umkreis von {RadiusNm:0} NM";
    }

    async Task Loop()
    {
        var ct = _cts.Token;
        if (_snap != null) { try { await Task.Delay(TimeSpan.FromSeconds(120), ct); } catch { return; } }
        while (!ct.IsCancellationRequested)
        {
            double wait = 120;
            try
            {
                var list = await FetchAsync(Lat, Lon, RadiusNm, ct);
                if (list != null) Publish(list);
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Ok = false; Status = "Tageslimit des Dienstes erreicht – simulierter Verkehr"; wait = 1800;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch
            {
                Ok = false; Status = "Dienst nicht erreichbar – simulierter Verkehr"; wait = 300;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); } catch { return; }
        }
    }

    /// <summary>Aircraft within <paramref name="nm"/> of the position, or throws on HTTP errors.</summary>
    public static async Task<List<LiveAc>?> FetchAsync(double lat, double lon, float nm, CancellationToken ct)
    {
        string url = string.Format(CultureInfo.InvariantCulture, "https://api.adsb.lol/v2/point/{0:0.000}/{1:0.000}/{2:0}", lat, lon, nm);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var resp = await DataStore.Http.GetAsync(url, cts.Token);
        resp.EnsureSuccessStatusCode();
        await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
        using var doc = await JsonDocument.ParseAsync(s, cancellationToken: cts.Token);
        if (!doc.RootElement.TryGetProperty("ac", out var arr) || arr.ValueKind != JsonValueKind.Array) return null;
        var list = new List<LiveAc>();
        foreach (var a in arr.EnumerateArray())
        {
            string Str(string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
            double Num(string k) => a.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
            double la = Num("lat"), lo = Num("lon");
            if (double.IsNaN(la) || double.IsNaN(lo)) continue;
            bool ground = a.TryGetProperty("alt_baro", out var ab) && ab.ValueKind == JsonValueKind.String;
            double alt = ground ? 0 : Num("alt_baro");
            double rate = Num("baro_rate"); if (double.IsNaN(rate)) rate = Num("geom_rate");
            list.Add(new LiveAc(Str("hex"), Str("flight"), Str("r"), Str("t"), la, lo, ground, double.IsNaN(alt) ? 0 : (int)alt,
                (float)(double.IsNaN(Num("gs")) ? 0 : Num("gs")), (float)(double.IsNaN(Num("track")) ? 0 : Num("track")),
                double.IsNaN(rate) ? 0 : (int)rate, Str("category")));
        }
        return list;
    }

    public void Dispose() { _cts.Cancel(); }
}
