using System.Numerics;

namespace TowerSim;

public sealed partial class Simulation
{
    // ------------------------------------------------------------------ route planning

    (int start, int prev) GraphStart(Aircraft ac)
    {
        var r = ac.Route;
        if (r != null && ac.S < r.Length - 1)
        {
            int j = -1;
            for (int i = 0; i < r.Pts.Count; i++)
                if (r.Cum[i] > ac.S + 1 && r.NodeIds[i] >= 0) { j = i; break; }
            if (j >= 0)
            {
                int prev = -1;
                for (int k = j - 1; k >= 0; k--) if (r.NodeIds[k] >= 0) { prev = r.NodeIds[k]; break; }
                if (ac.Reverse) return (ac.AtNode, ac.BehindNode);
                return (r.NodeIds[j], prev);
            }
        }
        if (ac.AtNode >= 0) return (ac.AtNode, ac.BehindNode);
        return (L.NearestNode(ac.Pos, n => n.OnRunway == null), -1);
    }

    /// <summary>Penalty for edges that other taxiing aircraft use in the opposite direction.</summary>
    Func<int, int, float> FlowCost(Aircraft me)
    {
        var used = new HashSet<int>();
        var blocked = new HashSet<int>();
        foreach (var o in Traffic)
        {
            if (o == me || !o.IsGround) continue;
            bool parked = o.Phase is Phase.Parked or Phase.AtStand || (o.Phase == Phase.Pushback && o.S < 0.5f);
            // the aircraft standing in our way (standoff): plan around it like around a parked one
            bool standoff = o == me.Blocker && o.Speed < 0.2f && o.Phase is Phase.TaxiIn or Phase.TaxiOut or Phase.Pushback;
            if (parked || standoff)
            {
                // edges passing too close to a parked aircraft
                float rr = parked ? (me.Type.Radius + o.Type.Radius * 0.7f) * 0.85f + 2 : (me.Type.Radius + o.Type.Radius) * 0.85f;
                foreach (var e in L.Edges)
                {
                    if (e.Stand != null && e.Stand == me.Stand) continue;
                    var pa = L.Nodes[e.A].P; var pb = L.Nodes[e.B].P;
                    if (MathF.Min(pa.X, pb.X) - rr > o.Pos.X || MathF.Max(pa.X, pb.X) + rr < o.Pos.X ||
                        MathF.Min(pa.Y, pb.Y) - rr > o.Pos.Y || MathF.Max(pa.Y, pb.Y) + rr < o.Pos.Y) continue;
                    if (Geo.DistPointSeg(o.Pos, pa, pb, out _) < rr) blocked.Add(e.Id);
                }
                continue;
            }
            if (o.Route == null) continue;
            var r = o.Route;
            for (int i = r.SegIndex(o.S); i + 1 < r.Pts.Count; i++)
            {
                int a = r.NodeIds[i], b = r.NodeIds[i + 1];
                int e = L.EdgeBetween(a, b);
                if (e >= 0) used.Add(e * 2 + (a == L.Edges[e].A ? 0 : 1));
            }
        }
        return (ei, from) => (used.Contains(ei * 2 + (from == L.Edges[ei].A ? 1 : 0)) ? 700 : 0) + (blocked.Contains(ei) ? 3000 : 0);
    }

    HashSet<Runway> ArrRunways() => ArrEnds.Select(e => e.Rwy).ToHashSet();

    public GroundRoute? PlanToRunway(Aircraft ac, RunwayEnd end, (int, int)? from = null, int? fixedEntry = null)
    {
        var (start, prev) = from ?? GraphStart(ac);
        // a fixed entry (chosen by the controller) or the cheapest of the allowed ones
        Func<int, float?> target = fixedEntry is int en ? (n => n == en ? 0 : null) : EntryCost(end);
        if (start < 0) return null;
        var path = Router.FindVia(L, start, prev, ac.Via, target, new Router.Options { AvoidRunway = end.Rwy, AllowStand1 = ac.Phase == Phase.AtStand ? ac.Stand : null, Extra = FlowCost(ac), AvoidCrossing = ArrRunways() });
        if (path == null && prev >= 0) { path = Router.FindVia(L, start, -1, ac.Via, target, new Router.Options { AvoidRunway = end.Rwy, AllowStand1 = ac.Phase == Phase.AtStand ? ac.Stand : null, Extra = FlowCost(ac), AvoidCrossing = ArrRunways() }); if (path != null) prev = -1; }
        if (path == null) return null;
        var pts = new List<Vector2> { ac.Pos };
        var ids = new List<int> { -1 };
        foreach (int n in path) { pts.Add(L.Nodes[n].P); ids.Add(n); }
        var entry = L.Nodes[path[^1]].P;
        pts.Add(entry + end.Dir * 45); ids.Add(-1);
        var route = GroundRoute.Build(L, pts, ids, end.Rwy);
        route.StartPrev = prev;
        if (!route.Holds.Any(h => h.LineUp))
        {
            int idx = pts.Count - 2;
            route.Holds.Add(new RouteHold { Rwy = end.Rwy, LineUp = true, S = MathF.Max(0, route.Cum[Math.Min(idx, route.Cum.Length - 1)] - (end.Rwy.Width / 2 + 40)) });
            route.Holds.Sort((a, b) => a.S.CompareTo(b.S));
        }
        route.EndNode = path[^1];
        return route;
    }

