using System.Numerics;
using System.Text.RegularExpressions;

namespace TowerSim;

/// <summary>
/// Weather during the shift: the wind drifts slowly and now and then a front turns it within a few minutes. When the
/// runways in use leave the wind limits the tower changes the runway direction (<see cref="ChangeRunways"/>): new
/// departures and taxiing aircraft go to the new runways, arrivals already on final still land the old way.
/// </summary>
public sealed partial class Simulation
{
    /// <summary>Wind changes during the shift (world map option). Off: the wind stays as loaded.</summary>
    public bool WeatherChanges;
    Random _wxRng = new();
    float _wDir = float.NaN, _wSpd, _tDir, _tSpd, _rDir, _rSpd;   // current, target, rate per second
    double _nextTrend;
    bool _front;
    int _pubDir, _pubSpd;
    double _pubT = -1e9;
    /// <summary>Forecast shown in the UI while a front passes ("" otherwise).</summary>
    public string WindTrend = "";
    public int RunwayChanges;

    /// <summary>Tailwind at most 5 kt and crosswind at most 20 kt (gusts included).</summary>
    public bool WindWithin(RunwayEnd e)
    {
        float gust = Wx.Gust > Wx.Spd && Wx.Spd > 0 ? (float)Wx.Gust / Wx.Spd : 1f;
        return Wx.Headwind(e.Heading) * gust >= -5f && MathF.Abs(Wx.Crosswind(e.Heading)) * gust <= 20f;
    }

    float CapacityScale()
    {
        int active = L.AllEnds.Count(e => e.Use != RunwayUse.Off);
        return (Apt.Large ? 1f : 0.7f) * (active >= 3 ? 2.0f : active == 2 ? 1.6f : 1f);
    }

    void WeatherTick()
    {
        if (float.IsNaN(_wDir))
        {
            _wDir = _tDir = Wx.Dir; _wSpd = _tSpd = Wx.Spd; _pubDir = Wx.Dir; _pubSpd = Wx.Spd;
            if (_nextTrend <= 0) _nextTrend = T + 600 + _wxRng.Next(0, 900);
        }
        if (T >= _nextTrend) NewTrend(null, null);
        const float dt = 0.1f;   // Step runs in 0.1 s slices
        float dd = Geo.AngleDiff(_wDir, _tDir);
        if (MathF.Abs(dd) > 0.01f) _wDir = Geo.Norm360(_wDir + MathF.Sign(dd) * MathF.Min(MathF.Abs(dd), _rDir * dt));
        float ds = _tSpd - _wSpd;
        if (MathF.Abs(ds) > 0.01f) _wSpd += MathF.Sign(ds) * MathF.Min(MathF.Abs(ds), _rSpd * dt);
        if (_front && MathF.Abs(Geo.AngleDiff(_wDir, _tDir)) < 1 && MathF.Abs(_tSpd - _wSpd) < 0.5f) { _front = false; WindTrend = ""; }

        int dir = (int)MathF.Round(_wDir / 10f) * 10; if (dir <= 0) dir += 360;
        int spd = (int)MathF.Round(_wSpd);
        // like a real ATIS: a new information only on a significant change, and not more often than every two minutes
        bool settled = !_front && (dir != _pubDir || spd != _pubSpd) && MathF.Abs(Geo.AngleDiff(_wDir, _tDir)) < 1 && MathF.Abs(_tSpd - _wSpd) < 0.5f;
        if (T - _pubT >= 120 && (MathF.Abs(Geo.AngleDiff(_pubDir, dir)) >= 30 || Math.Abs(spd - _pubSpd) >= 5 || (settled && (MathF.Abs(Geo.AngleDiff(_pubDir, dir)) >= 20 || Math.Abs(spd - _pubSpd) >= 3)))) PublishWind(dir, spd);
    }

