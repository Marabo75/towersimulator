using System.Numerics;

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
        if (_front && MathF.Abs(Geo.AngleDiff(_wDir, _tDir)) < 1 && MathF.Abs(_tSpd - _wSpd) < 0.5f)
        {
            _front = false; WindTrend = "";
            if (_rain) SetSky(9999, 5000, false, 15);   // the rain moves on with the front
        }
        bool sky = SkyTick(dt);

        int dir = (int)MathF.Round(_wDir / 10f) * 10; if (dir <= 0) dir += 360;
        int spd = (int)MathF.Round(_wSpd);
        // like a real ATIS: a new information only on a significant change, and not more often than every two minutes
        bool settled = !_front && (dir != _pubDir || spd != _pubSpd) && MathF.Abs(Geo.AngleDiff(_wDir, _tDir)) < 1 && MathF.Abs(_tSpd - _wSpd) < 0.5f;
        if (T - _pubT >= 120 && (sky || MathF.Abs(Geo.AngleDiff(_pubDir, dir)) >= 30 || Math.Abs(spd - _pubSpd) >= 5 || (settled && (MathF.Abs(Geo.AngleDiff(_pubDir, dir)) >= 20 || Math.Abs(spd - _pubSpd) >= 3)))) PublishWx(dir, spd);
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
        // a front brings rain and low cloud (IMC); light wind without a front sometimes lets fog form
        if (front) SetSky(_wxRng.Next(30, 71) * 100, _wxRng.Next(7, 15) * 100, true, minutes * 0.6);
        else if (_fogEnd < 0 && _tSpd <= 7 && _wxRng.NextDouble() < 0.25) StartFog();
        int td = (int)MathF.Round(_tDir / 10f) * 10; if (td <= 0) td += 360;
        if (front)
        {
            WindTrend = $"dreht auf {td:000}° {(int)MathF.Round(_tSpd)} kt";
            Sys($"Wetter: Front zieht durch – Wind dreht in den nächsten {sec / 60:0} min auf {td:000}° {(int)MathF.Round(_tSpd)} kt.", MsgKind.Warning);
        }
    }

    // ------------------------------------------------------------------ visibility and clouds

    float _vis = float.NaN, _visT, _ceil, _ceilT, _rVis, _rCeil;   // m / ft, rates in ln units per second
    double _fogEnd = -1;
    bool _rain;
    int _pubVis = 9999, _pubCeil = 5000;

    /// <summary>Low visibility procedures in force (visibility below 1500 m or ceiling below 500 ft).</summary>
    public bool Lvp => Wx.Lvp;

    void SkyInit()
    {
        _vis = _visT = Math.Min(Wx.VisM, 9999); _ceil = _ceilT = Math.Min(Wx.CeilFt, 5000);
        _pubVis = (int)_vis; _pubCeil = (int)_ceil;
    }

    /// <summary>Visibility and ceiling move towards new values within <paramref name="minutes"/>.</summary>
    void SetSky(float vis, float ceil, bool rain, double minutes)
    {
        if (float.IsNaN(_vis)) SkyInit();
        _visT = vis; _ceilT = ceil; _rain = rain;
        float sec = (float)Math.Max(60, minutes * 60);
        _rVis = MathF.Max(1e-5f, MathF.Abs(MathF.Log(_visT / _vis)) / sec);
        _rCeil = MathF.Max(1e-5f, MathF.Abs(MathF.Log(_ceilT / _ceil)) / sec);
    }

    /// <summary>Radiation fog in light wind: the visibility drops within 10 minutes and stays low for 25–50 minutes.</summary>
    public void StartFog(float? vis = null, double? lastsMin = null, double buildMin = 10)
    {
        float v = vis ?? _wxRng.Next(200, 1201);
        SetSky(v, v < 600 ? _wxRng.Next(1, 3) * 100 : _wxRng.Next(2, 5) * 100, false, buildMin);
        _fogEnd = T + 600 + (lastsMin ?? 25 + _wxRng.Next(0, 26)) * 60;
        Sys($"Wetter: Nebel zieht auf – Sicht sinkt in den nächsten 10 min auf etwa {RoundVis(v)} m.", MsgKind.Warning);
    }

    static float MoveLog(float cur, float target, float step)
    {
        if (MathF.Abs(MathF.Log(target / cur)) <= step) return target;
        return cur * MathF.Exp(MathF.Sign(target - cur) * step);
    }

    static int RoundVis(float v) => v >= 9999 ? 9999 : v >= 5000 ? (int)(v / 1000) * 1000 : v >= 800 ? (int)(v / 100) * 100 : (int)(v / 50) * 50;
    static int RoundCeil(float c) => c >= 5000 ? 5000 : (int)(c / 100) * 100;

    /// <summary>Sky part of the weather tick; true when the change is worth a new ATIS.</summary>
    bool SkyTick(float dt)
    {
        if (float.IsNaN(_vis)) SkyInit();
        if (_fogEnd > 0 && T >= _fogEnd)
        {
            _fogEnd = -1;
            SetSky(9999, 5000, false, 15);
            Sys("Wetter: Der Nebel löst sich auf – Sicht steigt in den nächsten 15 min.", MsgKind.Warning);
        }
        _vis = MoveLog(_vis, _visT, _rVis * dt);
        _ceil = MoveLog(_ceil, _ceilT, _rCeil * dt);
        int v = RoundVis(_vis), c = RoundCeil(_ceil);
        static string Cat(int v, int c) => v < 1500 || c < 500 ? "LVP" : v < 5000 || c < 1500 ? "IMC" : "VMC";
        if (Cat(v, c) != Cat(_pubVis, _pubCeil)) return true;
        float rv = MathF.Max(v, _pubVis) / (float)MathF.Max(1, MathF.Min(v, _pubVis)), rc = MathF.Max(c, _pubCeil) / (float)MathF.Max(1, MathF.Min(c, _pubCeil));
        return (rv >= 1.6f && MathF.Min(v, _pubVis) < 9999) || (rc >= 1.6f && MathF.Min(c, _pubCeil) < 5000);
    }

    /// <summary>New METAR and ATIS information from the current wind, visibility and clouds.</summary>
    void PublishWx(int dir, int spd)
    {
        bool wasLvp = Wx.Lvp, wasImc = Wx.Imc;
        _pubDir = dir; _pubSpd = spd; _pubT = T;
        Wx.Dir = dir; Wx.Spd = spd; Wx.Variable = false;
        if (Wx.Gust > 0 && Wx.Gust < spd + 5) Wx.Gust = 0;
        int v = RoundVis(_vis), c = RoundCeil(_ceil);
        _pubVis = v; _pubCeil = c;
        bool fog = _fogEnd > 0 || (!_rain && v < 5000);
        string phen = v < 1000 && fog ? "FG" : v < 5000 && fog ? "BR" : _rain ? (v < 4000 ? "RA" : "-RA") : "";
        string clouds = c >= 5000 ? (_rain ? "SCT020 BKN040" : "FEW030") : v < 1000 && fog ? $"VV{c / 100:000}" : $"{(c < 1000 ? "OVC" : "BKN")}{c / 100:000}";
        float dew = fog ? Wx.TempC - 0.5f : _rain ? Wx.TempC - 2 : Wx.TempC - 7;
        static string Tc(float t) => (t < 0 ? "M" : "") + $"{MathF.Abs(MathF.Round(t)):00}";
        string grp = $"{dir:000}{spd:00}{(Wx.Gust > 0 ? $"G{Wx.Gust:00}" : "")}KT";
        // from the first change on the weather is our own development, no longer the real report
        Wx.Raw = string.Join(" ", new[] { Apt.Code, $"{Utc:ddHHmm}Z", grp, $"{v:0000}", phen, clouds, $"{Tc(Wx.TempC)}/{Tc(dew)}", $"Q{Wx.Qnh}" }.Where(s => s.Length > 0));
        Wx.Live = false;
        Wx.ParseRaw();
        Atis = NextAtis(Atis);
        _advKey = "";
        string sky = v < 9999 || c < 5000 ? $", Sicht {(v >= 9999 ? "über 10 km" : v + " m")}{(c < 5000 ? $", Wolken {c} ft" : "")}" : "";
        Sys($"ATIS Information {Atis}: Wind {dir:000}° {spd} kt{sky}.");
        if (Wx.Lvp && !wasLvp) Sys("LVP in Kraft – Anflüge mit mindestens 6 NM Abstand, Rollen höchstens 10 kt.", MsgKind.Warning);
        else if (!Wx.Lvp && wasLvp) Sys("LVP aufgehoben – normale Abstände und Rollgeschwindigkeiten.", MsgKind.Good);
        else if (Wx.Imc && !wasImc) Sys("Instrumentenwetter (IMC).");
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
    public void ReassignDepartures(Func<RunwayEnd, bool>? invalid = null, string why = "runway change", string whyDe = "Pistenwechsel")
    {
        foreach (var ac in Traffic.ToList())
        {
            if (ac.IsArrival || ac.Collided || ac.Rwy == null) continue;
            if (invalid == null ? ac.Rwy.Dep : !invalid(ac.Rwy)) continue;
            switch (ac.Phase)
            {
                case Phase.AtStand:
                case Phase.Pushback:
                    ac.Rwy = OpenDepEnds.OrderBy(e => Vector2.Distance(e.Start, ac.Pos) + MixedPenalty(e)).FirstOrDefault() ?? ac.Rwy;
                    if (ac.TaxiPlanned)
                    {
                        ac.TaxiPlanned = false; ac.PlannedOut = null; ac.Via.Clear();
                        Sys($"{ac.Callsign}: vorgeplante Rollroute wegen {whyDe} verworfen.", MsgKind.Warning);
                    }
                    break;
                case Phase.ReadyTaxi:
                    {
                        var best = OpenDepEnds.Select(e => (e, r: PlanToRunway(ac, e))).Where(x => x.r != null).OrderBy(x => x.r!.Length + MixedPenalty(x.e) + QueuePenalty(x.e, ac)).FirstOrDefault();
                        if (best.e != null) ac.Rwy = best.e;
                        break;
                    }
                case Phase.TaxiOut when !ac.TakeoffClr && ac.Rwy != null && !ac.Rwy.Rwy.OnPavement(ac.Pos):
                    if (!RerouteToNewRunway(ac, why)) Sys($"{ac.Callsign}: keine Rollroute zur neuen Startbahn – bitte manuell führen.", MsgKind.Warning);
                    break;
            }
        }
    }

    /// <summary>
    /// New runway and route for a taxiing departure, straight on or after a 180° turn. Metres along a runway count fivefold:
    /// a departure just short of the old runway must not backtrack along it (EHAM: 3.7 km down 18R, the new landing runway).
    /// </summary>
    bool RerouteToNewRunway(Aircraft ac, string why = "runway change")
    {
        var (start, prev) = GraphStart(ac);
        (RunwayEnd e, GroundRoute r, bool turn, float cost)? best = null;
        foreach (var e in OpenDepEnds)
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
        Atc(ac, $"{why}, {turn1}taxi to holding point runway {end.Ident}{via}", $"{why}, {sTurn}taxi to holding point {end.Spoken}{sVia}");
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