    public GroundRoute? PlanToStand(Aircraft ac, (int, int)? from = null)
    {
        if (ac.Stand == null) return null;
        var (start, prev) = from ?? GraphStart(ac);
        if (start < 0) return null;
        var path = Router.FindVia(L, start, prev, ac.Via, n => n == ac.Stand.Node ? 0 : null, new Router.Options { AllowStand1 = ac.Stand, Extra = FlowCost(ac), AvoidCrossing = ArrRunways() });
        if (path == null && prev >= 0) { path = Router.FindVia(L, start, -1, ac.Via, n => n == ac.Stand.Node ? 0 : null, new Router.Options { AllowStand1 = ac.Stand, Extra = FlowCost(ac), AvoidCrossing = ArrRunways() }); if (path != null) prev = -1; }
        if (path == null) return null;
        var pts = new List<Vector2> { ac.Pos };
        var ids = new List<int> { -1 };
        foreach (int n in path) { pts.Add(L.Nodes[n].P); ids.Add(n); }
        var rt = GroundRoute.Build(L, pts, ids, null);
        rt.StartPrev = prev;
        return rt;
    }

    /// <summary>Route that the primary taxi command would issue (for the preview on the map).</summary>
    public GroundRoute? PreviewRoute(Aircraft ac)
    {
        switch (ac.Phase)
        {
            case Phase.ReadyTaxi:
                return ac.Rwy != null ? PlanToRunway(ac, ac.Rwy) : null;
            case Phase.TaxiOut:
                return ac.Via.Count > 0 && ac.Rwy != null ? PlanToRunway(ac, ac.Rwy) : null;
            case Phase.Vacated:
                return PlanToStand(ac);
            case Phase.TaxiIn:
                return ac.Via.Count > 0 ? PlanToStand(ac) : null;
        }
        return null;
    }

    void ApplyRoute(Aircraft ac, GroundRoute route)
    {
        var old = ac.Route;
        if (old != null)
        {
            foreach (var h in route.Holds)
            {
                var hp = route.PointAt(h.S);
                // only a clearance for a crossing still ahead or under way: one already completed does not cover crossing back there
                if (old.Holds.Any(o => o.Cleared && o.Rwy == h.Rwy && o.EndS(old) > ac.S && Vector2.Distance(old.PointAt(o.S), hp) < 40)) h.Cleared = true;
            }
        }
        // a new way to another holding point voids a line-up / take-off clearance: otherwise the aircraft stops at the
        // uncleared line-up hold without calling again and keeps the runway reserved (LOWW: VLG4786 turned around after line-up)
        if (ac.Phase == Phase.TaxiOut && (ac.LineUpClr || ac.TakeoffClr) && route.Holds.Any(h => h.LineUp && !h.Cleared))
        {
            ac.LineUpClr = ac.TakeoffClr = false;
            foreach (var h in route.Holds.Where(h => h.LineUp)) h.Requested = false;
        }
        // a conditional line-up survives a new way to the same runway (no new "ready" call), not a change of runway
        if (ac.LineUpBehind != null)
        {
            if (ac.LineUpBehind.Rwy == ac.Rwy) foreach (var h in route.Holds.Where(h => h.LineUp)) h.Requested = true;
            else ac.LineUpBehind = null;
        }
        ac.Route = route;
        ac.S = 0;
        ac.Reverse = false;
        ac.HoldPos = false;
        ac.Via.Clear();
        ac.GiveWayFor = null;   // a new route ends giving way (GiveWay sets it again afterwards)
    }

    // ------------------------------------------------------------------ commands for the UI

