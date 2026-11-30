using System.Text.Json;

namespace TowerSim;

public sealed class Weather
{
    public int Dir = 270, Spd = 8, Gust;
    public bool Variable;
    public int Qnh = 1013;
    public string Visibility = "9999";
    public string Raw = "";
    public bool Live;
    public float TempC = 15;

    /// <summary>Visibility (m) and lowest broken/overcast layer or vertical visibility (ft, 99999 = none), read from <see cref="Raw"/>.</summary>
    public int VisM = 9999, CeilFt = 99999;

    /// <summary>Low visibility procedures: visibility below 1500 m or ceiling below 500 ft.</summary>
    public bool Lvp => VisM < 1500 || CeilFt < 500;
    public bool Imc => VisM < 5000 || CeilFt < 1500;
    public string Rule => Lvp ? "LVP" : Imc ? "IMC" : "VMC";

    /// <summary>Visibility from the first four-digit group of the METAR (CAVOK and statute-mile reports count as good), ceiling from BKN/OVC/VV.</summary>
    public void ParseRaw()
    {
        var toks = Raw.Replace("(simuliert)", "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToArray();   // skip the station
        VisM = toks.Where(t => t.Length == 4 && t.All(char.IsDigit)).Select(int.Parse).DefaultIfEmpty(9999).First();
        CeilFt = 99999;
        foreach (var tok in toks)
            if ((tok.StartsWith("BKN") || tok.StartsWith("OVC")) && tok.Length >= 6 && int.TryParse(tok[3..6], out int h)) CeilFt = Math.Min(CeilFt, h * 100);
            else if (tok.StartsWith("VV") && tok.Length >= 5 && int.TryParse(tok[2..5], out int vv)) CeilFt = Math.Min(CeilFt, vv * 100);
    }

    /// <summary>Headwind component (knots) for a runway heading.</summary>
    public float Headwind(float rwyHeading) => Variable ? 0 : Spd * MathF.Cos((Dir - rwyHeading) * MathF.PI / 180f);
    public float Crosswind(float rwyHeading) => Variable ? 0 : Spd * MathF.Sin((Dir - rwyHeading) * MathF.PI / 180f);

    /// <summary>Current METAR from aviationweather.gov (NOAA). Falls back to plausible random weather.</summary>
    public static async Task<Weather> FetchAsync(string icao, Random rng)
    {
        var w = new Weather();
        try
        {
            string url = $"https://aviationweather.gov/api/data/metar?ids={Uri.EscapeDataString(icao)}&format=json";
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            string json = await DataStore.Http.GetStringAsync(url, cts.Token);
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Array && doc.RootElement.GetArrayLength() > 0)
            {
                var m = doc.RootElement[0];
                if (m.TryGetProperty("wdir", out var wd))
                {
                    if (wd.ValueKind == JsonValueKind.Number) w.Dir = wd.GetInt32();
                    else { w.Variable = true; w.Dir = rng.Next(0, 36) * 10; }
                }
                if (m.TryGetProperty("wspd", out var ws) && ws.ValueKind == JsonValueKind.Number) w.Spd = ws.GetInt32();
                if (m.TryGetProperty("wgst", out var wg) && wg.ValueKind == JsonValueKind.Number) w.Gust = wg.GetInt32();
                if (m.TryGetProperty("altim", out var al) && al.ValueKind == JsonValueKind.Number)
                {
                    double v = al.GetDouble();
                    w.Qnh = (int)Math.Round(v < 100 ? v * 33.8639 : v);
                }
                if (m.TryGetProperty("temp", out var t) && t.ValueKind == JsonValueKind.Number) w.TempC = t.GetSingle();
                if (m.TryGetProperty("visib", out var vi)) w.Visibility = vi.ToString();
                if (m.TryGetProperty("rawOb", out var raw)) w.Raw = raw.GetString() ?? "";
                if (w.Dir == 0 && w.Spd == 0) w.Dir = 360;
                w.Live = true;
                return w;
            }
        }
        catch { }
        return Simulated(icao, rng);
    }

    public static Weather Simulated(string icao, Random rng)
    {
        var w = new Weather();
        w.Dir = rng.Next(1, 37) * 10;
        w.Spd = rng.Next(3, 16);
        w.Qnh = rng.Next(1000, 1030);
        w.Raw = $"{icao} (simuliert) {w.Dir:000}{w.Spd:00}KT 9999 FEW030 {w.TempC:00}/08 Q{w.Qnh}";
        return w;
    }
}
