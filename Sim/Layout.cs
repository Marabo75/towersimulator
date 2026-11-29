using System.Numerics;

namespace TowerSim;

public enum EdgeKind { Taxiway, Taxilane, Runway, Stand }

public sealed class GNode
{
    public int Id;
    public Vector2 P;
    public List<int> Edges = new();
    public bool Holding;
    public Runway? OnRunway;
    public Stand? StandOf;     // this node is the parking point of a stand
}

public sealed class GEdge
{
    public int Id, A, B;
    public float Len;
    public EdgeKind Kind;
    public string Name = "";
    public Runway? Rwy;
    public Stand? Stand;
    public int Other(int n) => n == A ? B : A;
}

public enum RunwayUse { Off, Arr, Dep, Both }

public sealed class RunwayEnd
{
    public string Ident = "";
    public Runway Rwy = null!;
    public RunwayEnd Opp = null!;
    public Vector2 Threshold;   // landing threshold (incl. displacement)
    public Vector2 Start;       // pavement start, used for full-length departures
    public Vector2 Dir;         // landing / take-off direction
    public float Heading;
    public RunwayUse Use = RunwayUse.Off;
    public bool Usable = true;   // false for one-way runways (only one designator mapped)
    public bool Arr => Use is RunwayUse.Arr or RunwayUse.Both;
    public bool Dep => Use is RunwayUse.Dep or RunwayUse.Both;
    /// <summary>Distance from this end's pavement start along the take-off direction.</summary>
    public float AlongFromStart(Vector2 p) => Vector2.Dot(p - Start, Dir);
    public string Spoken => Phrase.Runway(Ident);
}

public sealed class RunwayExit
{
    public int Node, Edge;
    public Vector2 Out;     // unit direction leaving the runway
    public string Name = "";
}

public sealed class Runway
{
    public string Name = "";
    public RunwayEnd E1 = null!, E2 = null!;
    public float Width = 45, Length;
    public Vector2 P1, P2, Dir;     // pavement ends, P1 belongs to E1
    public float HoldDist = 85;
    public HashSet<int> Nodes = new();
    public List<RunwayExit> Exits = new();
    /// <summary>Other runways whose centre line crosses this one, and where.</summary>
    public List<(Runway Other, Vector2 At)> Crossings = new();
    public float Along(Vector2 p) => Vector2.Dot(p - P1, Dir);
    public float CrossDist(Vector2 p) => MathF.Abs(Geo.Cross(Dir, p - P1));
    public bool InZone(Vector2 p, float lateral, float endMargin = 40)
    {
        float a = Along(p);
        return a > -endMargin && a < Length + endMargin && CrossDist(p) < lateral;
    }
    public bool OnPavement(Vector2 p) => InZone(p, Width / 2 + 15, 30);
    public IEnumerable<RunwayEnd> Ends { get { yield return E1; yield return E2; } }
}

public sealed class Stand
{
    public string Ref = "";
    public Vector2 P;
    public float Heading;
    public int Node;
    public float MaxSpan = 85;
    public Aircraft? Occupant;
    public bool Bad;           // not reachable with the routing rules
    public float LaneDist = 999;   // distance from the parking point to the nearest lane other traffic uses (own stub excluded)
    /// <summary>
    /// Whether an aircraft of type <paramref name="t"/> parked here leaves the neighbouring lane passable for a narrow-body
    /// (same circle rule as TrafficStop for parked aircraft, plus a margin because routes cut corners).
    /// EDDF B26: an A333 parked 28 m beside N5 closed it for 40 minutes.
    /// </summary>
    public bool LeavesLaneFree(AircraftType t) => (t.Radius * 0.7f + 11) * 0.85f + 2 + 6 <= LaneDist;
    public bool Fits(AircraftType t) => MaxSpan >= t.SpanM * 0.95f && LeavesLaneFree(t);
    /// <summary>
    /// The same stand, or an alternative position on the same spot (same OSM ref, MARS: LOWW C37 has a large and a small
    /// position, and the small one is reached only over the large one's lead-in). Unnamed stands get their ref later.
    /// </summary>
    public bool SameSpot(Stand? o) => o == this || (o != null && Ref.Length > 0 && o.Ref == Ref);
    public override string ToString() => Ref;
}

public sealed class Poly
{
    public List<Vector2> Outer = new();
    public List<List<Vector2>> Holes = new();
    public List<Vector2> Tris = new();
    public List<Vector2> HoleTris = new();
}