    public List<Cmd> Commands(Aircraft ac)
    {
        var c = new List<Cmd>();
        if (ac.Collided) return c;
        switch (ac.Phase)
        {
            case Phase.Final:
                if (!ac.LandClr) c.Add(new Cmd($"Landefreigabe {ac.Rwy!.Ident}", "L", () => ClearLanding(ac), true));
                if (!ac.LandClr && !ac.Standby) c.Add(new Cmd("Anflug fortsetzen", "S", () => ContinueApproach(ac)));
                c.Add(new Cmd("Durchstarten!", "G", () => GoAroundCmd(ac), false, true));
                if (ac.Stand != null && !ac.TaxiInClr) c.Add(new Cmd($"Nach Landung: Rollen zu {ac.Stand.Ref}", "X", () => TaxiToStand(ac)));
                foreach (var x in ExitsAhead(ac).Take(6))
                    c.Add(new Cmd($"Abrollen via {x.Name}{(ac.ExitReq == x.Name ? "  (gewählt)" : "")}", "", () => VacateVia(ac, x.Name)));
                break;
            case Phase.Landing:
                if (ac.Stand != null && !ac.TaxiInClr) c.Add(new Cmd($"Rollen zu Position {ac.Stand.Ref}", "X", () => TaxiToStand(ac), true));
                if (ac.SpeedKt > 30)
                    foreach (var x in ExitsAhead(ac).Take(5))
                        c.Add(new Cmd($"Abrollen via {x.Name}", "", () => VacateVia(ac, x.Name)));
                break;
            case Phase.Vacated:
                c.Add(new Cmd($"Rollen zu Position {ac.Stand?.Ref ?? "?"}", "X", () => TaxiToStand(ac), true));
                c.Add(new Cmd("Standby", "S", () => StandbyCmd(ac)));
                AddCrossing(ac, c);
                break;
            case Phase.TaxiIn:
                AddCrossing(ac, c);
                AddHold(ac, c);
                if (ac.Via.Count > 0) c.Add(new Cmd("Neue Route (über Wegpunkte)", "N", () => TaxiToStand(ac), true));
                break;
            case Phase.AtStand:
                c.Add(new Cmd("Pushback genehmigt", "P", () => ApprovePushback(ac), ac.Request == Req.Pushback));
                if (ac.Request == Req.Pushback && !ac.Standby) c.Add(new Cmd("Standby", "S", () => StandbyCmd(ac)));
                break;
            case Phase.Pushback:
                if (!ac.Returning && ac.S < 0.5f)
                    c.Add(new Cmd("Pushback abbrechen", "B", () => CancelPushback(ac)));
                else if (!ac.Returning && ac.Speed < 0.2f && ac.Stand != null)
                    c.Add(new Cmd($"Zurück auf Position {ac.Stand.Ref}", "V", () => ReturnToStand(ac)));
                AddHold(ac, c);
                break;
            case Phase.ReadyTaxi:
                foreach (var e in DepEnds)
                    c.Add(new Cmd($"Rollen zum Rollhalt {e.Ident}", e == ac.Rwy ? "X" : "", () => TaxiToRunway(ac, e), e == ac.Rwy));
                if (ac.Request != Req.None && !ac.Standby) c.Add(new Cmd("Standby", "S", () => StandbyCmd(ac)));
                break;
            case Phase.TaxiOut:
                {
                    var next = NextHold(ac);
                    if (next != null && next.LineUp)
                    {
                        if (!ac.TakeoffClr) c.Add(new Cmd($"Startfreigabe {ac.Rwy!.Ident}", "T", () => ClearTakeoff(ac), ac.Request == Req.Departure));
                        if (!ac.LineUpClr && !ac.TakeoffClr && ac.LineUpBehind == null) c.Add(new Cmd($"Aufrollen und warten {ac.Rwy!.Ident}", "U", () => LineUp(ac)));
                        if (ac.LineUpBehind != null) c.Add(new Cmd("Bedingtes Line-up widerrufen", "A", () => CancelConditional(ac), false, true));
                        else if (!ac.LineUpClr && !ac.TakeoffClr) AddConditional(ac, c);
                        if (ac.Request == Req.Departure && !ac.Standby) c.Add(new Cmd("Halten vor der Piste (Standby)", "S", () => StandbyCmd(ac)));
                    }
                    else if ((ac.TakeoffClr || ac.LineUpClr) && ac.Rwy != null)
                        c.Add(new Cmd(ac.TakeoffClr ? "Startfreigabe widerrufen" : "Line-up widerrufen", "A", () => CancelTakeoff(ac), false, true));
                    AddCrossing(ac, c);
                    AddHold(ac, c);
                    if (ac.Via.Count > 0) c.Add(new Cmd("Neue Route (über Wegpunkte)", "N", () => TaxiToRunway(ac, ac.Rwy!), true));
                    foreach (var e in DepEnds.Where(e => e != ac.Rwy))
                        c.Add(new Cmd($"Umplanen auf Piste {e.Ident}", "", () => TaxiToRunway(ac, e)));
                    break;
                }
            case Phase.LinedUp:
                if (!ac.TakeoffClr) c.Add(new Cmd($"Startfreigabe {ac.Rwy!.Ident}", "T", () => ClearTakeoff(ac), true));
                else c.Add(new Cmd("Startfreigabe widerrufen", "A", () => CancelTakeoff(ac), false, true));
                break;
            case Phase.TakeoffRoll:
                if (!ac.Aborting && ac.SpeedKt < 80) c.Add(new Cmd("Start abbrechen!", "A", () => CancelTakeoff(ac), false, true));
                break;
            case Phase.Airborne:
                if (!ac.Handed) c.Add(new Cmd($"Kontakt Departure {DepFreq}", "D", () => ContactDeparture(ac), true));
                break;
        }
        return c;
    }

    void AddHold(Aircraft ac, List<Cmd> c)
    {
        if (ac.Phase is Phase.TaxiIn or Phase.TaxiOut && ac.Speed < 0.2f && ac.Blocker != null && ac.BlockedSince >= 0 && T - ac.BlockedSince > 15)
        {
            c.Add(new Cmd("180°-Wende (blockiert)", "W", () => TurnAround(ac)));
            // head-on with an aircraft that waits for us: back into a side branch and let it pass
            if (ac.Blocker is { } p && p.Phase is Phase.TaxiIn or Phase.TaxiOut && WaitsOn(p, ac))
                c.Add(new Cmd($"Ausweichen für {p.Callsign}", "E", () => GiveWay(ac, p)));
        }
        if (ac.HoldPos) c.Add(new Cmd("Weiterrollen", "R", () => ContinueTaxi(ac), true));
        else c.Add(new Cmd("Position halten", "H", () => HoldPosition(ac), false, true));
    }

