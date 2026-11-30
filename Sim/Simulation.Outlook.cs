using System.Numerics;

namespace TowerSim;

/// <summary>Departure planning aids for the controller: when can a departure go, and in which order is each runway's queue.</summary>
public sealed partial class Simulation
{
    /// <summary>Line-up and roll take about this long after the clearance at the holding point.</summary>
    const double LineUpSeconds = 45;

    /// <summary>
    /// Seconds until <paramref name="ac"/> can be cleared for take-off and the reason it has to wait ("" = now). Same rules
    /// the penalties use: departure / wake separation, runway occupied or given to someone else, landings on the same
    /// runway (they must have landed and vacated), and on a dependent runway the arrivals crossing the departure path.
    /// </summary>
    public (double wait, string why) TakeoffOutlook(Aircraft ac)
    {
        var e = ac.Rwy;
        if (e == null) return (0, "");
        var r = e.Rwy;
        double w = 0; string why = "";
        void Need(double s, string reason) { if (s > w + 0.5) { w = s; why = reason; } }

        if (DepartureSeparation(ac, out double since, out double need) && since < need)
            Need(need - since, ac.Type.Wake < Wake.H && need > 60 ? "Wirbelschleppe" : "Staffelung");
        if (RollingThrough(ac) is { } rt)
            Need(rt.Phase == Phase.TakeoffRoll ? 30 : 30, $"Startlauf {rt.Callsign} kommt durch");
        if (RunwayBlocker(r, ac) is { } b)
            Need(b.Phase switch { Phase.TakeoffRoll => 25, Phase.Landing => 45, _ => 30 }, $"Piste belegt ({b.Callsign})");
        else if (RunwayAssigned(r, ac) is { } asg)
            Need(asg.Phase == Phase.LinedUp ? 35 : 60, $"{asg.Callsign} zuerst");

        // the time we need on the runway before the next landing: line up (unless already lined up) and roll
        double occupy = ac.Phase == Phase.LinedUp ? 35 : LineUpSeconds + (ac.Route != null ? Math.Max(0, ac.Route.Length - ac.S) / 8.0 : 0);
        foreach (var o in Traffic.Where(o => o.Phase == Phase.Final && o.Rwy?.Rwy == r).OrderBy(o => o.Dist))
        {
            double eta = EtaSeconds(o);
            if (eta < w + occupy + 20) Need(eta + 45, $"Landung {o.Callsign}");   // after it has landed and vacated
        }
        // after a runway change: the last arrivals of the old direction land first
        foreach (var o in Traffic.Where(o => o.Phase == Phase.Final && o.Rwy != null && o.Rwy.Rwy != r && MathF.Abs(Geo.AngleDiff(o.Rwy.Heading, e.Heading)) > 150))
            Need(EtaSeconds(o) + 20, $"Gegenanflug {o.Callsign}");
        // dependent runway: wait until the crossing arrivals have passed over the departure path
        foreach (var (o, t) in CrossingArrivals(e))
            if (t > -15 && t < w + occupy + 10) Need(t + 15, $"Anflug {o.Callsign} kreuzt");
        return (w, why);
    }

    /// <summary>Arrivals whose final cuts the departure path of <paramref name="e"/>, with their seconds to the crossing point.</summary>
    IEnumerable<(Aircraft ac, float t)> CrossingArrivals(RunwayEnd e)
    {
        var path = DepPath(e);
        foreach (var x in ArrEnds)
        {
            if (x.Rwy == e.Rwy) continue;
            if (!Geo.SegIntersect(path.a, path.b, x.Threshold - x.Dir * FinalLen, x.Threshold, out var at, out _, out _)) continue;
            float dx = Vector2.Distance(at, x.Threshold);
            foreach (var o in Traffic)
                if (o.Phase == Phase.Final && o.Rwy == x) yield return (o, (o.Dist - dx) / MathF.Max(o.Speed, 50));
        }
    }

    /// <summary>
    /// Departure queue of a runway in take-off order (lined up first, then by the taxi distance left), each with the
    /// estimated seconds until it can go: its own outlook, but never earlier than the one ahead plus the separation.
    /// Only aircraft close to the runway (less than 600 m to go) or already asking for take-off are listed.
    /// </summary>
    public List<(Aircraft ac, double at, string why)> DepartureQueue(RunwayEnd e)
    {
        var q = Traffic.Where(a => !a.IsArrival && a.Rwy == e &&
                                   (a.Phase == Phase.LinedUp || (a.Phase == Phase.TaxiOut && (a.Request == Req.Departure || a.TakeoffClr || a.LineUpClr ||
                                    (a.Route != null && a.Route.Length - a.S < 600)))))
                       .OrderBy(a => a.Phase == Phase.LinedUp ? 0 : 1)
                       .ThenBy(a => a.Route != null ? a.Route.Length - a.S : 0)
                       .ToList();
        var res = new List<(Aircraft, double, string)>();
        double prev = -1; Wake prevWake = Wake.L;
        foreach (var a in q)
        {
            var (w, why) = TakeoffOutlook(a);
            if (prev >= 0)
            {
                double sep = prevWake == Wake.J && a.Type.Wake < Wake.J ? (a.Type.Wake == Wake.H ? 120 : 180)
                           : prevWake == Wake.H && a.Type.Wake < Wake.H ? 120 : 60;
                if (prev + sep > w) { w = prev + sep; why = "Reihenfolge"; }
            }
            res.Add((a, w, why));
            prev = w; prevWake = a.Type.Wake;
        }
        return res;
    }
}
