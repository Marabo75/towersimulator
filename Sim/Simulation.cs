using System.Numerics;

namespace TowerSim;

public enum Density { Low, Medium, High }

public sealed partial class Simulation
{
    public readonly AirportLayout L;
    public readonly AirportInfo Apt;
    public readonly AirportDatabase Db;
    public readonly Weather Wx;
    public readonly Random Rng;
    public readonly VoiceOutput Voice;

    public readonly List<Aircraft> Traffic = new();
    public readonly List<RadioMsg> Log = new();
    readonly List<RadioMsg> _pending = new();
    readonly List<(double t, Aircraft ac)> _reentry = new();
    readonly Dictionary<Runway, (double t, Wake w)> _lastTakeoff = new();

    public double T;
    public DateTime StartUtc = DateTime.UtcNow;   // set by the restore constructor too (and by tests)
    public DateTime Utc => StartUtc.AddSeconds(T);
    public int Score, Landings, Departures, GoArounds, Incidents;
    public string Station;
    public string DepFreq, AppFreq;
    public char Atis;
    public float ArrPerHour, DepPerHour;
    double _nextArr, _nextDep;
    int _nextId = 1;
    readonly HashSet<string> _usedCallsigns = new();
    public const float SpawnDistNm = 10f;

    public Simulation(AirportLayout layout, AirportDatabase db, Weather wx, Density density, VoiceOutput voice, int? seed = null, LiveTraffic? live = null)
    {
        Rng = seed.HasValue ? new Random(seed.Value) : new Random();
        _wxRng = seed.HasValue ? new Random(seed.Value * 7919 + 17) : new Random();   // own stream: weather on/off keeps the traffic identical
        L = layout; Apt = layout.Info; Db = db; Wx = wx; Voice = voice; Wx.ParseRaw(); LiveFeed = live;
        L.RecordSplits = true;
        string city = Apt.City.Length > 0 ? Apt.City : Apt.Name;
        foreach (var cut in new[] { " am ", " an der ", " im ", "/", ",", " (", "-" })
        {
            int ci = city.IndexOf(cut, StringComparison.Ordinal);
            if (ci > 2) city = city[..ci];
        }
        Station = city + " Tower";
        Atis = (char)('A' + Rng.Next(0, 26));
        DepFreq = $"{Rng.Next(119, 136)}.{Rng.Next(0, 40) * 25:000}".Replace("1000", "975");
        AppFreq = $"{Rng.Next(118, 136)}.{Rng.Next(0, 40) * 25:000}";
        ConfigureRunwaysForWind();
        // movements per hour: one mixed-mode runway handles ~35/h, parallel systems a lot more
        float scale = CapacityScale();
        float per = density switch { Density.Low => 6f, Density.High => 17f, _ => 11f };
        ArrPerHour = DepPerHour = per * scale;
        InitialTraffic();
    }

    // ------------------------------------------------------------------ runway configuration

    public void ConfigureRunwaysForWind()
    {
        var ends = L.AllEnds.ToList();
        if (ends.Count == 0) return;
        // runways flown in the same direction as `b` (parallels and near-parallels of similar length)
        List<RunwayEnd> Group(RunwayEnd b) => ends.Where(e => e.Usable && MathF.Abs(Geo.AngleDiff(e.Heading, b.Heading)) < 25 && e.Rwy.Length >= 0.55f * b.Rwy.Length).ToList();
        // like real towers: among the directions within the wind limits (tailwind <= 5 kt, crosswind <= 20 kt)
        // take the one with the most runways; only in strong wind does the best headwind decide alone
        bool Within(RunwayEnd e) => WindWithin(e);
        var best = ends.Where(e => e.Usable).DefaultIfEmpty(ends[0])
            .OrderByDescending(e => Within(e))
            .ThenByDescending(e => Within(e) ? Group(e).Count : 0)
            .ThenByDescending(e => Wx.Headwind(e.Heading) + e.Rwy.Length / 10000f).First();
        foreach (var e in ends) e.Use = RunwayUse.Off;
        var active = Group(best);
        // order parallel runways side by side and use a segregated / mixed mode like real multi-runway airports
        var normal = new Vector2(-best.Dir.Y, best.Dir.X);
        // where are the stands? (arrivals land on the outer runway and cross departure-only runways)
        var c = L.Stands.Count > 0 ? new Vector2(L.Stands.Average(s => s.P.X), L.Stands.Average(s => s.P.Y)) : Vector2.Zero;
        float Off(RunwayEnd e) => Vector2.Dot((e.Rwy.P1 + e.Rwy.P2) / 2 - c, normal);
        if (active.Count == 1)
        {
            active[0].Use = RunwayUse.Both;
            // no parallel runway: land on one runway and depart from a converging one, as LOWW does (land 34, depart 29)
            var pair = DivergentPair(ends.Where(e => e.Usable && Within(e)).ToList());
            if (pair is var (arr, dep)) { active[0].Use = RunwayUse.Off; arr.Use = RunwayUse.Arr; dep.Use = RunwayUse.Dep; }
        }
        else
        {
            var pos = active.Where(e => Off(e) >= 0).OrderBy(Off).ToList();
            var neg = active.Where(e => Off(e) < 0).OrderBy(e => -Off(e)).ToList();
            var main = pos.Count >= neg.Count ? pos : neg;
            var other = main == pos ? neg : pos;
            if (main.Count == 1 && other.Count >= 1) { main[0].Use = RunwayUse.Arr; foreach (var e in other) e.Use = RunwayUse.Dep; }
            else
            {
                for (int i = 0; i < main.Count; i++) main[i].Use = i == main.Count - 1 ? RunwayUse.Arr : RunwayUse.Dep;
                // two runways on the other side too (LFPG): land on the outer one, depart from the inner one there as well
                if (other.Count >= 2) for (int i = 0; i < other.Count; i++) other[i].Use = i == other.Count - 1 ? RunwayUse.Arr : RunwayUse.Dep;
                else foreach (var e in other) e.Use = RunwayUse.Both;
            }
            // a landing runway needs exits it can use in this direction (EHAM 36L: the rapid exits all face 18R).
            // Without them every arrival rolls to the end and backtracks – use it for departures only, as long as another
            // runway with exits keeps taking arrivals. Moving the arrivals elsewhere would make them cross active runways.
            foreach (var a in active.Where(e => e.Arr && LandingExits(e) == 0).ToList())
            {
                if (active.Any(e => e != a && e.Arr && LandingExits(e) > 0)) { a.Use = RunwayUse.Dep; continue; }
                var d = active.Where(e => e.Use == RunwayUse.Dep && LandingExits(e) > 0).OrderByDescending(LandingExits).FirstOrDefault();
                if (d != null) (a.Use, d.Use) = (d.Use, a.Use);
            }
            // departure runways but no landing-only one left (EHAM 36L lost its arrivals for lack of exits): the mixed
            // runway takes the arrivals alone instead of queueing departures behind them
            if (active.Any(e => e.Use == RunwayUse.Dep) && !active.Any(e => e.Use == RunwayUse.Arr))
                foreach (var e in active.Where(e => e.Use == RunwayUse.Both && LandingExits(e) > 0)) e.Use = RunwayUse.Arr;
        }
        AddDependentDepartures(ends.Where(e => e.Usable && Within(e)).ToList());
    }

    const float DepClimb = 6000, FinalLen = 15000;
    static (Vector2 a, Vector2 b) DepPath(RunwayEnd e) => (e.Start, e.Start + e.Dir * (e.Rwy.Length + DepClimb));

