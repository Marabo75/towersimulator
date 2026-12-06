using System.Numerics;

namespace TowerSim;

public sealed partial class Simulation
{
    List<(Airline? al, float w, string[] fleet)>? _carriers;
    List<AirportInfo>? _destinations;

    List<(Airline? al, float w, string[] fleet)> Carriers()
    {
        if (_carriers != null) return _carriers;
        float longest = L.Runways.Count > 0 ? L.Runways.Max(r => r.Length) : 2500;
        bool TypeOk(string t)
        {
            var at = AircraftDb.Get(t);
            if (longest < 2100 && at.Wake >= Wake.H) return false;
            if (longest < 1500 && (at.Jet && at.SpanM > 30)) return false;
            if (longest < 1000 && at.Wake >= Wake.M) return false;
            if (at.Wake == Wake.J && (!Apt.Large || longest < 2900)) return false;
            if (L.Stands.Count > 0 && !L.Stands.Any(s => !s.Bad && s.MaxSpan >= at.SpanM * 0.9f && s.LeavesLaneFree(at))) return false;
            return true;
        }
        var list = new List<(Airline?, float, string[])>();
        foreach (var a in AirlineDb.All)
        {
            float w = 0;
            if (a.Country == Apt.Country) w = 12;
            else if (a.Continent == Apt.Continent) w = Apt.Large ? 2.5f : 1.5f;
            else if (a.Global && Apt.Large) w = 0.9f;
            if (a.Cargo) w *= 0.35f;
            if (w <= 0) continue;
            var fleet = a.Fleet.Where(TypeOk).ToArray();
            if (fleet.Length == 0) continue;
            // home carriers fly their widebodies only from big airports
            list.Add((a, w, fleet));
        }
        var ga = new[] { "C56X", "CL35", "GLF6", "PC12", "C172", "P28A" }.Where(TypeOk).ToArray();
        if (ga.Length > 0) list.Add((null, list.Count == 0 ? 10 : Apt.Large ? 0.6f : 2f, ga));
        if (list.Count == 0) list.Add((null, 1, new[] { "C172" }));
        _carriers = list;
        return list;
    }

    AirportInfo? PickOtherAirport(Aircraft ac)
    {
        _destinations ??= Db.Airports.Where(a => a.Large && a != Apt && a.Icao.Length == 4).ToList();
        if (_destinations.Count == 0) return null;
        bool longHaul = ac.Type.Wake >= Wake.H;
        for (int i = 0; i < 40; i++)
        {
            var d = _destinations[Rng.Next(_destinations.Count)];
            double km = Geo.DistM(Apt.Lat, Apt.Lon, d.Lat, d.Lon) / 1000;
            if (ac.Type.Wake == Wake.L && km > 600) continue;
            if (!ac.Type.Jet && km > 1200) continue;
            if (longHaul ? km < 2500 : km > 4500) continue;
            if (ac.Airline != null && !longHaul && ac.Airline.Continent != Apt.Continent && ac.Airline.Country != d.Country && ac.Airline.Continent != d.Continent) continue;
            return d;
        }
        return _destinations[Rng.Next(_destinations.Count)];
    }

    Aircraft CreateFlight(bool arrival)
    {
        var carriers = Carriers();
        float tot = carriers.Sum(c => c.w);
        float pick = (float)Rng.NextDouble() * tot;
        var c = carriers[0];
        foreach (var x in carriers) { pick -= x.w; if (pick <= 0) { c = x; break; } }
        var type = AircraftDb.Get(c.fleet[Rng.Next(c.fleet.Length)]);
        var ac = new Aircraft { Id = _nextId++, Type = type, Airline = c.al, IsArrival = arrival, VoiceSeed = Rng.Next(1000), SpawnTime = T };
        NewCallsign(ac);
        ac.Squawk = $"{Rng.Next(1, 8)}{Rng.Next(0, 8)}{Rng.Next(0, 8)}{Rng.Next(0, 8)}";
        ac.OtherAirport = PickOtherAirport(ac)?.Icao ?? "";
        return ac;
    }

