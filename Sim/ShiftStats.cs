namespace TowerSim;

/// <summary>What happened during a shift: points by cause and how long requests waited for an answer.</summary>
public sealed class ShiftStats
{
    public sealed class Wait { public int N; public double Sum, Max; public double Mean => N > 0 ? Sum / N : 0; }

    public Dictionary<string, int> Penalties = new(), PenaltyCount = new(), Bonuses = new();
    public Dictionary<Req, Wait> Waits = new();

    public void AddPenalty(string cause, int pts)
    {
        Penalties[cause] = Penalties.GetValueOrDefault(cause) + pts;
        PenaltyCount[cause] = PenaltyCount.GetValueOrDefault(cause) + 1;
    }

    public void AddBonus(string cause, int pts) => Bonuses[cause] = Bonuses.GetValueOrDefault(cause) + pts;

    public void AddWait(Req r, double sec)
    {
        if (!Waits.TryGetValue(r, out var w)) Waits[r] = w = new Wait();
        w.N++; w.Sum += sec; w.Max = Math.Max(w.Max, sec);
    }

    public static string Name(Req r) => r switch
    {
        Req.Landing => "Landefreigabe",
        Req.Pushback => "Pushback",
        Req.Taxi => "Rollfreigabe (Abflug)",
        Req.TaxiIn => "Rollfreigabe (Ankunft)",
        Req.Crossing => "Pistenkreuzung",
        Req.Departure => "Startfreigabe",
        _ => r.ToString()
    };
}

public sealed partial class Simulation
{
    public ShiftStats Stats = new();
    readonly Dictionary<Aircraft, (Req r, double t)> _openReq = new();

    /// <summary>Records how long each request waited, from the call until it was answered (standby does not count as an answer).</summary>
    void TrackRequests()
    {
        foreach (var a in Traffic)
        {
            bool open = a.Request != Req.None;
            if (_openReq.TryGetValue(a, out var o) && (!open || o.r != a.Request || o.t != a.RequestTime))
            {
                Stats.AddWait(o.r, T - o.t);
                _openReq.Remove(a);
            }
            if (open && !_openReq.ContainsKey(a)) _openReq[a] = (a.Request, a.RequestTime);
        }
        if (_openReq.Count > Traffic.Count) foreach (var k in _openReq.Keys.Where(k => k.Phase == Phase.Gone).ToList()) _openReq.Remove(k);
    }
}

public sealed partial class Simulation
{
    /// <summary>
    /// School grade for the shift (1 = sehr gut … 6 = ungenügend) from the share of penalty points in the bonus points,
    /// with the main reason. A collision means 5 at best. Null for shifts under ten minutes.
    /// </summary>
    public (int grade, string word, string why)? Grade()
    {
        if (T < 600) return null;
        int pen = Stats.Penalties.Values.Sum(), bon = Math.Max(1, Stats.Bonuses.Values.Sum());
        double r = pen / (double)bon;
        int g = r < 0.05 ? 1 : r < 0.15 ? 2 : r < 0.30 ? 3 : r < 0.50 ? 4 : r < 0.80 ? 5 : 6;
        if (Stats.Penalties.ContainsKey("Kollision")) g = Math.Max(g, 5);
        if (Landings + Departures == 0) g = 6;
        string word = g switch { 1 => "sehr gut", 2 => "gut", 3 => "befriedigend", 4 => "ausreichend", 5 => "mangelhaft", _ => "ungenügend" };
        string why = Stats.Penalties.ContainsKey("Kollision") ? "Kollision – das geht vor allem anderen"
            : pen == 0 ? "keine Abzüge – saubere Schicht"
            : $"Abzüge {pen} von {bon} Bonuspunkten ({r:P0}), vor allem: {Stats.Penalties.OrderByDescending(kv => kv.Value).First().Key}";
        return (g, word, why);
    }
}
