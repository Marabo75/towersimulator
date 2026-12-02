using System.Numerics;

namespace TowerSim;

/// <summary>Turns OSM data (or, as a fallback, OurAirports runway data) into a routable airport model.</summary>
public static class LayoutBuilder
{
    public static AirportLayout Build(AirportInfo apt, OsmData? osm)
    {
        var L = new AirportLayout { Info = apt, Proj = new LocalProj(apt.Lat, apt.Lon) };
        bool ok = false;
        if (osm != null)
        {
            try { ok = BuildFromOsm(L, osm); }
            catch (Exception e) { Console.WriteLine("OSM build failed: " + e); ok = false; }
        }
        if (!ok)
        {
            L = new AirportLayout { Info = apt, Proj = new LocalProj(apt.Lat, apt.Lon) };
            BuildSynthetic(L);
        }
        Finish(L);
        return L;
    }

    // ------------------------------------------------------------------ OSM

    static bool BuildFromOsm(AirportLayout L, OsmData osm)
    {
        L.FromOsm = true;
        var P = (long id) => { var g = osm.NodePos[id]; return L.Proj.ToLocal(g.lat, g.lon); };
        var nodeMap = new Dictionary<long, int>();
        int N(long id)
        {
            if (!nodeMap.TryGetValue(id, out int i)) { i = L.AddNode(P(id)).Id; nodeMap[id] = i; }
            return i;
        }

        // ---- runways
        var rwyWays = osm.Ways.Where(w => w.Tag("aeroway") == "runway" && w.Tag("area") != "yes" && !w.Closed
                                          && !w.Tag("ref").TrimStart().StartsWith("H", StringComparison.OrdinalIgnoreCase)).ToList();
        // pieces without a designator (e.g. runway=displaced_threshold) belong to the collinear runway
        foreach (var w in rwyWays.Where(w => NormRef(w.Tag("ref")).Length == 0).ToList())
        {
            Vector2 a = P(w.Nodes[0]), b = P(w.Nodes[^1]);
            foreach (var o in rwyWays.Where(o => NormRef(o.Tag("ref")).Length > 0))
            {
                Vector2 oa = P(o.Nodes[0]), ob = P(o.Nodes[^1]);
                var od = Vector2.Normalize(ob - oa);
                if (MathF.Abs(Geo.Cross(od, Vector2.Normalize(b - a))) > 0.07f) continue;
                if (MathF.Abs(Geo.Cross(od, a - oa)) > 25 || MathF.Abs(Geo.Cross(od, b - oa)) > 25) continue;
                w.Tags["ref"] = o.Tag("ref");
                break;
            }
        }
        var groups = rwyWays.GroupBy(w => NormRef(w.Tag("ref")) is { Length: > 0 } r ? string.Join("/", r.Split("/").OrderBy(x => x)) : "#" + w.Id);
        foreach (var g in groups)
        {
            var pts = g.SelectMany(w => w.Nodes).Select(P).ToList();
            // farthest pair of way end points defines the runway axis
            var ends = g.SelectMany(w => new[] { w.Nodes[0], w.Nodes[^1] }).Select(P).ToList();
            Vector2 a = ends[0], b = ends[0]; float best = -1;
            for (int i = 0; i < ends.Count; i++)
                for (int j = i + 1; j < ends.Count; j++)
                {
                    float d = Vector2.DistanceSquared(ends[i], ends[j]);
                    if (d > best) { best = d; a = ends[i]; b = ends[j]; }
                }
            float len = Vector2.Distance(a, b);
            if (len < 250) continue;
            string refTag = g.Key.StartsWith('#') ? "" : g.Select(w => NormRef(w.Tag("ref"))).GroupBy(x => x).OrderByDescending(x => x.Count()).First().Key;
            float width = OsmLoader.ParseWidth(g.First().Tag("width"), 0);
            if (ForeignRunway(L, refTag, (a + b) / 2)) continue;   // a neighbouring airport inside the map area
            var rwy = MakeRunway(L, refTag, a, b, width);
            foreach (var w in g)
                for (int i = 0; i + 1 < w.Nodes.Count; i++)
                {
                    int na = N(w.Nodes[i]), nb = N(w.Nodes[i + 1]);
                    L.Nodes[na].OnRunway = rwy; L.Nodes[nb].OnRunway = rwy;
                    rwy.Nodes.Add(na); rwy.Nodes.Add(nb);
                    L.AddEdge(na, nb, EdgeKind.Runway, rwy.Name, rwy);
                }
        }
        if (L.Runways.Count == 0) return false;
        // stubs far shorter than the main runways (LFPG: a 441 m "27/09") stay pavement, but are never used for traffic
        float longest = L.Runways.Max(r => r.Length);
        foreach (var r in L.Runways.Where(r => r.Length < 0.3f * longest)) { r.E1.Usable = false; r.E2.Usable = false; }

        // ---- taxiways, taxilanes, stand lead-in lines
        var parkWays = new List<OsmWay>();
        foreach (var w in osm.Ways)
        {
            string aw = w.Tag("aeroway");
            if (aw is not ("taxiway" or "taxilane" or "parking_position")) continue;
            if (w.Tag("area") == "yes") continue;
            if (aw == "parking_position" && w.Closed) continue;
            EdgeKind kind = aw switch
            {
                "taxilane" => EdgeKind.Taxilane,
                "parking_position" => EdgeKind.Stand,
                _ => w.Tag("taxiway") is "taxilane" or "parking" ? EdgeKind.Taxilane : EdgeKind.Taxiway
            };
            string name = w.Tag("ref");
            if (name.Length == 0 && kind != EdgeKind.Stand) name = w.Tag("name");
            if (name.Length > 8) name = "";
            for (int i = 0; i + 1 < w.Nodes.Count; i++)
                L.AddEdge(N(w.Nodes[i]), N(w.Nodes[i + 1]), kind, kind == EdgeKind.Stand ? "" : name);
            float wd = OsmLoader.ParseWidth(w.Tag("width"), kind switch { EdgeKind.Taxiway => 23, EdgeKind.Taxilane => 18, _ => 3 });
            L.Ways.Add(new DrawWay { Pts = w.Nodes.Select(P).ToArray(), Width = wd, Kind = kind, Name = name });
            if (kind == EdgeKind.Stand) parkWays.Add(w);
        }

        // ---- holding positions
        foreach (var n in osm.Nodes.Where(n => n.Tags.GetValueOrDefault("aeroway") == "holding_position"))
            if (nodeMap.TryGetValue(n.Id, out int gi)) L.Nodes[gi].Holding = true;
        foreach (var w in osm.Ways.Where(w => w.Tag("aeroway") == "holding_position"))
            for (int i = 0; i + 1 < w.Nodes.Count; i++) L.HoldBars.Add((P(w.Nodes[i]), P(w.Nodes[i + 1])));

        InsertRunwayCrossings(L);

        // ---- decide which end of every parking_position way is the stand
        var standEnds = new HashSet<int>();
        var leadEnds = new List<int>();
        var pending = new List<(int standNode, int prevNode, OsmWay w)>();
        foreach (var w in parkWays)
        {
            int n0 = nodeMap[w.Nodes[0]], n1 = nodeMap[w.Nodes[^1]];
            int t0 = L.Nodes[n0].Edges.Count(e => L.Edges[e].Kind is EdgeKind.Taxiway or EdgeKind.Taxilane);
            int t1 = L.Nodes[n1].Edges.Count(e => L.Edges[e].Kind is EdgeKind.Taxiway or EdgeKind.Taxilane);
            int stand, lead;
            if (t0 > t1) { lead = n0; stand = n1; }
            else if (t1 > t0) { lead = n1; stand = n0; }
            else
            {
                // the lead-in end lies on (or next to) a taxilane, the parking end is away from it
                float a0 = L.NearestEdge(L.Nodes[n0].P, e => e.Kind is EdgeKind.Taxiway or EdgeKind.Taxilane && e.A != n0 && e.B != n0).dist;
                float a1 = L.NearestEdge(L.Nodes[n1].P, e => e.Kind is EdgeKind.Taxiway or EdgeKind.Taxilane && e.A != n1 && e.B != n1).dist;
                if (L.Nodes[n0].Edges.Count > 1 && L.Nodes[n1].Edges.Count == 1 && MathF.Abs(a0 - a1) < 5) { a0 = 0; }
                else if (L.Nodes[n1].Edges.Count > 1 && L.Nodes[n0].Edges.Count == 1 && MathF.Abs(a0 - a1) < 5) { a1 = 0; }
                if (a0 <= a1) { lead = n0; stand = n1; } else { lead = n1; stand = n0; }
            }
            standEnds.Add(stand);
            if (L.Nodes[lead].Edges.Count == 1) leadEnds.Add(lead);
            int prev = stand == n1 ? nodeMap[w.Nodes[^2]] : nodeMap[w.Nodes[1]];
            pending.Add((stand, prev, w));
        }

        SnapDanglingEnds(L, standEnds, new HashSet<int>(leadEnds));

        foreach (var (sn, prev, w) in pending)
        {
            var p = L.Nodes[sn].P;
            if (L.Stands.Any(s => Vector2.Distance(s.P, p) < 6)) continue;
            var st = new Stand { Ref = StandRef(w.Tags), P = p, Node = sn, Heading = Geo.HeadingOf(p - L.Nodes[prev].P) };
            MarkStandEdges(L, st);
            L.Stands.Add(st);
        }

        // ---- parking positions mapped as nodes
        foreach (var n in osm.Nodes.Where(n => n.Tags.GetValueOrDefault("aeroway") == "parking_position"))
            AddNodeStand(L, P(n.Id), StandRef(n.Tags), nodeMap.TryGetValue(n.Id, out int gi) ? gi : -1);
        if (L.Stands.Count == 0)
            foreach (var n in osm.Nodes.Where(n => n.Tags.GetValueOrDefault("aeroway") == "gate"))
                AddNodeStand(L, P(n.Id), StandRef(n.Tags), -1);

        // ---- polygons
        foreach (var w in osm.Ways)
        {
            string aw = w.Tag("aeroway");
            if (!w.Closed) continue;
            var ring = w.Nodes.Select(P).ToList();
            if (aw == "apron") L.Aprons.Add(new Poly { Outer = ring });
            else if (aw is "terminal" or "hangar" || w.Tag("building") == "terminal") L.Buildings.Add(new Poly { Outer = ring });
        }
        foreach (var r in osm.Relations)
        {
            var poly = new Poly
            {
                Outer = r.Outer.OrderByDescending(x => x.Count).First().Select(g => L.Proj.ToLocal(g.lat, g.lon)).ToList(),
                Holes = r.Inner.Select(ring => ring.Select(g => L.Proj.ToLocal(g.lat, g.lon)).ToList()).ToList()
            };
            if (r.Tags.GetValueOrDefault("aeroway") == "apron") L.Aprons.Add(poly); else L.Buildings.Add(poly);
            foreach (var extra in r.Outer.OrderByDescending(x => x.Count).Skip(1))
            {
                var p2 = new Poly { Outer = extra.Select(g => L.Proj.ToLocal(g.lat, g.lon)).ToList() };
                if (r.Tags.GetValueOrDefault("aeroway") == "apron") L.Aprons.Add(p2); else L.Buildings.Add(p2);
            }
        }

        if (L.Stands.Count == 0) GenerateApronStands(L);
        if (L.Stands.Count == 0) return false;
        return true;
    }

