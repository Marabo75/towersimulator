using System.Text.Json;

namespace TowerSim;

/// <summary>Best shifts per airport, kept in %LOCALAPPDATA%\TowerSim\records.json.</summary>
public sealed class Records
{
    public sealed class Entry
    {
        public int Score = int.MinValue, Grade = 7, Moves;
        public double Hours;
        public DateTime When;
    }

    public Dictionary<string, Entry> ByAirport = new(StringComparer.OrdinalIgnoreCase);

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true };
    static string Path => DataStore.PathFor("records.json");
    static Records? _cache;

    public static Records Load()
    {
        if (_cache != null) return _cache;
        try { if (File.Exists(Path)) _cache = JsonSerializer.Deserialize<Records>(File.ReadAllText(Path), Json); } catch { }
        return _cache ??= new Records();
    }

    public Entry? Of(string airport) => ByAirport.TryGetValue(airport, out var e) && e.Score > int.MinValue ? e : null;

    /// <summary>Records a finished shift; true if its score is a new best for the airport.</summary>
    public bool Submit(string airport, int score, int grade, int moves, double hours)
    {
        if (!ByAirport.TryGetValue(airport, out var e)) ByAirport[airport] = e = new Entry();
        bool best = score > e.Score;
        if (best) { e.Score = score; e.When = DateTime.Now; }
        e.Grade = Math.Min(e.Grade, grade);
        e.Moves = Math.Max(e.Moves, moves);
        e.Hours = Math.Max(e.Hours, hours);
        try { File.WriteAllText(Path, JsonSerializer.Serialize(this, Json)); } catch { }
        return best;
    }
}