    void NewCallsign(Aircraft ac)
    {
        _usedCallsigns.Remove(ac.Callsign);
        for (int tries = 0; tries < 50; tries++)
        {
            string cs, spoken;
            if (ac.Airline != null)
            {
                string num = Rng.Next(4) switch
                {
                    0 => Rng.Next(1, 100).ToString(),
                    1 => Rng.Next(100, 1000).ToString(),
                    2 => Rng.Next(1000, 9999).ToString(),
                    _ => Rng.Next(1, 100) + ((char)('A' + Rng.Next(26))).ToString() + ((char)('A' + Rng.Next(26))).ToString(),
                };
                cs = ac.Airline.Icao + num;
                spoken = ac.Airline.Callsign + " " + Phrase.Spell(num);
            }
            else
            {
                string pre = AirlineDb.RegPrefix.GetValueOrDefault(Apt.Country, "N");
                string rest = pre == "N"
                    ? Rng.Next(100, 999) + ((char)('A' + Rng.Next(26))).ToString() + ((char)('A' + Rng.Next(26))).ToString()
                    : new string(Enumerable.Range(0, 5 - pre.Replace("-", "").Length).Select(_ => (char)('A' + Rng.Next(26))).ToArray());
                cs = (pre + rest).Replace("-", "");
                spoken = Phrase.Spell(cs);
                if (ac.Type.Jet) { cs = cs.Length > 7 ? cs[..7] : cs; }
            }
            if (_usedCallsigns.Add(cs)) { ac.Callsign = cs; ac.Spoken = spoken; return; }
        }
    }

    static float SeparationNm(Wake lead, Wake follow)
    {
        return (lead, follow) switch
        {
            (Wake.J, Wake.J) => 4,
            (Wake.J, Wake.H) => 6,
            (Wake.J, Wake.M) => 7,
            (Wake.J, Wake.L) => 8,
            (Wake.H, Wake.H) => 4,
            (Wake.H, Wake.M) => 5,
            (Wake.H, Wake.L) => 6,
            (Wake.M, Wake.L) => 5,
            _ => 3
        };
    }

    double NextInterval(float perHour)
    {
        double mean = 3600.0 / Math.Max(0.5, perHour);
        return mean * (0.45 + 0.55 * -Math.Log(1 - Rng.NextDouble()));
    }

    void Spawner()
    {
        for (int i = _reentry.Count - 1; i >= 0; i--)
        {
            if (_reentry[i].t > T) continue;
            if (TrySpawnArrival(_reentry[i].ac)) _reentry.RemoveAt(i);
            else _reentry[i] = (T + 20, _reentry[i].ac);
        }
        LiveTick();
        if (T >= _nextArr)
        {
            float tf = TrafficFactor();   // daily pattern / curfew (1 without the option)
            _nextArr = LiveActive ? T + 30 : tf <= 0 ? T + 60 : TrySpawnArrival(null) ? T + NextIntervalNow(ArrPerHour, tf) : T + 15;   // live arrivals replace the generator
        }
        if (T >= _nextDep)
        {
            float tf = TrafficFactor();
            _nextDep = tf <= 0 ? T + 60 : TrySpawnDeparture() ? T + NextIntervalNow(DepPerHour, tf) : T + 20;
        }
        if (L.Stands.Count(s => s.Occupant == null) < 3)
        {
            var old = Traffic.Where(a => a.Phase == Phase.Parked).OrderBy(a => a.TurnaroundAt).FirstOrDefault();
            if (old != null) Remove(old);
        }
    }

    /// <summary>Time between two landings on a mixed runway while departures wait there.</summary>
    const float MixedGapS = 210;
    /// <summary>The same with two or more departures queued there (EHAM 18L, 250/10: mean departure wait 36 -> 33 s, the rest unchanged).</summary>
    const float Gap2S = 270;
    const float Q2M = 600;   // metres before the end of the route that count as "in the queue"
    /// <summary>Time between two landings while someone waits to cross the runway (vacate, 2.5 NM final, crossing).</summary>
    const float CrossGapS = 150;

