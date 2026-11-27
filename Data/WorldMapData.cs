using System.Numerics;
using System.Text.Json;

namespace TowerSim;

/// <summary>Coastlines and borders (Natural Earth, public domain) as lon/lat polylines.</summary>
public sealed class WorldMapData
{
    public sealed class Line
    {
        public Vector2[] Pts = Array.Empty<Vector2>(); // X = lon, Y = lat
        public float MinLon, MaxLon, MinLat, MaxLat;
    }

    public List<Line> Coast = new();
    public List<Line> Borders = new();

    const string Base = "https://raw.githubusercontent.com/nvkelso/natural-earth-vector/master/geojson/";

    public static async Task<WorldMapData> LoadAsync(Action<string> status)
    {
        var w = new WorldMapData();
        status("Lade Weltkarte (Natural Earth) …");
        try
        {
            string land = await DataStore.GetCachedAsync(Base + "ne_50m_land.geojson", "naturalearth/ne_50m_land.geojson", TimeSpan.FromDays(365));
            w.Coast = ParseLines(land);
        }
        catch (Exception e) { status("Weltkarte nicht verfügbar: " + e.Message); }
        try
        {
            string b = await DataStore.GetCachedAsync(Base + "ne_50m_admin_0_boundary_lines_land.geojson",
                "naturalearth/ne_50m_admin_0_boundary_lines_land.geojson", TimeSpan.FromDays(365));
            w.Borders = ParseLines(b);
        }
        catch { }
        return w;
    }

    static List<Line> ParseLines(string json)
    {
        var res = new List<Line>();
        using var doc = JsonDocument.Parse(json);
        foreach (var f in doc.RootElement.GetProperty("features").EnumerateArray())
        {
            if (!f.TryGetProperty("geometry", out var g) || g.ValueKind != JsonValueKind.Object) continue;
            string type = g.GetProperty("type").GetString() ?? "";
            var c = g.GetProperty("coordinates");
            switch (type)
            {
                case "LineString": res.Add(Mk(c)); break;
                case "MultiLineString":
                case "Polygon":
                    foreach (var l in c.EnumerateArray()) res.Add(Mk(l));
                    break;
                case "MultiPolygon":
                    foreach (var p in c.EnumerateArray())
                        foreach (var l in p.EnumerateArray()) res.Add(Mk(l));
                    break;
            }
        }
        return res;
    }

    static Line Mk(JsonElement arr)
    {
        var pts = new List<Vector2>();
        foreach (var p in arr.EnumerateArray())
            pts.Add(new Vector2(p[0].GetSingle(), p[1].GetSingle()));
        var l = new Line { Pts = pts.ToArray() };
        l.MinLon = pts.Min(p => p.X); l.MaxLon = pts.Max(p => p.X);
        l.MinLat = pts.Min(p => p.Y); l.MaxLat = pts.Max(p => p.Y);
        return l;
    }
}