    static string StandRef(Dictionary<string, string> tags)
    {
        string r = tags.GetValueOrDefault("ref", "");
        if (r.Length == 0) r = tags.GetValueOrDefault("name", "");
        if (r.Length > 10) r = r[..10];
        return r;
    }

    static void MarkStandEdges(AirportLayout L, Stand st)
    {
        // walk the lead-in line from the stand towards the taxilane
        int cur = st.Node, prevE = -1;
        for (int guard = 0; guard < 60; guard++)
        {
            int next = -1;
            foreach (int ei in L.Nodes[cur].Edges)
            {
                var e = L.Edges[ei];
                if (ei == prevE || e.Kind != EdgeKind.Stand || e.Stand != null) continue;
                e.Stand = st; next = e.Other(cur); prevE = ei; break;
            }
            if (next < 0) break;
            cur = next;
        }
    }

    static void AddNodeStand(AirportLayout L, Vector2 p, string refName, int graphNode)
    {
        if (L.Stands.Any(s => Vector2.Distance(s.P, p) < 8)) return;
        var st = new Stand { Ref = refName, P = p };
        if (graphNode >= 0 && L.Nodes[graphNode].Edges.Count > 0)
        {
            st.Node = graphNode;
            var e = L.Edges[L.Nodes[graphNode].Edges[0]];
            st.Heading = Geo.HeadingOf(L.Nodes[e.Other(graphNode)].P - p) + 180;
            L.Stands.Add(st);
            return;
        }
        var (ei, q, d) = L.NearestEdge(p, e => e.Kind is EdgeKind.Taxiway or EdgeKind.Taxilane && e.Stand == null);
        if (ei < 0 || d > 110) return;
        if (d < 3) { st.Node = L.SplitEdge(ei, q); st.Heading = Geo.HeadingOf(L.Nodes[L.Edges[ei].A].P - q) + 90; L.Stands.Add(st); return; }
        int qn = L.SplitEdge(ei, q);
        var sn = L.AddNode(p);
        L.AddEdge(qn, sn.Id, EdgeKind.Stand, "", null, st);
        st.Node = sn.Id;
        st.Heading = Geo.HeadingOf(p - L.Nodes[qn].P);
        L.Stands.Add(st);
    }

