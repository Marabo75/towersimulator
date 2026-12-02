using System.Numerics;
namespace TowerSim;

/// <summary>
/// Head-on deadlock avoidance: aircraft never enter a taxiway section that an aircraft
/// coming the other way is already using (or will reach first).
/// </summary>
public sealed partial class Simulation
{
    sealed class Upcoming
    {
        public readonly List<(long key, float s)> Edges = new();
        public readonly Dictionary<long, float> ByKey = new();
        public readonly HashSet<long> Rest = new();   // every edge still ahead, beyond the look-ahead window too
    }

    readonly Dictionary<Aircraft, Upcoming> _upc = new();
    static readonly string? FlowDbg = Environment.GetEnvironmentVariable("TS_FLOWDBG");
    static long Key(int a, int b) => ((long)a << 32) | (uint)b;

    void BuildUpcoming()
    {
        _upc.Clear();
        foreach (var ac in Traffic)
        {
            if (!ac.IsGround || ac.Phase is Phase.TakeoffRoll or Phase.Parked or Phase.AtStand) continue;
            var u = new Upcoming();
            void Add(GroundRoute r, float from, float offset)
            {
                for (int i = r.SegIndex(from); i + 1 < r.Pts.Count; i++)
                {
                    int a = r.NodeIds[i], b = r.NodeIds[i + 1];
                    if (a < 0 && i == 0) a = r.StartPrev;
                    if (a < 0 || b < 0) continue;
                    long k = Key(a, b);
                    u.Rest.Add(k);
                    if (r.Cum[i] - from >= 900 || u.ByKey.ContainsKey(k)) continue;
                    u.Edges.Add((k, r.Cum[i] + offset));
                    u.ByKey[k] = r.Cum[i] + offset;
                }
            }
            // a pushback (or an aircraft waiting for its taxi clearance after it) will soon taxi the other way
            bool pushing = ac.Phase == Phase.Pushback && ac.Route != null;
            if (ac.Phase is Phase.Pushback or Phase.ReadyTaxi && ac.PlannedOut is { } po)
            {
                if (pushing) Add(ac.Route!, ac.S, 0);
                float startS = pushing ? ac.Route!.Length : ac.S;   // positions on the planned route are measured from there
                Add(po, 0, startS);
            }
            else if (ac.Route != null) Add(ac.Route, ac.S, 0);
            else continue;
            _upc[ac] = u;
        }
    }

    /// <summary>Route position where <paramref name="a"/> has to wait for opposite traffic, or MaxValue.</summary>
    float FlowStop(Aircraft a)
    {
        if (!_upc.TryGetValue(a, out var ua) || ua.Edges.Count == 0) return float.MaxValue;
        float stop = float.MaxValue;
        foreach (var (b, ub) in _upc)
        {
            if (b == a || ub.Edges.Count == 0) continue;
            // first edge of my route that b travels the other way
            float sA = -1; long hitKey = 0;
            int hit = -1;
            for (int i = 0; i < ua.Edges.Count; i++)
            {
                long k = ua.Edges[i].key, rev = (k << 32) | (k >> 32 & 0xffffffffL);
                if (ub.ByKey.ContainsKey(rev)) { sA = ua.Edges[i].s; hitKey = rev; hit = i; break; }
            }
            if (sA < 0) continue;
            // the shared section may start earlier, where b only gets beyond its look-ahead window (EKCH B: AUA756 entered
            // it there unaware, CFG96 came the other way, and both met nose to nose)
            for (int i = hit - 1; i >= 0; i--)
            {
                long k = ua.Edges[i].key, rev = (k << 32) | (k >> 32 & 0xffffffffL);
                if (!ub.Rest.Contains(rev)) break;
                sA = ua.Edges[i].s;
            }
            // b's entry into the shared section
            float sB = float.MaxValue;
            foreach (var (k, s) in ub.Edges)
            {
                long rev = (k << 32) | (k >> 32 & 0xffffffffL);
                if (ua.ByKey.ContainsKey(rev)) { sB = s; break; }
            }
            float dA = sA - a.S, dB = sB - b.S;
            if (FlowDbg != null && FlowDbg.Contains(a.Callsign) && FlowDbg.Contains(b.Callsign)) Console.WriteLine($"{T:0} FLOWDBG {a.Callsign}->{b.Callsign} sA={sA:0} sB={sB:0} dA={dA:0} dB={dB:0} hold={b.HoldPos} waitsOn={WaitsOn(b, a)} aS={a.S:0}");
            bool aInside = dA <= 0, bInside = dB <= 0;
            if (aInside && bInside) continue;            // already nose to nose – controller must solve it
            if (aInside) continue;                        // I'm in, b has to wait
            bool bFirst = bInside || dB < dA - 5 || (MathF.Abs(dB - dA) <= 5 && b.Id < a.Id);
            if (b.Phase == Phase.Landing) bFirst = true; // runway traffic always has priority
            if (!bFirst) continue;
            if (b.HoldPos && !bInside) continue;          // b is told to hold – don't wait for it
            if (WaitsOn(b, a)) continue;                  // b is stuck behind me (EHAM G: THY83 behind CTN1126) – waiting for it never ends
            float waitAt = sA - MathF.Max(a.Type.LengthM * 0.5f + b.Type.SpanM * 0.5f + 8, (a.Type.Radius + b.Type.Radius + 4) * 1.5f + 8);
            if (waitAt < stop) { stop = waitAt; a.FlowWaitFor = b; }
        }
        return stop;
    }
}