    void AddCrossing(Aircraft ac, List<Cmd> c)
    {
        var h = NextHold(ac);
        if (h != null && !h.LineUp)
        {
            c.Add(new Cmd($"Piste {h.Rwy.Name} kreuzen", "C", () => CrossRunway(ac), ac.Request == Req.Crossing));
            // Vacated already offers Standby on its own
            if (ac.Request == Req.Crossing && !ac.Standby && ac.Phase != Phase.Vacated) c.Add(new Cmd("Halten vor der Piste (Standby)", "S", () => StandbyCmd(ac)));
        }
    }

    public RouteHold? NextHold(Aircraft ac)
    {
        if (ac.Route == null) return null;
        float nose = ac.Type.LengthM * 0.5f + 3;
        return ac.Route.Holds.FirstOrDefault(h => !h.Cleared && h.S - nose >= ac.S - 3);
    }

    /// <summary>Another departure that already holds a line-up / take-off clearance for this runway.</summary>
    public Aircraft? RunwayAssigned(Runway r, Aircraft except) =>
        Traffic.FirstOrDefault(o => o != except && o.Rwy?.Rwy == r && (o.LineUpClr || o.TakeoffClr) &&
                                    o.Phase is Phase.TaxiOut or Phase.LinedUp or Phase.TakeoffRoll)
        ?? Traffic.FirstOrDefault(o => o != except && o.IsGround && o.Route != null &&
                                       o.Route.Holds.Any(h => h.Rwy == r && h.Cleared && !h.LineUp && h.EndS(o.Route) > o.S));

    public Aircraft? ArrivalWithin(Runway r, float nm, Aircraft? except = null) =>
        Traffic.FirstOrDefault(o => o != except && o.Phase == Phase.Final && o.Rwy!.Rwy == r && o.Dist < nm * Geo.Nm);

    // ------------------------------------------------------------------ instructions

    void ClearLanding(Aircraft ac)
    {
        ac.LandClr = true; ac.ClearRequest();
        var e = ac.Rwy!;
        Atc(ac, $"{Phrase.WindText(Wx)}, runway {e.Ident}, cleared to land", $"{Phrase.Wind(Wx)}, {e.Spoken}, cleared to land");
        Readback(ac, $"Cleared to land runway {e.Ident}", $"Cleared to land, {e.Spoken}");
    }

    void ContinueApproach(Aircraft ac)
    {
        ac.Standby = true;
        int number = Traffic.Count(o => o.Phase == Phase.Final && o.Rwy == ac.Rwy && o.Dist < ac.Dist) + 1;
        Atc(ac, $"continue approach, number {number}", $"continue approach, number {Phrase.SpellNumber(number)}");
        Readback(ac, "Continue approach", "Continue approach");
    }

    void GoAroundCmd(Aircraft ac)
    {
        Atc(ac, "go around, climb straight ahead 3000 feet", "go around, I say again, go around, climb straight ahead three thousand feet");
        StartGoAround(ac, "instructed");
    }

    void VacateVia(Aircraft ac, string exit)
    {
        ac.ExitReq = exit;
        Atc(ac, $"vacate via {exit}", $"vacate via {Phrase.Spell(exit)}");
        Readback(ac, $"Vacate via {exit}", $"Vacate via {Phrase.Spell(exit)}");
        if (ac.Phase == Phase.Landing)
        {
            var end = ac.Rwy!;
            var x = ChooseExit(ac, end.AlongFromStart(ac.Pos), ac.Speed, exit);
            if (x != null && x != ac.Exit)
            {
                ac.Exit = x;
                var (pts, ids) = ExitPath(ac, x);
                ac.Route = GroundRoute.Build(L, pts, ids, null, rollout: true);
                ac.S = 0;
                if (ac.TaxiInClr) ExtendToStand(ac);
            }
        }
    }

    void TaxiToStand(Aircraft ac)
    {
        if (ac.Stand == null) AssignArrivalStand(ac);
        if (ac.Stand == null) { Sys("Keine freie Parkposition verfügbar.", MsgKind.Warning); return; }
        if (ac.Phase is Phase.Final or Phase.Landing)
        {
            ac.TaxiInClr = true;
            if (ac.Phase == Phase.Landing) ExtendToStand(ac);
            Atc(ac, $"when vacated, taxi to stand {ac.Stand.Ref}", $"when vacated, taxi to stand {Phrase.Spell(ac.Stand.Ref)}");
            Readback(ac, $"When vacated taxi to stand {ac.Stand.Ref}", $"When vacated, taxi to stand {Phrase.Spell(ac.Stand.Ref)}");
            return;
        }
        var route = PlanToStand(ac);
        for (int tries = 0; route == null && tries < 4; tries++)
        {
            // stand not reachable with the mapped taxiways – pick another one
            ac.Stand.Bad = true;
            if (ac.Stand.Occupant == ac) ac.Stand.Occupant = null;
            ac.Stand = null;
            AssignArrivalStand(ac);
            if (ac.Stand == null) break;
            route = PlanToStand(ac);
        }
        if (route == null || ac.Stand == null) { Sys("Keine Rollroute zu einer freien Parkposition gefunden.", MsgKind.Warning); return; }
        ApplyRoute(ac, route);
        ac.Phase = Phase.TaxiIn;
        ac.ClearRequest();
        string via = route.Via.Length > 0 ? $" via {route.Via}" : "";
        string sVia = route.Via.Length > 0 ? $" via {Phrase.Taxiways(route.Via)}" : "";
        Atc(ac, $"taxi to stand {ac.Stand.Ref}{via}", $"taxi to stand {Phrase.Spell(ac.Stand.Ref)}{sVia}");
        Readback(ac, $"Taxi to stand {ac.Stand.Ref}{via}", $"Taxi to stand {Phrase.Spell(ac.Stand.Ref)}{sVia}");
    }

