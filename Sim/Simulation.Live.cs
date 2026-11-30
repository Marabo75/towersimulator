using System.Numerics;

namespace TowerSim;

/// <summary>
/// Live traffic: inbound aircraft of the real ADS-B picture are scheduled to call on final when they would reach 10 NM,
/// with their real callsign and type; aircraft on the ground at the start fill the stands nearest to their real
/// position. Without live data (night, curfew, service down) the simulated traffic fills in.
/// </summary>
public sealed partial class Simulation
{
    public LiveTraffic? LiveFeed;
    int _liveVersion = -1;
    readonly List<(double at, double first, Aircraft ac)> _liveQueue = new();
    readonly HashSet<string> _liveSeen = new();
    readonly Queue<LiveAc> _liveDepPool = new();
    double _lastLiveArr = -1e9;
    public int LiveArrivals, LiveDropped;
    readonly HashSet<Aircraft> _liveNoRoute = new();
    double _nextRouteCheck;

    /// <summary>Live arrivals are flowing: the simulated arrival generator pauses.</summary>
    public bool LiveActive => LiveFeed != null && LiveFeed.Ok && (_liveQueue.Count > 0 || T - _lastLiveArr < 600);

    public int LiveQueued => _liveQueue.Count;

    void LiveTick()
    {
        var feed = LiveFeed;
        if (feed == null) return;
        if (feed.Version != _liveVersion && feed.Snapshot is { } snap)
        {
            _liveVersion = feed.Version;
            Schedule(snap);
        }
        for (int i = 0; i < _liveQueue.Count; i++)
        {
            var (at, first, ac) = _liveQueue[i];
            if (at > T) continue;
            if (TrySpawnArrival(ac)) { _liveQueue.RemoveAt(i--); _lastLiveArr = T; LiveArrivals++; if (ac.OtherAirport.Length == 0) _liveNoRoute.Add(ac); continue; }
            if (T - first > 900) { _usedCallsigns.Remove(ac.Callsign); _liveQueue.RemoveAt(i--); _liveNoRoute.Remove(ac); LiveDropped++; continue; }   // never found a gap
            _liveQueue[i] = (T + 15, first, ac);
        }
        if (T >= _nextRouteCheck && _liveNoRoute.Count > 0) ApplyRoutes();
    }

    /// <summary>
    /// Origin / destination from the route lookup (adsbdb.com), once the answer is there. Only routes that start or end
    /// here are believed; an airline the game does not know gets its radio callsign ("SPEEDBIRD") from the lookup.
    /// </summary>
    void ApplyRoutes()
    {
        _nextRouteCheck = T + 5;
        foreach (var ac in _liveNoRoute.ToList())
        {
            if (ac.Phase == Phase.Gone) { _liveNoRoute.Remove(ac); continue; }
            if (!LiveTraffic.RouteLooked(ac.Callsign)) continue;
            _liveNoRoute.Remove(ac);
            if (LiveTraffic.RouteOf(ac.Callsign) is not var (from, to, tele)) continue;
            if (ac.IsArrival && to == Apt.Code) ac.OtherAirport = from;
            else if (!ac.IsArrival && from == Apt.Code) ac.OtherAirport = to;
            string cs = ac.Callsign;
            if (ac.Airline == null && tele.Length > 1 && cs.Length > 3 && char.IsLetter(cs[2]) && char.IsDigit(cs[3]))
                ac.Spoken = char.ToUpperInvariant(tele[0]) + tele[1..].ToLowerInvariant() + " " + Phrase.Spell(cs[3..]);
        }
    }

    /// <summary>Inbound aircraft in the snapshot get a time to call on final; ground aircraft feed the departure pool.</summary>
    void Schedule(List<LiveAc> snap)
    {
        var apt = L.Proj.ToLocal(Apt.Lat, Apt.Lon);
        int inbound = 0;
        foreach (var a in snap)
        {
            if (a.Hex.Length == 0 || _liveSeen.Contains(a.Hex)) continue;
            if (a.Category.Length > 0 && a.Category[0] != 'A' || a.Category == "A7") continue;   // no helicopters, gliders, vehicles
            var p = L.Proj.ToLocal(a.Lat, a.Lon);
            float distNm = Vector2.Distance(p, apt) / Geo.Nm;
            if (a.Ground)
            {
                if (distNm < 3 && a.Callsign.Length > 0 && _liveDepPool.Count < 40) { _liveSeen.Add(a.Hex); _liveDepPool.Enqueue(a); }
                continue;
            }
            // inbound: low, descending or already low, heading for the airport
            float toApt = Geo.HeadingOf(apt - p);
            bool heading = MathF.Abs(Geo.AngleDiff(a.Track, toApt)) < (distNm < 15 ? 100 : 70);
            bool descending = a.Rate < -200 || (a.AltFt < 5000 && a.Rate < 300);   // climbing departures are not inbound
            if (a.AltFt > 15000 || a.Gs < 100 || !heading || !descending || distNm < 6) continue;
            var ac = CreateLiveFlight(a, true);
            if (ac == null) continue;
            _liveSeen.Add(a.Hex);
            // flight time to 10 NM final, plus some vectoring on the way in
            double eta = Math.Max(0, distNm - 10) / Math.Max(150, a.Gs) * 3600 * 1.2;
            _liveQueue.Add((T + eta, T + eta, ac));
            inbound++;
        }
        if (inbound > 0 && _lastLiveArr < -1e8) _lastLiveArr = T;
    }