public sealed class DrawWay
{
    public Vector2[] Pts = Array.Empty<Vector2>();
    public float Width;
    public EdgeKind Kind;
    public string Name = "";
}

public sealed class MapLabel
{
    public Vector2 P;
    public string Text = "";
}

public sealed class AirportLayout
{
    public AirportInfo Info = null!;
    public LocalProj Proj = null!;
    public bool FromOsm;
    public List<GNode> Nodes = new();
    public List<GEdge> Edges = new();
    public List<Runway> Runways = new();
    public List<Stand> Stands = new();
    public List<Poly> Aprons = new();
    public List<Poly> Buildings = new();
    public List<DrawWay> Ways = new();
    public List<(Vector2 a, Vector2 b)> HoldBars = new();
    public List<MapLabel> TaxiLabels = new();
    public Vector2 Min, Max;
    /// <summary>Edge splits made while the simulation runs (pushback end points), replayed in order when a saved shift is loaded.</summary>
    public readonly List<(int Edge, Vector2 P)> Splits = new();
    public bool RecordSplits;

    public IEnumerable<RunwayEnd> AllEnds => Runways.SelectMany(r => r.Ends);

    public GNode AddNode(Vector2 p)
    {
        var n = new GNode { Id = Nodes.Count, P = p };
        Nodes.Add(n);
        return n;
    }

    public GEdge? AddEdge(int a, int b, EdgeKind kind, string name, Runway? rwy = null, Stand? stand = null)
    {
        if (a == b) return null;
        foreach (int ei in Nodes[a].Edges)
        {
            var x = Edges[ei];
            if (x.Other(a) == b) return x;
        }
        var e = new GEdge { Id = Edges.Count, A = a, B = b, Kind = kind, Name = name, Rwy = rwy, Stand = stand, Len = Vector2.Distance(Nodes[a].P, Nodes[b].P) };
        Edges.Add(e);
        Nodes[a].Edges.Add(e.Id);
        Nodes[b].Edges.Add(e.Id);
        return e;
    }

    /// <summary>Splits an edge at point p and returns the new node.</summary>
    public int SplitEdge(int ei, Vector2 p)
    {
        var e = Edges[ei];
        if (Vector2.Distance(Nodes[e.A].P, p) < 2f) return e.A;
        if (Vector2.Distance(Nodes[e.B].P, p) < 2f) return e.B;
        if (RecordSplits) Splits.Add((ei, p));
        var n = AddNode(p);
        if (e.Rwy != null && e.Kind == EdgeKind.Runway) { n.OnRunway = e.Rwy; e.Rwy.Nodes.Add(n.Id); }
        int oldB = e.B;
        Nodes[oldB].Edges.Remove(ei);
        e.B = n.Id;
        e.Len = Vector2.Distance(Nodes[e.A].P, p);
        n.Edges.Add(ei);
        var e2 = new GEdge { Id = Edges.Count, A = n.Id, B = oldB, Kind = e.Kind, Name = e.Name, Rwy = e.Rwy, Stand = e.Stand, Len = Vector2.Distance(p, Nodes[oldB].P) };
        Edges.Add(e2);
        n.Edges.Add(e2.Id);
        Nodes[oldB].Edges.Add(e2.Id);
        return n.Id;
    }

    public (int edge, Vector2 p, float dist) NearestEdge(Vector2 p, Func<GEdge, bool> filter)
    {
        int best = -1; float bd = float.MaxValue; Vector2 bp = default;
        foreach (var e in Edges)
        {
            if (!filter(e)) continue;
            float d = Geo.DistPointSeg(p, Nodes[e.A].P, Nodes[e.B].P, out float t);
            if (d < bd) { bd = d; best = e.Id; bp = Vector2.Lerp(Nodes[e.A].P, Nodes[e.B].P, t); }
        }
        return (best, bp, bd);
    }

    public int NearestNode(Vector2 p, Func<GNode, bool>? filter = null)
    {
        int best = -1; float bd = float.MaxValue;
        foreach (var n in Nodes)
        {
            if (n.Edges.Count == 0 || (filter != null && !filter(n))) continue;
            float d = Vector2.DistanceSquared(n.P, p);
            if (d < bd) { bd = d; best = n.Id; }
        }
        return best;
    }

    public Runway? RunwayAt(Vector2 p) => Runways.FirstOrDefault(r => r.OnPavement(p));

    public int EdgeBetween(int a, int b)
    {
        if (a < 0 || b < 0) return -1;
        foreach (int ei in Nodes[a].Edges) if (Edges[ei].Other(a) == b) return ei;
        return -1;
    }
}