    /// <summary>OSM taxiways sometimes cross runways without a shared node – add the junction.</summary>
    static void InsertRunwayCrossings(AirportLayout L)
    {
        foreach (var r in L.Runways)
        {
            int count = L.Edges.Count;
            for (int ei = 0; ei < count; ei++)
            {
                var e = L.Edges[ei];
                if (e.Kind == EdgeKind.Runway) continue;
                var a = L.Nodes[e.A].P; var b = L.Nodes[e.B].P;
                if (L.Nodes[e.A].OnRunway == r || L.Nodes[e.B].OnRunway == r) continue;
                if (!Geo.SegIntersect(a, b, r.P1, r.P2, out _, out _, out _)) continue;
                // find the runway edge that is crossed
                foreach (var re in L.Edges.Where(x => x.Rwy == r && x.Kind == EdgeKind.Runway).ToList())
                {
                    if (!Geo.SegIntersect(a, b, L.Nodes[re.A].P, L.Nodes[re.B].P, out var hit, out _, out _)) continue;
                    int rn = L.SplitEdge(re.Id, hit);
                    L.Nodes[rn].OnRunway = r; r.Nodes.Add(rn);
                    // split taxiway edge and join to the runway node
                    var ta = e.A; var tb = e.B;
                    L.Nodes[tb].Edges.Remove(e.Id);
                    e.B = rn; e.Len = Vector2.Distance(L.Nodes[ta].P, L.Nodes[rn].P);
                    L.Nodes[rn].Edges.Add(e.Id);
                    L.AddEdge(rn, tb, e.Kind, e.Name);
                    break;
                }
            }
        }
    }

