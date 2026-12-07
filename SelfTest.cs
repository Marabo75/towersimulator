namespace TowerSim;

/// <summary>
/// Headless test: builds an airport and lets an automatic controller run the traffic.
/// Usage: TowerSim --selftest ICAO [osm.json] [minutes]
/// </summary>
public static class SelfTest
{
    public static void Run(string[] args)
    {
        string icao = args.Length > 0 ? args[0] : "EDDF";
        string? osmFile = args.Length > 1 && File.Exists(args[1]) ? args[1] : null;
        int minutes = args.Length > 2 ? int.Parse(args[2]) : 60;
        int seed = args.Length > 3 && int.TryParse(args[3], out int sd) ? sd : 7;

        Console.WriteLine($"TowerSim {Ui.Version}");
        var db = AirportDatabase.LoadAsync(Console.WriteLine).GetAwaiter().GetResult();
        Console.WriteLine($"Airports: {db.Airports.Count}");
        var apt = db.Airports.First(a => a.Code.Equals(icao, StringComparison.OrdinalIgnoreCase));
        OsmData? osm = null;
        if (osmFile != null) osm = OsmLoader.Parse(File.ReadAllText(osmFile));
        else if (File.Exists(OsmLoader.CachePath(icao))) osm = OsmLoader.Parse(File.ReadAllText(OsmLoader.CachePath(icao)));
        else if (!args.Contains("--synthetic"))
            osm = OsmLoader.LoadAsync(apt, Program.BoundingBox(apt), false, Console.WriteLine, CancellationToken.None).GetAwaiter().GetResult();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var L = LayoutBuilder.Build(apt, osm);
        Console.WriteLine($"Layout {(L.FromOsm ? "OSM" : "synthetic")} in {sw.ElapsedMilliseconds} ms: nodes {L.Nodes.Count}, edges {L.Edges.Count}, runways {L.Runways.Count}, stands {L.Stands.Count} ({L.Stands.Count(s => s.Bad)} on through lanes), aprons {L.Aprons.Count}, buildings {L.Buildings.Count}");
        foreach (var r in L.Runways)
            Console.WriteLine($"  RWY {r.Name} len {r.Length:0} m width {r.Width:0} exits {r.Exits.Count} nodes {r.Nodes.Count}  thr1 {r.E1.AlongFromStart(r.E1.Threshold):0} m  thr2 {r.E2.AlongFromStart(r.E2.Threshold):0} m{string.Concat(r.Crossings.Select(c => $"  crosses {c.Other.Name} at {r.E1.Ident}+{r.E1.AlongFromStart(c.At):0} m"))}");

        if (args.Contains("--exits"))
        {
            foreach (var r in L.Runways)
                foreach (var x in r.Exits.OrderBy(x => r.Along(L.Nodes[x.Node].P)))
                    Console.WriteLine($"  {r.Name} exit {x.Name,-6} along {r.Along(L.Nodes[x.Node].P),6:0}  angle {Geo.AngleDiff(r.E1.Heading, Geo.HeadingOf(x.Out)),5:0}  node {x.Node} deg {L.Nodes[x.Node].Edges.Count}");
            return;
        }
        if (args.Contains("--diag")) { Diag(L); return; }
        if (args.Contains("--stands"))
        {
            // which stands each type may use (MaxSpan and LeavesLaneFree), and why the others are out
            var types = new[] { "A320", "B738", "A333", "B77W", "A388" }.Select(AircraftDb.Get).ToList();
            foreach (var s in L.Stands.OrderBy(s => s.Ref))
                Console.WriteLine($"  STAND {s.Ref,-6} span {s.MaxSpan,3:0} lane {s.LaneDist,5:0} m bad={s.Bad} pos={s.P.X:0},{s.P.Y:0} fits={string.Join(",", types.Where(s.Fits).Select(t => t.Icao))}");
            // TS_NEAR=x,y,radius prints the graph around a point
            if ((Environment.GetEnvironmentVariable("TS_NEAR") ?? "").Split(',') is [var nx, var ny, var nr])
            {
                var c = new System.Numerics.Vector2(float.Parse(nx), float.Parse(ny)); float rad = float.Parse(nr);
                foreach (var e in L.Edges.Where(e => Geo.DistPointSeg(c, L.Nodes[e.A].P, L.Nodes[e.B].P, out _) < rad))
                    Console.WriteLine($"  EDGE {e.Id} {e.Kind} '{e.Name}' {e.A}({L.Nodes[e.A].P.X:0},{L.Nodes[e.A].P.Y:0} deg {L.Nodes[e.A].Edges.Count} {L.Nodes[e.A].StandOf?.Ref}) - {e.B}({L.Nodes[e.B].P.X:0},{L.Nodes[e.B].P.Y:0} deg {L.Nodes[e.B].Edges.Count} {L.Nodes[e.B].StandOf?.Ref}) stand={e.Stand?.Ref}");
            }
            foreach (var t in types)
                Console.WriteLine($"  TYPE {t.Icao} r={t.Radius:0}: span ok {L.Stands.Count(s => !s.Bad && s.MaxSpan >= t.SpanM * 0.95f)}, also lane free {L.Stands.Count(s => !s.Bad && s.Fits(t))}");
            return;
        }
        var rng = new Random(1);
        var wx = Weather.Simulated(icao, rng);
        // --wind 250/12 fixes the wind (default: the simulated 090/4 of Random(1), kept so older runs stay comparable)
        int wi = Array.IndexOf(args, "--wind");
        if (wi >= 0 && wi + 1 < args.Length && args[wi + 1].Split('/') is [var wd, var ws] && int.TryParse(wd, out int wdir) && int.TryParse(ws, out int wspd))
        { wx.Dir = wdir; wx.Spd = wspd; }
        using var voice = new VoiceOutput();
        LiveTraffic? feed = null;
        if (args.Contains("--live"))
        {
            List<LiveAc>? first = null;
            try { first = LiveTraffic.FetchAsync(apt.Lat, apt.Lon, 60, default).GetAwaiter().GetResult(); } catch (Exception e) { Console.WriteLine("LIVE fetch failed: " + e.Message); }
            Console.WriteLine($"LIVE snapshot: {first?.Count ?? 0} aircraft, {first?.Count(a => a.Ground) ?? 0} on the ground");
            feed = new LiveTraffic(apt.Lat, apt.Lon, 60, first);
        }
        var sim = new Simulation(L, db, wx, Density.High, voice, seed, feed);
        sim.EventsEnabled = args.Contains("--events");   // off by default so matrices stay comparable
        sim.WeatherChanges = args.Contains("--weather");
        sim.RadioQuirks = args.Contains("--radio");   // say again / blocked calls / listen before transmit (radio log only)
        sim.DailyPattern = args.Contains("--daily");
        // --starthour H: the shift starts at local hour H today (daily pattern tests)
        int shi = Array.IndexOf(args, "--starthour");
        if (shi >= 0 && shi + 1 < args.Length)
        {
            var loc = LocalTime.At(apt, DateTime.UtcNow);
            var want = loc.Date.AddHours(double.Parse(args[shi + 1], System.Globalization.CultureInfo.InvariantCulture));
            sim.StartUtc = DateTime.SpecifyKind(want - LocalTime.Offset(apt, DateTime.UtcNow), DateTimeKind.Utc);
        }
        // --wxshift MIN DIR/SPD: a front at MIN minutes turning the wind to DIR/SPD within 6 minutes (runway change test)
        int xi = Array.IndexOf(args, "--wxshift");
        double shiftAt = xi >= 0 && xi + 2 < args.Length ? double.Parse(args[xi + 1]) * 60 : -1;
        int shiftDir = 0, shiftSpd = 0;
        if (shiftAt >= 0 && args[xi + 2].Split('/') is [var wsd, var ss2]) { shiftDir = int.Parse(wsd); shiftSpd = int.Parse(ss2); sim.WeatherChanges = true; }
        double adviceSince = -1;
        // --fog MIN: fog (400 m) forms at MIN minutes and lasts 30 minutes
        int fi = Array.IndexOf(args, "--fog");
        double fogAt = fi >= 0 && fi + 1 < args.Length ? double.Parse(args[fi + 1]) * 60 : -1;
        if (fogAt >= 0) sim.WeatherChanges = true;
        double lvpSec = 0;
        var movByHour = new SortedDictionary<int, int>(); int lastMov = 0;
        // --birdstrike MIN / --debris MIN: the next departure / landing after MIN minutes gets the event (runway inspection test)
        int bi = Array.IndexOf(args, "--birdstrike"), di = Array.IndexOf(args, "--debris");
        double birdAt = bi >= 0 && bi + 1 < args.Length ? double.Parse(args[bi + 1]) * 60 : -1, debrisAt = di >= 0 && di + 1 < args.Length ? double.Parse(args[di + 1]) * 60 : -1;
        Console.WriteLine($"Wind {wx.Dir}/{wx.Spd}; active: {string.Join(",", L.AllEnds.Where(e => e.Use != RunwayUse.Off).Select(e => e.Ident + ":" + e.Use))}");
        Console.WriteLine($"Initial traffic {sim.Traffic.Count}");

        sim.OnCollision = (a, b) =>
        {
            foreach (var x in new[] { a, b })
                Console.WriteLine($"   COLL {x.Callsign} {x.Phase} v={x.Speed:0.0} hdg={x.Heading:0} rev={x.Reverse} S={x.S:0}/{x.Route?.Length:0} holdpos={x.HoldPos} type={x.Type.Icao} r={x.Type.Radius:0} pos={x.Pos.X:0},{x.Pos.Y:0}");
            Console.WriteLine($"   dist {System.Numerics.Vector2.Distance(a.Pos, b.Pos):0.0}");
        };
        var auto = new Dictionary<Aircraft, double>();
        int logged = 0;
        RadioMsg? lastMsg = null;
        int pushCmds = 0, condCmds = 0;
        var depWhy = new Dictionary<string, double>();
        var planStats = new Dictionary<string, int>(); var planRng = new Random(seed);   // --plantest
        var prePlanned = new Dictionary<Aircraft, int>(); var preChecked = new HashSet<Aircraft>();
        var lastWende = new Dictionary<Aircraft, double>();
        var wendeTries = new Dictionary<Aircraft, int>();
        int wendeCmds = 0, giveWayCmds = 0;        var trace = (Environment.GetEnvironmentVariable("TS_TRACE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);        // real waiting time from request to answer (Standby stops the penalty, not the wait)
        var pending = new Dictionary<Aircraft, (Req req, double since)>();
        var waits = new Dictionary<Req, List<double>>();
        var depByRwy = new SortedDictionary<string, List<double>>();   // departure waits per runway end
        void TrackWaits()
        {
            foreach (var ac in sim.Traffic)
            {
                if (pending.TryGetValue(ac, out var p) && (ac.Request != p.req || ac.RequestTime != p.since))
                {
                    if (!waits.TryGetValue(p.req, out var l)) waits[p.req] = l = new();
                    l.Add(sim.T - p.since);
                    if (p.req == Req.Departure && ac.Rwy != null) { if (!depByRwy.TryGetValue(ac.Rwy.Ident, out var dl)) depByRwy[ac.Rwy.Ident] = dl = new(); dl.Add(sim.T - p.since); }
                    if (sim.T - p.since > 240)
                        Console.WriteLine($"{sim.StartUtc.AddSeconds(sim.T):HH:mm:ss} LONGWAIT {ac.Callsign} {p.req} {sim.T - p.since:0}s since {sim.StartUtc.AddSeconds(p.since):HH:mm:ss} rwy={ac.Rwy?.Ident} S={ac.S:0}/{ac.Route?.Length:0}");
                    pending.Remove(ac);
                }
                if (ac.Request != Req.None && !pending.ContainsKey(ac)) pending[ac] = (ac.Request, ac.RequestTime);
            }
        }
        // how long each taxiing aircraft has been standing still (for the end report: a long stop is a jam, a short one normal waiting)
        var still = new Dictionary<Aircraft, double>();
        void TrackStill()
        {
            foreach (var ac in sim.Traffic)
                if (ac.IsGround && ac.Phase is Phase.TaxiIn or Phase.TaxiOut && ac.Speed < 0.1f) still.TryAdd(ac, sim.T);
                else still.Remove(ac);
        }
        sw.Restart();
        // --savetest MIN: save after MIN minutes, restore onto a freshly built layout, compare, and continue with the copy
        int sti = Array.IndexOf(args, "--savetest");
        double saveAt = sti >= 0 && sti + 1 < args.Length ? double.Parse(args[sti + 1]) * 60 : -1;
        for (double t = 0; t < minutes * 60; t += 0.5)
        {
            if (saveAt >= 0 && t >= saveAt)
            {
                saveAt = -1;
                var g1 = sim.ToSave(Density.High);
                string path = Path.Combine(Path.GetTempPath(), $"towersim-savetest-{Environment.ProcessId}.json");
                g1.Write(path);
                var g2 = SaveGame.Read(path);
                var L2 = LayoutBuilder.Build(apt, osm);
                if (!SaveGame.LayoutMatches(g2, L2)) Console.WriteLine("SAVETEST layout mismatch");
                var sim2 = new Simulation(L2, db, voice, g2);
                var g3 = sim2.ToSave(Density.High);
                g3.SavedAt = g1.SavedAt;
                string j1 = SaveGame.ToJson(g1), j3 = SaveGame.ToJson(g3);
                int diff = 0; while (diff < Math.Min(j1.Length, j3.Length) && j1[diff] == j3[diff]) diff++;
                Console.WriteLine(j1 == j3 ? $"SAVETEST ok: {sim.Traffic.Count} aircraft, {j1.Length / 1024} KB, {new FileInfo(path).Length / 1024} KB on disk"
                    : $"SAVETEST MISMATCH at {diff}: ...{j1.Substring(Math.Max(0, diff - 80), Math.Min(160, j1.Length - Math.Max(0, diff - 80)))}\n   vs ...{j3.Substring(Math.Max(0, diff - 80), Math.Min(160, j3.Length - Math.Max(0, diff - 80)))}");
                if (Environment.GetEnvironmentVariable("TS_SAVEKEEP") is string keep) File.Copy(path, keep, true);   // e.g. to open the state in the game (--load)
                File.Delete(path);
                sim2.OnCollision = sim.OnCollision;
                sim = sim2; L = L2;
                auto.Clear(); lastWende.Clear(); wendeTries.Clear(); still.Clear();
            }
            TrackWaits();
            sim.Update(0.5f);
            TrackStill();
            if (shiftAt >= 0 && sim.T >= shiftAt) { shiftAt = -1; sim.NewTrend(shiftDir, shiftSpd, 6); }
            if (fogAt >= 0 && sim.T >= fogAt) { fogAt = -1; sim.StartFog(400, 30); }
            if (sim.Lvp) lvpSec += 0.5;
            if (sim.DailyPattern && sim.Landings + sim.Departures > lastMov) { int hh = sim.LocalNow.Hour; movByHour[hh] = movByHour.GetValueOrDefault(hh) + sim.Landings + sim.Departures - lastMov; lastMov = sim.Landings + sim.Departures; }
            if (birdAt >= 0 && sim.T >= birdAt) { birdAt = -1; sim.ArmEvent(1); }
            if (debrisAt >= 0 && sim.T >= debrisAt) { debrisAt = -1; sim.ArmEvent(2); }
            // the controller changes the runway direction one minute after the wind left the limits
            if (sim.WeatherChanges && sim.RunwayChangeAdvice() is { } adv)
            {
                if (adviceSince < 0) adviceSince = sim.T;
                else if (sim.T - adviceSince > 60) { Console.WriteLine($"{sim.StartUtc.AddSeconds(sim.T):HH:mm:ss} RWYCHANGE ({adv}) wind {sim.Wx.Dir}/{sim.Wx.Spd}"); sim.ChangeRunways(); adviceSince = -1;
                    Console.WriteLine($"   active: {string.Join(",", L.AllEnds.Where(e => e.Use != RunwayUse.Off).Select(e => e.Ident + ":" + e.Use))}"); }
            }
            else adviceSince = -1;
            TrackWaits();
            // TS_TRACE=CALLSIGN,CALLSIGN prints those aircraft every 5 s
            if (trace.Length > 0 && (int)(sim.T * 2) % 10 == 0)
                foreach (var x in sim.Traffic.Where(a => trace.Contains(a.Callsign)))
                    Console.WriteLine($"{sim.StartUtc.AddSeconds(sim.T):HH:mm:ss} TRACE {x.Callsign} {x.Phase} {x.Type.Icao}/r{x.Type.Radius:0} rwy={x.Rwy?.Ident}{(x.Phase == Phase.ReadyTaxi && x.Rwy != null && sim.PlanToRunway(x, x.Rwy) == null ? "(no route)" : "")} pos={x.Pos.X:0},{x.Pos.Y:0} hdg={x.Heading:0} v={x.Speed:0.0} S={x.S:0}/{x.Route?.Length:0} blk={x.Blocker?.Callsign} flow={x.FlowWaitFor?.Callsign} rev={x.Reverse} via=[{x.Route?.Via}] req={x.Request} sb={x.Standby} st={sim.StatusOf(x)} cmds=[{string.Join("|", sim.Commands(x).Select(c => c.Label))}]");
                foreach (var x in sim.Traffic.Where(a => trace.Contains(a.Callsign) && a.Phase == Phase.LinedUp && a.Rwy != null))
                    Console.WriteLine($"   LINEUP-WHY blocker={sim.RunwayBlocker(x.Rwy!.Rwy, x)?.Callsign} assigned={sim.RunwayAssigned(x.Rwy.Rwy, x)?.Callsign} sep={(sim.DepartureSeparation(x, out double s1, out double s2) ? $"{s1:0}/{s2:0}" : "-")} dep={sim.DependentConflict(x, 50)?.Callsign} opp={sim.OppositeArrival(x.Rwy)?.Callsign} final={sim.Traffic.FirstOrDefault(o => o.Phase == Phase.Final && o.Rwy!.Rwy == x.Rwy.Rwy && o.Dist < 2.3f * Geo.Nm)?.Callsign} req={x.Request} tko={x.TakeoffClr}");
                { var tr = sim.Traffic.Where(a => trace.Contains(a.Callsign) && a.IsGround).ToList(); if (tr.Count == 2) Console.WriteLine("   FLOW " + sim.FlowDebug(tr[0], tr[1])); }
            foreach (var ac in sim.Traffic.ToList())
            {
                if (ac.Phase == Phase.Airborne && !ac.Handed && ac.Alt > 800) Do(sim, ac, "Kontakt");
                // closed runway ahead (fire services, inspection, a MAYDAY landing in front): send the arrival around in time
                if (ac.Phase == Phase.Final && ac.Rwy?.Rwy is { } fr && ac.Dist < 4f * Geo.Nm && ac.Emergency == Emergency.None &&
                    (sim.RunwayClosedBy(fr) != null || sim.CheckOf(fr) is { Active: true } ||
                     sim.Traffic.Any(o => o != ac && o.Emergency == Emergency.Mayday && o.Rwy?.Rwy == fr && (o.Phase == Phase.Landing || (o.Phase == Phase.Final && o.Dist < ac.Dist)))))
                    Do(sim, ac, "Durchstarten");
                // head-on standoff: the one with the shorter way into a side branch gives way
                if (ac.Phase is Phase.TaxiIn or Phase.TaxiOut && ac.Blocker is { } gp && gp.Blocker == ac && gp.Phase is Phase.TaxiIn or Phase.TaxiOut &&
                    ac.GiveWayFor == null && gp.GiveWayFor == null && ac.BlockedSince >= 0 && sim.T - ac.BlockedSince > 60 &&
                    sim.T - lastWende.GetValueOrDefault(ac, -999) > 60 && sim.T - lastWende.GetValueOrDefault(gp, -999) > 60)
                {
                    var ra = sim.GiveWayRoute(ac, gp); var rb = sim.GiveWayRoute(gp, ac);
                    var y = ra == null ? (rb == null ? null : gp) : rb == null || ra.Length <= rb.Length ? ac : gp;
                    if (y != null)
                    {
                        lastWende[ac] = lastWende[gp] = sim.T;
                        Do(sim, y, "Ausweichen");
                        giveWayCmds++;
                    }
                }
                // head-on standoff: the controller turns one of them around (own timer – the sim's failed auto reroutes reset LastReroute every minute)
                // the one with fewer attempts turns (ties: the younger one), so a turn that did not help is tried by the other side next
                if (ac.Phase is Phase.TaxiIn or Phase.TaxiOut && ac.Blocker?.Blocker == ac && ac.BlockedSince >= 0 && sim.T - ac.BlockedSince > 60 && wendeTries.GetValueOrDefault(ac) < 4 &&
                    (ac.Blocker.Phase is not (Phase.TaxiIn or Phase.TaxiOut) ||   // a pushback cannot turn – we have to
                     (wendeTries.GetValueOrDefault(ac), -ac.Id).CompareTo((wendeTries.GetValueOrDefault(ac.Blocker), -ac.Blocker.Id)) < 0) &&
                    sim.T - lastWende.GetValueOrDefault(ac, -999) > 60 && sim.T - lastWende.GetValueOrDefault(ac.Blocker, -999) > 60)
                {
                    lastWende[ac] = sim.T;
                    wendeTries[ac] = wendeTries.GetValueOrDefault(ac) + 1;
                    Do(sim, ac, "Wende");
                    wendeCmds++;
                }
                // cleared for take-off but queued behind another departure for the same runway: revoke, the other one goes first
                if (ac.Phase == Phase.TaxiOut && (ac.TakeoffClr || ac.LineUpClr) && ac.Blocker is { } qb && qb.Phase == Phase.TaxiOut && qb.Rwy?.Rwy == ac.Rwy?.Rwy &&
                    !qb.TakeoffClr && !qb.LineUpClr && ac.BlockedSince >= 0 && sim.T - ac.BlockedSince > 20)
                    Do(sim, ac, "widerrufen");
                // stuck pushbacks: take them back onto the stand (the player's tools for apron standoffs)
                if (ac.Phase == Phase.Pushback && !ac.Returning && ac.Blocker != null && ac.Speed < 0.1f && ac.BlockedSince >= 0 && sim.T - ac.BlockedSince > 90)
                {
                    if (ac.S < 0.5f) Do(sim, ac, "Pushback abbrechen"); else Do(sim, ac, "Zurück auf Position");
                    pushCmds++;
                }
                // lined up and waiting: take-off as soon as the runway is free and the separation is met
                if (ac.Phase == Phase.LinedUp && !ac.TakeoffClr && ac.Rwy?.Rwy is { } lr && sim.RunwayBlocker(lr, ac) == null && sim.RunwayAssigned(lr, ac) == null &&
                    !(sim.DepartureSeparation(ac, out double sepSince, out double sepNeed) && sepSince < sepNeed) &&
                    sim.DependentConflict(ac, 50) == null && sim.OppositeArrival(ac.Rwy) == null && !sim.InspectionPending(lr) &&
                    !sim.Traffic.Any(o => o.Phase == Phase.Final && o.Rwy!.Rwy == lr && o.Dist < (sim.Lvp ? 3.3f : 2.3f) * Geo.Nm))
                    Do(sim, ac, "Startfreigabe");
                if (args.Contains("--plantest"))
                {
                    // plan during the pushback (every other one), then check that the push ends straight into that route
                    if (ac.Phase == Phase.Pushback && !ac.Returning && ac.S > 3 && !prePlanned.ContainsKey(ac) && ac.Id % 2 == 0 && ac.Rwy != null)
                    {
                        var cand = L.Nodes.Where(n => n.OnRunway == null && n.StandOf == null && n.Edges.Any(ei => L.Edges[ei].Kind == EdgeKind.Taxiway) &&
                                                      System.Numerics.Vector2.Distance(n.P, ac.Pos) is var dd && dd > 300 && dd < 1500).ToList();
                        int via = cand.Count > 0 ? cand[planRng.Next(cand.Count)].Id : -1;
                        if (via >= 0) ac.Via.Add(via);
                        bool ok = sim.PrePlanTaxi(ac, ac.Rwy, null);
                        if (!ok) { ac.Via.Clear(); planStats["pre: no route"] = planStats.GetValueOrDefault("pre: no route") + 1; }
                        prePlanned[ac] = ok ? via : -2;
                    }
                    if (ac.Phase == Phase.TaxiOut && prePlanned.TryGetValue(ac, out int pv) && pv != -2 && ac.Route != null && !preChecked.Contains(ac))
                    {
                        preChecked.Add(ac);
                        planStats["pre: taxied"] = planStats.GetValueOrDefault("pre: taxied") + 1;
                        if (pv >= 0 && !ac.Route.NodeIds.Contains(pv)) planStats["pre: via missed"] = planStats.GetValueOrDefault("pre: via missed") + 1;
                    }
                }
                if (ac.Request == Req.None || ac.Standby) continue;
                if (!auto.TryGetValue(ac, out double since) || since > sim.T) { auto[ac] = sim.T; continue; }
                if (sim.T - since < 4) continue;
                auto.Remove(ac);
                var r = ac.Rwy?.Rwy;
                switch (ac.Request)
                {
                    case Req.Departure:
                        {
                            var rb = r == null ? null : sim.RunwayBlocker(r, ac);
                            var ra = r == null ? null : sim.RunwayAssigned(r, ac);
                            // line-up + roll take ~90 s, plus the taxi still ahead (the call comes up to 150 m before the runway;
                            // EDDF 07L: IBE4762 needed 80 s more and ANA6539 had to go around)
                            double toGo = ac.Route != null ? Math.Max(0, ac.Route.Length - ac.S) / 8.0 : 0;
                            bool fin = sim.Traffic.Any(o => o.Phase == Phase.Final && o.Rwy!.Rwy == r && o.Dist < (sim.Lvp ? 5f : 4f) * Geo.Nm) ||
                                       (r != null && ArrivalEta(sim, r) < 90 + toGo);
                            string why = ac.Blocker != null ? (ac.Blocker.Request == Req.Departure ? "queue" : "blocked") :
                                rb != null ? "rwy-" + rb.Phase : ra != null ? "assigned-" + ra.Phase : fin ? "final" : sim.DependentConflict(ac, 90 + (float)toGo) != null ? "dependent" : sim.OppositeArrival(ac.Rwy) != null ? "opposite" : r != null && sim.InspectionPending(r) ? "inspection" : "";
                            if (trace.Contains(ac.Callsign)) Console.WriteLine($"   DEP-WHY {ac.Callsign} why={why} rb={rb?.Callsign} ra={ra?.Callsign} eta={(r != null ? ArrivalEta(sim, r) : -1):0} toGo={toGo:0} dep={sim.DependentConflict(ac, 90 + (float)toGo)?.Callsign} opp={sim.OppositeArrival(ac.Rwy)?.Callsign}");
                            // --cond: conditional line-up behind the landing traffic when the one after it leaves room for the take-off
                            var etas = r == null ? new List<double>() : sim.Traffic.Where(o => o.Phase == Phase.Final && o.Rwy!.Rwy == r).Select(o => (double)(o.Dist / Math.Max(o.Speed, 50))).OrderBy(x => x).ToList();
                            bool landingFirst = r != null && (sim.Traffic.Any(o => o.Phase == Phase.Landing && o.Rwy?.Rwy == r) ? etas.Count == 0 || etas[0] > 150 : etas.Count > 0 && (etas.Count == 1 || etas[1] - etas[0] > 160));
                            if (why == "") Do(sim, ac, "Startfreigabe");
                            else if (args.Contains("--cond") && why is "final" or "rwy-Landing" && ac.Blocker == null && landingFirst && sim.Commands(ac).Any(c => c.Label.StartsWith("Line-up hinter landender")))
                            { Do(sim, ac, "Line-up hinter landender"); condCmds++; }
                            else if (r != null && ac.Blocker == null && !sim.InspectionPending(r) && sim.CheckOf(r) == null && OnlyRollingAhead(sim, ac, r) &&
                                     ArrivalEta(sim, r) > (sim.DepartureSeparation(ac, out double ss, out double sn) ? Math.Max(0, sn - ss) : 0) + 90)
                                Do(sim, ac, "Aufrollen und warten");   // line up behind the departure that is rolling
                            else { auto[ac] = sim.T; depWhy[why] = depWhy.GetValueOrDefault(why) + 4; }
                            break;
                        }
                    case Req.Crossing:
                        var h = sim.NextHold(ac);
                        if (trace.Contains(ac.Callsign) && h != null)
                            foreach (var lo in sim.Traffic.Where(o => o.Rwy?.Rwy == h.Rwy && (o.Phase == Phase.LinedUp || o.LineUpClr)))
                                Console.WriteLine($"   CROSS-DBG {ac.Callsign} hold={h.Rwy.Name}@{h.S:0} conflict={sim.CrossingConflict(ac, h)?.Callsign} lined={lo.Callsign} {lo.Phase} pos={lo.Pos.X:0},{lo.Pos.Y:0} end={lo.Route?.Pts[^1].X:0},{lo.Route?.Pts[^1].Y:0} entry={Entry(ac, h)} along={(lo.Rwy == null ? 0 : lo.Rwy.AlongFromStart(lo.Pos)):0} crossPt={ac.Route?.PointAt(h.S).X:0},{ac.Route?.PointAt(h.S).Y:0}");
                        // --xoutlook: decide by the crossing outlook the player sees on the strip
                        if (args.Contains("--xoutlook") && sim.T - ac.RequestTime > 120 && (int)(sim.T - ac.RequestTime) % 60 < 4)
                            Console.WriteLine($"{sim.StartUtc.AddSeconds(sim.T):HH:mm:ss} XWAIT {ac.Callsign} {(int)(sim.T - ac.RequestTime)}s rwy={h?.Rwy.Name} {sim.CrossingOutlook(ac)}");
                        if (args.Contains("--xoutlook") ? sim.CrossingOutlook(ac).wait < 1 :
                            h != null && sim.CrossingConflict(ac, h) == null &&
                            !sim.Traffic.Any(o => o.Phase == Phase.Final && o.Rwy!.Rwy == h.Rwy && o.Dist < (sim.Lvp ? 4.5f : 2.5f) * Geo.Nm))
                            Do(sim, ac, "kreuzen");
                        else auto[ac] = sim.T;
                        break;
                    case Req.Taxi when args.Contains("--plantest") && ac.Phase == Phase.ReadyTaxi && ac.Rwy != null:
                        {
                            // controller-planned route: a random taxiway node 300-1500 m away as waypoint and a random allowed entry;
                            // the issued route must pass the waypoint and end at that entry
                            var cand = L.Nodes.Where(n => n.OnRunway == null && n.StandOf == null && n.Edges.Any(ei => L.Edges[ei].Kind == EdgeKind.Taxiway) &&
                                                          System.Numerics.Vector2.Distance(n.P, ac.Pos) is var dd && dd > 300 && dd < 1500).ToList();
                            var entries = sim.EntryOptions(ac.Rwy, ac.Type).ToList();   // intersections further down included
                            int? via = cand.Count > 0 ? cand[planRng.Next(cand.Count)].Id : null;
                            int? entry = entries.Count > 0 ? entries[planRng.Next(entries.Count)] : null;
                            if (via is int v) ac.Via.Add(v);
                            bool ok = sim.ManualTaxi(ac, ac.Rwy, entry);
                            if (!ok) { ac.Via.Clear(); planStats["no route"] = planStats.GetValueOrDefault("no route") + 1; var p0 = sim.Commands(ac).FirstOrDefault(c => c.Primary); p0?.Run(); break; }
                            var ids = ac.Route!.NodeIds;
                            planStats["ok"] = planStats.GetValueOrDefault("ok") + 1;
                            if (via is int v2 && !ids.Contains(v2)) planStats["via missed"] = planStats.GetValueOrDefault("via missed") + 1;
                            if (entry is int en && ac.Route.EndNode != en) planStats["entry missed"] = planStats.GetValueOrDefault("entry missed") + 1;
                            break;
                        }
                    default:
                        var p = sim.Commands(ac).FirstOrDefault(c => c.Primary);
                        p?.Run();
                        break;
                }
            }
            // the log is trimmed from the front, so continue after the last printed message instead of a fixed index
            for (logged = lastMsg == null ? 0 : sim.Log.LastIndexOf(lastMsg) + 1; logged < sim.Log.Count; logged++)
            {
                var m = lastMsg = sim.Log[logged];
                if (m.Kind is MsgKind.Warning || args.Contains("-v"))
                    Console.WriteLine($"{sim.StartUtc.AddSeconds(m.Time):HH:mm:ss} {m.Kind,-7} {m.Text}");
            }
        }
        foreach (var (c, p) in sim.Stats.Penalties.OrderByDescending(kv => kv.Value)) Console.WriteLine($"PENALTY {p,5} {sim.Stats.PenaltyCount[c],4}x {c}");
        if (feed != null) Console.WriteLine($"LIVE arrivals {sim.LiveArrivals}, still queued {sim.LiveQueued}, status {feed.Status}");
        if (sim.Grade() is var (gr, gw, gwhy)) Console.WriteLine($"GRADE {gr} ({gw}): {gwhy}");
        if (sim.DailyPattern) Console.WriteLine("HOURLY (local) " + string.Join("  ", movByHour.Select(kv => $"{kv.Key:00}h:{kv.Value}")) + $"  curfew now: {sim.CurfewNow ?? "-"}");
        if (sim.WeatherChanges) Console.WriteLine($"WEATHER wind {sim.Wx.Dir}/{sim.Wx.Spd}, runway changes {sim.RunwayChanges}, LVP {lvpSec / 60:0} min, now {sim.Wx.Rule} {sim.Wx.Raw}");
        if (planStats.Count > 0) Console.WriteLine("PLANTEST " + string.Join("  ", planStats.Select(kv => $"{kv.Key}={kv.Value}")));
        if (args.Contains("--savefile")) { var sp = Path.Combine(SaveGame.Folder, $"{icao}_{DateTime.Now:yyyyMMdd_HHmmss}.json"); sim.ToSave(Density.High).Write(sp); Console.WriteLine("SAVED " + sp); }
        Console.WriteLine($"Sim {minutes} min in {sw.ElapsedMilliseconds} ms. Score {sim.Score}, landings {sim.Landings}, departures {sim.Departures}, go-arounds {sim.GoArounds}, incidents {sim.Incidents}");
        Console.WriteLine($"Pushback commands (cancel / pull forward): {pushCmds}, turn-around commands: {wendeCmds}, give-way commands: {giveWayCmds}, conditional line-ups: {condCmds}");
        Console.WriteLine("Departure not cleared because: " + string.Join("  ", depWhy.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value:0}s")));
        foreach (var (rq, l) in waits.OrderBy(k => k.Key.ToString()))
        {
            l.Sort();
            Console.WriteLine($"WAIT {rq,-10} n={l.Count,4} mean={l.Average(),5:0}s p90={l[(int)(l.Count * 0.9)],5:0}s max={l[^1],5:0}s");
        }
        if (depByRwy.Count > 0) Console.WriteLine("DEPRWY " + string.Join("  ", depByRwy.Select(kv => $"{kv.Key}:n={kv.Value.Count},mean={kv.Value.Average():0}s,max={kv.Value.Max():0}s")));
        var byPhase = sim.Traffic.GroupBy(a => a.Phase).Select(g => $"{g.Key}:{g.Count()}");
        Console.WriteLine("Remaining: " + string.Join(" ", byPhase));
        var seenCycles = new HashSet<Aircraft>();
        foreach (var a in sim.Traffic.Where(a => a.Blocker != null))
        {
            var chain = new List<Aircraft> { a };
            var c = a.Blocker;
            while (c != null && !chain.Contains(c) && chain.Count < 30) { chain.Add(c); c = c.Blocker; }
            if (c == null || seenCycles.Contains(c)) continue;
            int start = chain.IndexOf(c);
            var cyc = chain.Skip(start).ToList();
            foreach (var x in cyc) seenCycles.Add(x);
            Console.WriteLine("  CYCLE: " + string.Join(" -> ", cyc.Select(x =>
            {
                var dir = x.Route?.DirAt(x.S) ?? Geo.HeadingVec(x.Heading);
                var bd = x.Blocker!.Route?.DirAt(x.Blocker.S) ?? Geo.HeadingVec(x.Blocker.Heading);
                return $"{x.Callsign}[{x.Phase},{Vector2Dot(dir, bd):0.00},d={System.Numerics.Vector2.Distance(x.Pos, x.Blocker.Pos):0}]";
            })));
            foreach (var x in cyc)
            {
                float minD = float.MaxValue, atS = 0;
                if (x.Route != null)
                    for (float s = x.S; s <= MathF.Min(x.S + 150, x.Route.Length); s += 2)
                    {
                        float dd = System.Numerics.Vector2.Distance(x.Route.PointAt(s), x.Blocker!.Pos);
                        if (dd < minD) { minD = dd; atS = s - x.S; }
                    }
                Console.WriteLine($"     {x.Callsign} {x.Type.Icao} r={x.Type.Radius:0} len={x.Type.LengthM:0} span={x.Type.SpanM:0} S={x.S:0}/{x.Route?.Length:0} rev={x.Reverse} stand={x.Stand?.Ref} -> closest to {x.Blocker!.Callsign}: {minD:0.0} m at +{atS:0} m, flowWait={x.FlowWaitFor?.Callsign}" +
                    $" reroutes={x.AutoReroutes} blocked={(x.BlockedSince >= 0 ? sim.T - x.BlockedSince : -1):0}s lastRR={sim.T - x.LastReroute:0}s hold={x.HoldPos} cmds=[{string.Join("|", sim.Commands(x).Select(c => c.Label))}]");
            }
        }
        foreach (var a in sim.Traffic.Where(a => a.IsGround && L.Runways.Any(r => r.OnPavement(a.Pos))))
        {
            var r = L.Runways.First(r => r.OnPavement(a.Pos));
            var nh = sim.NextHold(a);
            Console.WriteLine($"  ON RWY {r.Name}: {a.Callsign} {a.Phase} v={a.Speed:0.0} S={a.S:0}/{a.Route?.Length:0} cross={r.CrossDist(a.Pos):0} along={r.Along(a.Pos):0} holds=[{string.Join(";", a.Route?.Holds.Select(h => $"{h.Rwy.Name}@{h.S:0}{(h.Cleared ? "c" : "")}{(h.LineUp ? "L" : "")}") ?? [])}] next={nh?.Rwy.Name} blocker={a.Blocker?.Callsign} req={a.Request} tko={a.TakeoffClr} lu={a.LineUpClr}");
        }
        foreach (var rw in L.Runways)
        {
            var any = sim.Traffic.FirstOrDefault();
            if (any == null) break;
            var asg = sim.RunwayAssigned(rw, any); var blk = sim.RunwayBlocker(rw, any);
            if (asg != null || blk != null) Console.WriteLine($"  RWY {rw.Name}: assigned={asg?.Callsign}({asg?.Phase},{(asg != null ? sim.StatusOf(asg) : "")}) blocker={blk?.Callsign}({blk?.Phase})" +
                (asg != null ? $" lu={asg.LineUpClr} to={asg.TakeoffClr} S={asg.S:0} rwy={asg.Rwy?.Ident} holds=[{string.Join(";", asg.Route?.Holds.Select(h => $"{h.Rwy.Name}@{h.S:0}{(h.Cleared ? "c" : "")}{(h.LineUp ? "L" : "")}") ?? [])}]" : ""));
        }
        foreach (var a in sim.Traffic.Where(a => a.Request != Req.None))
            Console.WriteLine($"  open request {a.Callsign} {a.Phase} {a.Request} since {sim.T - a.RequestTime:0}s  {sim.StatusOf(a)}");
        foreach (var a in sim.Traffic.Where(a => a.Request == Req.Departure))
        {
            string holds = string.Join(";", a.Route?.Holds.Select(h => $"{h.Rwy.Name}@{h.S:0}{(h.Cleared ? "c" : "")}{(h.LineUp ? "L" : "")}") ?? []);
            Console.WriteLine($"     {a.Callsign} S={a.S:0}/{a.Route?.Length:0} holds=[{holds}] cmds=[{string.Join("|", sim.Commands(a).Select(c => c.Label))}] lu={a.LineUpClr} to={a.TakeoffClr} sb={a.Standby} blk={a.Blocker?.Callsign}");
        }
        foreach (var a in sim.Traffic.Where(a => a.IsGround && a.Phase is Phase.TaxiIn or Phase.TaxiOut && a.Speed < 0.1f))
            Console.WriteLine($"  stopped {a.Callsign} {a.Phase} {sim.StatusOf(a)} hold={a.HoldPos} S={a.S:0}/{a.Route?.Length:0} for={(still.TryGetValue(a, out var st0) ? sim.T - st0 : 0):0}s");
    }

    static void Diag(AirportLayout L)
    {
        // connected components (undirected)
        var comp = new int[L.Nodes.Count]; Array.Fill(comp, -1);
        int nc = 0; var sizes = new List<int>();
        for (int i = 0; i < L.Nodes.Count; i++)
        {
            if (comp[i] >= 0 || L.Nodes[i].Edges.Count == 0) continue;
            var st = new Stack<int>(); st.Push(i); comp[i] = nc; int size = 0;
            while (st.Count > 0)
            {
                int n = st.Pop(); size++;
                foreach (int e in L.Nodes[n].Edges) { int o = L.Edges[e].Other(n); if (comp[o] < 0) { comp[o] = nc; st.Push(o); } }
            }
            sizes.Add(size); nc++;
        }
        int main = sizes.IndexOf(sizes.Max());
        Console.WriteLine($"Components: {nc}, main size {sizes[main]}, others: {string.Join(",", sizes.Where((s, i) => i != main).OrderByDescending(s => s).Take(15))}");
        var dists = L.Stands.Select(s => (s, d: L.NearestEdge(s.P, e => e.Kind is EdgeKind.Taxiway or EdgeKind.Taxilane && e.A != s.Node && e.B != s.Node).dist)).ToList();
        Console.WriteLine($"Stand distance to nearest taxi edge: <10m {dists.Count(x => x.d < 10)}, <20m {dists.Count(x => x.d < 20)}, <30m {dists.Count(x => x.d < 30)}, total {dists.Count}");
        foreach (var (s, d) in dists.Where(x => x.d < 20).Take(8))
            Console.WriteLine($"   stand {s.Ref} d={d:0} deg={L.Nodes[s.Node].Edges.Count} kinds={string.Join(",", L.Nodes[s.Node].Edges.Select(e => L.Edges[e].Kind))}");
        int standsOff = L.Stands.Count(s => comp[s.Node] != main);
        Console.WriteLine($"Stands outside main component: {standsOff}/{L.Stands.Count}");
        foreach (var r in L.Runways)
            Console.WriteLine($"  {r.Name}: nodes in main {r.Nodes.Count(n => comp[n] == main)}/{r.Nodes.Count}");
        // router reachability stand -> each runway end (no turn info)
        foreach (var end in L.AllEnds)
        {
            int fail = 0;
            var entries = end.Rwy.Nodes.Where(n => L.Nodes[n].Edges.Any(e => L.Edges[e].Kind != EdgeKind.Runway) && end.AlongFromStart(L.Nodes[n].P) < end.Rwy.Length * 0.3f).ToHashSet();
            foreach (var s in L.Stands.Where(s => comp[s.Node] == main))
            {
                var p = Router.Find(L, s.Node, -1, n => entries.Contains(n) ? 0 : null, new Router.Options { AllowStand1 = s, AvoidRunway = end.Rwy });
                if (p == null) fail++;
            }
            Console.WriteLine($"  to {end.Ident}: entries {entries.Count}, unreachable from {fail} stands");
        }
        // sample failing stand
        var end0 = L.AllEnds.First();
        foreach (var s in L.Stands.Where(s => comp[s.Node] == main).Take(400))
        {
            var entries = end0.Rwy.Nodes.ToHashSet();
            var p = Router.Find(L, s.Node, -1, n => entries.Contains(n) ? 0 : null, new Router.Options { AllowStand1 = s });
            if (p != null) continue;
            var n0 = L.Nodes[s.Node];
            Console.WriteLine($"  FAIL stand {s.Ref} node {s.Node} deg {n0.Edges.Count} edges: {string.Join(" | ", n0.Edges.Select(e => $"{L.Edges[e].Kind} stand={L.Edges[e].Stand?.Ref} -> deg {L.Nodes[L.Edges[e].Other(s.Node)].Edges.Count}"))}");
            break;
        }
    }

    /// <summary>The only traffic on the runway is a departure rolling the same way, and no crossing is cleared.</summary>
    static string Entry(Aircraft ac, RouteHold h)
    {
        if (ac.Route == null) return "-";
        for (float s = h.S; s < MathF.Min(ac.Route.Length, h.S + 400); s += 5)
            if (h.Rwy.OnPavement(ac.Route.PointAt(s))) { var p = ac.Route.PointAt(s); return $"{s:0}:{p.X:0},{p.Y:0}"; }
        return "none len=" + ac.Route.Length.ToString("0");
    }

    static bool OnlyRollingAhead(Simulation sim, Aircraft ac, Runway r)
    {
        bool rolling = false;
        foreach (var o in sim.Traffic)
        {
            if (o == ac || !o.IsGround || o.Phase == Phase.Gone) continue;
            bool roll = o.Phase == Phase.TakeoffRoll && o.Rwy == ac.Rwy && !o.Aborting;
            if (roll && sim.RollingThrough(ac) == o) return false;   // rolls through our (intersection) entry
            if (roll) { rolling = true; continue; }
            if (r.OnPavement(o.Pos)) return false;
            // another departure already cleared to line up, or a cleared crossing that has not passed yet
            if (o.Rwy?.Rwy == r && (o.LineUpClr || o.TakeoffClr) && o.Phase is Phase.TaxiOut or Phase.LinedUp) return false;
            if (o.Route != null && o.Route.Holds.Any(h => h.Rwy == r && h.Cleared && !h.LineUp && h.EndS(o.Route) > o.S)) return false;
        }
        return rolling;
    }

    /// <summary>Seconds until the next arrival reaches the runway (MaxValue if none).</summary>
    static double ArrivalEta(Simulation sim, Runway r)
    {
        double eta = double.MaxValue;
        foreach (var o in sim.Traffic)
            if (o.Phase == Phase.Final && o.Rwy!.Rwy == r) eta = Math.Min(eta, o.Dist / Math.Max(o.Speed, 50));
        return eta;
    }

    static float Vector2Dot(System.Numerics.Vector2 a, System.Numerics.Vector2 b) => System.Numerics.Vector2.Dot(a, b);

    static void Do(Simulation sim, Aircraft ac, string contains)
    {
        var c = sim.Commands(ac).FirstOrDefault(x => x.Label.Contains(contains, StringComparison.OrdinalIgnoreCase));
        c?.Run();
    }
}