public sealed partial class Simulation
{
    /// <summary>180Â° turn on the taxiway (escape from a head-on standoff), then continue to the same destination.</summary>
    /// <param name="auto">the pilot resolves a standoff on his own – no penalty for the controller</param>
    public void TurnAround(Aircraft ac, bool auto = false)
    {
        var (start, prev) = GraphStart(ac);
        if (prev < 0 || start < 0) { Sys("Wenden an dieser Stelle nicht möglich.", MsgKind.Warning); return; }
        GroundRoute? route = ac.Phase == Phase.TaxiOut && ac.Rwy != null
            ? PlanToRunway(ac, ac.Rwy, (prev, start))
            : PlanToStand(ac, (prev, start));
        if (route == null) { Sys("Nach dem Wenden keine Route zum Ziel gefunden.", MsgKind.Warning); return; }
        ApplyRoute(ac, route);
        ac.Speed = 0;
        if (!auto) { Score -= 5; Stats.AddPenalty("Angeordnete Wenden", 5); }
        string via = route.Via.Length > 0 ? $", then via {route.Via}" : "";
        Atc(ac, $"turn around{via}", $"make a one eighty{(route.Via.Length > 0 ? ", then via " + Phrase.Taxiways(route.Via) : "")}");
        Readback(ac, "Turning around", "Turning around");
    }
}