    void ApprovePushback(Aircraft ac)
    {
        var route = BuildPushback(ac);
        if (route == null) return;
        ac.Route = route; ac.S = 0; ac.Reverse = true;
        ac.Phase = Phase.Pushback;
        var dep = ac.Rwy ?? DepEnds.FirstOrDefault();
        ac.PlannedOut = dep != null && ac.AtNode >= 0 ? PlanToRunway(ac, dep, (ac.AtNode, ac.BehindNode)) : null;
        ac.Timer = T + 5 + Rng.Next(0, 6);
        ac.ClearRequest();
        var lastDir = route.DirAt(route.Length);
        string facing = Phrase.Cardinal(Geo.HeadingOf(-lastDir));
        Atc(ac, $"pushback and start-up approved, facing {facing}", $"push back and start up approved, facing {facing}");
        Readback(ac, $"Pushback and start-up approved, facing {facing}", $"Push back and start up approved, facing {facing}");
    }

    /// <summary>Approved push that has not started moving yet: stay on the stand and ask again later.</summary>
    void CancelPushback(Aircraft ac)
    {
        if (ac.Phase != Phase.Pushback || ac.S >= 0.5f || ac.Stand == null) return;
        BackOnStand(ac);
        Atc(ac, "cancel pushback, remain on stand, I'll call you back", "cancel push back, remain on stand, I'll call you back");
        Readback(ac, "Cancel pushback, remaining on stand", "Cancel push back, remaining on stand");
    }

    /// <summary>Push stuck half-way: the tug pulls the aircraft forward back onto its stand along the same path.</summary>
    void ReturnToStand(Aircraft ac)
    {
        var r = ac.Route;
        if (ac.Phase != Phase.Pushback || r == null || ac.Stand == null) return;
        var pts = new List<Vector2> { ac.Pos };
        var ids = new List<int> { -1 };
        for (int i = r.Pts.Count - 1; i >= 0; i--)
            if (r.Cum[i] < ac.S - 0.5f) { pts.Add(r.Pts[i]); ids.Add(r.NodeIds[i]); }
        if (pts.Count < 2) { BackOnStand(ac); return; }
        var back = GroundRoute.Build(L, pts, ids, null);
        for (int i = 0; i < back.SegCap.Length; i++) back.SegCap[i] = 1.6f;
        back.Holds.Clear();
        ac.Route = back; ac.S = 0; ac.Speed = 0;
        ac.Reverse = false;        // the nose points to the stand – it moves nose first
        ac.Returning = true;
        ac.HoldPos = false;
        ac.PlannedOut = null; ac.TaxiPlanned = false; ac.Via.Clear();
        Atc(ac, $"pull forward onto stand {ac.Stand.Ref}", $"pull forward onto stand {Phrase.Spell(ac.Stand.Ref)}");
        Readback(ac, $"Pulling forward onto stand {ac.Stand.Ref}", $"Pulling forward onto stand {Phrase.Spell(ac.Stand.Ref)}");
    }

    /// <summary>Aircraft is (again) parked on its stand, waiting to request the next pushback.</summary>
    void BackOnStand(Aircraft ac)
    {
        ac.Route = null; ac.S = 0; ac.Speed = 0;
        ac.Reverse = false; ac.Returning = false; ac.HoldPos = false;
        ac.PlannedOut = null; ac.Blocker = null; ac.FlowWaitFor = null; ac.BlockedSince = -1; ac.TaxiPlanned = false; ac.Via.Clear();
        ac.Phase = Phase.AtStand;
        ac.Pos = ac.Stand!.P; ac.Heading = ac.Stand.Heading;
        ac.Stand.Occupant = ac;
        ac.ClearRequest();
        ac.Timer = T + 90 + Rng.Next(0, 60);
    }

    /// <summary>
    /// The controller's own taxi route: through the waypoints in <see cref="Aircraft.Via"/> to the runway (and entry) or,
    /// for arrivals, to the stand. Clears the waypoints afterwards.
    /// </summary>
    public bool ManualTaxi(Aircraft ac, RunwayEnd? end, int? entry)
    {
        bool dep = !ac.IsArrival && ac.Phase is Phase.ReadyTaxi or Phase.TaxiOut;
        if (dep && end != null)
        {
            if (PlanToRunway(ac, end, null, entry) == null) return false;
            TaxiToRunway(ac, end, entry);
        }
        else if (ac.Phase is Phase.Vacated or Phase.TaxiIn)
        {
            if (PlanToStand(ac) == null) return false;
            TaxiToStand(ac);
        }
        else return false;
        ac.Via.Clear();
        return true;
    }

