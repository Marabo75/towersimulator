using System.Numerics;

namespace TowerSim;

public sealed class RouteHold
{
    public float S;              // stop position (route distance of the holding point)
    public Runway Rwy = null!;
    public bool LineUp;          // the departure runway (needs line-up / take-off clearance)
    public bool Cleared;
    public bool Requested;
    float _endS = -1;

    /// <summary>
    /// Route distance at which a crossing of <see cref="Rwy"/> is complete: after the route has been on the runway pavement
    /// it is clear of it again (half the width plus 30 m – parallel taxiways 70-85 m out do not count). Taken from the geometry because the way from the holding point onto the
    /// runway can be long (LOWW A6 runs beside 11/29 for 500 m after the hold – a fixed allowance let a take-off roll into it).
    /// </summary>
    public float EndS(GroundRoute r)
    {
        if (_endS >= 0) return _endS;
        float fallback = S + 2 * Rwy.HoldDist + Rwy.Width;
        bool entered = false;
        for (float s = S; s <= MathF.Min(r.Length, S + 3000); s += 5)
        {
            float d = Rwy.CrossDist(r.PointAt(s));
            bool along = Rwy.InZone(r.PointAt(s), Rwy.HoldDist, 60);
            if (!entered && s > S + 400) return _endS = fallback;   // the runway is touched right after the hold, not later (EDDF: a line-up on the same runway 2.4 km on)
            if (!entered && along && d < Rwy.Width / 2 + 15) entered = true;
            else if (entered && (!along || d > Rwy.Width / 2 + 30)) return _endS = MathF.Max(s, fallback);   // clear of a rolling aircraft
        }
        return _endS = entered ? MathF.Max(r.Length, fallback) : fallback;
    }
}

public sealed class GroundRoute
{
    public List<Vector2> Pts = new();
    public List<int> NodeIds = new();
    public float[] Cum = Array.Empty<float>();
    public float[] SegCap = Array.Empty<float>();   // speed limit per segment (m/s)
    public float[] VertexLimit = Array.Empty<float>();
    public bool[] SegRunway = Array.Empty<bool>();
    public List<RouteHold> Holds = new();
    public string Via = "";
    public int EndNode = -1, EndPrev = -1;
    public int StartPrev = -1;   // graph node behind the first route point
    public float Length => Cum.Length == 0 ? 0 : Cum[^1];