    /// <summary>Connect taxiway / lead-in ends that stop just short of another taxiway.</summary>
    static void SnapDanglingEnds(AirportLayout L, HashSet<int> standEnds, HashSet<int> leadEnds)
    {
        var dangling = L.Nodes.Where(n => n.Edges.Count == 1 && !standEnds.Contains(n.Id) && n.OnRunway == null).Select(n => n.Id).ToList();
        foreach (int ni in dangling)
        {
            var n = L.Nodes[ni];
            if (n.Edges.Count != 1) continue;
            int own = n.Edges[0];
            int ownOther = L.Edges[own].Other(ni);
            float radius = leadEnds.Contains(ni) ? 45 : 15;
            var (ei, q, d) = L.NearestEdge(n.P, e => e.Id != own && e.A != ni && e.B != ni && e.A != ownOther && e.B != ownOther
                                                      && (e.Kind != EdgeKind.Stand || e.Stand == null));
            if (ei < 0 || d > radius) continue;
            var target = L.Edges[ei];
            int tn = L.SplitEdge(ei, q);
            if (target.Kind == EdgeKind.Runway && target.Rwy != null) { L.Nodes[tn].OnRunway = target.Rwy; target.Rwy.Nodes.Add(tn); }
            var oe = L.Edges[own];
            L.AddEdge(ni, tn, oe.Kind, oe.Name);
        }
    }

    static void GenerateApronStands(AirportLayout L)
    {
        int made = 0;
        foreach (var ap in L.Aprons.OrderByDescending(a => Area(a.Outer)))
        {
            var min = new Vector2(ap.Outer.Min(p => p.X), ap.Outer.Min(p => p.Y));
            var max = new Vector2(ap.Outer.Max(p => p.X), ap.Outer.Max(p => p.Y));
            for (float x = min.X + 30; x < max.X; x += 55)
                for (float y = min.Y + 30; y < max.Y; y += 55)
                {
                    var p = new Vector2(x, y);
                    if (!Geo.PointInPolygon(p, ap.Outer)) continue;
                    if (L.Runways.Any(r => r.InZone(p, r.HoldDist + 60, 200))) continue;
                    var (_, _, d) = L.NearestEdge(p, e => e.Kind is EdgeKind.Taxiway or EdgeKind.Taxilane);
                    if (d < 40 || d > 110) continue;
                    if (L.Stands.Any(s => Vector2.Distance(s.P, p) < 50)) continue;
                    AddNodeStand(L, p, (made + 1).ToString(), -1);
                    if (++made >= 40) return;
                }
        }
    }

    // ------------------------------------------------------------------ runway helpers

    /// <summary>
    /// A runway of another airport inside the map area (LFPG: Le Bourget's 09/27): its designator is none of this airport's
    /// runways and it lies well away from all of them. Renamed runways (new designator after magnetic drift) stay, they lie
    /// where this airport's runway is.
    /// </summary>
    static bool ForeignRunway(AirportLayout L, string refTag, Vector2 mid)
    {
        var infos = L.Info.Runways;
        if (infos.Count == 0 || refTag.Length == 0) return false;
        var ids = refTag.Split('/');
        if (infos.Any(x => ids.Contains(NormIdent(x.LeIdent)) || ids.Contains(NormIdent(x.HeIdent)))) return false;
        var withCoords = infos.Where(x => x.HasCoords).ToList();
        if (withCoords.Count > 0)
            return withCoords.All(x => Vector2.Distance(mid, (L.Proj.ToLocal(x.LeLat, x.LeLon) + L.Proj.ToLocal(x.HeLat, x.HeLon)) / 2) > 2500);
        return Vector2.Distance(mid, L.Proj.ToLocal(L.Info.Lat, L.Info.Lon)) > 4000;
    }

    public static string NormRef(string r)
    {
        r = r.Replace(" ", "").ToUpperInvariant();
        return string.Join("/", r.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(NormIdent));
    }

    public static string NormIdent(string id)
    {
        id = id.Trim().ToUpperInvariant();
        int i = 0; while (i < id.Length && char.IsDigit(id[i])) i++;
        if (i == 1) id = "0" + id;
        return id;
    }

    static int IdentNum(string id) => int.TryParse(new string(id.TakeWhile(char.IsDigit).ToArray()), out int n) ? n : -1;

    static string Opposite(string id)
    {
        int n = IdentNum(id);
        if (n < 0) return id + "R";
        int o = (n + 18 - 1) % 36 + 1;
        string suf = id.EndsWith("L") ? "R" : id.EndsWith("R") ? "L" : id.EndsWith("C") ? "C" : "";
        return o.ToString("00") + suf;
    }