    /// <summary>
    /// Extra departure-only runway off the main direction, as EDDF uses 18 West beside the 07/25 parallels. Only runways the
    /// traffic reaches without crossing an active runway (EHAM 04/24 failed on that: 7× more stopped aircraft), that cross no
    /// active runway, and whose departure path stays clear of go-arounds and other departure paths. A departure path through a
    /// final makes the runway dependent: take-offs wait for a gap in that approach (<see cref="DependentConflict"/>).
    /// </summary>
    void AddDependentDepartures(List<RunwayEnd> cand)
    {
        bool Cuts((Vector2 a, Vector2 b) p, Vector2 c, Vector2 d) => Geo.SegIntersect(p.a, p.b, c, d, out _, out _, out _);
        foreach (var e in cand.OrderByDescending(e => Wx.Headwind(e.Heading)))
        {
            var active = L.AllEnds.Where(x => x.Use != RunwayUse.Off).ToList();
            if (active.Count == 0) return;
            if (active.Any(x => x.Rwy == e.Rwy || MathF.Abs(Geo.AngleDiff(x.Heading, e.Heading)) < 25)) continue;
            if (e.Rwy.Crossings.Any(c => active.Any(x => x.Rwy == c.Other))) continue;
            var path = DepPath(e);
            bool clash = active.Any(x =>
                (x.Arr && Cuts(path, x.Threshold, x.Threshold + x.Dir * (x.Rwy.Length + DepClimb))) ||   // go-around
                (x.Dep && Cuts(path, DepPath(x).a, DepPath(x).b)));
            var blocked = active.Select(x => x.Rwy).ToHashSet();
            if (clash || ReachableShare(e.Rwy, blocked) < 0.8f) continue;
            // nor may it stand in the way of the other runways' traffic (EHAM 04: everyone else would have to cross it)
            bool cutsOthers = blocked.Any(x =>
            {
                var without = blocked.Where(b => b != x).ToHashSet();
                float before = ReachableShare(x, without);
                without.Add(e.Rwy);
                return ReachableShare(x, without) < before - 0.05f;
            });
            if (cutsOthers) continue;
            e.Use = RunwayUse.Dep;
        }
    }

    /// <summary>Share of the stands from which <paramref name="target"/> is reachable without touching one of <paramref name="blocked"/>.</summary>
    float ReachableShare(Runway target, HashSet<Runway> blocked)
    {
        var stands = L.Stands.Where(s => !s.Bad && s.Node >= 0).ToList();
        if (stands.Count == 0) return 0;
        var seen = new bool[L.Nodes.Count];
        var q = new Queue<int>();
        foreach (int n in target.Nodes) { seen[n] = true; q.Enqueue(n); }
        while (q.Count > 0)
        {
            int n = q.Dequeue();
            foreach (int ei in L.Nodes[n].Edges)
            {
                int m = L.Edges[ei].Other(n);
                if (seen[m]) continue;
                if (L.Nodes[m].OnRunway is { } rw && rw != target && blocked.Contains(rw)) continue;
                seen[m] = true; q.Enqueue(m);
            }
        }
        return stands.Count(s => seen[s.Node]) / (float)stands.Count;
    }

    /// <summary>
    /// Dependent runway: an arrival that will be over the point where our departure path cuts its final within
    /// <paramref name="lookSec"/> seconds (or passed it less than 15 s ago). Null when the take-off is free.
    /// </summary>
    public Aircraft? DependentConflict(Aircraft ac, float lookSec = 45)
    {
        var e = ac.Rwy;
        if (e == null) return null;
        var path = DepPath(e);
        foreach (var x in ArrEnds)
        {
            if (x.Rwy == e.Rwy) continue;
            if (!Geo.SegIntersect(path.a, path.b, x.Threshold - x.Dir * FinalLen, x.Threshold, out var at, out _, out _)) continue;
            float dx = Vector2.Distance(at, x.Threshold);
            foreach (var o in Traffic)
                if (o.Phase == Phase.Final && o.Rwy == x && (o.Dist - dx) / MathF.Max(o.Speed, 50) is var t && t > -15 && t < lookSec) return o;
        }
        return null;
    }

    /// <summary>
    /// Landing runway end plus departure runway end on two non-parallel runways that do not cross on the ground, where the
    /// departures stay out of the final approach (and, if possible, out of the go-around path). Null if there is none.
    /// </summary>
    (RunwayEnd arr, RunwayEnd dep)? DivergentPair(List<RunwayEnd> cand)
    {
        (RunwayEnd, RunwayEnd)? best = null; float bestScore = float.MinValue;
        foreach (var a in cand)
            foreach (var d in cand)
            {
                if (a.Rwy == d.Rwy || MathF.Abs(Geo.AngleDiff(a.Heading, d.Heading)) < 25 || a.Rwy.Crossings.Any(c => c.Other == d.Rwy)) continue;
                if (LandingExits(a) == 0) continue;
                var d1 = d.Start; var d2 = d.Start + d.Dir * (d.Rwy.Length + 6000);
                if (Geo.SegIntersect(d1, d2, a.Threshold - a.Dir * 15000, a.Threshold, out _, out _, out _)) continue;   // through the final
                bool goAround = Geo.SegIntersect(d1, d2, a.Threshold, a.Threshold + a.Dir * (a.Rwy.Length + 6000), out _, out _, out _);
                float score = (goAround ? -100 : 0) + Wx.Headwind(a.Heading) + Wx.Headwind(d.Heading) + LandingExits(a) * 0.1f;
                if (score > bestScore) { bestScore = score; best = (a, d); }
            }
        return best;
    }

    /// <summary>Exits a landing on <paramref name="e"/> can take between 900 m past the threshold and 300 m before the end.</summary>
    int LandingExits(RunwayEnd e)
    {
        float thr = e.AlongFromStart(e.Threshold);
        return e.Rwy.Exits.Count(x =>
        {
            if (Vector2.Dot(x.Out, e.Dir) < -0.25f) return false;
            float d = e.AlongFromStart(L.Nodes[x.Node].P) - thr;
            return d > 900 && d < e.Rwy.Length - thr - 300;
        });
    }

    public IEnumerable<RunwayEnd> ArrEnds => L.AllEnds.Where(e => e.Arr);
    public IEnumerable<RunwayEnd> DepEnds => L.AllEnds.Where(e => e.Dep);

    /// <summary>
    /// Metres of extra taxi a crew accepts to avoid a mixed-mode runway when a departure-only runway is open, or a dependent
    /// runway that has to wait for gaps in a crossing approach (EDDF 18 West is the overflow for 07C, not the first choice).
    /// </summary>
    public float MixedPenalty(RunwayEnd e) => (e.Use == RunwayUse.Both && L.AllEnds.Any(o => o.Use == RunwayUse.Dep) ? 3000 : 0) + (IsDependent(e) ? DependentPenalty : 0);

    const float DependentPenalty = 3000;   // EDDF 90 runs: 0 / 1500 / 3000 / 6000 m all within noise of each other and of no 18 at all

    /// <summary>The departure path of this end cuts the final of an active arrival runway.</summary>
    public bool IsDependent(RunwayEnd e)
    {
        var p = DepPath(e);
        return ArrEnds.Any(x => x.Rwy != e.Rwy && Geo.SegIntersect(p.a, p.b, x.Threshold - x.Dir * FinalLen, x.Threshold, out _, out _, out _));
    }

    /// <summary>Metres of extra taxi a crew accepts per departure already heading for that runway.</summary>
    float QueuePenalty(RunwayEnd e, Aircraft me) =>
        1000 * Traffic.Count(o => o != me && o.Rwy == e && !o.IsArrival && o.Phase is Phase.TaxiOut or Phase.LinedUp);

    // ------------------------------------------------------------------ radio

    public void Atc(Aircraft ac, string text, string speech)
    {
        var m = new RadioMsg { Time = T, From = "TWR", Text = $"{ac.Callsign}, {text}", Speech = $"{ac.Spoken}, {speech}", Kind = MsgKind.Atc, Ac = ac, Voice = Voice.AtcVoice };
        Log.Add(m);
        Voice.Say(m.Speech, m.Voice, 2, atc: true, station: "TWR");   // controllers talk briskly
        TowerTransmits(m.Text);
    }

    public void Pilot(Aircraft ac, string text, string speech, double delay = -1)
    {
        if (delay < 0) delay = 1.2 + Rng.NextDouble();
        _pending.Add(new RadioMsg { Time = T + delay, From = ac.Callsign, Text = text, Speech = speech, Kind = MsgKind.Pilot, Ac = ac, Voice = Voice.PilotVoice(ac.VoiceSeed) });
    }


    public void Sys(string text, MsgKind kind = MsgKind.System) => Log.Add(new RadioMsg { Time = T, From = "", Text = text, Kind = kind });

    void Penalty(int pts, string reason, Aircraft? ac = null, string? cause = null)
    {
        Score -= pts;
        Stats.AddPenalty(cause ?? reason, pts);
        Sys($"−{pts}: {reason}{(ac != null ? " (" + ac.Callsign + ")" : "")}", MsgKind.Warning);
    }

    void Bonus(int pts, string reason) { Score += pts; Stats.AddBonus(reason, pts); }

    // ------------------------------------------------------------------ main update