    public int SegIndex(float s)
    {
        int lo = 0, hi = Cum.Length - 2;
        if (hi < 0) return 0;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (Cum[mid] <= s) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    public Vector2 PointAt(float s)
    {
        if (Pts.Count == 1) return Pts[0];
        s = Math.Clamp(s, 0, Length);
        int i = SegIndex(s);
        float seg = Cum[i + 1] - Cum[i];
        return seg < 1e-4f ? Pts[i] : Vector2.Lerp(Pts[i], Pts[i + 1], (s - Cum[i]) / seg);
    }

    public Vector2 DirAt(float s)
    {
        var a = PointAt(s - 4); var b = PointAt(s + 4);
        var d = b - a;
        if (d.LengthSquared() < 1e-4f)
        {
            int i = Math.Min(SegIndex(s), Pts.Count - 2);
            d = Pts[i + 1] - Pts[i];
        }
        return d.LengthSquared() < 1e-6f ? Vector2.UnitY : Vector2.Normalize(d);
    }

    public static GroundRoute Build(AirportLayout L, List<Vector2> pts, List<int> nodeIds, Runway? departureRwy, bool rollout = false)
    {
        var r = new GroundRoute();
        // remove duplicate points
        for (int i = 0; i < pts.Count; i++)
        {
            if (r.Pts.Count > 0 && Vector2.Distance(r.Pts[^1], pts[i]) < 0.3f) { if (nodeIds[i] >= 0) r.NodeIds[^1] = nodeIds[i]; continue; }
            r.Pts.Add(pts[i]); r.NodeIds.Add(nodeIds[i]);
        }
        if (r.Pts.Count == 1) { r.Pts.Add(r.Pts[0] + new Vector2(0.01f, 0)); r.NodeIds.Add(-1); }
        int n = r.Pts.Count;
        r.Cum = new float[n];
        for (int i = 1; i < n; i++) r.Cum[i] = r.Cum[i - 1] + Vector2.Distance(r.Pts[i - 1], r.Pts[i]);

        // segment speed caps by edge kind
        r.SegCap = new float[n - 1];
        r.SegRunway = new bool[n - 1];
        for (int i = 0; i < n - 1; i++)
        {
            float cap = 8.2f; // ~16 kt
            var mid = (r.Pts[i] + r.Pts[i + 1]) / 2;
            int a = r.NodeIds[i], b = r.NodeIds[i + 1];
            GEdge? e = null;
            if (a >= 0 && b >= 0) foreach (int ei in L.Nodes[a].Edges) if (L.Edges[ei].Other(a) == b) { e = L.Edges[ei]; break; }
            if (e != null)
                cap = e.Kind switch { EdgeKind.Taxilane => 5.5f, EdgeKind.Stand => 2.5f, EdgeKind.Runway => 11f, _ => 8.2f };
            bool onRwy = L.Runways.Any(rw => rw.OnPavement(mid));
            r.SegRunway[i] = onRwy;
            if (rollout && onRwy) cap = 99;
            r.SegCap[i] = cap;
        }

        // turn speed limits: heading change over a +-18 m window
        r.VertexLimit = new float[n];
        for (int i = 0; i < n; i++)
        {
            if (i == 0 || i == n - 1) { r.VertexLimit[i] = 99; continue; }
            var d1 = r.PointAt(r.Cum[i]) - r.PointAt(r.Cum[i] - 18);
            var d2 = r.PointAt(r.Cum[i] + 18) - r.PointAt(r.Cum[i]);
            if (d1.LengthSquared() < 1 || d2.LengthSquared() < 1) { r.VertexLimit[i] = 99; continue; }
            float ang = MathF.Abs(Geo.AngleDiff(Geo.HeadingOf(d1), Geo.HeadingOf(d2)));
            r.VertexLimit[i] = ang > 70 ? 4.5f : ang > 40 ? 7f : ang > 20 ? 12f : ang > 8 ? 20f : 99f;
        }

        // runway holding points: every transition from outside to inside a runway's protected area
        foreach (var rwy in L.Runways)
        {
            bool inside = rwy.InZone(r.Pts[0], rwy.HoldDist);
            for (int i = 0; i < n - 1; i++)
            {
                bool nextIn = rwy.InZone(r.Pts[i + 1], rwy.HoldDist);
                if (!inside && nextIn)
                {
                    float lo = r.Cum[i], hi = r.Cum[i + 1];
                    for (int k = 0; k < 20; k++)
                    {
                        float mid = (lo + hi) / 2;
                        if (rwy.InZone(r.PointAt(mid), rwy.HoldDist)) hi = mid; else lo = mid;
                    }
                    float sHold = lo;
                    // prefer a mapped holding position slightly further out
                    for (int j = i; j >= 0 && r.Cum[j] > sHold - 140; j--)
                    {
                        int nid = r.NodeIds[j];
                        if (nid >= 0 && L.Nodes[nid].Holding && rwy.CrossDist(r.Pts[j]) > rwy.Width / 2 + 20) { sHold = r.Cum[j]; break; }
                    }
                    r.Holds.Add(new RouteHold { S = sHold, Rwy = rwy });
                }
                inside = nextIn;
            }
        }
        r.Holds.Sort((x, y) => x.S.CompareTo(y.S));
        if (departureRwy != null)
        {
            var last = r.Holds.LastOrDefault(h => h.Rwy == departureRwy);
            if (last != null) last.LineUp = true;
        }

        // textual "via" description from taxiway names
        var names = new List<string>();
        for (int i = 0; i + 1 < n; i++)
        {
            int a = r.NodeIds[i], b = r.NodeIds[i + 1];
            if (a < 0 || b < 0) continue;
            foreach (int ei in L.Nodes[a].Edges)
            {
                var e = L.Edges[ei];
                if (e.Other(a) != b) continue;
                if (e.Kind is EdgeKind.Taxiway or EdgeKind.Taxilane && e.Name.Length > 0 && (names.Count == 0 || names[^1] != e.Name))
                    names.Add(e.Name);
                break;
            }
        }
        r.Via = string.Join(" ", names);
        return r;
    }
}

public static class Router
{
    public sealed class Options
    {
        public Stand? AllowStand1, AllowStand2;
        public Runway? AvoidRunway;          // e.g. the departure runway before the entry point
        public float RunwayFactor = 6f;
        /// <summary>Extra cost for travelling edge (id) starting at node (from) – used to avoid opposite-direction traffic.</summary>
        public Func<int, int, float>? Extra;
        /// <summary>Runways that should not be crossed if avoidable (active arrival runways).</summary>
        public HashSet<Runway>? AvoidCrossing;
    }