    static Runway MakeRunway(AirportLayout L, string refTag, Vector2 a, Vector2 b, float width)
    {
        float hdg = Geo.HeadingOf(b - a);
        string id1, id2;
        var parts = refTag.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 1 && IdentNum(parts[0]) > 0)
        {
            id1 = parts[0];
            id2 = parts.Length >= 2 ? parts[1] : Opposite(parts[0]);
            if (MathF.Abs(Geo.AngleDiff(hdg, IdentNum(id1) * 10)) > 90) (a, b) = (b, a);
        }
        else
        {
            int n = (int)MathF.Round(hdg / 10f); if (n == 0) n = 36;
            id1 = n.ToString("00"); id2 = Opposite(id1);
        }
        var r = new Runway { P1 = a, P2 = b, Length = Vector2.Distance(a, b) };
        r.Dir = Vector2.Normalize(b - a);
        r.Name = id1 + "/" + id2;
        var info = L.Info.Runways.FirstOrDefault(x =>
            (NormIdent(x.LeIdent) == id1 && NormIdent(x.HeIdent) == id2) || (NormIdent(x.LeIdent) == id2 && NormIdent(x.HeIdent) == id1));
        if (width <= 0) width = info != null && info.WidthFt > 30 ? info.WidthFt * Geo.Ft : 45;
        r.Width = width;
        r.HoldDist = r.Length >= 1800 ? 85 : r.Length >= 1200 ? 65 : 45;
        r.E1 = new RunwayEnd { Ident = id1, Rwy = r, Start = a, Dir = r.Dir, Heading = Geo.HeadingOf(r.Dir), Threshold = a };
        r.E2 = new RunwayEnd { Ident = id2, Rwy = r, Start = b, Dir = -r.Dir, Heading = Geo.HeadingOf(-r.Dir), Threshold = b };
        r.E1.Opp = r.E2; r.E2.Opp = r.E1;
        if (info != null && info.HasCoords)
        {
            bool leIsE1 = NormIdent(info.LeIdent) == id1;
            SetThreshold(L, r, r.E1, leIsE1 ? info.LeLat : info.HeLat, leIsE1 ? info.LeLon : info.HeLon, (leIsE1 ? info.LeDisplacedFt : info.HeDisplacedFt) * Geo.Ft);
            SetThreshold(L, r, r.E2, leIsE1 ? info.HeLat : info.LeLat, leIsE1 ? info.HeLon : info.LeLon, (leIsE1 ? info.HeDisplacedFt : info.LeDisplacedFt) * Geo.Ft);
        }
        if (parts.Length == 1 && IdentNum(parts[0]) > 0) r.E2.Usable = false;
        L.Runways.Add(r);
        return r;
    }

    static void SetThreshold(AirportLayout L, Runway r, RunwayEnd e, double lat, double lon, float displacedM)
    {
        var p = L.Proj.ToLocal(lat, lon);
        if (r.CrossDist(p) > 60) return; // data does not match the OSM geometry
        float along = e.AlongFromStart(p) + displacedM;
        along = Math.Clamp(along, 0, r.Length * 0.4f);
        e.Threshold = e.Start + e.Dir * along;
    }

    // ------------------------------------------------------------------ synthetic fallback

    static void BuildSynthetic(AirportLayout L)
    {
        var apt = L.Info;
        var infos = apt.Runways.Where(r => r.LengthFt > 1500).ToList();
        if (infos.Count == 0) infos = apt.Runways.ToList();
        if (infos.Count == 0) infos.Add(new RunwayInfo { LeIdent = "09", HeIdent = "27", LengthFt = 9000, WidthFt = 148 });
        int idx = 0;
        var aprons = new List<(Vector2 c, Vector2 dir, Vector2 side)>();
        foreach (var info in infos.Take(4))
        {
            Vector2 a, b;
            if (info.HasCoords) { a = L.Proj.ToLocal(info.LeLat, info.LeLon); b = L.Proj.ToLocal(info.HeLat, info.HeLon); }
            else
            {
                int n = IdentNum(NormIdent(info.LeIdent)); if (n <= 0) n = 9;
                var dir = Geo.HeadingVec(n * 10);
                float len = Math.Max(800, info.LengthFt * Geo.Ft);
                var side = new Vector2(-dir.Y, dir.X) * (idx * 1100);
                a = side - dir * len / 2; b = side + dir * len / 2;
            }
            if (Vector2.Distance(a, b) < 300) continue;
            var r = MakeRunway(L, NormIdent(info.LeIdent) + "/" + NormIdent(info.HeIdent), a, b, info.WidthFt * Geo.Ft);
            var rd = r.Dir; var left = new Vector2(-rd.Y, rd.X);
            float off = r.Length >= 1800 ? 190 : 110;
            int segs = Math.Max(4, (int)(r.Length / 250));
            var rn = new int[segs + 1]; var tn = new int[segs + 1];
            for (int i = 0; i <= segs; i++)
            {
                var p = r.P1 + rd * (r.Length * i / segs);
                var rnode = L.AddNode(p); rnode.OnRunway = r; r.Nodes.Add(rnode.Id); rn[i] = rnode.Id;
                tn[i] = L.AddNode(p + left * off).Id;
                if (i > 0)
                {
                    L.AddEdge(rn[i - 1], rn[i], EdgeKind.Runway, r.Name, r);
                    L.AddEdge(tn[i - 1], tn[i], EdgeKind.Taxiway, ((char)('A' + idx)).ToString());
                }
            }
            string tw = ((char)('A' + idx)).ToString();
            var conn = new[] { 0, segs / 3, segs / 2, 2 * segs / 3, segs }.Distinct();
            int k = 1;
            foreach (int i in conn)
            {
                var mid = L.AddNode(Vector2.Lerp(L.Nodes[rn[i]].P, L.Nodes[tn[i]].P, 0.5f));
                L.AddEdge(rn[i], mid.Id, EdgeKind.Taxiway, tw + k);
                L.AddEdge(mid.Id, tn[i], EdgeKind.Taxiway, tw + k);
                k++;
            }
            L.Ways.Add(new DrawWay { Pts = tn.Select(i => L.Nodes[i].P).ToArray(), Width = 23, Kind = EdgeKind.Taxiway, Name = tw });
            k = 1;
            foreach (int i in conn)
                L.Ways.Add(new DrawWay { Pts = new[] { L.Nodes[rn[i]].P, L.Nodes[tn[i]].P }, Width = 23, Kind = EdgeKind.Taxiway, Name = tw + k++ });
            if (idx == 0) aprons.Add((Vector2.Lerp(L.Nodes[tn[segs / 2]].P, L.Nodes[tn[segs / 2]].P, 1) + left * 160, rd, left));
            // apron connection
            if (idx == 0)
            {
                var (c, d, s) = aprons[0];
                float half = Math.Min(400, r.Length * 0.3f);
                var lane = new List<int>();
                for (int i = 0; i <= 8; i++) lane.Add(L.AddNode(c - s * 70 + d * (-half + 2 * half * i / 8)).Id);
                for (int i = 1; i < lane.Count; i++) L.AddEdge(lane[i - 1], lane[i], EdgeKind.Taxilane, "");
                L.AddEdge(lane[0], L.NearestNode(L.Nodes[lane[0]].P, n => n.OnRunway == null && !lane.Contains(n.Id)), EdgeKind.Taxiway, tw);
                L.AddEdge(lane[^1], L.NearestNode(L.Nodes[lane[^1]].P, n => n.OnRunway == null && !lane.Contains(n.Id)), EdgeKind.Taxiway, tw);
                L.Ways.Add(new DrawWay { Pts = lane.Select(i => L.Nodes[i].P).ToArray(), Width = 18, Kind = EdgeKind.Taxilane });
                var corners = new List<Vector2>
                {
                    c - s * 120 - d * (half + 40), c - s * 120 + d * (half + 40), c + s * 90 + d * (half + 40), c + s * 90 - d * (half + 40)
                };
                L.Aprons.Add(new Poly { Outer = corners });
                var term = new List<Vector2> { c + s * 95 - d * half, c + s * 95 + d * half, c + s * 140 + d * half, c + s * 140 - d * half };
                L.Buildings.Add(new Poly { Outer = term });
                for (int i = 0; i < 10; i++)
                {
                    var p = c + s * 15 + d * (-half + 30 + (2 * half - 60) * i / 9f);
                    AddNodeStand(L, p, (i + 1).ToString(), -1);
                }
            }
            idx++;
        }
    }

    // ------------------------------------------------------------------ final processing

    static int[] Components(AirportLayout L, out int main)
    {
        var comp = new int[L.Nodes.Count]; Array.Fill(comp, -1);
        var sizes = new List<int>();
        for (int i = 0; i < L.Nodes.Count; i++)
        {
            if (comp[i] >= 0 || L.Nodes[i].Edges.Count == 0) continue;
            int id = sizes.Count, size = 0;
            var st = new Stack<int>(); st.Push(i); comp[i] = id;
            while (st.Count > 0)
            {
                int n = st.Pop(); size++;
                foreach (int e in L.Nodes[n].Edges) { int o = L.Edges[e].Other(n); if (comp[o] < 0) { comp[o] = id; st.Push(o); } }
            }
            sizes.Add(size);
        }
        main = sizes.Count == 0 ? -1 : sizes.IndexOf(sizes.Max());
        return comp;
    }

    /// <summary>Join small disconnected islands (mapping gaps) to the main taxiway network.</summary>
    static void ConnectIslands(AirportLayout L)
    {
        var comp = Components(L, out int main);
        if (main < 0) return;
        var islands = Enumerable.Range(0, L.Nodes.Count).Where(i => comp[i] >= 0 && comp[i] != main).GroupBy(i => comp[i]).ToList();
        foreach (var isl in islands)
        {
            int bestNode = -1, bestEdge = -1; float bd = 60; Vector2 bp = default;
            foreach (int n in isl)
            {
                var (ei, q, d) = L.NearestEdge(L.Nodes[n].P, e => comp[e.A] == main && comp[e.B] == main && e.Kind != EdgeKind.Runway && L.Nodes[e.A].StandOf == null && L.Nodes[e.B].StandOf == null);
                if (ei >= 0 && d < bd) { bd = d; bestNode = n; bestEdge = ei; bp = q; }
            }
            if (bestNode < 0) continue;
            int tn = L.SplitEdge(bestEdge, bp);
            L.AddEdge(bestNode, tn, EdgeKind.Taxilane, "");
            foreach (int n in isl) comp[n] = main;
            if (tn >= comp.Length) { Array.Resize(ref comp, L.Nodes.Count); comp[tn] = main; }
        }
    }


    static void Finish(AirportLayout L)
    {
        foreach (var s in L.Stands) L.Nodes[s.Node].StandOf = s;
        ConnectIslands(L);
        {
            var comp = Components(L, out int main);
            L.Stands.RemoveAll(s => comp[s.Node] != main);
        }
        // parking point mapped onto a through taxilane: an aircraft parked there would block the lane for everybody
        foreach (var s in L.Stands)
            if (L.Nodes[s.Node].Edges.Count(ei => L.Edges[ei].Kind is EdgeKind.Taxiway or EdgeKind.Taxilane) >= 2) s.Bad = true;
        // intersecting runways (centre lines, pavement ends included)
        foreach (var r in L.Runways)
            foreach (var o in L.Runways)
                if (o != r && Geo.SegIntersect(r.P1, r.P2, o.P1, o.P2, out var hit, out _, out _))
                    r.Crossings.Add((o, hit));
        // how close the nearest lane of other traffic passes: everything except the stand's own stub up to the first junction
        foreach (var s in L.Stands)
        {
            var own = new HashSet<int>();
            var stack = new Stack<int>(); stack.Push(s.Node);
            var seen = new HashSet<int> { s.Node };
            while (stack.Count > 0)
            {
                int n = stack.Pop();
                if (n != s.Node && (L.Nodes[n].Edges.Count >= 3 || L.Nodes[n].OnRunway != null)) continue;
                foreach (int ei in L.Nodes[n].Edges)
                {
                    // another stand's lead-in is never ours, even where it runs through our parking point (EDDF P170 through P168)
                    if (L.Edges[ei].Stand is { } es && !es.SameSpot(s)) continue;
                    own.Add(ei);
                    int m = L.Edges[ei].Other(n);
                    if (seen.Add(m)) stack.Push(m);
                }
            }
            // the lead-in lines of other stands count as well (LOWW: F51's lead-in passes 14 m from F53's parking point);
            // stands with the same ref are alternative positions on the same spot (MARS) and never used together
            foreach (var e in L.Edges)
                if ((e.Kind is EdgeKind.Taxiway or EdgeKind.Taxilane || (e.Kind == EdgeKind.Stand && e.Stand != null && !e.Stand.SameSpot(s))) && !own.Contains(e.Id))
                    s.LaneDist = MathF.Min(s.LaneDist, Geo.DistPointSeg(s.P, L.Nodes[e.A].P, L.Nodes[e.B].P, out _));
        }
        // runway exits
        foreach (var r in L.Runways)
            foreach (int ni in r.Nodes)
                foreach (int ei in L.Nodes[ni].Edges)
                {
                    var e = L.Edges[ei];
                    if (e.Kind == EdgeKind.Runway) continue;
                    var (dir, name) = ProbeExit(L, ni, ei);
                    if (dir == Vector2.Zero) continue;
                    r.Exits.Add(new RunwayExit { Node = ni, Edge = ei, Out = dir, Name = name });
                }

        // stand size limits from neighbour spacing
        foreach (var s in L.Stands)
        {
            float d = L.Stands.Where(o => o != s).Select(o => Vector2.Distance(o.P, s.P)).DefaultIfEmpty(999).Min();
            s.MaxSpan = Math.Clamp(d * 1.15f + 4, 20, 90);
            if (string.IsNullOrEmpty(s.Ref)) s.Ref = "P" + (L.Stands.IndexOf(s) + 1);
        }

        // taxiway labels
        foreach (var w in L.Ways.Where(w => w.Name.Length > 0 && w.Kind != EdgeKind.Stand))
        {
            float tot = 0;
            for (int i = 1; i < w.Pts.Length; i++) tot += Vector2.Distance(w.Pts[i - 1], w.Pts[i]);
            if (tot < 30) continue;
            float half = tot / 2, acc = 0; Vector2 mid = w.Pts[0];
            for (int i = 1; i < w.Pts.Length; i++)
            {
                float seg = Vector2.Distance(w.Pts[i - 1], w.Pts[i]);
                if (acc + seg >= half) { mid = Vector2.Lerp(w.Pts[i - 1], w.Pts[i], (half - acc) / Math.Max(seg, 0.01f)); break; }
                acc += seg;
            }
            if (L.TaxiLabels.Any(l => l.Text == w.Name && Vector2.Distance(l.P, mid) < 300)) continue;
            L.TaxiLabels.Add(new MapLabel { P = mid, Text = w.Name });
        }

        // holding position bars for nodes that are mapped as points
        foreach (var n in L.Nodes.Where(n => n.Holding && n.Edges.Count > 0))
        {
            var e = L.Edges[n.Edges[0]];
            var d = Vector2.Normalize(L.Nodes[e.Other(n.Id)].P - n.P);
            var perp = new Vector2(-d.Y, d.X) * 12;
            L.HoldBars.Add((n.P - perp, n.P + perp));
        }

        foreach (var p in L.Aprons.Concat(L.Buildings))
        {
            p.Tris = Triangulator.Triangulate(p.Outer);
            foreach (var h in p.Holes) p.HoleTris.AddRange(Triangulator.Triangulate(h));
        }

        var all = L.Nodes.Select(n => n.P).Concat(L.Aprons.SelectMany(a => a.Outer)).ToList();
        if (all.Count == 0) all.Add(Vector2.Zero);
        L.Min = new Vector2(all.Min(p => p.X), all.Min(p => p.Y));
        L.Max = new Vector2(all.Max(p => p.X), all.Max(p => p.Y));
    }

    static (Vector2 dir, string name) ProbeExit(AirportLayout L, int runwayNode, int firstEdge)
    {
        int cur = runwayNode, e = firstEdge; float acc = 0; string name = "";
        Vector2 start = L.Nodes[runwayNode].P;
        for (int guard = 0; guard < 30; guard++)
        {
            var ed = L.Edges[e];
            if (name.Length == 0) name = ed.Name;
            int nx = ed.Other(cur);
            acc += ed.Len;
            cur = nx;
            if (acc >= 40 || L.Nodes[cur].Edges.Count != 2) break;
            int next = L.Nodes[cur].Edges[0] == e ? L.Nodes[cur].Edges[1] : L.Nodes[cur].Edges[0];
            if (L.Edges[next].Kind == EdgeKind.Runway) break;
            e = next;
        }
        var v = L.Nodes[cur].P - start;
        if (v.Length() < 3) return (Vector2.Zero, "");
        return (Vector2.Normalize(v), name);
    }

    static float Area(List<Vector2> pts)
    {
        float a = 0;
        for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++) a += Geo.Cross(pts[j], pts[i]);
        return MathF.Abs(a / 2);
    }
}