    /// <summary>
    /// Taxi route given during the pushback ("after pushback, taxi …"): planned from the point the push ends, announced
    /// to the head-on avoidance at once (PlannedOut) and issued when the push is complete.
    /// </summary>
    public bool PrePlanTaxi(Aircraft ac, RunwayEnd end, int? entry)
    {
        if (ac.Phase != Phase.Pushback || ac.Returning || ac.AtNode < 0) return false;
        var route = PlanToRunway(ac, end, (ac.AtNode, ac.BehindNode), entry);
        if (route == null) return false;
        ac.TaxiPlanned = true; ac.PlanEnd = end; ac.PlanEntry = entry ?? -1;
        ac.Rwy = end;
        ac.PlannedOut = route;
        string via = route.Via.Length > 0 ? $" via {route.Via}" : "";
        string sVia = route.Via.Length > 0 ? $" via {Phrase.Taxiways(route.Via)}" : "";
        Atc(ac, $"after pushback, taxi to holding point runway {end.Ident}{via}", $"after push back, taxi to holding point {end.Spoken}{sVia}");
        Readback(ac, $"After pushback, taxi to holding point runway {end.Ident}{via}", $"After push back, taxi to holding point {end.Spoken}{sVia}");
        return true;
    }

    /// <summary>Push complete: take the pre-planned route straight away (false if it is no longer possible).</summary>
    bool StartPlannedTaxi(Aircraft ac)
    {
        if (!ac.TaxiPlanned || ac.PlanEnd == null) return false;
        ac.TaxiPlanned = false;
        var route = ac.PlanEnd.Use is RunwayUse.Dep or RunwayUse.Both ? PlanToRunway(ac, ac.PlanEnd, null, ac.PlanEntry >= 0 ? ac.PlanEntry : null) : null;
        if (route == null)
        {
            ac.Via.Clear();
            Sys($"{ac.Callsign}: vorgeplante Rollroute nicht mehr möglich – meldet sich rollbereit.", MsgKind.Warning);
            return false;
        }
        ac.Rwy = ac.PlanEnd;
        ApplyRoute(ac, route);
        ac.Phase = Phase.TaxiOut;
        ac.ClearRequest();
        Pilot(ac, $"{ac.Callsign}, pushback complete, taxiing", $"{ac.Spoken}, push back complete, taxiing", 0.5);
        return true;
    }

    void TaxiToRunway(Aircraft ac, RunwayEnd end, int? entry = null)
    {
        var route = PlanToRunway(ac, end, null, entry);
        if (route == null) { Sys($"Keine Rollroute zur Piste {end.Ident} gefunden.", MsgKind.Warning); return; }
        bool re = ac.Phase == Phase.TaxiOut;
        ac.Rwy = end;
        ac.TakeoffClr = ac.LineUpClr = false;
        ApplyRoute(ac, route);
        ac.Phase = Phase.TaxiOut;
        ac.ClearRequest();
        string via = route.Via.Length > 0 ? $" via {route.Via}" : "";
        string sVia = route.Via.Length > 0 ? $" via {Phrase.Taxiways(route.Via)}" : "";
        string pre = re ? "re-route, " : "";
        Atc(ac, $"{pre}taxi to holding point runway {end.Ident}{via}", $"{pre}taxi to holding point {end.Spoken}{sVia}");
        Readback(ac, $"Taxi to holding point runway {end.Ident}{via}", $"Taxi to holding point {end.Spoken}{sVia}");
    }

    void HoldPosition(Aircraft ac)
    {
        ac.HoldPos = true;
        Atc(ac, "hold position", "hold position");
        Readback(ac, "Holding position", "Holding position");
    }

    void ContinueTaxi(Aircraft ac)
    {
        ac.HoldPos = false;
        Atc(ac, "continue taxi", "continue taxi");
        Readback(ac, "Continue taxi", "Continue taxi");
    }

    void StandbyCmd(Aircraft ac)
    {
        ac.Standby = true;
        Atc(ac, "standby", "standby");
    }

