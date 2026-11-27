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
    }

    readonly Dictionary<Aircraft, Upcoming> _upc = new();

    static long Key(int a, int b) => ((long)a << 32) | (uint)b;

    void BuildUpcoming()
    {
        _upc.Clear();
        foreach (var ac in Traffic)
        {
            if (!ac.IsGround || ac.Route == null || ac.Phase is Phase.TakeoffRoll or Phase.Parked or Phase.AtStand) continue;
            var r = ac.Route;
            var u = new Upcoming();
            int si = r.SegIndex(ac.S);
            for (int i = si; i + 1 < r.Pts.Count && r.Cum[i] - ac.S < 900; i++)
            {
                int a = r.NodeIds[i], b = r.NodeIds[i + 1];
                if (a < 0 && i == 0) a = r.StartPrev;
                if (a < 0 || b < 0) continue;
                long k = Key(a, b);
                if (u.ByKey.ContainsKey(k)) continue;
                u.Edges.Add((k, r.Cum[i]));
                u.ByKey[k] = r.Cum[i];
            }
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
            foreach (var (k, s) in ua.Edges)
            {
                long rev = (k << 32) | (k >> 32 & 0xffffffffL);
                if (ub.ByKey.ContainsKey(rev)) { sA = s; hitKey = rev; break; }
            }
            if (sA < 0) continue;
            // b's entry into the shared section
            float sB = float.MaxValue;
            foreach (var (k, s) in ub.Edges)
            {
                long rev = (k << 32) | (k >> 32 & 0xffffffffL);
                if (ua.ByKey.ContainsKey(rev)) { sB = s; break; }
            }
            float dA = sA - a.S, dB = sB - b.S;
            bool aInside = dA <= 0, bInside = dB <= 0;
            if (aInside && bInside) continue;            // already nose to nose – controller must solve it
            if (aInside) continue;                        // I'm in, b has to wait
            bool bFirst = bInside || dB < dA - 5 || (MathF.Abs(dB - dA) <= 5 && b.Id < a.Id);
            if (b.Phase == Phase.Landing) bFirst = true; // runway traffic always has priority
            if (!bFirst) continue;
            if (b.HoldPos && !bInside) continue;          // b is told to hold – don't wait for it
            float waitAt = sA - MathF.Max(a.Type.LengthM * 0.5f + b.Type.SpanM * 0.5f + 8, (a.Type.Radius + b.Type.Radius + 4) * 1.5f + 8);
            if (waitAt < stop) { stop = waitAt; a.FlowWaitFor = b; }
        }
        return stop;
    }
}

public sealed partial class Simulation
{
    /// <summary>180Â° turn on the taxiway (escape from a head-on standoff), then continue to the same destination.</summary>
    public void TurnAround(Aircraft ac)
    {
        var (start, prev) = GraphStart(ac);
        if (prev < 0 || start < 0) { Sys("Wenden an dieser Stelle nicht möglich.", MsgKind.Warning); return; }
        GroundRoute? route = ac.Phase == Phase.TaxiOut && ac.Rwy != null
            ? PlanToRunway(ac, ac.Rwy, (prev, start))
            : PlanToStand(ac, (prev, start));
        if (route == null) { Sys("Nach dem Wenden keine Route zum Ziel gefunden.", MsgKind.Warning); return; }
        ApplyRoute(ac, route);
        ac.Speed = 0;
        Score -= 5;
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
        foreach (var b in Traffic)
        {
            if (b == a || !b.IsGround || b.Route == null || b.Phase is Phase.Parked or Phase.AtStand or Phase.Pushback or Phase.Landing) continue;
            if (b.Speed < 0.2f && WaitsOn(b, a)) continue;   // it is already (indirectly) waiting for our push
            float rr = (a.Type.Radius + b.Type.Radius) * 0.85f + 6;
            for (float s = b.S; s < b.S + 300 && s <= b.Route.Length; s += 10)
            {
                var bp = b.Route.PointAt(s);
                for (float t = 0; t <= pr.Length; t += 10)
                    if (Vector2.DistanceSquared(bp, pr.PointAt(t)) < rr * rr) { a.Blocker = b; return false; }
            }
        }
        return true;
    }

    /// <summary>New route to the same destination that keeps clear of the standing aircraft <paramref name="o"/>.</summary>
    void RerouteAround(Aircraft ac, Aircraft o)
    {
        ac.LastReroute = T;
        // never closer than the safety radius – or than now, if we are already inside it
        float rr = MathF.Min((ac.Type.Radius + o.Type.Radius * 0.7f) * 0.85f + 2, Vector2.Distance(ac.Pos, o.Pos) - 1);
        bool Clear(GroundRoute? r)
        {
            if (r == null) return false;
            for (float s = 0; s <= MathF.Min(r.Length, 600); s += 4)
                if (Vector2.Distance(r.PointAt(s), o.Pos) < rr) return false;
            return true;
        }
        GroundRoute? Plan((int, int)? from) => ac.Phase == Phase.TaxiOut && ac.Rwy != null ? PlanToRunway(ac, ac.Rwy, from) : PlanToStand(ac, from);

        var route = Plan(null);
        if (!Clear(route))
        {
            // no way past it – turn around on the spot
            var (start, prev) = GraphStart(ac);
            if (start >= 0 && prev >= 0 && Clear(route = Plan((prev, start)))) { TurnAround(ac); ac.BlockedSince = -1; ac.BlockReported = false; }
            return;   // otherwise the controller has to solve it
        }
        ApplyRoute(ac, route!);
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