    /// <summary>Next trend: usually a slow drift, sometimes a front that turns the wind by 70–150°. Forced values for tests.</summary>
    public void NewTrend(int? dir, int? spd, double minutes = 10)
    {
        if (float.IsNaN(_wDir)) { _wDir = Wx.Dir; _wSpd = Wx.Spd; _pubDir = Wx.Dir; _pubSpd = Wx.Spd; }
        bool front = dir.HasValue || _wxRng.NextDouble() < 0.3;
        if (dir.HasValue) { _tDir = dir.Value; _tSpd = spd ?? _wSpd; }
        else if (front)
        {
            _tDir = Geo.Norm360(_wDir + (_wxRng.Next(2) == 0 ? -1 : 1) * _wxRng.Next(70, 151));
            _tSpd = _wxRng.Next(6, 19);
            minutes = 8 + _wxRng.Next(0, 7);
        }
        else
        {
            _tDir = Geo.Norm360(_wDir + _wxRng.Next(-25, 26));
            _tSpd = Math.Clamp(_wSpd + _wxRng.Next(-3, 4), 2, 20);
            minutes = 10 + _wxRng.Next(0, 11);
        }
        double sec = Math.Max(60, minutes * 60);
        _rDir = MathF.Max(0.002f, MathF.Abs(Geo.AngleDiff(_wDir, _tDir)) / (float)sec);
        _rSpd = MathF.Max(0.001f, MathF.Abs(_tSpd - _wSpd) / (float)sec);
        _front = front;
        _nextTrend = T + sec + 600 + _wxRng.Next(0, 900);
        int td = (int)MathF.Round(_tDir / 10f) * 10; if (td <= 0) td += 360;
        if (front)
        {
            WindTrend = $"dreht auf {td:000}° {(int)MathF.Round(_tSpd)} kt";
            Sys($"Wetter: Front zieht durch – Wind dreht in den nächsten {sec / 60:0} min auf {td:000}° {(int)MathF.Round(_tSpd)} kt.", MsgKind.Warning);
        }
    }

    void PublishWind(int dir, int spd)
    {
        _pubDir = dir; _pubSpd = spd; _pubT = T;
        Wx.Dir = dir; Wx.Spd = spd; Wx.Variable = false;
        if (Wx.Gust > 0 && Wx.Gust < spd + 5) Wx.Gust = 0;
        string grp = $"{dir:000}{spd:00}{(Wx.Gust > 0 ? $"G{Wx.Gust:00}" : "")}KT";
        var rx = new Regex(@"\b(\d{3}|VRB)\d{2,3}(G\d{2,3})?KT\b");
        Wx.Raw = rx.IsMatch(Wx.Raw) ? rx.Replace(Wx.Raw, grp, 1) : $"{Apt.Code} {grp} {Wx.Raw}".Trim();
        Atis = NextAtis(Atis);
        _advKey = "";
        Sys($"ATIS Information {Atis}: Wind {dir:000}° {spd} kt.");
    }

    static char NextAtis(char c) => c >= 'Z' || c < 'A' ? 'A' : (char)(c + 1);

    // ------------------------------------------------------------------ runway change

    string _advKey = "";
    string? _adv;
    /// <summary>The runway use the advice proposes, as text ("Landungen 25L, Starts 25C").</summary>
    public string AdvicePlan = "";

    /// <summary>
    /// Why the runway direction should change ("Rückenwind 7 kt auf 25L"), or null while every runway in use is within
    /// the wind limits or the wind offers nothing better.
    /// </summary>
    public string? RunwayChangeAdvice()
    {
        string key = $"{Wx.Dir}/{Wx.Spd}/{Wx.Gust}/" + string.Concat(L.AllEnds.Select(e => (int)e.Use));
        if (key == _advKey) return _adv;
        _advKey = key; _adv = null;
        var bad = L.AllEnds.Where(e => e.Use != RunwayUse.Off && !WindWithin(e))
                           .OrderBy(e => Wx.Headwind(e.Heading)).FirstOrDefault();
        if (bad == null) return null;
        var prop = ProposedConfig();
        if (prop.All(kv => kv.Key.Use == kv.Value)) return null;
        if (prop.Where(kv => kv.Value != RunwayUse.Off).Any(kv => !WindWithin(kv.Key))) return null;   // nothing better available
        float hw = Wx.Headwind(bad.Heading), xw = MathF.Abs(Wx.Crosswind(bad.Heading));
        _adv = hw < -5 ? $"Rückenwind {-hw:0} kt auf {bad.Ident}" : $"Seitenwind {xw:0} kt auf {bad.Ident}";
        AdvicePlan = DescribeConfig(prop);
        return _adv;
    }