    /// <summary>
    /// Fast traffic on the runway that has not yet passed the crossing point (crossing behind it is fine),
    /// or an aircraft cleared for take-off that has not started rolling yet.
    /// </summary>
    public Aircraft? CrossingConflict(Aircraft ac, RouteHold h)
    {
        var r = h.Rwy;
        var cross = ac.Route?.PointAt(h.S) ?? ac.Pos;
        if (CheckOf(r) is { Active: true } chk) return chk.Vehicle;   // inspection vehicle on the runway
        foreach (var o in Traffic)
        {
            if (o == ac || o.Rwy?.Rwy != r) continue;
            if (o.TakeoffClr && o.Phase is Phase.LinedUp or Phase.TaxiOut) return o;
            if (o.Phase == Phase.TakeoffRoll || (o.Phase == Phase.Landing && o.SpeedKt > 40))
            {
                float margin = o.Type.LengthM * 0.5f + ac.Type.SpanM * 0.5f + 30;
                if (o.Rwy.AlongFromStart(cross) > o.Rwy.AlongFromStart(o.Pos) - margin) return o;
            }
            // lined up right where we would cross (LEMD 14R: IBE97 crossed into LOT2857 waiting at the threshold – neither
            // could move again: the crossing aircraft was stuck in front of it, and it could not take off over it)
            if (o.Phase == Phase.LinedUp || (o.Phase == Phase.TaxiOut && (o.LineUpClr || o.TakeoffClr) && o.Route is { Pts.Count: > 0 }))
            {
                var at = o.Phase == Phase.LinedUp ? o.Pos : o.Route!.Pts[^1];   // where it stands or will stand lined up
                // only in front of it or beside it: crossing behind its tail does not stop its take-off
                float clear = o.Type.LengthM * 0.5f + ac.Type.SpanM * 0.5f + 40, behind = o.Type.LengthM * 0.5f + ac.Type.SpanM * 0.5f + 15;
                float atAlong = o.Rwy.AlongFromStart(at);
                bool InWay(Vector2 p) { float d = o.Rwy!.AlongFromStart(p) - atAlong; return d > -behind && d < clear; }
                if (InWay(cross)) return o;
                // the hold point lies beside the runway, often well along from where the route crosses: follow it over the runway
                if (ac.Route != null)
                {
                    bool on = false;
                    for (float s = h.S; s < MathF.Min(ac.Route.Length, h.S + 600); s += 5)
                    {
                        var p = ac.Route.PointAt(s);
                        if (r.OnPavement(p)) { on = true; if (Vector2.Distance(p, at) < clear && InWay(p)) return o; }
                        else if (on) break;   // off the runway again
                    }
                }
            }
        }
        return null;
    }

    void CrossRunway(Aircraft ac)
    {
        var h = NextHold(ac);
        if (h == null || h.LineUp) return;
        h.Cleared = true;
        if (ac.Request == Req.Crossing) ac.ClearRequest();
        var r = h.Rwy;
        var arr = ArrivalWithin(r, Lvp ? 3f : 1.5f);   // LVP: the ILS sensitive area must be clear early
        var roll = CrossingConflict(ac, h);
        if (arr != null) Penalty(40, $"Pistenkreuzung freigegeben, obwohl {arr.Callsign} im Endanflug ist", ac, "Kreuzung vor Anflug/Startlauf");
        else if (roll != null) Penalty(40, $"Pistenkreuzung freigegeben während {roll.Callsign} auf der Piste {(roll.Phase is Phase.TakeoffRoll or Phase.Landing ? "rollt" : "steht")}", ac, "Kreuzung vor Anflug/Startlauf");
        Atc(ac, $"cross runway {r.Name}", $"cross runway {Phrase.Runway(r.E1.Ident).Replace("runway ", "")}");
        Readback(ac, $"Crossing runway {r.Name}", "Crossing");
    }

    /// <summary>
    /// A departure rolling on our runway that has not yet passed the point where we line up (an intersection entry ahead of
    /// a full-length departure): lining up there puts us in its way.
    /// </summary>
    public Aircraft? RollingThrough(Aircraft ac)
    {
        var e = ac.Rwy;
        if (e == null) return null;
        float ours = ac.Phase == Phase.LinedUp ? e.AlongFromStart(ac.Pos)
                   : ac.Route is { } r && r.Pts.Count > 0 ? e.AlongFromStart(r.Pts[^1]) - 45 : float.NaN;   // the entry (route ends 45 m down the runway)
        if (float.IsNaN(ours)) return null;
        return Traffic.FirstOrDefault(o => o != ac && o.Phase == Phase.TakeoffRoll && o.Rwy == e && !o.Aborting &&
                                           e.AlongFromStart(o.Pos) < ours - 30);   // still behind our entry: it will roll through
    }

    void LineUp(Aircraft ac)
    {
        var h = NextHold(ac);
        if (h != null && h.LineUp) h.Cleared = true;
        ac.LineUpClr = true;
        ac.LineUpBehind = null;
        ac.ClearRequest();
        CheckLineUp(ac, null);
        Atc(ac, $"runway {ac.Rwy!.Ident}, line up and wait", $"{ac.Rwy.Spoken}, line up and wait");
        Readback(ac, $"Lining up and waiting runway {ac.Rwy.Ident}", $"Line up and wait, {ac.Rwy.Spoken}");
    }

