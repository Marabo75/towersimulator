using System.Numerics;
namespace TowerSim;

/// <summary>
/// Head-on standoff on a single lane where both have to pass each other: one of them turns around,
/// taxis back into the nearest side branch that is clear of the other one's route, waits there and
/// continues once the other one has passed.
/// </summary>
public sealed partial class Simulation
{
    /// <summary>Distance at which <paramref name="p"/> stops for <paramref name="y"/> (see TrafficStop) plus a margin.</summary>
    static float PassClearance(Aircraft y, Aircraft p) => (y.Type.Radius + p.Type.Radius) * 0.85f + 2 + 6;

    /// <summary>Remaining route of <paramref name="p"/> as sample points (where <paramref name="y"/> must not stand).</summary>
    static List<Vector2> RouteAhead(Aircraft p, float len)
    {
        var pts = new List<Vector2> { p.Pos };
        if (p.Route is { } r)
            for (float s = p.S; s <= MathF.Min(r.Length, p.S + len); s += 4) pts.Add(r.PointAt(s));
        return pts;
    }

    /// <summary>Route for <paramref name="y"/> back into a side branch off <paramref name="p"/>'s way, or null.</summary>
    public GroundRoute? GiveWayRoute(Aircraft y, Aircraft p)
    {
        if (y.Route == null || p.Route == null) return null;
        var (start, prev) = GraphStart(y);
        if (start < 0 || prev < 0) return null;
        var theirs = RouteAhead(p, 1500);
        float clr = PassClearance(y, p);
        // nor where somebody else is about to taxi (EHAM G: UAE41TE gave way into the lane the next arrival came up)
        var others = new List<(Vector2 pt, float r)>();
        foreach (var o in Traffic)
            if (o != y && o != p && o.Phase is Phase.TaxiIn or Phase.TaxiOut && o.Route != null)
            {
                float ro = PassClearance(y, o);
                for (float s = o.S + 4; s <= MathF.Min(o.Route.Length, o.S + 800); s += 4) others.Add((o.Route.PointAt(s), ro));
            }
        bool ClearOfThem(Vector2 q)
        {
            foreach (var t in theirs) if (Vector2.DistanceSquared(t, q) < clr * clr) return false;
            foreach (var (t, ro) in others) if (Vector2.DistanceSquared(t, q) < ro * ro) return false;
            foreach (var o in Traffic)
            {
                if (o == y || o == p || !o.IsGround) continue;
                float ro = (y.Type.Radius + o.Type.Radius * (o.Phase is Phase.Parked or Phase.AtStand ? 0.7f : 1f)) * 0.85f + 4;
                if (Vector2.DistanceSquared(o.Pos, q) < ro * ro) return false;
            }
            return true;
        }

        // Dijkstra backwards from the node behind us (we turn around first)
        var dist = new Dictionary<int, float> { [prev] = Vector2.Distance(y.Pos, L.Nodes[prev].P) };
        var from = new Dictionary<int, int> { [prev] = start };
        var done = new HashSet<int>();
        var pq = new PriorityQueue<int, float>();
        pq.Enqueue(prev, dist[prev]);
        int bestU = -1, bestV = -1; float bestT = 0, best = float.MaxValue;
        while (pq.TryDequeue(out int u, out float du))
        {
            if (!done.Add(u) || du > 800 || du >= best) continue;
            foreach (int ei in L.Nodes[u].Edges)
            {
                var e = L.Edges[ei];
                int v = e.Other(u);
                if (v == from[u] || e.Kind is EdgeKind.Runway or EdgeKind.Stand || L.Nodes[v].OnRunway != null) continue;
                // first point along this edge where we would be out of their way
                var a = L.Nodes[u].P; var b = L.Nodes[v].P;
                for (float t = 4; t <= e.Len; t += 4)
                {
                    if (du + t >= best) break;
                    if (ClearOfThem(Vector2.Lerp(a, b, t / e.Len))) { best = du + t; bestU = u; bestV = v; bestT = t; break; }
                }
                float dv = du + e.Len;
                if (!dist.TryGetValue(v, out float old) || dv < old) { dist[v] = dv; from[v] = u; pq.Enqueue(v, dv); }
            }
        }
        if (bestU < 0) return null;

        var nodes = new List<int>();
        for (int n = bestU; ; n = from[n]) { nodes.Add(n); if (n == prev) break; }
        nodes.Reverse();
        var pts = new List<Vector2> { y.Pos };
        var ids = new List<int> { -1 };
        foreach (int n in nodes) { pts.Add(L.Nodes[n].P); ids.Add(n); }
        var ea = L.Nodes[bestU].P; var eb = L.Nodes[bestV].P;
        float elen = Vector2.Distance(ea, eb);
        // a little beyond the clear point, so that the stop point lies inside the route
        pts.Add(Vector2.Lerp(ea, eb, MathF.Min(1, (bestT + 4) / elen))); ids.Add(-1);
        var route = GroundRoute.Build(L, pts, ids, null);
        route.StartPrev = start;
        return route;
    }

