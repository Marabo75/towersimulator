using System.Globalization;
using System.Text.Json;

namespace TowerSim;

public sealed class OsmNode
{
    public long Id;
    public double Lat, Lon;
    public Dictionary<string, string> Tags = new();
}

public sealed class OsmWay
{
    public long Id;
    public List<long> Nodes = new();
    public List<(double lat, double lon)> Geom = new();
    public Dictionary<string, string> Tags = new();
    public string Tag(string k) => Tags.GetValueOrDefault(k, "");
    public bool Closed => Nodes.Count > 3 && Nodes[0] == Nodes[^1];
}

public sealed class OsmMultiPolygon
{
    public Dictionary<string, string> Tags = new();
    public List<List<(double lat, double lon)>> Outer = new(), Inner = new();
}

public sealed class OsmData
{
    public List<OsmNode> Nodes = new();
    public List<OsmWay> Ways = new();
    public List<OsmMultiPolygon> Relations = new();
    public Dictionary<long, (double lat, double lon)> NodePos = new();
}

/// <summary>Real airport layouts (runways, taxiways, aprons, stands) from OpenStreetMap via Overpass.</summary>
public static class OsmLoader
{
    static readonly string[] Servers =
    {
        "https://overpass-api.de/api/interpreter",
        "https://maps.mail.ru/osm/tools/overpass/api/interpreter",
        "https://overpass.private.coffee/api/interpreter",
        "https://overpass.kumi.systems/api/interpreter",
    };

    public static string CachePath(string code) => DataStore.PathFor($"osm/{code.ToUpperInvariant()}.json");