    void ClearTakeoff(Aircraft ac)
    {
        var h = NextHold(ac);
        if (h != null && h.LineUp) h.Cleared = true;
        ac.TakeoffClr = true; ac.LineUpClr = true;
        ac.LineUpBehind = null;
        ac.ClearRequest();
        var r = ac.Rwy!.Rwy;
        var blocker = Traffic.FirstOrDefault(o => o != ac && o.IsGround && (r.OnPavement(o.Pos) || (o.Phase == Phase.TakeoffRoll && o.Rwy?.Rwy == r)) &&
                                                  !(o.Phase == Phase.TaxiOut && o.Route != null && !r.OnPavement(o.Pos)));
        var arr = ArrivalWithin(r, Lvp ? 3f : 2.0f);
        var other = RunwayAssigned(r, ac);
        if (other != null && blocker == null) blocker = other;
        if (blocker == null && CheckOf(r) is { Active: true } ck) blocker = ck.Vehicle;
        if (blocker != null) Penalty(50, $"Startfreigabe bei belegter Piste ({blocker.Callsign})", ac, "Startfreigabe bei belegter Piste");
        else if (arr != null) Penalty(40, $"Startfreigabe obwohl {arr.Callsign} unter {(Lvp ? 3 : 2)} NM im Anflug ist", ac, "Startfreigabe vor Anflug");
        else if (OppositeArrival(ac.Rwy) is { } opp) Penalty(50, $"Start gegen die Landerichtung: {opp.Callsign} im Anflug auf {opp.Rwy!.Ident}", ac, "Start gegen Landerichtung");
        Atc(ac, $"{Phrase.WindText(Wx)}, runway {ac.Rwy.Ident}, cleared for take-off", $"{Phrase.Wind(Wx)}, {ac.Rwy.Spoken}, cleared for take off");
        Readback(ac, $"Cleared for take-off runway {ac.Rwy.Ident}", $"Cleared for take off, {ac.Rwy.Spoken}");
    }

    void CancelTakeoff(Aircraft ac)
    {
        if (ac.Phase == Phase.TakeoffRoll)
        {
            ac.Aborting = true;
            Atc(ac, "stop immediately, I say again, stop immediately", "stop immediately, I say again, stop immediately");
            Readback(ac, "Stopping", "Stopping");
            return;
        }
        if (ac.TakeoffClr)
        {
            Atc(ac, "hold position, cancel take-off clearance", "hold position, cancel take off, I say again, cancel take off");
            Readback(ac, "Holding, take-off clearance cancelled", "Holding position");
        }
        else
        {
            Atc(ac, "hold short, cancel line-up clearance", "hold short, cancel line up");
            Readback(ac, "Holding short", "Holding short");
        }
        ac.TakeoffClr = false;
        if (ac.Phase == Phase.TaxiOut)
        {
            // still short of the holding point: the runway is free again for others (a take-off clearance includes line-up)
            var h = ac.Route?.Holds.LastOrDefault(x => x.LineUp);
            if (h != null && h.S - ac.Type.LengthM / 2 > ac.S) { h.Cleared = false; h.Requested = false; ac.LineUpClr = false; }
        }
    }

    void ContactDeparture(Aircraft ac)
    {
        ac.Handed = true;
        if (ac.Alt < 3000) Bonus(10, "Abflug übergeben");
        Atc(ac, $"contact departure {DepFreq}, goodbye", $"contact departure {Phrase.Spell(DepFreq)}, goodbye");
        Readback(ac, $"Departure {DepFreq}, goodbye", $"Departure {Phrase.Spell(DepFreq)}, good day");
    }

    // ------------------------------------------------------------------ status line for flight strips

    public string StatusOf(Aircraft ac)
    {
        if (ac.Collided) return "KOLLISION";
        if (ac.GiveWayFor != null && ac.IsGround) return $"Weicht aus für {ac.GiveWayFor.Callsign}";
        if (ac.Blocker != null && ac.BlockedSince >= 0 && T - ac.BlockedSince > 8 && ac.IsGround) return $"Wartet auf Verkehr {ac.Blocker.Callsign}";
        return ac.Phase switch
        {
            Phase.Final => $"Endanflug {ac.Dist / Geo.Nm:0.0} NM{(ac.LandClr ? " · Landefreigabe" : "")}",
            Phase.Landing => ac.TaxiInClr ? "Ausrollen · Rollfreigabe" : $"Ausrollen {ac.SpeedKt:0} kt",
            Phase.Vacated => "Piste verlassen – wartet",
            Phase.TaxiIn => ac.HoldPos ? "Hält Position" : ac.Request == Req.Crossing ? "Wartet: Pistenkreuzung" : $"Rollt zu {ac.Stand?.Ref}",
            Phase.Parked => "Geparkt",
            Phase.AtStand => ac.Request == Req.Pushback ? "Pushback angefragt" : "Am Stand",
            Phase.Pushback => ac.Returning ? "Wird auf Position gezogen" : T < ac.Timer ? "Pushback – Triebwerksstart" : "Pushback",
            Phase.ReadyTaxi => ac.Request == Req.Taxi ? "Rollbereit" : "Startet Triebwerke",
            Phase.TaxiOut => ac.HoldPos ? "Hält Position" :
                ac.Request == Req.Crossing ? "Wartet: Pistenkreuzung" :
                ac.LineUpBehind != null ? $"Line-up hinter {ac.LineUpBehind.Callsign}" :
                ac.Request == Req.Departure ? $"Abflugbereit {ac.Rwy?.Ident}" :
                ac.TakeoffClr ? "Startfreigabe" : ac.LineUpClr ? "Line-up" : $"Rollt zu {ac.Rwy?.Ident}",
            Phase.LinedUp => ac.TakeoffClr ? "Startfreigabe" : "Line-up – wartet",
            Phase.TakeoffRoll => ac.Aborting ? "Startabbruch!" : $"Startlauf {ac.SpeedKt:0} kt",
            Phase.Airborne => ac.Handed ? "An Departure übergeben" : $"Steigflug {ac.Alt:0} ft",
            Phase.GoAround => "Durchstarten",
            _ => ""
        };
    }
}