    public void Update(float dt)
    {
        while (dt > 0)
        {
            float step = MathF.Min(dt, 0.1f);
            Step(step);
            dt -= step;
        }
    }

    void Step(float dt)
    {
        T += dt;
        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            if (_pending[i].Time > T) continue;
            var m = _pending[i];
            if (m.Ac != null && m.Ac.Phase == Phase.Gone) { _pending.RemoveAt(i); continue; }
            if (!PilotMayTransmit(m)) continue;   // frequency busy or blocked: postponed, stays pending
            _pending.RemoveAt(i);
            Log.Add(m);
            bool atc = m.Kind == MsgKind.Atc;   // the tower repeating ("I say again") or asking after a blocked call
            if (atc) TowerTransmits(m.Text);
            Transmitted(m);
            Voice.Say(m.Speech, m.Voice, 2, atc: atc, seed: m.Ac?.VoiceSeed ?? 0, station: atc ? "TWR" : m.From);
        }
        if (Log.Count > 400) Log.RemoveRange(0, 100);

        if (WeatherChanges) WeatherTick();
        RunwayEventTick(dt);
        Spawner();
        TrackRequests();
        BuildUpcoming();
        foreach (var ac in Traffic.ToList())
        {
            if (ac.Collided) { ac.Speed = 0; if (T - ac.Timer > 90) Remove(ac); continue; }
            if (ac.LineUpBehind != null) { if (ac.Phase == Phase.TaxiOut) UpdateConditional(ac); else ac.LineUpBehind = null; }
            switch (ac.Phase)
            {
                case Phase.Final: UpdateFinal(ac, dt); break;
                case Phase.Landing: UpdateLanding(ac, dt); break;
                case Phase.Pushback: if (T >= ac.Timer) UpdateGround(ac, dt); break;
                case Phase.Vacated:
                case Phase.TaxiIn:
                case Phase.TaxiOut: UpdateGround(ac, dt); break;
                case Phase.Parked: UpdateParked(ac); break;
                case Phase.AtStand: UpdateAtStand(ac); break;
                case Phase.ReadyTaxi: UpdateReadyTaxi(ac); break;
                case Phase.LinedUp: UpdateLinedUp(ac); break;
                case Phase.TakeoffRoll: UpdateTakeoffRoll(ac, dt); break;
                case Phase.Airborne: UpdateAirborne(ac, dt); break;
                case Phase.GoAround: UpdateGoAround(ac, dt); break;
            }
            if (ac.Request != Req.None && !ac.Standby && T > ac.NextWaitPenalty)
            {
                ac.NextWaitPenalty = T + 60;
                Score -= 2;
                Stats.AddPenalty("Anfrage länger als 2 min offen", 2);
                if (T - ac.RequestTime < 190) Sys($"{ac.Callsign} wartet seit über 2 Minuten auf eine Antwort (−2/min)", MsgKind.Warning);
            }
        }
        CheckCollisions();
        Traffic.RemoveAll(a => a.Phase == Phase.Gone);
    }

    void Remove(Aircraft ac)
    {
        if (ac.Stand != null && ac.Stand.Occupant == ac) ac.Stand.Occupant = null;
        ac.Phase = Phase.Gone;
        _usedCallsigns.Remove(ac.Callsign);
    }

    // ------------------------------------------------------------------ airborne arrivals

    static float FinalAlt(float dist, float td) => dist > 0 ? 50 + dist / Geo.Nm * 318f : MathF.Max(0, 50 - (-dist) / MathF.Max(td, 1) * 50);

    /// <summary>Ground speed (m/s) on final at <paramref name="dist"/> metres before the threshold: 180 kt at most beyond 5 NM, then down to Vapp.</summary>
    float FinalGs(AircraftType t, float dist, RunwayEnd end)
    {
        float nm = dist / Geo.Nm;
        float vapp = t.VappKt;
        float ias = nm > 5 ? MathF.Min(180, vapp + 45) : nm > 3.5f ? vapp + (nm - 3.5f) / 1.5f * 45 * 0.8f : vapp;
        if (nm <= 3.5f && nm > 0) ias = vapp + 5 * nm / 3.5f;
        if (dist < 0) ias = vapp - 5;
        return MathF.Max(40, ias - Wx.Headwind(end.Heading)) * Geo.Kt;
    }

    /// <summary>Seconds until an aircraft of type <paramref name="t"/> at <paramref name="dist"/> metres reaches the threshold.</summary>
    float TimeToThreshold(AircraftType t, float dist, RunwayEnd end)
    {
        float time = 0;
        for (float d = dist; d > 0; d -= 200) time += MathF.Min(200, d) / FinalGs(t, d, end);
        return time;
    }

    void UpdateFinal(Aircraft ac, float dt)
    {
        var end = ac.Rwy!;
        float gs = FinalGs(ac.Type, ac.Dist, end);
        ac.Speed = gs;
        ac.Dist -= gs * dt;
        ac.Pos = end.Threshold - end.Dir * ac.Dist;
        ac.Heading = end.Heading;
        ac.Alt = FinalAlt(ac.Dist, ac.TdDist);

        if (!ac.LandClr && !ac.Reminded && ac.Dist < 2.2f * Geo.Nm)
        {
            ac.Reminded = true;
            Pilot(ac, $"{Station}, {ac.Callsign}, short final {end.Ident}, request landing clearance",
                $"{Station}, {ac.Spoken}, short final, {end.Spoken}, request landing clearance", 0.3);
            ac.Ask(Req.Landing, T);
        }

        if (ac.Dist < 0.35f * Geo.Nm && ac.Dist > 0)
        {
            if (!ac.LandClr)
            {
                StartGoAround(ac, "no landing clearance");
                Penalty(20, "Durchstarten – keine Landefreigabe", ac);
                return;
            }
            var blocker = RunwayBlocker(end.Rwy, ac);
            if (blocker != null)
            {
                StartGoAround(ac, "runway occupied");
                Penalty(40, $"Durchstarten – Piste belegt durch {blocker.Callsign}", ac, "Durchstarten – Piste belegt");
                return;
            }
        }

        if (ac.Dist <= -ac.TdDist) Touchdown(ac);
    }

    /// <summary>Next arrival on final for this runway end and its seconds to the threshold (for the runway status display).</summary>
    public (Aircraft ac, float eta)? NextArrival(RunwayEnd e)
    {
        (Aircraft, float)? best = null;
        foreach (var o in Traffic)
        {
            if (o.Phase != Phase.Final || o.Rwy != e) continue;
            float t = TimeToThreshold(o.Type, MathF.Max(0, o.Dist), e);
            if (best == null || t < best.Value.Item2) best = (o, t);
        }
        return best;
    }

    /// <summary>Seconds until an aircraft on final reaches its threshold.</summary>
    public float EtaSeconds(Aircraft a) => a.Phase == Phase.Final && a.Rwy != null ? TimeToThreshold(a.Type, MathF.Max(0, a.Dist), a.Rwy) : 0;

    /// <summary>Seconds since the last take-off from this runway, or null if there was none yet.</summary>
    public double? SinceTakeoff(Runway r) => _lastTakeoff.TryGetValue(r, out var l) ? T - l.t : null;

    public Aircraft? RunwayBlocker(Runway r, Aircraft? except)
    {
        foreach (var c in Checks) if (c.Active && c.Rwy == r && c.Vehicle != except) return c.Vehicle;   // inspection vehicle
        return TrafficOnRunway(r, except);
    }

    Aircraft? TrafficOnRunway(Runway r, Aircraft? except)
    {
        foreach (var o in Traffic)
        {
            if (o == except || !o.IsGround || o.Phase == Phase.Gone) continue;
            if (o.Phase == Phase.TakeoffRoll && o.Rwy?.Rwy == r) return o;
            if (r.OnPavement(o.Pos)) return o;
        }
        return null;
    }

    void StartGoAround(Aircraft ac, string reason)
    {
        ac.Phase = Phase.GoAround;
        ac.LandClr = false;
        ac.ClearRequest();
        if (ac.Emergency != Emergency.None) Penalty(30, $"Notfall {ac.Callsign} musste durchstarten", ac, "Notfall durchgestartet");
        GoArounds++;
        Pilot(ac, $"Going around ({reason}), {ac.Callsign}", $"Going around, {ac.Spoken}", 0.5);
        Sys($"{ac.Callsign} startet durch.", MsgKind.Warning);
        if (ac.Stand != null && ac.Stand.Occupant == ac) { ac.Stand.Occupant = null; ac.Stand = null; }
    }

    void UpdateGoAround(Aircraft ac, float dt)
    {
        ac.Alt = MathF.Min(3000, ac.Alt + 2000f / 60f * dt);
        ac.Speed = MathF.Min(190 * Geo.Kt, ac.Speed + 1.2f * dt);
        ac.Pos += Geo.HeadingVec(ac.Heading) * ac.Speed * dt;
        ac.Timer += dt;
        if (ac.Pos.Length() > 9000 || ac.Alt >= 3000)
        {
            // back to approach, re-sequenced for another approach
            Remove(ac);
            _usedCallsigns.Add(ac.Callsign);
            _reentry.Add((T + 360 + Rng.Next(0, 240), ac));
            Sys($"{ac.Callsign} an Approach übergeben, erneuter Anflug in einigen Minuten.");
        }
    }

    // ------------------------------------------------------------------ landing roll

    void Touchdown(Aircraft ac)
    {
        var end = ac.Rwy!;
        ac.Phase = Phase.Landing;
        ac.Alt = 0;
        ac.ClearRequest();
        float along = end.AlongFromStart(ac.Pos);
        var exit = ChooseExit(ac, along, ac.Speed, ac.ExitReq);
        ac.Exit = exit;
        var (pts, ids) = ExitPath(ac, exit);
        ac.Route = GroundRoute.Build(L, pts, ids, null, rollout: true);
        ac.S = 0;
        if (ac.TaxiInClr) ExtendToStand(ac);
    }

    public IEnumerable<RunwayExit> ExitsAhead(Aircraft ac)
    {
        var end = ac.Rwy!;
        float along = ac.Phase == Phase.Final ? end.AlongFromStart(end.Threshold) + ac.TdDist : end.AlongFromStart(ac.Pos);
        return end.Rwy.Exits
            .Where(x => Vector2.Dot(x.Out, end.Dir) > -0.25f && end.AlongFromStart(L.Nodes[x.Node].P) > along + 120 && x.Name.Length > 0)
            .GroupBy(x => x.Name).Select(g => g.OrderBy(x => end.AlongFromStart(L.Nodes[x.Node].P)).First())
            .OrderBy(x => end.AlongFromStart(L.Nodes[x.Node].P));
    }

    RunwayExit? ChooseExit(Aircraft ac, float alongTd, float v, string? prefer)
    {
        var end = ac.Rwy!;
        // which side of the runway do we want to leave to? (towards the assigned stand / the aprons)
        Vector2 goal = ac.Stand?.P ?? (L.Stands.Count > 0 ? new Vector2(L.Stands.Average(s => s.P.X), L.Stands.Average(s => s.P.Y)) : Vector2.Zero);
        var side = new Vector2(-end.Dir.Y, end.Dir.X);
        float goalSide = MathF.Sign(Vector2.Dot(goal - end.Threshold, side));
        RunwayExit? best = null; float bestScore = float.MaxValue;
        RunwayExit? farthest = null; float farScore = float.MinValue;
        foreach (var x in end.Rwy.Exits)
        {
            float dot = Vector2.Dot(x.Out, end.Dir);
            if (dot < -0.25f) continue;
            float d = end.AlongFromStart(L.Nodes[x.Node].P) - alongTd;
            if (d < 60) continue;
            var xp = ExitClearPath(ac, x);
            if (xp == null) continue;
            // the pilot avoids exits where somebody is standing or coming the other way (the controller's choice is obeyed)
            bool occupied = ExitOccupied(ac, xp);
            float ang = MathF.Acos(Math.Clamp(dot, -1, 1)) * 180 / MathF.PI;
            float vex = ang <= 40 ? 12 : ang <= 65 ? 7 : 4.5f;
            bool rightSide = MathF.Sign(Vector2.Dot(x.Out, side)) == goalSide;
            if (rightSide && d - (occupied ? 10000 : 0) > farScore) { farScore = d - (occupied ? 10000 : 0); farthest = x; }
            if (prefer != null && x.Name == prefer)
            {
                if (d >= (v * v - vex * vex) / (2 * 2.6f)) return x;
                continue;
            }
            float need = (v * v - vex * vex) / (2 * 1.5f);
            if (d < need) continue;
            float score = d + (rightSide ? 0 : 1500) + (x.Name.Length == 0 ? 150 : 0) + (occupied ? 3000 : 0);
            if (score < bestScore) { bestScore = score; best = x; }
        }
        if (prefer != null && best != null)
            Pilot(ac, $"Unable {prefer}, vacating via {best.Name}", $"Unable {Phrase.Spell(prefer)}, vacating via {Phrase.Spell(best.Name)}, {ac.Spoken}");
        return best ?? farthest;
    }

    /// <summary>Shortest legal path from a runway exit to the first node clear of the runway's protected area.</summary>
    List<int>? ExitClearPath(Aircraft ac, RunwayExit exit)
    {
        var r = exit.Edge >= 0 ? ac.Rwy!.Rwy : null;
        if (r == null) return null;
        float clearDist = r.HoldDist + ac.Type.LengthM / 2 + 12;
        int first = L.Edges[exit.Edge].Other(exit.Node);
        var path = Router.Find(L, first, exit.Node,
            n => L.Nodes[n].OnRunway == null && !r.InZone(L.Nodes[n].P, clearDist, 80) && !L.Runways.Any(o => o != r && o.InZone(L.Nodes[n].P, o.HoldDist))
                 ? 0 : null,
            new Router.Options { RunwayFactor = 200, AvoidRunway = r });
        if (path == null) return null;
        // don't accept detours: an exit must lead off the runway quickly
        float len = 0;
        for (int i = 1; i < path.Count; i++) len += Vector2.Distance(L.Nodes[path[i - 1]].P, L.Nodes[path[i]].P);
        if (len > 900) return null;
        path.Insert(0, exit.Node);
        return path;
    }

    /// <summary>During the rollout: the planned exit got blocked -> take another one that is still reachable.</summary>
    void ReconsiderExit(Aircraft ac)
    {
        if (ac.Vacated || ac.Exit == null || ac.ExitReq != null || T - ac.LastExitCheck < 1) return;
        ac.LastExitCheck = T;
        var end = ac.Rwy!;
        float along = end.AlongFromStart(ac.Pos);
        if (end.AlongFromStart(L.Nodes[ac.Exit.Node].P) - along < 60) return;   // already turning off
        var cur = ExitClearPath(ac, ac.Exit);
        if (cur == null || !ExitOccupied(ac, cur)) return;
        var x = ChooseExit(ac, along, ac.Speed, null);
        if (x == null || x == ac.Exit) return;
        var xp = ExitClearPath(ac, x);
        if (xp == null || ExitOccupied(ac, xp)) return;
        ac.Exit = x;
        var (pts, ids) = ExitPath(ac, x);
        ac.Route = GroundRoute.Build(L, pts, ids, null, rollout: true);
        ac.S = 0;
        if (ac.TaxiInClr) ExtendToStand(ac);
    }

    /// <summary>Somebody stands on the exit path, or taxis on it towards the runway.</summary>
    bool ExitOccupied(Aircraft ac, List<int> path)
    {
        foreach (var b in Traffic)
        {
            if (b == ac || !b.IsGround || b.Phase is Phase.Gone or Phase.TakeoffRoll) continue;
            bool atStand = b.Phase is Phase.Parked or Phase.AtStand;
            float rr = (ac.Type.Radius + b.Type.Radius * (atStand ? 0.7f : 1f)) * 0.85f + 2;
            for (int i = 1; i < path.Count; i++)
            {
                var pa = L.Nodes[path[i - 1]].P; var pb = L.Nodes[path[i]].P;
                if (Geo.DistPointSeg(b.Pos, pa, pb, out _) >= rr) continue;
                if (!b.Moving || b.Route == null) return true;
                var seg = pb - pa;
                if (seg.LengthSquared() > 0.01f && Vector2.Dot(b.Route.DirAt(b.S), Vector2.Normalize(seg)) < 0.3f) return true;
            }
        }
        return false;
    }

    (List<Vector2> pts, List<int> ids) ExitPath(Aircraft ac, RunwayExit? exit)
    {
        var end = ac.Rwy!;
        var pts = new List<Vector2> { ac.Pos };
        var ids = new List<int> { -1 };
        var path = exit != null ? ExitClearPath(ac, exit) : null;
        if (path == null)
        {
            pts.Add(end.Opp.Start - end.Dir * 60); ids.Add(-1);
            return (pts, ids);
        }
        foreach (int n in path) { pts.Add(L.Nodes[n].P); ids.Add(n); }
        return (pts, ids);
    }

    void UpdateLanding(Aircraft ac, float dt)
    {
        ReconsiderExit(ac);
        UpdateGround(ac, dt);
        UpdateEmergencyRollout(ac);
        if (!ac.Vacated && !ac.Rwy!.Rwy.InZone(ac.Pos, ac.Rwy.Rwy.HoldDist + 5, 60))
        {
            ac.Vacated = true;
            Landings++;
            Bonus(10, "Landung");
            if (ac.Emergency != Emergency.None) Bonus(30, "Notfall sicher abgewickelt");
            MaybeDebris(ac);
            string via = ac.Exit?.Name is { Length: > 0 } n ? n : "";
            if (ac.TaxiInClr)
            {
                ac.Phase = Phase.TaxiIn;
                Pilot(ac, $"Runway {ac.Rwy.Ident} vacated{(via != "" ? " via " + via : "")}", $"{ac.Spoken}, runway vacated", 0.5);
            }
            else
            {
                ac.Phase = Phase.Vacated;
                if (ac.Stand == null) AssignArrivalStand(ac);
                Pilot(ac, $"{Station}, {ac.Callsign}, vacated {ac.Rwy.Ident}{(via != "" ? " via " + via : "")}, request taxi{(ac.Stand != null ? " to stand " + ac.Stand.Ref : "")}",
                    $"{Station}, {ac.Spoken}, runway vacated{(via != "" ? " via " + Phrase.Spell(via) : "")}, request taxi", 0.8);
                ac.Ask(Req.TaxiIn, T);
            }
        }
        else if (ac.Phase == Phase.Landing && ac.Route != null && ac.S >= ac.Route.Length - 0.5f && ac.Speed < 0.2f)
        {
            // stopped without being able to vacate (e.g. no exit) – needs a taxi instruction
            ac.Phase = Phase.Vacated;
            SetNodeFromRouteEnd(ac);
            ac.Route = null;
            if (ac.Stand == null) AssignArrivalStand(ac);
            Pilot(ac, $"{ac.Callsign}, on runway {ac.Rwy!.Ident}, request taxi", $"{ac.Spoken}, request taxi instructions", 0.5);
            ac.Ask(Req.TaxiIn, T);
        }
    }

    void ExtendToStand(Aircraft ac)
    {
        if (ac.Route == null || ac.Stand == null) return;
        var r = ac.Route;
        int end = r.NodeIds.LastOrDefault(x => x >= 0, -1);
        int idx = r.NodeIds.LastIndexOf(end);
        int prev = -1;
        for (int i = idx - 1; i >= 0; i--) if (r.NodeIds[i] >= 0) { prev = r.NodeIds[i]; break; }
        if (end < 0) return;
        var path = Router.FindVia(L, end, prev, ac.Via, n => n == ac.Stand.Node ? 0 : null, new Router.Options { AllowStand1 = ac.Stand, Extra = FlowCost(ac), AvoidCrossing = ArrRunways() });
        if (path == null) return;
        var pts = r.Pts.Take(idx + 1).ToList();
        var ids = r.NodeIds.Take(idx + 1).ToList();
        foreach (int n in path.Skip(1)) { pts.Add(L.Nodes[n].P); ids.Add(n); }
        float s = ac.S;
        var cleared = r.Holds.Where(h => h.Cleared).Select(h => (h.Rwy, h.S)).ToList();
        ac.Route = GroundRoute.Build(L, pts, ids, null, rollout: true);
        foreach (var h in ac.Route.Holds) if (cleared.Any(c => c.Rwy == h.Rwy && MathF.Abs(c.S - h.S) < 5)) h.Cleared = true;
        ac.S = s;
    }

    // ------------------------------------------------------------------ ground movement

    float TrafficStop(Aircraft a, float look)
    {
        a.Blocker = null;
        if (a.Route == null) return float.MaxValue;
        var myDir = a.Route.DirAt(a.S);
        var leaders = Leaders(a, look);
        for (float d = 5; d < look; d += 5)
        {
            float s = a.S + d;
            if (s > a.Route.Length + 2) break;
            var p = a.Route.PointAt(s);
            // in trail: keep clear of the leader's next stretch too, not only of its body – on a sharp turn the leader's
            // onward path swings back towards us (EGLL: EIN67TD turned 95° and found BAW2TX, close behind, in its way)
            foreach (var (b, pts) in leaders)
            {
                float rr = (a.Type.Radius + b.Type.Radius) * 0.85f + 2;
                foreach (var q in pts)
                    if (Vector2.Distance(q, p) < rr) { a.Blocker = b; return MathF.Max(0, d - 6); }
            }
            foreach (var b in Traffic)
            {
                if (b == a || !b.IsGround || b.Phase == Phase.Gone) continue;
                bool atStand = b.Phase is Phase.Parked or Phase.AtStand || (b.Phase == Phase.Pushback && b.S < 0.5f);
                float rr = (a.Type.Radius + b.Type.Radius * (atStand ? 0.7f : 1f)) * 0.85f + 2;
                float db = Vector2.Distance(b.Pos, p);
                if (atStand && b.Phase == Phase.Pushback && WaitsOn(b, a) && db > (a.Type.Radius + b.Type.Radius) * 0.65f) continue;   // the push waits for me
                if (db > rr) continue;
                if (Vector2.Dot(b.Pos - a.Pos, myDir) < -2) continue;   // behind me
                // mutual wait (b is waiting for me): the lower id goes first unless we meet head-on
                if (b.Blocker == a && !b.Moving && b.Route != null && db > (a.Type.Radius + b.Type.Radius) * 0.6f
                    && b.Phase != Phase.Pushback)
                {
                    float hd = Vector2.Dot(b.Route.DirAt(b.S), myDir);
                    if (hd > -0.5f && a.Id < b.Id) continue;
                }
                if (b.Moving && b.Route != null)
                {
                    var bdir = b.Route.DirAt(b.S);
                    bool approaching = Vector2.Dot(bdir, p - b.Pos) > 0;
                    // first come, first served – but only for real crossings, never for head-on or in-trail traffic
                    float cross = MathF.Abs(Vector2.Dot(bdir, myDir));
                    bool crossing = cross < 0.85f && Vector2.Distance(a.Pos, b.Pos) > rr + 10;
                    if (crossing && approaching && (db > d + 2 || (MathF.Abs(db - d) <= 2 && a.Id < b.Id))) continue;
                }
                a.Blocker = b;
                return MathF.Max(0, d - 6);
            }
        }
        return float.MaxValue;
    }

    /// <summary>
    /// Taxiing aircraft that <paramref name="a"/> follows in trail (a's route ahead runs through their position in the same
    /// direction), with sample points of their next 100 m.
    /// </summary>
    List<(Aircraft b, List<Vector2> pts)> Leaders(Aircraft a, float look)
    {
        var res = new List<(Aircraft, List<Vector2>)>();
        if (a.Route == null || a.Phase is not (Phase.TaxiOut or Phase.TaxiIn or Phase.Vacated)) return res;
        foreach (var b in Traffic)
        {
            if (b == a || b.Route == null || b.Phase is not (Phase.TaxiOut or Phase.TaxiIn or Phase.Vacated) || b.Reverse) continue;
            if (Vector2.Distance(a.Pos, b.Pos) > look + 60) continue;
            var bdir = b.Route.DirAt(b.S);
            bool follows = false;
            for (float d = 0; d < look + 60 && a.S + d <= a.Route.Length; d += 5)
                if (Vector2.Distance(a.Route.PointAt(a.S + d), b.Pos) < 6 && Vector2.Dot(a.Route.DirAt(a.S + d), bdir) > 0.7f) { follows = true; break; }
            if (!follows) continue;
            var pts = new List<Vector2>();
            for (float d = 10; d <= 100 && b.S + d <= b.Route.Length; d += 5) pts.Add(b.Route.PointAt(b.S + d));
            res.Add((b, pts));
        }
        return res;
    }

    void UpdateGround(Aircraft ac, float dt)
    {
        // giving way in a side branch (may switch to the onward route, so before the route is read)
        float giveWayStop = ac.GiveWayFor != null ? GiveWayStop(ac) : float.MaxValue;
        var r = ac.Route;
        if (r == null) { ac.Speed = 0; return; }
        bool rollout = ac.Phase == Phase.Landing;
        float decel = rollout ? 1.9f : 1.0f;
        float stopS = r.Length;
        RouteHold? nextHold = null;
        float nose = ac.Type.LengthM * 0.5f + 3;
        foreach (var h in r.Holds)
        {
            if (h.Cleared) continue;
            float at = h.S - nose;
            if (at < ac.S - 3) continue;
            nextHold = h;
            stopS = MathF.Min(stopS, MathF.Max(ac.S, at));
            break;
        }
        float vmax = 99;
        if (ac.HoldPos || ac.StopUntil > T) vmax = 0;
        float look = ac.Speed * ac.Speed / (2 * decel) + 35 + ac.Type.LengthM * 0.5f;
        float tstop = TrafficStop(ac, MathF.Min(look, 260));
        if (tstop < float.MaxValue) stopS = MathF.Min(stopS, ac.S + tstop);
        ac.FlowWaitFor = null;
        if (ac.Phase == Phase.Pushback && ac.S < 0.5f && !ac.Returning && !PushClear(ac)) stopS = ac.S;
        if (ac.Phase is Phase.TaxiIn or Phase.TaxiOut or Phase.Vacated || (ac.Phase == Phase.Pushback && ac.S < 0.5f && !ac.Returning))
        {
            float fs = FlowStop(ac);
            if (fs < float.MaxValue && ac.Phase == Phase.Pushback) stopS = ac.S;   // never stop half-way through a push: wait at the stand
            else if (fs < float.MaxValue && fs > ac.S - 2) stopS = MathF.Min(stopS, MathF.Max(ac.S, fs));
            else ac.FlowWaitFor = null;
            if (ac.FlowWaitFor != null && ac.Speed < 0.2f && ac.Blocker == null) ac.Blocker = ac.FlowWaitFor;
        }

        stopS = MathF.Min(stopS, giveWayStop);
        int si = r.SegIndex(ac.S);
        vmax = MathF.Min(vmax, r.SegCap[Math.Min(si, r.SegCap.Length - 1)]);
        if (ac.Reverse) vmax = MathF.Min(vmax, 1.6f);
        if (Lvp && ac.Phase is Phase.TaxiIn or Phase.TaxiOut or Phase.Vacated && !r.SegRunway[Math.Min(si, r.SegRunway.Length - 1)]) vmax = MathF.Min(vmax, 5.2f);   // LVP: 10 kt
        for (int i = si + 1; i < r.Pts.Count && r.Cum[i] - ac.S < 600; i++)
        {
            float dd = r.Cum[i] - ac.S;
            vmax = MathF.Min(vmax, MathF.Sqrt(r.VertexLimit[i] * r.VertexLimit[i] + 2 * decel * dd));
            if (i < r.SegCap.Length) vmax = MathF.Min(vmax, MathF.Sqrt(r.SegCap[i] * r.SegCap[i] + 2 * decel * dd));
        }
        float toStop = MathF.Max(0, stopS - ac.S);
        vmax = MathF.Min(vmax, MathF.Sqrt(2 * decel * toStop));
        if (toStop < 0.4f) vmax = 0;

        if (ac.Speed > vmax) ac.Speed = MathF.Max(vmax, ac.Speed - (rollout ? 3.0f : 2.0f) * dt);
        else ac.Speed = MathF.Min(vmax, ac.Speed + (ac.Reverse ? 0.3f : 0.6f) * dt);
        ac.S = MathF.Min(ac.S + ac.Speed * dt, MathF.Max(stopS, ac.S));
        ac.Pos = r.PointAt(ac.S);
        var dir = r.DirAt(ac.S);
        float target = Geo.HeadingOf(ac.Reverse ? -dir : dir);
        float diff = Geo.AngleDiff(ac.Heading, target);
        float maxTurn = 45 * dt * MathF.Max(1, ac.Speed / 3);
        ac.Heading = Geo.Norm360(ac.Heading + Math.Clamp(diff, -maxTurn, maxTurn));

        // blocked by other traffic for a long time -> tell the controller
        if (ac.Blocker != null && ac.Speed < 0.1f)
        {
            if (ac.BlockedSince < 0) ac.BlockedSince = T;
            else if (!ac.BlockReported && T - ac.BlockedSince > 40)
            {
                ac.BlockReported = true;
                Pilot(ac, $"{ac.Callsign}, holding, traffic {ac.Blocker.Callsign} is blocking our taxi route", $"{ac.Spoken}, we are holding, traffic ahead is blocking our route", 0.3);
            }
        }
        else if (ac.Blocker == null) { ac.BlockedSince = -1; ac.BlockReported = false; }

        // an aircraft parked on our route after it was planned, or a standoff where it (indirectly) waits for us
        // -> look for a way around it or turn around
        if (ac.Blocker is { } sb && ac.Speed < 0.1f && ac.BlockedSince >= 0 && T - ac.BlockedSince > 20 && T - ac.LastReroute > 60 && ac.AutoReroutes < 3
            && ac.Phase is Phase.TaxiIn or Phase.TaxiOut && !ac.HoldPos
            && (sb.Phase is Phase.Parked or Phase.AtStand || (sb.Phase == Phase.Pushback && sb.S < 0.5f)
                || (!sb.Moving && WaitsOn(sb, ac))))
            RerouteAround(ac, sb);

        // pilot calls at holding points
        if (nextHold != null && !nextHold.Requested)
        {
            float distToHold = nextHold.S - nose - ac.S;
            bool lineUp = nextHold.LineUp && ac.Phase == Phase.TaxiOut;
            bool first = ac.Blocker == null || Vector2.Distance(ac.Blocker.Pos, ac.Route!.PointAt(nextHold.S)) > Vector2.Distance(ac.Pos, ac.Route.PointAt(nextHold.S));
            if (first && ((lineUp && distToHold < 150) || distToHold < 40 || (ac.Speed < 0.2f && distToHold < 5)) && !(lineUp && QueuedBehind(ac, nextHold.S)))
            {
                nextHold.Requested = true;
                if (lineUp)
                {
                    if (!ac.TakeoffClr && !ac.LineUpClr)
                    {
                        Pilot(ac, $"{Station}, {ac.Callsign}, ready for departure runway {ac.Rwy!.Ident}",
                            $"{Station}, {ac.Spoken}, ready for departure, {ac.Rwy.Spoken}", 0.3);
                        ac.Ask(Req.Departure, T);
                    }
                }
                else
                {
                    var end = nextHold.Rwy;
                    Pilot(ac, $"{ac.Callsign}, approaching runway {end.Name}, request crossing",
                        $"{ac.Spoken}, holding short runway {Phrase.Runway(end.E1.Ident).Replace("runway ", "")}, request crossing", 0.3);
                    ac.Ask(Req.Crossing, T);
                }
            }
        }

        // route complete
        if (ac.S >= r.Length - 0.3f && ac.Speed < 0.05f)
            RouteComplete(ac);
    }

    void SetNodeFromRouteEnd(Aircraft ac)
    {
        var r = ac.Route!;
        int end = -1, prev = -1;
        for (int i = r.NodeIds.Count - 1; i >= 0; i--)
        {
            if (r.NodeIds[i] < 0) continue;
            if (end < 0) end = r.NodeIds[i];
            else { prev = r.NodeIds[i]; break; }
        }
        ac.AtNode = end; ac.BehindNode = prev;
    }

    void RouteComplete(Aircraft ac)
    {
        switch (ac.Phase)
        {
            case Phase.Pushback when ac.Returning && ac.Stand != null:
                BackOnStand(ac);
                Pilot(ac, $"{ac.Callsign}, back on stand {ac.Stand.Ref}", $"{ac.Spoken}, back on stand", 0.5);
                break;
            case Phase.Pushback:
                ac.Route = null;
                ac.Reverse = false;
                if (ac.Stand != null && ac.Stand.Occupant == ac) ac.Stand.Occupant = null;
                ac.Stand = null;
                ac.Phase = Phase.ReadyTaxi;
                ac.Timer = T + 6 + Rng.Next(0, 18);
                if (ac.TaxiPlanned) StartPlannedTaxi(ac);   // AtNode/BehindNode were set by BuildPushback
                break;
            case Phase.TaxiIn:
                ac.Route = null;
                ac.Phase = Phase.Parked;
                if (ac.Stand != null) { ac.Heading = ac.Stand.Heading; ac.Pos = ac.Stand.P; ac.Stand.Occupant = ac; }
                ac.TurnaroundAt = T + 60 * (ac.Type.Wake >= Wake.H ? Rng.Next(15, 30) : Rng.Next(6, 16));
                Bonus(5, "Am Stand");
                ac.Emergency = Emergency.None; ac.EmergencyStopped = false; ac.StopUntil = 0;   // handled; the turnaround flies normally
                ac.ClearRequest();
                break;
            case Phase.Vacated:
                SetNodeFromRouteEnd(ac);
                ac.Route = null;
                break;
            case Phase.TaxiOut:
                if (ac.Rwy != null && ac.Rwy.Rwy.OnPavement(ac.Pos))
                {
                    ac.Phase = Phase.LinedUp;
                    ac.LinedUpAt = T;
                    ac.Heading = ac.Rwy.Heading;
                    ac.Route = null;
                }
                else { SetNodeFromRouteEnd(ac); ac.Route = null; ac.Phase = Phase.ReadyTaxi; }
                break;
        }
    }

    // ------------------------------------------------------------------ stands, pushback

    void UpdateParked(Aircraft ac)
    {
        ac.Speed = 0;
        if (ac.Stand != null) { ac.Pos = ac.Stand.P; ac.Heading = ac.Stand.Heading; }
    }

    void UpdateAtStand(Aircraft ac)
    {
        ac.Speed = 0;
        if (ac.Request == Req.None && !ac.Standby && T >= ac.Timer && ac.Timer > 0)
        {
            ac.Timer = 0;
            Pilot(ac, $"{Station}, {ac.Callsign}, stand {ac.Stand?.Ref}, information {Atis}, request pushback",
                $"{Station}, {ac.Spoken}, stand {Phrase.Spell(ac.Stand?.Ref ?? "")}, information {Phrase.Letter(Atis)}, request push back", 0);
            ac.Ask(Req.Pushback, T);
        }
    }

    void UpdateReadyTaxi(Aircraft ac)
    {
        ac.Speed = 0;
        if (ac.Request == Req.None && !ac.Standby && ac.Timer > 0 && T >= ac.Timer)
        {
            ac.Timer = 0;
            // the crew expects the departure runway with the shortest taxi
            var best = OpenDepEnds.Select(e => (e, r: PlanToRunway(ac, e))).Where(x => x.r != null).OrderBy(x => x.r!.Length + MixedPenalty(x.e) + QueuePenalty(x.e, ac)).FirstOrDefault();
            if (best.e != null) ac.Rwy = best.e;
            Pilot(ac, $"{ac.Callsign}, ready for taxi", $"{ac.Spoken}, ready for taxi", 0);
            ac.Ask(Req.Taxi, T);
        }
    }

    GroundRoute? BuildPushback(Aircraft ac)
    {
        var st = ac.Stand;
        if (st == null) return null;
        int cur = st.Node;
        var pts = new List<Vector2> { st.P };
        var ids = new List<int> { cur };
        int prevE = -1, prevNode = -1;
        for (int guard = 0; guard < 40; guard++)
        {
            int nextE = -1;
            foreach (int ei in L.Nodes[cur].Edges)
            {
                var e = L.Edges[ei];
                if (ei == prevE || e.Kind != EdgeKind.Stand) continue;
                if (e.Stand != null && !e.Stand.SameSpot(st)) continue;   // MARS: the small LOWW C37 is pushed over the large one's lead-in
                nextE = ei; break;
            }
            if (nextE < 0) break;
            prevNode = cur;
            cur = L.Edges[nextE].Other(cur);
            prevE = nextE;
            pts.Add(L.Nodes[cur].P); ids.Add(cur);
            if (L.Nodes[cur].Edges.Any(x => L.Edges[x].Kind != EdgeKind.Stand)) break;
        }
        int junction = cur;
        // direction in which the aircraft will taxi afterwards
        Vector2 taxiDir = -Geo.HeadingVec(st.Heading);
        var dep = ac.Rwy ?? DepEnds.FirstOrDefault();
        if (dep != null)
        {
            var path = Router.Find(L, junction, prevNode, EntryCost(dep), new Router.Options { AvoidRunway = dep.Rwy, Extra = FlowCost(ac), AvoidCrossing = ArrRunways() });
            if (path != null && path.Count >= 2) taxiDir = Vector2.Normalize(L.Nodes[path[1]].P - L.Nodes[junction].P);
        }
        // push tail-first onto the taxilane, away from the taxi direction
        int pushEdge = -1; float bestDot = 9;
        foreach (int ei in L.Nodes[junction].Edges)
        {
            var e = L.Edges[ei];
            if (ei == prevE || e.Kind == EdgeKind.Stand || e.Kind == EdgeKind.Runway) continue;
            var d = Vector2.Normalize(L.Nodes[e.Other(junction)].P - L.Nodes[junction].P);
            float dot = Vector2.Dot(d, taxiDir);
            if (dot < bestDot) { bestDot = dot; pushEdge = ei; }
        }
        float pushLen = ac.Type.LengthM * 0.75f + 12;
        int ahead = junction, behind = -1;
        if (pushEdge >= 0)
        {
            int c = junction, e = pushEdge; float acc = 0;
            for (int guard = 0; guard < 30; guard++)
            {
                var ed = L.Edges[e];
                int nx = ed.Other(c);
                if (acc + ed.Len >= pushLen)
                {
                    var p = Vector2.Lerp(L.Nodes[c].P, L.Nodes[nx].P, (pushLen - acc) / ed.Len);
                    int mid = L.SplitEdge(e, p);
                    pts.Add(L.Nodes[mid].P); ids.Add(mid);
                    ahead = c; behind = mid == nx ? -1 : nx;
                    if (mid != nx) { cur = mid; } else cur = nx;
                    break;
                }
                acc += ed.Len;
                pts.Add(L.Nodes[nx].P); ids.Add(nx);
                ahead = c; c = nx; cur = nx;
                int next = -1;
                var din = Vector2.Normalize(L.Nodes[nx].P - L.Nodes[ed.Other(nx)].P);
                float bt = 999;
                foreach (int ei in L.Nodes[nx].Edges)
                {
                    if (ei == e || L.Edges[ei].Kind is EdgeKind.Stand or EdgeKind.Runway) continue;
                    var dout = L.Nodes[L.Edges[ei].Other(nx)].P - L.Nodes[nx].P;
                    float t = MathF.Abs(Geo.AngleDiff(Geo.HeadingOf(din), Geo.HeadingOf(dout)));
                    if (t < bt) { bt = t; next = ei; }
                }
                if (next < 0 || bt > 60) { behind = -1; break; }
                e = next;
            }
        }
        var route = GroundRoute.Build(L, pts, ids, null);
        for (int i = 0; i < route.SegCap.Length; i++) route.SegCap[i] = 1.6f;
        route.Holds.Clear();
        // after the push the nose points towards 'ahead'; the node behind the tail forbids reversing
        behind = -1;
        if (ahead != cur)
        {
            var fwd = Vector2.Normalize(L.Nodes[ahead].P - L.Nodes[cur].P);
            float bd = 0.3f;
            foreach (int ei in L.Nodes[cur].Edges)
            {
                int o = L.Edges[ei].Other(cur);
                if (o == ahead) continue;
                var d = L.Nodes[o].P - L.Nodes[cur].P;
                if (d.LengthSquared() < 0.01f) continue;
                float dot = -Vector2.Dot(Vector2.Normalize(d), fwd);
                if (dot > bd) { bd = dot; behind = o; }
            }
        }
        ac.AtNode = cur;
        ac.BehindNode = behind;
        return route;
    }

    Func<int, float?> EntryCost(RunwayEnd end)
    {
        var res = EntryCosts(end);
        return n => res.TryGetValue(n, out float c) ? c : null;
    }

    /// <summary>Runway entries a departure may use (full length or intersections with most of the runway left), with their cost.</summary>
    public Dictionary<int, float> EntryCosts(RunwayEnd end)
    {
        var r = end.Rwy;
        var entries = new Dictionary<int, float>();
        float minA = float.MaxValue;
        foreach (int n in r.Nodes)
        {
            if (!L.Nodes[n].Edges.Any(e => L.Edges[e].Kind != EdgeKind.Runway)) continue;
            float a = end.AlongFromStart(L.Nodes[n].P);
            if (a > r.Length * 0.5f) continue;
            minA = MathF.Min(minA, a);
            entries[n] = a;
        }
        var res = entries.Where(kv => kv.Value <= MathF.Max(minA + 200, r.Length * 0.22f))
                         .ToDictionary(kv => kv.Key, kv => MathF.Max(0, kv.Value - minA) * 2.5f);
        if (res.Count == 0) res = entries.ToDictionary(kv => kv.Key, kv => kv.Value * 2.5f);
        return res;
    }

    /// <summary>Runway a type needs for the take-off: the roll up to rotation at its mean acceleration, plus 30 % and 300 m.</summary>
    public static float RequiredTora(AircraftType t)
    {
        float vr = t.VrKt * Geo.Kt;
        return vr * vr / (2 * t.TakeoffAccel) * 1.3f + 300;
    }

    /// <summary>Runway left ahead of an entry node.</summary>
    public float ToraFrom(RunwayEnd end, int node) => end.Rwy.Length - end.AlongFromStart(L.Nodes[node].P);

    /// <summary>
    /// Entries the controller may choose in the route planner: the usual ones and every intersection further down that
    /// leaves enough runway for this type (a short-haul jet can skip the queue at the threshold).
    /// </summary>
    public HashSet<int> EntryOptions(RunwayEnd end, AircraftType t)
    {
        var res = EntryCosts(end).Keys.ToHashSet();
        float need = RequiredTora(t);
        foreach (int n in end.Rwy.Nodes)
            if (L.Nodes[n].Edges.Any(e => L.Edges[e].Kind != EdgeKind.Runway) && end.AlongFromStart(L.Nodes[n].P) >= 0 && ToraFrom(end, n) >= need)
                res.Add(n);
        return res;
    }

    // ------------------------------------------------------------------ departures

    void UpdateLinedUp(Aircraft ac)
    {
        ac.Speed = 0;
        if (ac.TakeoffClr && T - ac.LinedUpAt > 4)
        {
            ac.Phase = Phase.TakeoffRoll;
            ac.Heading = ac.Rwy!.Heading;
            var r = ac.Rwy.Rwy;
            if (DepartureSeparation(ac, out double since, out double need) && since < need)
                Penalty(25, $"Wirbelschleppen-/Abflugstaffelung unterschritten ({since:0}s statt {need:0}s)", ac, "Abflugstaffelung unterschritten");
            if (DependentConflict(ac) is { } dc)
                Penalty(25, $"Abhängige Piste: Start in den Anflug von {dc.Callsign}", ac, "Abhängige Piste: Start in den Anflug");
            _lastTakeoff[r] = (T, ac.Type.Wake);
        }
    }

    /// <summary>Another aircraft stands on our route between us and the holding point (we are number 2 or later).</summary>
    bool QueuedBehind(Aircraft ac, float holdS)
    {
        var r = ac.Route!;
        foreach (var o in Traffic)
        {
            if (o == ac || !o.IsGround || o.Phase is Phase.Parked or Phase.AtStand or Phase.TakeoffRoll) continue;
            float rr = (ac.Type.Radius + o.Type.Radius) * 0.85f;
            for (float s = ac.S + 4; s <= MathF.Min(holdS, r.Length); s += 6)
                if (Vector2.DistanceSquared(r.PointAt(s), o.Pos) < rr * rr) return true;
        }
        return false;
    }

    /// <summary>Time since the last departure from this (or a dependent parallel) runway and the wake / departure separation required.</summary>
    public bool DepartureSeparation(Aircraft ac, out double since, out double need)
    {
        since = need = 0;
        var r = ac.Rwy?.Rwy;
        if (r == null || !(_lastTakeoff.TryGetValue(r, out var last) || TryParallelTakeoff(r, out last))) return false;
        need = 60;
        if (last.w == Wake.J && ac.Type.Wake < Wake.J) need = ac.Type.Wake == Wake.H ? 120 : 180;
        else if (last.w == Wake.H && ac.Type.Wake < Wake.H) need = 120;
        since = T - last.t;
        return true;
    }

    bool TryParallelTakeoff(Runway r, out (double t, Wake w) last)
    {
        last = default;
        foreach (var o in L.Runways)
        {
            if (o == r || !_lastTakeoff.TryGetValue(o, out var lt)) continue;
            bool parallel = MathF.Abs(Geo.Cross(o.Dir, r.Dir)) < 0.2f && o.CrossDist((r.P1 + r.P2) / 2) < 760;
            if (parallel && lt.t > last.t) last = lt;
        }
        return last.t > 0;
    }

    void UpdateTakeoffRoll(Aircraft ac, float dt)
    {
        var end = ac.Rwy!;
        if (ac.Aborting)
        {
            ac.Speed = MathF.Max(0, ac.Speed - 3.5f * dt);
            ac.Pos += end.Dir * ac.Speed * dt;
            if (ac.Speed <= 0)
            {
                ac.Aborting = false;
                ac.TakeoffClr = ac.LineUpClr = false;
                ac.Phase = Phase.ReadyTaxi;
                var r = end.Rwy;
                int ahead = -1, behind = -1; float da = float.MaxValue, db = float.MaxValue;
                float my = end.AlongFromStart(ac.Pos);
                foreach (int n in r.Nodes)
                {
                    float a = end.AlongFromStart(L.Nodes[n].P) - my;
                    if (a >= 0 && a < da) { da = a; ahead = n; }
                    if (a < 0 && -a < db) { db = -a; behind = n; }
                }
                ac.AtNode = ahead; ac.BehindNode = behind;
                if (ahead >= 0) ac.Pos = L.Nodes[ahead].P;
                Pilot(ac, $"{ac.Callsign}, stopped on runway {end.Ident}, request taxi instructions", $"{ac.Spoken}, stopped on the runway, request taxi instructions", 0.5);
                ac.Ask(Req.Taxi, T);
            }
            return;
        }
        ac.Speed += ac.Type.TakeoffAccel * dt;
        ac.Pos += end.Dir * ac.Speed * dt;
        ac.Heading = end.Heading;
        if (ac.SpeedKt >= ac.Type.VrKt)
        {
            ac.Phase = Phase.Airborne;
            ac.Alt = 1;
            ac.ClearRequest();
            MaybeBirdStrike(ac);
        }
    }

    void UpdateAirborne(Aircraft ac, float dt)
    {
        float climb = ac.Type.ClimbFpm / 60f * (ac.Alt < 50 ? 0.5f : 1f);
        ac.Alt += climb * dt;
        float target = (ac.Alt < 1500 ? ac.Type.VrKt + 25 : ac.Alt < 3000 ? 210 : 250) * Geo.Kt;
        ac.Speed = MathF.Min(target, ac.Speed + 1.0f * dt);
        ac.Pos += Geo.HeadingVec(ac.Heading) * ac.Speed * dt;
        float dist = ac.Pos.Length();
        if (ac.Handed && (dist > 12000 || ac.Alt > 5000))
        {
            Departures++;
            Remove(ac);
        }
        else if (!ac.Handed && (ac.Alt > 4000 || dist > 15000))
        {
            Penalty(10, "Übergabe an Departure vergessen", ac);
            Departures++;
            Remove(ac);
        }
    }

    // ------------------------------------------------------------------ collisions

    public Action<Aircraft, Aircraft>? OnCollision;

    void CheckCollisions()
    {
        var g = Traffic.Where(a => a.IsGround && !a.Collided && a.Phase != Phase.Gone).ToList();
        for (int i = 0; i < g.Count; i++)
            for (int j = i + 1; j < g.Count; j++)
            {
                var a = g[i]; var b = g[j];
                if (a.Phase is Phase.Parked or Phase.AtStand && b.Phase is Phase.Parked or Phase.AtStand) continue;
                float d = Vector2.Distance(a.Pos, b.Pos);
                if (d < (a.Type.Radius + b.Type.Radius) * 0.55f && (a.Moving || b.Moving))
                {
                    OnCollision?.Invoke(a, b);
                    a.Collided = b.Collided = true;
                    a.Timer = b.Timer = T;
                    Incidents++;
                    Penalty(150, $"KOLLISION zwischen {a.Callsign} und {b.Callsign}!", null, "Kollision");
                }
            }
    }
}