    public static async Task<OsmData?> LoadAsync(AirportInfo apt, (double s, double w, double n, double e) bbox,
        bool forceReload, Action<string> status, CancellationToken ct)
    {
        string path = CachePath(apt.Code);
        string? json = null;
        if (!forceReload && File.Exists(path))
        {
            status("Lade Flughafenlayout aus dem Cache …");
            json = await File.ReadAllTextAsync(path, ct);
        }
        else
        {
            string bb = string.Format(CultureInfo.InvariantCulture, "{0:F5},{1:F5},{2:F5},{3:F5}", bbox.s, bbox.w, bbox.n, bbox.e);
            string q = "[out:json][timeout:180];(" +
                       $"way[\"aeroway\"~\"^(runway|taxiway|taxilane|apron|parking_position|holding_position|terminal|hangar|stopway)$\"]({bb});" +
                       $"node[\"aeroway\"~\"^(parking_position|gate|holding_position)$\"]({bb});" +
                       $"relation[\"aeroway\"~\"^(apron|terminal)$\"]({bb});" +
                       $"way[\"building\"=\"terminal\"]({bb});" +
                       ");out geom;";
            int attempt = 0;
            var delay = TimeSpan.FromSeconds(4);
            while (json == null && attempt < 12)
            {
                ct.ThrowIfCancellationRequested();
                string server = Servers[attempt % Servers.Length];
                attempt++;
                status($"Lade echtes Layout aus OpenStreetMap … (Versuch {attempt}, {new Uri(server).Host})");
                try
                {
                    using var content = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("data", q) });
                    using var resp = await DataStore.Http.PostAsync(server, content, ct);
                    string body = await resp.Content.ReadAsStringAsync(ct);
                    if (resp.IsSuccessStatusCode && body.TrimStart().StartsWith("{"))
                    {
                        json = body;
                        await File.WriteAllTextAsync(path, json, ct);
                        break;
                    }
                    status($"Server ausgelastet ({(int)resp.StatusCode}), neuer Versuch in {delay.TotalSeconds:0} s …");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception e)
                {
                    status($"Netzwerkfehler ({e.GetType().Name}), neuer Versuch in {delay.TotalSeconds:0} s …");
                }
                if (attempt % Servers.Length == 0)
                {
                    await Task.Delay(delay, ct);
                    delay = TimeSpan.FromSeconds(Math.Min(60, delay.TotalSeconds * 2));
                }
            }
        }
        if (json == null) return null;
        status("Verarbeite OSM-Daten …");
        return Parse(json);
    }

    static Dictionary<string, string> Tags(JsonElement e)
    {
        var d = new Dictionary<string, string>();
        if (e.TryGetProperty("tags", out var t))
            foreach (var p in t.EnumerateObject()) d[p.Name] = p.Value.GetString() ?? "";
        return d;
    }

    static List<(double, double)> Geom(JsonElement e)
    {
        var l = new List<(double, double)>();
        if (e.TryGetProperty("geometry", out var g))
            foreach (var p in g.EnumerateArray())
                if (p.ValueKind == JsonValueKind.Object)
                    l.Add((p.GetProperty("lat").GetDouble(), p.GetProperty("lon").GetDouble()));
        return l;
    }

    public static OsmData Parse(string json)
    {
        var d = new OsmData();
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.GetProperty("elements").EnumerateArray())
        {
            string type = e.GetProperty("type").GetString() ?? "";
            if (type == "node")
            {
                var n = new OsmNode { Id = e.GetProperty("id").GetInt64(), Lat = e.GetProperty("lat").GetDouble(), Lon = e.GetProperty("lon").GetDouble(), Tags = Tags(e) };
                d.Nodes.Add(n);
                d.NodePos[n.Id] = (n.Lat, n.Lon);
            }
            else if (type == "way")
            {
                var w = new OsmWay { Id = e.GetProperty("id").GetInt64(), Tags = Tags(e), Geom = Geom(e) };
                if (e.TryGetProperty("nodes", out var ns))
                    foreach (var n in ns.EnumerateArray()) w.Nodes.Add(n.GetInt64());
                if (w.Nodes.Count != w.Geom.Count || w.Geom.Count < 2) continue;
                for (int i = 0; i < w.Nodes.Count; i++) d.NodePos[w.Nodes[i]] = w.Geom[i];
                d.Ways.Add(w);
            }
            else if (type == "relation")
            {
                var r = new OsmMultiPolygon { Tags = Tags(e) };
                var outer = new List<List<(double, double)>>();
                var inner = new List<List<(double, double)>>();
                if (e.TryGetProperty("members", out var ms))
                    foreach (var m in ms.EnumerateArray())
                    {
                        if (m.GetProperty("type").GetString() != "way") continue;
                        var g = Geom(m);
                        if (g.Count < 2) continue;
                        string role = m.TryGetProperty("role", out var ro) ? ro.GetString() ?? "" : "";
                        (role == "inner" ? inner : outer).Add(g);
                    }
                r.Outer = JoinRings(outer);
                r.Inner = JoinRings(inner);
                if (r.Outer.Count > 0) d.Relations.Add(r);
            }
        }
        return d;
    }

    /// <summary>Joins multipolygon member ways into closed rings by matching end points.</summary>
    static List<List<(double lat, double lon)>> JoinRings(List<List<(double lat, double lon)>> parts)
    {
        var rings = new List<List<(double, double)>>();
        var pool = parts.Select(p => new List<(double, double)>(p)).ToList();
        static bool Eq((double a, double b) x, (double a, double b) y) => Math.Abs(x.a - y.a) < 1e-9 && Math.Abs(x.b - y.b) < 1e-9;
        while (pool.Count > 0)
        {
            var cur = pool[0]; pool.RemoveAt(0);
            bool grown = true;
            while (!Eq(cur[0], cur[^1]) && grown)
            {
                grown = false;
                for (int i = 0; i < pool.Count; i++)
                {
                    var p = pool[i];
                    if (Eq(cur[^1], p[0])) { cur.AddRange(p.Skip(1)); }
                    else if (Eq(cur[^1], p[^1])) { p.Reverse(); cur.AddRange(p.Skip(1)); }
                    else if (Eq(cur[0], p[^1])) { cur.InsertRange(0, p.Take(p.Count - 1)); }
                    else if (Eq(cur[0], p[0])) { p.Reverse(); cur.InsertRange(0, p.Take(p.Count - 1)); }
                    else continue;
                    pool.RemoveAt(i); grown = true; break;
                }
            }
            if (cur.Count >= 4) rings.Add(cur);
        }
        return rings;
    }

    public static float ParseWidth(string s, float def)
    {
        if (string.IsNullOrWhiteSpace(s)) return def;
        s = s.Trim().ToLowerInvariant();
        bool feet = s.EndsWith("'") || s.EndsWith("ft");
        string num = new string(s.TakeWhile(c => char.IsDigit(c) || c == '.' || c == ',').ToArray()).Replace(',', '.');
        if (!float.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out float v) || v <= 0) return def;
        if (feet) v *= Geo.Ft;
        return Math.Clamp(v, 5, 120);
    }
}