    /// <summary>Player / pilot command: <paramref name="y"/> gives way to <paramref name="p"/> in a side branch.</summary>
    public bool GiveWay(Aircraft y, Aircraft p, bool announce = true)
    {
        var route = GiveWayRoute(y, p);
        if (route == null) { if (announce) Sys($"{y.Callsign}: kein Ausweichplatz für {p.Callsign} gefunden.", MsgKind.Warning); return false; }
        ApplyRoute(y, route);
        y.Speed = 0;
        y.GiveWayFor = p;
        y.GiveWayS = MathF.Max(0, route.Length - 4);
        y.GiveWaySince = T;
        y.BlockedSince = -1; y.BlockReported = false;
        if (announce)
        {
            Atc(y, $"turn around and give way to {p.Callsign}, hold clear", $"make a one eighty and give way to {p.Spoken}, hold clear");
            Readback(y, $"Turning around, giving way to {p.Callsign}", $"Turning around, giving way");
        }
        return true;
    }

    /// <summary>Called every tick for an aircraft that gives way: stop point, and continue once the other one has passed.</summary>
    float GiveWayStop(Aircraft y)
    {
        var p = y.GiveWayFor!;
        bool arrived = y.S >= y.GiveWayS - 1 && y.Speed < 0.2f;
        bool gone = !p.IsGround || p.Phase is Phase.Parked or Phase.AtStand or Phase.LinedUp or Phase.TakeoffRoll;
        bool passed = gone || (arrived && Vector2.Distance(p.Pos, y.Pos) > PassClearance(y, p) + 10 &&
                               RouteAhead(p, 600).All(t => Vector2.Distance(t, y.Pos) > PassClearance(y, p) - 4));
        bool timeout = T - y.GiveWaySince > 300;
        if ((passed || timeout) && T - y.LastReroute > 20)
        {
            // being out of their way is not enough: they may still be standing where we go next (EHAM G: LOT79 came
            // straight back out of its branch towards CTN1126, sixty times) – wait until our way on is free of them
            if (ResumeAfterGiveWay(y, gone || timeout ? null : p)) return float.MaxValue;
            y.LastReroute = T;   // no onward route yet, or the other one is still on it: keep waiting, retry later
        }
        return y.GiveWayS;
    }

    bool ResumeAfterGiveWay(Aircraft y, Aircraft? notThrough = null)
    {
        GroundRoute? Plan((int, int)? f) => y.Phase == Phase.TaxiOut && y.Rwy != null ? PlanToRunway(y, y.Rwy, f) : PlanToStand(y, f);
        var (start, prev) = GraphStart(y);
        var fwd = Plan(null);
        var back = start >= 0 && prev >= 0 ? Plan((prev, start)) : null;
        var route = fwd == null ? back : back == null ? fwd : back.Length < fwd.Length ? back : fwd;
        if (route == null) return false;
        if (notThrough != null)
        {
            float clr = PassClearance(y, notThrough);
            for (float s = 0; s <= MathF.Min(route.Length, 400); s += 4)
                if (Vector2.Distance(route.PointAt(s), notThrough.Pos) < clr) return false;
        }
        ApplyRoute(y, route);   // also ends giving way
        y.Speed = 0;
        string via = route.Via.Length > 0 ? $" via {route.Via}" : "";
        Atc(y, $"traffic passed, taxi{via}", $"traffic passed, taxi{(route.Via.Length > 0 ? " via " + Phrase.Taxiways(route.Via) : "")}");
        Readback(y, $"Taxi{via}", $"taxi{(route.Via.Length > 0 ? " via " + Phrase.Taxiways(route.Via) : "")}");
        return true;
    }
}
