using System.Globalization;

namespace TowerSim;

public sealed class RunwayInfo
{
    public string LeIdent = "", HeIdent = "";
    public double LeLat, LeLon, HeLat, HeLon;
    public bool HasCoords;
    public float LengthFt, WidthFt, LeDisplacedFt, HeDisplacedFt;
    public string Surface = "";
    public bool Closed;
}

public sealed class AirportInfo
{
    public string Ident = "", Icao = "", Iata = "", Name = "", City = "", Country = "", CountryName = "", Continent = "", Type = "";
    public double Lat, Lon;
    public float ElevFt;
    public bool Scheduled;
    public List<RunwayInfo> Runways = new();
    public bool Large => Type == "large_airport";
    public string Code => Icao.Length > 0 ? Icao : Ident;
    public float LongestRunwayM => Runways.Count == 0 ? 0 : Runways.Max(r => r.LengthFt) * Geo.Ft;
}

/// <summary>Airports and runways of the world from the public-domain OurAirports data set.</summary>
public sealed class AirportDatabase
{
    const string Base = "https://davidmegginson.github.io/ourairports-data/";
    public List<AirportInfo> Airports = new();
    public Dictionary<string, AirportInfo> ByIdent = new(StringComparer.OrdinalIgnoreCase);

    public static async Task<AirportDatabase> LoadAsync(Action<string> status)
    {
        var db = new AirportDatabase();
        var age = TimeSpan.FromDays(30);
        status("Lade Flughafendatenbank (OurAirports) …");
        string apt = await DataStore.GetCachedAsync(Base + "airports.csv", "ourairports/airports.csv", age);
        status("Lade Pistendaten …");
        string rwy = await DataStore.GetCachedAsync(Base + "runways.csv", "ourairports/runways.csv", age);
        string cty = "";
        try { cty = await DataStore.GetCachedAsync(Base + "countries.csv", "ourairports/countries.csv", age); } catch { }
        status("Verarbeite Flughafendaten …");
        db.Parse(apt, rwy, cty);
        return db;
    }

    static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
    static double D(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

    void Parse(string aptCsv, string rwyCsv, string ctyCsv)
    {
        var countries = new Dictionary<string, string>();
        if (ctyCsv.Length > 0)
        {
            var cr = Csv.Parse(ctyCsv);
            var ch = Index(cr[0]);
            foreach (var r in cr.Skip(1))
                if (r.Length > ch["name"]) countries[r[ch["code"]]] = r[ch["name"]];
        }

        var rows = Csv.Parse(aptCsv);
        var h = Index(rows[0]);
        int iIcao = h.GetValueOrDefault("icao_code", -1);
        foreach (var r in rows.Skip(1))
        {
            if (r.Length < h.Count - 2) continue;
            string type = r[h["type"]];
            bool sched = r[h["scheduled_service"]] == "yes";
            if (type != "large_airport" && type != "medium_airport" && !(type == "small_airport" && sched)) continue;
            var a = new AirportInfo
            {
                Ident = r[h["ident"]],
                Type = type,
                Name = r[h["name"]],
                Lat = D(r[h["latitude_deg"]]),
                Lon = D(r[h["longitude_deg"]]),
                ElevFt = F(r[h["elevation_ft"]]),
                Continent = r[h["continent"]],
                Country = r[h["iso_country"]],
                City = r[h["municipality"]],
                Scheduled = sched,
                Iata = r[h["iata_code"]],
            };
            string icao = iIcao >= 0 && iIcao < r.Length ? r[iIcao] : "";
            if (icao.Length == 0) icao = r[h["gps_code"]];
            if (icao.Length == 0 && a.Ident.Length == 4 && a.Ident.All(char.IsLetter)) icao = a.Ident;
            a.Icao = icao;
            a.CountryName = countries.GetValueOrDefault(a.Country, a.Country);
            if (double.IsNaN(a.Lat) || double.IsNaN(a.Lon)) continue;
            Airports.Add(a);
            ByIdent[a.Ident] = a;
        }

        var rr = Csv.Parse(rwyCsv);
        var rh = Index(rr[0]);
        foreach (var r in rr.Skip(1))
        {
            if (r.Length < rh.Count - 2) continue;
            if (!ByIdent.TryGetValue(r[rh["airport_ident"]], out var a)) continue;
            var w = new RunwayInfo
            {
                LeIdent = r[rh["le_ident"]].Trim(),
                HeIdent = r[rh["he_ident"]].Trim(),
                LengthFt = F(r[rh["length_ft"]]),
                WidthFt = F(r[rh["width_ft"]]),
                Surface = r[rh["surface"]],
                Closed = r[rh["closed"]] == "1",
                LeLat = D(r[rh["le_latitude_deg"]]),
                LeLon = D(r[rh["le_longitude_deg"]]),
                HeLat = D(r[rh["he_latitude_deg"]]),
                HeLon = D(r[rh["he_longitude_deg"]]),
                LeDisplacedFt = F(r[rh["le_displaced_threshold_ft"]]),
                HeDisplacedFt = F(r[rh["he_displaced_threshold_ft"]]),
            };
            w.HasCoords = !double.IsNaN(w.LeLat) && !double.IsNaN(w.HeLat) && !double.IsNaN(w.LeLon) && !double.IsNaN(w.HeLon);
            if (w.Closed) continue;
            if (w.LeIdent.StartsWith('H')) continue; // helipads
            a.Runways.Add(w);
        }
        // airports without any runway are useless for a tower simulation
        Airports.RemoveAll(a => a.Runways.Count == 0);
        // big ones first so that they are drawn on top / found first
        Airports.Sort((x, y) => Rank(y).CompareTo(Rank(x)));
    }

    static int Rank(AirportInfo a) => a.Type switch { "large_airport" => 3, "medium_airport" => 2, _ => 1 };

    static Dictionary<string, int> Index(string[] header)
    {
        var d = new Dictionary<string, int>();
        for (int i = 0; i < header.Length; i++) d[header[i].Trim()] = i;
        return d;
    }

    public IEnumerable<AirportInfo> Search(string q)
    {
        q = q.Trim();
        if (q.Length == 0) yield break;
        var seen = new HashSet<AirportInfo>();
        foreach (var a in Airports)
            if (a.Icao.Equals(q, StringComparison.OrdinalIgnoreCase) || a.Iata.Equals(q, StringComparison.OrdinalIgnoreCase))
                if (seen.Add(a)) yield return a;
        foreach (var a in Airports)
            if (a.Icao.StartsWith(q, StringComparison.OrdinalIgnoreCase) && seen.Add(a)) yield return a;
        foreach (var a in Airports)
            if ((a.City.Contains(q, StringComparison.OrdinalIgnoreCase) || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase)) && seen.Add(a))
                yield return a;
    }
}