    /// <summary>The runway use the wind asks for, without applying it.</summary>
    public Dictionary<RunwayEnd, RunwayUse> ProposedConfig()
    {
        var before = L.AllEnds.ToDictionary(e => e, e => e.Use);
        ConfigureRunwaysForWind();
        var prop = L.AllEnds.ToDictionary(e => e, e => e.Use);
        foreach (var (e, u) in before) e.Use = u;
        return prop;
    }

    public static string DescribeConfig(IEnumerable<KeyValuePair<RunwayEnd, RunwayUse>> cfg)
    {
        var l = cfg.ToList();
        string arr = string.Join("/", l.Where(kv => kv.Value is RunwayUse.Arr or RunwayUse.Both).Select(kv => kv.Key.Ident));
        string dep = string.Join("/", l.Where(kv => kv.Value is RunwayUse.Dep or RunwayUse.Both).Select(kv => kv.Key.Ident));
        return $"Landungen {arr}, Starts {dep}";
    }

    /// <summary>
    /// Change the runway direction for the current wind. Departures not yet on the runway get a new runway (taxiing ones a
    /// new route); arrivals on final continue to the old runway, and new arrivals wait until the opposite traffic is gone.
    /// </summary>
    public bool ChangeRunways()
    {
        var before = L.AllEnds.ToDictionary(e => e, e => e.Use);
        float oldScale = CapacityScale();
        ConfigureRunwaysForWind();
        if (L.AllEnds.All(e => before[e] == e.Use)) { Sys("Pistenbetrieb passt bereits zum Wind."); return false; }
        float scale = CapacityScale();
        if (oldScale > 0) { ArrPerHour *= scale / oldScale; DepPerHour *= scale / oldScale; }
        Atis = NextAtis(Atis);
        _advKey = "";
        RunwayChanges++;
        Sys($"Pistenwechsel: {DescribeConfig(L.AllEnds.Select(e => new KeyValuePair<RunwayEnd, RunwayUse>(e, e.Use)))} – ATIS Information {Atis}.", MsgKind.Good);
        ReassignDepartures();
        int last = Traffic.Count(o => o.Phase == Phase.Final && o.Rwy is { Arr: false });
        if (last > 0) Sys($"{last} Anflug/Anflüge landen noch in alter Richtung – Starts in Gegenrichtung erst danach.", MsgKind.Warning);
        return true;
    }

    /// <summary>Departures whose runway is no longer in use for take-off get the best runway in use (taxiing ones a new route).</summary>
    public void ReassignDepartures()
    {
        foreach (var ac in Traffic.ToList())
        {
            if (ac.IsArrival || ac.Collided || ac.Rwy is { Dep: true }) continue;
            switch (ac.Phase)
            {
                case Phase.AtStand:
                case Phase.Pushback:
                    ac.Rwy = DepEnds.OrderBy(e => Vector2.Distance(e.Start, ac.Pos) + MixedPenalty(e)).FirstOrDefault() ?? ac.Rwy;
                    if (ac.TaxiPlanned)
                    {
                        ac.TaxiPlanned = false; ac.PlannedOut = null; ac.Via.Clear();
                        Sys($"{ac.Callsign}: vorgeplante Rollroute wegen Pistenwechsel verworfen.", MsgKind.Warning);
                    }
                    break;
                case Phase.ReadyTaxi:
                    {
                        var best = DepEnds.Select(e => (e, r: PlanToRunway(ac, e))).Where(x => x.r != null).OrderBy(x => x.r!.Length + MixedPenalty(x.e) + QueuePenalty(x.e, ac)).FirstOrDefault();
                        if (best.e != null) ac.Rwy = best.e;
                        break;
                    }
                case Phase.TaxiOut when !ac.TakeoffClr && ac.Rwy != null && !ac.Rwy.Rwy.OnPavement(ac.Pos):
                    if (!RerouteToNewRunway(ac)) Sys($"{ac.Callsign}: keine Rollroute zur neuen Startbahn – bitte manuell führen.", MsgKind.Warning);
                    break;
            }
        }
    }