public static class Triangulator
{
    public static List<Vector2> Triangulate(List<Vector2> input)
    {
        var res = new List<Vector2>();
        var pts = new List<Vector2>();
        foreach (var p in input)
            if (pts.Count == 0 || Vector2.Distance(pts[^1], p) > 0.8f) pts.Add(p);
        if (pts.Count > 2 && Vector2.Distance(pts[0], pts[^1]) < 0.8f) pts.RemoveAt(pts.Count - 1);
        if (pts.Count < 3) return res;
        float area = 0;
        for (int i = 0, j = pts.Count - 1; i < pts.Count; j = i++) area += Geo.Cross(pts[j], pts[i]);
        if (area < 0) pts.Reverse();

        var idx = Enumerable.Range(0, pts.Count).ToList();
        int cursor = 0, fails = 0;
        while (idx.Count > 3)
        {
            int n = idx.Count;
            int i0 = idx[(cursor + n - 1) % n], i1 = idx[cursor % n], i2 = idx[(cursor + 1) % n];
            Vector2 a = pts[i0], b = pts[i1], c = pts[i2];
            bool ear = Geo.Cross(b - a, c - b) > 1e-4f;
            if (ear)
            {
                for (int k = 0; k < n && ear; k++)
                {
                    int ik = idx[k];
                    if (ik == i0 || ik == i1 || ik == i2) continue;
                    if (InTri(pts[ik], a, b, c)) ear = false;
                }
            }
            if (ear)
            {
                res.Add(a); res.Add(b); res.Add(c);
                idx.RemoveAt(cursor % n);
                fails = 0;
                if (cursor >= idx.Count) cursor = 0;
            }
            else
            {
                cursor = (cursor + 1) % n;
                if (++fails > n)
                {
                    // degenerate / self-intersecting: finish with a fan
                    for (int k = 1; k + 1 < idx.Count; k++) { res.Add(pts[idx[0]]); res.Add(pts[idx[k]]); res.Add(pts[idx[k + 1]]); }
                    return res;
                }
            }
        }
        res.Add(pts[idx[0]]); res.Add(pts[idx[1]]); res.Add(pts[idx[2]]);
        return res;
    }

    static bool InTri(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Geo.Cross(b - a, p - a), d2 = Geo.Cross(c - b, p - b), d3 = Geo.Cross(a - c, p - c);
        return d1 >= 0 && d2 >= 0 && d3 >= 0;
    }
}