    /// <summary>Aircraft with the live callsign and type (null if the callsign is taken or the type cannot use this airport).</summary>
    Aircraft? CreateLiveFlight(LiveAc a, bool arrival)
    {
        string cs = (a.Callsign.Length > 0 ? a.Callsign : a.Reg).Replace("-", "").ToUpperInvariant();
        if (cs.Length < 3 || _usedCallsigns.Contains(cs)) return null;
        var type = AircraftDb.Types.TryGetValue(a.Type, out var t) ? t : null;
        if (type == null) return null;
        float longest = L.Runways.Count > 0 ? L.Runways.Max(r => r.Length) : 2500;
        if (longest < 2100 && type.Wake >= Wake.H) return null;
        var airline = cs.Length > 3 && char.IsLetter(cs[2]) && char.IsDigit(cs[3]) ? AirlineDb.All.FirstOrDefault(x => x.Icao == cs[..3]) : null;
        var ac = new Aircraft { Id = _nextId++, Type = type, Airline = airline, IsArrival = arrival, VoiceSeed = Rng.Next(1000), SpawnTime = T };
        ac.Callsign = cs;
        ac.Spoken = airline != null ? airline.Callsign + " " + Phrase.Spell(cs[3..]) : Phrase.Spell(cs);
        ac.Squawk = $"{Rng.Next(1, 8)}{Rng.Next(0, 8)}{Rng.Next(0, 8)}{Rng.Next(0, 8)}";
        ac.OtherAirport = "";   // the open data has no reliable origin / destination
        _usedCallsigns.Add(cs);
        _liveNoRoute.Add(ac);
        LiveFeed?.LookupRoutes(new[] { cs });
        return ac;
    }

    /// <summary>New departure from the live ground picture (null when the pool is empty).</summary>
    Aircraft? LiveDeparture()
    {
        while (_liveDepPool.Count > 0)
        {
            var a = _liveDepPool.Dequeue();
            var ac = CreateLiveFlight(a, false);
            if (ac == null) continue;
            var st = NearestStand(ac.Type, L.Proj.ToLocal(a.Lat, a.Lon));
            if (st == null) { _usedCallsigns.Remove(ac.Callsign); continue; }
            ac.Stand = st; st.Occupant = ac;
            _liveNoRoute.Add(ac);
            Traffic.Add(ac);
            return ac;
        }
        return null;
    }

    /// <summary>Free stand for the type closest to a real position (within 800 m, else any free fitting stand).</summary>
    Stand? NearestStand(AircraftType t, Vector2 p)
    {
        var best = L.Stands.Where(s => StandFree(s) && s.Fits(t)).OrderBy(s => Vector2.Distance(s.P, p)).FirstOrDefault();
        return best != null && Vector2.Distance(best.P, p) < 800 ? best : FreeStandFor(t);
    }

    /// <summary>Initial picture from live data: ground aircraft near the airport become parked aircraft and early departures.</summary>
    int LiveInitialTraffic(int maxParked)
    {
        var snap = LiveFeed?.Snapshot;
        if (snap == null) return 0;
        Schedule(snap);
        int n = 0;
        // the pool holds the ground aircraft with a callsign; the first ones are parked (arrived), two are about to leave
        var parked = new List<Aircraft>();
        while (n < maxParked && _liveDepPool.Count > 2 && LiveDeparture() is { } ac)
        {
            ac.IsArrival = true;
            ac.Phase = Phase.Parked;
            ac.Pos = ac.Stand!.P; ac.Heading = ac.Stand.Heading;
            ac.TurnaroundAt = T + 90 + Rng.Next(0, 1500);
            n++;
        }
        for (int i = 0; i < 2 && LiveDeparture() is { } d; i++) PrepareDeparture(d, T + 4 + i * 35);
        return n;
    }
}