    /// <summary>
    /// Edge-state Dijkstra: no reversing on a taxiway and no turns sharper than ~150°.
    /// Returns the node sequence starting with <paramref name="start"/>.
    /// </summary>
    public static List<int>? Find(AirportLayout L, int start, int prev, Func<int, float?> targetCost, Options opt)
    {
        int E = L.Edges.Count;
        var dist = new float[E * 2 + 1];
        var from = new int[E * 2 + 1];
        Array.Fill(dist, float.MaxValue);
        Array.Fill(from, -1);
        var pq = new PriorityQueue<int, float>();
        int startState = E * 2; // virtual
        dist[startState] = 0;
        pq.Enqueue(startState, 0);
        int bestState = -1; float bestCost = float.MaxValue;

        // state s = edge*2 + dir; dir 0 => travelling A->B (arrived at B), 1 => B->A (arrived at A)
        int NodeOf(int s) => s == startState ? start : (s % 2 == 0 ? L.Edges[s / 2].B : L.Edges[s / 2].A);
        int FromNode(int s) => s == startState ? prev : (s % 2 == 0 ? L.Edges[s / 2].A : L.Edges[s / 2].B);

        float? t0 = targetCost(start);
        if (t0.HasValue && prev < 0) return new List<int> { start };

        while (pq.TryDequeue(out int s, out float d))
        {
            if (d > dist[s]) continue;
            if (d >= bestCost) break;
            int node = NodeOf(s);
            {
                float? tc = targetCost(node);
                if (tc.HasValue && d + tc.Value < bestCost) { bestCost = d + tc.Value; bestState = s; }
            }
            int pn = FromNode(s);
            Vector2 din = pn >= 0 ? Vector2.Normalize(L.Nodes[node].P - L.Nodes[pn].P) : Vector2.Zero;
            if (float.IsNaN(din.X)) din = Vector2.Zero;
            int inEdge = s == startState ? -1 : s / 2;
            foreach (int ei in L.Nodes[node].Edges)
            {
                if (ei == inEdge) continue;
                var e = L.Edges[ei];
                int nx = e.Other(node);
                if (nx == pn) continue;
                // never taxi into somebody else's parking position; lead-in lines may be shared
                var so = L.Nodes[nx].StandOf;
                bool foreignStand = so != null && !so.SameSpot(opt.AllowStand1) && !so.SameSpot(opt.AllowStand2);
                if (foreignStand && (L.Nodes[nx].Edges.Count == 1 || so!.Occupant != null)) continue;   // occupied stands are never taxied through
                if (e.Kind == EdgeKind.Stand && L.Nodes[nx].Edges.Count == 1 && so == null) continue;
                var dout = L.Nodes[nx].P - L.Nodes[node].P;
                float len = dout.Length();
                if (len > 0.01f) dout /= len;
                float turnPen = 0;
                if (din != Vector2.Zero && len > 0.01f)
                {
                    float dot = Vector2.Dot(din, dout);
                    if (dot < -0.87f) continue;      // > ~150° turn
                    if (dot < 0.5f) turnPen = 25 * (1 - dot);
                }
                float factor = 1;
                if (e.Kind == EdgeKind.Runway) factor = e.Rwy == opt.AvoidRunway ? 40 : opt.RunwayFactor;
                else if (e.Kind == EdgeKind.Taxilane) factor = 1.25f;
                else if (e.Kind == EdgeKind.Stand) factor = e.Stand != null && (e.Stand.SameSpot(opt.AllowStand1) || e.Stand.SameSpot(opt.AllowStand2)) ? 1 : 4;
                if (opt.AvoidCrossing != null && L.Nodes[nx].OnRunway is { } cr && L.Nodes[node].OnRunway != cr && cr != opt.AvoidRunway && opt.AvoidCrossing.Contains(cr)) turnPen += 600;
                float nd = d + e.Len * factor + turnPen + (foreignStand ? 400 : 0) + (opt.Extra?.Invoke(ei, node) ?? 0);
                int ns = ei * 2 + (nx == e.B ? 0 : 1);
                if (nd < dist[ns]) { dist[ns] = nd; from[ns] = s; pq.Enqueue(ns, nd); }
            }
        }
        if (bestState < 0) return null;
        var path = new List<int>();
        for (int s = bestState; s != -1; s = from[s]) path.Add(NodeOf(s));
        path.Reverse();
        return path;
    }

    /// <summary>Route through optional via-nodes. Each leg starts where the previous one ended.</summary>
    public static List<int>? FindVia(AirportLayout L, int start, int prev, List<int> via, Func<int, float?> targetCost, Options opt)
    {
        var full = new List<int> { start };
        int cur = start, cp = prev;
        foreach (int v in via)
        {
            var leg = Find(L, cur, cp, n => n == v ? 0 : null, opt);
            if (leg == null) return null;
            if (leg.Count >= 2) { cp = leg[^2]; full.AddRange(leg.Skip(1)); }
            cur = v;
        }
        var last = Find(L, cur, cp, targetCost, opt);
        if (last == null) return null;
        full.AddRange(last.Skip(1));
        return full;
    }
}