    /// <summary>
    /// New runway and route for a taxiing departure, straight on or after a 180° turn. Metres along a runway count fivefold:
    /// a departure just short of the old runway must not backtrack along it (EHAM: 3.7 km down 18R, the new landing runway).
    /// </summary>
    bool RerouteToNewRunway(Aircraft ac)
    {
        var (start, prev) = GraphStart(ac);
        (RunwayEnd e, GroundRoute r, bool turn, float cost)? best = null;
        foreach (var e in DepEnds)
        {
            foreach (bool turn in new[] { false, true })
            {
                if (turn && (prev < 0 || start < 0)) continue;
                var r = turn ? PlanToRunway(ac, e, (prev, start)) : PlanToRunway(ac, e);
                if (r == null) continue;
                float cost = r.Length + 5 * RunwayRun(r) + MixedPenalty(e) + QueuePenalty(e, ac) + (turn ? 150 : 0);
                if (best == null || cost < best.Value.cost) best = (e, r, turn, cost);
            }
        }
        if (best is not var (end, route, turned, _)) return false;
        ac.Rwy = end;
        ac.TakeoffClr = ac.LineUpClr = false;
        ApplyRoute(ac, route);
        if (turned) ac.Speed = 0;
        ac.Phase = Phase.TaxiOut;
        ac.ClearRequest();
        string via = route.Via.Length > 0 ? $" via {route.Via}" : "";
        string sVia = route.Via.Length > 0 ? $" via {Phrase.Taxiways(route.Via)}" : "";
        string turn1 = turned ? "turn around, " : "", sTurn = turned ? "make a one eighty, " : "";
        Atc(ac, $"runway change, {turn1}taxi to holding point runway {end.Ident}{via}", $"runway change, {sTurn}taxi to holding point {end.Spoken}{sVia}");
        Readback(ac, $"{(turned ? "Turning around, t" : "T")}axi to holding point runway {end.Ident}{via}", $"Taxi to holding point {end.Spoken}{sVia}");
        return true;
    }

    /// <summary>Metres of the route on runway pavement (crossings are short, backtracks long).</summary>
    static float RunwayRun(GroundRoute r)
    {
        float m = 0;
        for (int i = 0; i < r.SegRunway.Length && i + 1 < r.Cum.Length; i++)
            if (r.SegRunway[i]) m += r.Cum[i + 1] - r.Cum[i];
        return m;
    }

    static bool Opposite(RunwayEnd a, RunwayEnd b) => MathF.Abs(Geo.AngleDiff(a.Heading, b.Heading)) > 150;

    /// <summary>An arrival on final for a runway flown in the opposite direction: a take-off from <paramref name="e"/> would climb into it.</summary>
    public Aircraft? OppositeArrival(RunwayEnd? e) =>
        e == null ? null : Traffic.FirstOrDefault(o => o.Phase == Phase.Final && o.Rwy != null && Opposite(o.Rwy, e) && o.Dist > 0);

    /// <summary>Departure lined up or rolling (or cleared) on a runway flown opposite to <paramref name="e"/>: no new arrival for e yet.</summary>
    bool OppositeDeparture(RunwayEnd e) =>
        Traffic.Any(o => !o.IsArrival && o.Rwy != null && Opposite(o.Rwy, e) &&
                         (o.Phase is Phase.LinedUp or Phase.TakeoffRoll || (o.Phase == Phase.TaxiOut && (o.TakeoffClr || o.LineUpClr))));
}