public sealed partial class Simulation
{
    /// <summary>The ground crew only starts a push when no taxiing aircraft is about to pass behind the aircraft.</summary>
    bool PushClear(Aircraft a)
    {
        var pr = a.Route;
        if (pr == null) return true;
        HashSet<long>? outEdges = null;
        // the way out is blocked by a parked aircraft (stand too close to the lane): stay on the stand until it has left
        if (a.PlannedOut is { } way)
            foreach (var b in Traffic)
            {
                if (b == a || b.Phase is not (Phase.Parked or Phase.AtStand)) continue;
                float rp = (a.Type.Radius + b.Type.Radius * 0.7f) * 0.85f + 2;
                for (float s = pr.Length; s <= MathF.Min(way.Length, 400); s += 5)
                    if (Vector2.DistanceSquared(way.PointAt(s), b.Pos) < rp * rp) { a.Blocker = b; return false; }
            }
        foreach (var b in Traffic)
        {
            if (b == a || !b.IsGround || b.Phase is Phase.Parked or Phase.AtStand or Phase.Landing) continue;
            float rr = (a.Type.Radius + b.Type.Radius) * 0.85f + 6;
            // another push in progress, or an aircraft that has finished its push and waits for taxi: keep clear of where it goes next
            GroundRoute? next = b.Phase == Phase.Pushback ? (b.S >= 0.5f ? b.Route : null) : b.Phase == Phase.ReadyTaxi ? b.PlannedOut : null;
            if (b.Phase is Phase.Pushback or Phase.ReadyTaxi)
            {
                var their = new List<Vector2> { b.Pos };
                if (next != null)
                    for (float s = b.Phase == Phase.Pushback ? b.S : 0; s <= MathF.Min(next.Length, (b.Phase == Phase.Pushback ? b.S : 0) + 150); s += 8) their.Add(next.PointAt(s));
                if (b.Phase == Phase.Pushback && b.S < 0.5f) continue;   // not moving yet – its own PushClear sees us
                foreach (var bp in their)
                    for (float t = 0; t <= pr.Length; t += 10)
                        if (Vector2.DistanceSquared(bp, pr.PointAt(t)) < rr * rr) { a.Blocker = b; return false; }
                continue;
            }
            if (b.Route == null) continue;
            if (b.Speed < 0.2f && WaitsOn(b, a)) continue;   // it is already (indirectly) waiting for our push
            // push + engine start take 2–3 minutes: look far enough ahead along the other aircraft's route
            for (float s = b.S; s < b.S + 900 && s <= b.Route.Length; s += 10)
            {
                var bp = b.Route.PointAt(s);
                for (float t = 0; t <= pr.Length; t += 10)
                    if (Vector2.DistanceSquared(bp, pr.PointAt(t)) < rr * rr) { a.Blocker = b; return false; }
            }
            // after push + start-up we taxi off: don't meet it head-on on the first part of our way out
            if (outEdges == null)
            {
                outEdges = new HashSet<long>();
                if (a.PlannedOut is { } po)
                    for (int i = 0; i + 1 < po.Pts.Count && po.Cum[i] < 300; i++)
                    {
                        int x = po.NodeIds[i], y = po.NodeIds[i + 1];
                        if (x < 0 && i == 0) x = po.StartPrev;
                        if (x >= 0 && y >= 0) outEdges.Add(Key(y, x));   // stored reversed: the direction an oncoming aircraft uses
                    }
            }
            if (outEdges.Count > 0 && b.Phase is Phase.TaxiIn or Phase.Vacated or Phase.TaxiOut)
            {
                var r = b.Route;
                for (int i = r.SegIndex(b.S); i + 1 < r.Pts.Count && r.Cum[i] - b.S < 2500; i++)
                {
                    int x = r.NodeIds[i], y = r.NodeIds[i + 1];
                    if (x < 0 && i == 0) x = r.StartPrev;
                    if (x >= 0 && y >= 0 && outEdges.Contains(Key(x, y))) { a.Blocker = b; return false; }
                }
            }
        }
        return true;
    }
    /// <summary>New route to the same destination that keeps clear of the standing aircraft <paramref name="o"/>.</summary>
    void RerouteAround(Aircraft ac, Aircraft o)
    {
        ac.LastReroute = T;
        // never closer than the safety radius – or than now, if we are already inside it
        bool atStand = o.Phase is Phase.Parked or Phase.AtStand || (o.Phase == Phase.Pushback && o.S < 0.5f);
        float rr = MathF.Min((ac.Type.Radius + o.Type.Radius * (atStand ? 0.7f : 1f)) * 0.85f + 2 + (atStand ? 0 : 4), Vector2.Distance(ac.Pos, o.Pos) - 1);
        // a pushback still moves: keep clear of the rest of its push path as well
        var keepClear = new List<Vector2> { o.Pos };
        if (o.Phase == Phase.Pushback && o.Route != null)
            for (float s = o.S + 8; s <= o.Route.Length; s += 8) keepClear.Add(o.Route.PointAt(s));
        // nodes still ahead on the current route
        var ahead = new List<int>();
        if (ac.Route is { } cr)
            for (int i = cr.SegIndex(ac.S) + 1; i < cr.NodeIds.Count; i++) if (cr.NodeIds[i] >= 0) ahead.Add(cr.NodeIds[i]);
        bool SameWay(GroundRoute r)
        {
            var next = r.NodeIds.Where(n => n >= 0).Take(6).ToList();
            if (next.Count == 0 || ahead.Count < next.Count) return false;
            int k = ahead.IndexOf(next[0]);
            return k >= 0 && k + next.Count <= ahead.Count && next.SequenceEqual(ahead.Skip(k).Take(next.Count));
        }
        bool Clear(GroundRoute? r)
        {
            if (r == null || SameWay(r)) return false;   // the same way again is no help
            for (float s = 0; s <= MathF.Min(r.Length, 600); s += 4)
            {
                var p = r.PointAt(s);
                if (Vector2.Distance(p, o.Pos) < rr) return false;
                for (int i = 1; i < keepClear.Count; i++)
                    if (Vector2.Distance(p, keepClear[i]) < (ac.Type.Radius + o.Type.Radius) * 0.85f + 2) return false;
            }
            return true;
        }
        GroundRoute? Plan((int, int)? from) => ac.Phase == Phase.TaxiOut && ac.Rwy != null ? PlanToRunway(ac, ac.Rwy, from) : PlanToStand(ac, from);

        var route = Plan(null);
        if (route == null || !Clear(route))
        {
            // no way past it – turn around on the spot
            var (start, prev) = GraphStart(ac);
            if (start >= 0 && prev >= 0 && Clear(route = Plan((prev, start)))) { TurnAround(ac, auto: true); ac.AutoReroutes++; ac.BlockedSince = -1; ac.BlockReported = false; }
            return;   // otherwise the controller has to solve it
        }
        ApplyRoute(ac, route);
        ac.AutoReroutes++;
        ac.BlockedSince = -1; ac.BlockReported = false;
        string via = route.Via.Length > 0 ? $" via {route.Via}" : "";
        Atc(ac, $"taxi{via}, traffic {o.Callsign} on your route", $"taxi{(route.Via.Length > 0 ? " via " + Phrase.Taxiways(route.Via) : "")}, traffic on your route");
        Readback(ac, $"Taxi{via}", $"taxi{(route.Via.Length > 0 ? " via " + Phrase.Taxiways(route.Via) : "")}");
    }

    /// <summary>True if <paramref name="b"/> waits on <paramref name="a"/>, directly or through a chain of blocked aircraft.</summary>
    static bool WaitsOn(Aircraft b, Aircraft a)
    {
        var c = b.Blocker;
        for (int i = 0; c != null && i < 12; i++, c = c.Blocker)
        {
            if (c == a) return true;
            if (c == b) return false;
        }
        return false;
    }
}

public sealed partial class Simulation
{
    /// <summary>Debug (selftest trace): the upcoming edges of two aircraft and the first section they share head-on.</summary>
    public string FlowDebug(Aircraft a, Aircraft b)
    {
        if (!_upc.TryGetValue(a, out var ua) || !_upc.TryGetValue(b, out var ub)) return "no upcoming";
        string E(Upcoming u) => string.Join(" ", u.Edges.Take(14).Select(e => $"{e.key >> 32}-{e.key & 0xffffffffL}@{e.s:0}"));
        return $"A S={a.S:0} [{E(ua)}]\n      B S={b.S:0} [{E(ub)}]";
    }
}