    bool TrySpawnArrival(Aircraft? reuse, float? distNm = null)
    {
        // landing-only runways first; a mixed runway takes arrivals only when they have no gap
        // (EHAM 18L got more landings than 18R, and its departures queued behind them)
        var ends = ArrEnds.OrderBy(e => e.Use == RunwayUse.Both ? 1 : 0).ThenBy(_ => Rng.Next()).ToList();
        ends.RemoveAll(e => ArrivalsBlocked(e.Rwy));   // approach sends nobody to a runway under inspection or behind a MAYDAY
        if (ends.Count == 0) return false;
        var ac = reuse ?? CreateFlight(true);
        float dist = (distNm ?? SpawnDistNm + (float)Rng.NextDouble() * 0.6f) * Geo.Nm;
        // traffic waiting for this runway: departures at a mixed runway (holding point or lined up), or aircraft that want to
        // cross it – approach then leaves a bigger gap (EHAM 36R: BAW855 waited 8 min to cross a steady stream of landings)
        var gapFor = new Dictionary<RunwayEnd, float>();
        foreach (var e in ends)
        {
            bool waiting = e.Use == RunwayUse.Both && Traffic.Any(o => o.Rwy == e && (o.Phase == Phase.LinedUp || o.Request == Req.Departure && T - o.RequestTime > 30));
            // the queue behind the first one has not called yet: count the departures standing on the last few hundred metres to this runway
            int waitingDeps = !waiting ? 0 : Traffic.Count(o => o.Rwy == e && !o.IsArrival && (o.Phase == Phase.LinedUp || o.Phase == Phase.TaxiOut && o.Speed < 1 && o.Route != null && o.Route.Length - o.S < Q2M));
            if (waiting) gapFor[e] = waitingDeps >= 2 ? Gap2S : MixedGapS;
            else if (Traffic.Any(o => o.Request == Req.Crossing && T - o.RequestTime > 60 && NextHold(o)?.Rwy == e.Rwy)) gapFor[e] = CrossGapS;
        }
        // distance now, and time over the threshold: a jet behind a slow light aircraft closes in on final (LOWW: OEMZT,
        // a P28A, went around three times because the jets spawned behind it were still on the runway or overtook it)
        bool Gap(RunwayEnd e) => Traffic.Where(o => o.Phase == Phase.Final && o.Rwy == e).All(o =>
        {
            bool behind = o.Dist < dist;
            var (lead, follow) = behind ? (o.Type, ac.Type) : (ac.Type, o.Type);
            // LVP: at least 6 NM so the ILS sensitive area is clear before the next one is close in
            float sepNm = Lvp ? MathF.Max(6, SeparationNm(lead.Wake, follow.Wake)) : SeparationNm(lead.Wake, follow.Wake);
            float sep = (sepNm + 0.8f) * Geo.Nm;
            if (MathF.Abs(o.Dist - dist) < sep) return false;
            float dt = TimeToThreshold(ac.Type, dist, e) - TimeToThreshold(o.Type, o.Dist, e);
            // over the threshold the follower must still be (separation - 0.5 NM) behind at its approach speed – reduced
            // separation on final is 2.5 NM; pairs of equal types compress from 3.8 to about 2.9 NM and stay allowed
            float needT = (sepNm - 0.5f) * Geo.Nm / FinalGs(follow, 0, e);
            // someone waits for this runway: the gap a take-off or a crossing fits into (LTFM 18: PGT27 waited 12 min
            // because the landings came 105 s apart and no departure ever fitted)
            if (gapFor.TryGetValue(e, out float gap)) needT = MathF.Max(needT, gap);
            return behind ? dt >= needT : -dt >= needT;
        });
        // after a runway change: not while traffic still uses the opposite direction (last arrivals, lined-up departures)
        var end = ends.FirstOrDefault(e => Gap(e) && !OppositeDeparture(e) && OppositeArrival(e) == null);
        if (end == null)
        {
            if (reuse == null) _usedCallsigns.Remove(ac.Callsign);
            return false;
        }
        ac.IsArrival = true;
        ac.Phase = Phase.Final;
        ac.Rwy = end;
        ac.Dist = dist;
        ac.TdDist = 300 + (float)Rng.NextDouble() * 180;
        ac.Pos = end.Threshold - end.Dir * dist;
        ac.Heading = end.Heading;
        ac.Alt = FinalAlt(dist, ac.TdDist);
        ac.LandClr = ac.TaxiInClr = ac.Vacated = ac.Reminded = ac.Collided = false;
        ac.ExitReq = null; ac.Exit = null; ac.Route = null; ac.Via.Clear(); ac.HoldPos = false;
        ac.Speed = 170 * Geo.Kt;
        if (ac.Stand == null) AssignArrivalStand(ac);
        Traffic.Add(ac);
        _usedCallsigns.Add(ac.Callsign);
        MaybeEmergency(ac);
        Pilot(ac, $"{Station}, {ac.Callsign}, ILS {end.Ident}, {dist / Geo.Nm:0} miles",
            $"{Station}, {ac.Spoken}, established I L S {end.Spoken}, {Phrase.SpellNumber((int)MathF.Round(dist / Geo.Nm))} miles", 0.5);
        ac.Ask(Req.Landing, T);
        return true;
    }

    public void AssignArrivalStand(Aircraft ac)
    {
        var free = L.Stands.Where(s => StandFree(s)).ToList();
        if (free.Count == 0)
        {
            var old = Traffic.Where(a => a.Phase == Phase.Parked).OrderBy(a => a.TurnaroundAt).FirstOrDefault();
            if (old != null) { Remove(old); free = L.Stands.Where(s => StandFree(s)).ToList(); }
        }
        if (free.Count == 0) return;
        var fit = free.Where(s => s.Fits(ac.Type)).ToList();
        // do not waste the big stands on small aircraft if possible
        var snug = fit.Where(s => s.MaxSpan < ac.Type.SpanM * 1.9f + 10).ToList();
        var pool = snug.Count > 0 ? snug : fit.Count > 0 ? fit : free.OrderByDescending(s => s.LeavesLaneFree(ac.Type)).ThenByDescending(s => s.MaxSpan).Take(1).ToList();
        var st = pool[Rng.Next(pool.Count)];
        st.Occupant = ac;
        ac.Stand = st;
    }

