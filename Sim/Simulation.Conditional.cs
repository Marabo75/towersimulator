namespace TowerSim;

/// <summary>
/// Conditional line-up ("behind landing Airbus A320 on final, line up runway 25R and wait behind"): the clearance is given
/// in advance, the pilot lines up on his own as soon as the named traffic has passed. Not in low visibility – the pilot has
/// to see the traffic.
/// </summary>
public sealed partial class Simulation
{
    /// <summary>Where along the runway a departure lines up (its entry), NaN without a route.</summary>
    float EntryAlong(Aircraft ac)
    {
        var e = ac.Rwy;
        if (e == null) return float.NaN;
        if (ac.Phase == Phase.LinedUp) return e.AlongFromStart(ac.Pos);
        return ac.Route is { Pts.Count: > 0 } r ? e.AlongFromStart(r.Pts[^1]) - 45 : float.NaN;   // the route ends 45 m down the runway
    }

    /// <summary>The traffic has gone by our entry (or left the runway): nothing of it is still to come past us.</summary>
    bool PassedEntry(Aircraft o, RunwayEnd e, float ours) => e.AlongFromStart(o.Pos) > ours + o.Type.LengthM * 0.5f + 30;

    void AddConditional(Aircraft ac, List<Cmd> c)
    {
        var e = ac.Rwy;
        if (Lvp || e == null) return;
        float ours = EntryAlong(ac);
        if (float.IsNaN(ours)) return;
        var dep = Traffic.Where(o => o != ac && o.Rwy == e && !o.IsArrival &&
                                     (o.Phase == Phase.TakeoffRoll && !o.Aborting && !PassedEntry(o, e, ours) || o.Phase == Phase.LinedUp ||
                                      o.Phase == Phase.TaxiOut && (o.TakeoffClr || o.LineUpClr)))
                         .OrderBy(o => o.Phase == Phase.TakeoffRoll ? 0 : o.Phase == Phase.LinedUp ? 1 : 2).FirstOrDefault();
        var arr = Traffic.Where(o => o.Rwy == e && (o.Phase == Phase.Landing && !PassedEntry(o, e, ours) || o.Phase == Phase.Final && o.Dist < 6 * Geo.Nm))
                         .OrderBy(o => o.Phase == Phase.Landing ? -1e9f : o.Dist).FirstOrDefault();
        if (dep != null) c.Add(new Cmd($"Line-up hinter startender {dep.Type.Icao} ({dep.Callsign})", "J", () => ConditionalLineUp(ac, dep)));
        if (arr != null) c.Add(new Cmd($"Line-up hinter landender {arr.Type.Icao} ({arr.Callsign})", dep == null ? "J" : "", () => ConditionalLineUp(ac, arr)));
    }

    void ConditionalLineUp(Aircraft ac, Aircraft behind)
    {
        var h = NextHold(ac);
        if (h == null || !h.LineUp || ac.Rwy == null) return;
        ac.LineUpBehind = behind;
        h.Requested = true;   // no "ready for departure" call any more at this hold
        ac.ClearRequest();
        var e = ac.Rwy;
        bool landing = behind.IsArrival;
        string where = landing ? behind.Phase == Phase.Landing ? "" : behind.Dist < 4 * Geo.Nm ? " on short final" : " on final" : "";
        string what = landing ? "landing" : "departing";
        Atc(ac, $"behind {what} {behind.Type.Icao}{where}, runway {e.Ident}, line up and wait behind",
                $"behind {what} {behind.Type.Name}{where}, {e.Spoken}, line up and wait behind");
        Readback(ac, $"Behind {what} {behind.Type.Icao}, lining up runway {e.Ident} behind", $"Behind the {what} {behind.Type.Name}, line up and wait behind, {e.Spoken}");
    }

    void CancelConditional(Aircraft ac)
    {
        ac.LineUpBehind = null;
        Atc(ac, "hold short, cancel line-up clearance", "hold short, cancel line up");
        Readback(ac, "Holding short", "Holding short");
        if (NextHold(ac) is { LineUp: true } h) h.Requested = false;   // calls ready again at the holding point
    }

    /// <summary>Each step while a conditional line-up is pending: line up once the traffic has passed, drop it if it will not.</summary>
    void UpdateConditional(Aircraft ac)
    {
        var o = ac.LineUpBehind!;
        var e = ac.Rwy;
        var h = NextHold(ac);
        if (e == null || h == null || !h.LineUp || ac.LineUpClr || ac.TakeoffClr) { ac.LineUpBehind = null; return; }
        float ours = EntryAlong(ac);
        bool met, lost;
        if (o.IsArrival)
        {
            lost = o.Phase == Phase.GoAround || o.Rwy != e && o.Phase is Phase.Final or Phase.Landing;
            met = !lost && (o.Phase is not (Phase.Final or Phase.Landing) || o.Phase == Phase.Landing && PassedEntry(o, e, ours));
        }
        else
        {
            lost = o.Rwy != e || o.Aborting || o.Phase is Phase.ReadyTaxi or Phase.AtStand or Phase.Pushback;
            met = !lost && (o.Phase is Phase.Airborne or Phase.GoAround or Phase.Gone || o.Phase == Phase.TakeoffRoll && PassedEntry(o, e, ours));
        }
        if (lost)
        {
            // the condition will not come true (go-around, aborted take-off, other runway): hold short and call again
            ac.LineUpBehind = null;
            h.Requested = true;
            Pilot(ac, $"{Station}, {ac.Callsign}, holding short runway {e.Ident}, {o.Callsign} {(o.Phase == Phase.GoAround ? "went around" : "did not depart")}, ready for departure",
                $"{Station}, {ac.Spoken}, holding short, ready for departure, {e.Spoken}", 0.8);
            ac.Ask(Req.Departure, T);
            return;
        }
        if (!met) return;
        ac.LineUpBehind = null;
        h.Cleared = true;
        ac.LineUpClr = true;
        CheckLineUp(ac, o);
    }

    /// <summary>Penalties for a line-up onto a runway that is not free (<paramref name="behind"/>: the traffic it was told to follow).</summary>
    void CheckLineUp(Aircraft ac, Aircraft? behind)
    {
        var r = ac.Rwy!.Rwy;
        var arr = ArrivalWithin(r, Lvp ? 2f : 1.0f, behind);
        var other = RunwayAssigned(r, ac);
        if (other == behind) other = null;
        var through = RollingThrough(ac);
        if (CheckOf(r) is { Active: true }) Penalty(40, $"Line-up auf {r.Name} während der Pistenkontrolle", ac, "Line-up auf belegte Piste");
        else if (through != null) Penalty(40, $"Line-up vor {through.Callsign} im Startlauf", ac, "Line-up vor startendem Verkehr");
        else if (other != null && other.Phase != Phase.TakeoffRoll) Penalty(40, $"Piste bereits an {other.Callsign} vergeben (Line-up)", ac, "Line-up auf belegte Piste");
        else if (arr != null) Penalty(20, $"Line-up obwohl {arr.Callsign} unter {(Lvp ? 2 : 1)} NM ist", ac, "Line-up vor Anflug");
    }
}