    /// <summary>Usable and free, and no alternative position on the same spot (MARS) is taken.</summary>
    bool StandFree(Stand s) => s.Occupant == null && !s.Bad && !L.Stands.Any(o => o != s && o.Occupant != null && o.SameSpot(s));

    Stand? FreeStandFor(AircraftType t)
    {
        var fit = L.Stands.Where(s => StandFree(s) && s.Fits(t)).ToList();
        var snug = fit.Where(s => s.MaxSpan < t.SpanM * 1.9f + 10).ToList();
        var pool = snug.Count > 0 ? snug : fit;
        return pool.Count == 0 ? null : pool[Rng.Next(pool.Count)];
    }

    bool TrySpawnDeparture()
    {
        int onGround = Traffic.Count(a => !a.IsArrival && a.Phase is Phase.AtStand or Phase.Pushback or Phase.ReadyTaxi or Phase.TaxiOut or Phase.LinedUp);
        if (onGround >= 10 || !DepEnds.Any()) return false;
        var turn = Traffic.Where(a => a.Phase == Phase.Parked && T >= a.TurnaroundAt).OrderBy(a => a.TurnaroundAt).FirstOrDefault();
        Aircraft ac;
        if (turn != null)
        {
            ac = turn;
            ac.IsArrival = false;
            NewCallsign(ac);
            ac.OtherAirport = PickOtherAirport(ac)?.Icao ?? "";
            ac.Squawk = $"{Rng.Next(1, 8)}{Rng.Next(0, 8)}{Rng.Next(0, 8)}{Rng.Next(0, 8)}";
        }
        else if (LiveFeed != null && LiveDeparture() is { } live) ac = live;   // a real aircraft from the ground picture
        else
        {
            ac = CreateFlight(false);
            var st = FreeStandFor(ac.Type);
            if (st == null) { _usedCallsigns.Remove(ac.Callsign); return false; }
            ac.Stand = st;
            st.Occupant = ac;
            Traffic.Add(ac);
        }
        PrepareDeparture(ac, T + 5 + Rng.Next(0, 50));
        return true;
    }

    void PrepareDeparture(Aircraft ac, double callAt)
    {
        ac.Phase = Phase.AtStand;
        ac.LandClr = ac.TakeoffClr = ac.LineUpClr = ac.TaxiInClr = ac.Handed = ac.Vacated = false;
        ac.Route = null; ac.Via.Clear(); ac.HoldPos = false; ac.Speed = 0; ac.Alt = 0;
        ac.ClearRequest();
        if (ac.Stand != null) { ac.Pos = ac.Stand.P; ac.Heading = ac.Stand.Heading; ac.AtNode = ac.Stand.Node; ac.BehindNode = -1; }
        ac.Rwy = OpenDepEnds.OrderBy(e => Vector2.Distance(e.Start, ac.Pos) + MixedPenalty(e)).FirstOrDefault();
        ac.Timer = callAt;
    }

    void InitialTraffic()
    {
        int parked = Math.Min(L.Stands.Count / 4, 14);
        int live = LiveFeed != null ? LiveInitialTraffic(parked) : 0;
        for (int i = live; i < parked; i++)
        {
            var ac = CreateFlight(true);
            var st = FreeStandFor(ac.Type);
            if (st == null) { _usedCallsigns.Remove(ac.Callsign); continue; }
            ac.Stand = st; st.Occupant = ac;
            ac.Phase = Phase.Parked;
            ac.Pos = st.P; ac.Heading = st.Heading;
            ac.TurnaroundAt = T + 90 + Rng.Next(0, 1500);
            Traffic.Add(ac);
        }
        for (int i = live > 0 ? 2 : 0; i < 2; i++)   // live: two real departures are already on their way
        {
            var ac = CreateFlight(false);
            var st = FreeStandFor(ac.Type);
            if (st == null) { _usedCallsigns.Remove(ac.Callsign); continue; }
            ac.Stand = st; st.Occupant = ac;
            Traffic.Add(ac);
            PrepareDeparture(ac, T + 4 + i * 35);
        }
        if (!LiveActive) { TrySpawnArrival(null, 4.5f);
        TrySpawnArrival(null, 8.5f); }
        _nextArr = T + 120;
        _nextDep = T + 100;
    }
}
