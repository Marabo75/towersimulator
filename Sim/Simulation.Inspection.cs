using System.Numerics;

namespace TowerSim;

/// <summary>A runway inspection: requested after a bird strike or a debris report, driven by the vehicle "RUNWAY 1".</summary>
public sealed class RunwayCheck
{
    public Runway Rwy = null!;
    public string Reason = "";
    public double RequestedAt;
    /// <summary>The vehicle is on the runway (until then the inspection waits for the runway to be free).</summary>
    public bool Active;
    public float Along;
    public Aircraft Vehicle = null!;
    public const float Speed = 16;   // m/s, about 60 km/h
    public double SecondsLeft => Active ? Math.Max(0, (Rwy.Length - Along) / Speed) : Rwy.Length / Speed;
}

/// <summary>
/// Runway events (world map option "Notfälle", like the emergencies): a departure reports a bird strike right after
/// lift-off and returns (PAN PAN), or a landing aircraft reports debris. Either way the runway must be inspected: the
/// vehicle enters as soon as the runway is free, drives its full length and reports it clear again. Meanwhile the
/// runway counts as occupied and new arrivals are sent to other runways.
/// </summary>
public sealed partial class Simulation
{
    public readonly List<RunwayCheck> Checks = new();
    double _nextRwyEvent = -1;
    int _armedEvent;   // 0 none, 1 bird strike (next departure), 2 debris (next landing)
    public static readonly AircraftType VehicleType = new("VEH", "Pistenkontrollfahrzeug", Wake.L, 2.0f, 5.0f, 0, 0, 0, 0, false);

    public RunwayCheck? CheckOf(Runway r) => Checks.FirstOrDefault(c => c.Rwy == r);

    /// <summary>Departure runways not under inspection (all of them if every one is).</summary>
    public IEnumerable<RunwayEnd> OpenDepEnds => Checks.Count == 0 || DepEnds.All(e => CheckOf(e.Rwy) != null) ? DepEnds : DepEnds.Where(e => CheckOf(e.Rwy) == null);

    /// <summary>No new arrivals for this runway: an inspection, or a MAYDAY that will stop on it (until it has vacated).</summary>
    public bool ArrivalsBlocked(Runway r) =>
        Checks.Any(c => c.Rwy == r) || Traffic.Any(a => a.Emergency == Emergency.Mayday && a.Rwy?.Rwy == r && a.Phase is Phase.Final or Phase.Landing);

    /// <summary>An inspection is waiting for this runway: no new take-off or landing should be cleared.</summary>
    public bool InspectionPending(Runway r) => Checks.Any(c => c.Rwy == r && !c.Active);

    /// <summary>Test aid: the next departure (1) or landing (2) gets the event.</summary>
    public void ArmEvent(int kind) => _armedEvent = kind;

    void RunwayEventTick(float dt)
    {
        if (EventsEnabled)
        {
            if (_nextRwyEvent < 0) _nextRwyEvent = T + 1200 + Rng.Next(0, 1200);   // first one after 20–40 minutes
            if (_armedEvent == 0 && T >= _nextRwyEvent)
            {
                _armedEvent = Rng.Next(2) == 0 ? 1 : 2;
                _nextRwyEvent = T + 2700 + Rng.Next(0, 2700);   // then every 45–90 minutes
            }
        }
        UpdateInspections(dt);
    }

    /// <summary>Lift-off: the armed bird strike hits this departure.</summary>
    void MaybeBirdStrike(Aircraft ac)
    {
        if (_armedEvent != 1 || ac.Emergency != Emergency.None || ac.Rwy == null) return;
        _armedEvent = 0;
        var rwy = ac.Rwy.Rwy;
        ac.Emergency = Emergency.Pan;
        ac.IsArrival = true;
        ac.Handed = false;
        ac.OtherAirport = "";
        if (ac.Stand != null && ac.Stand.Occupant == ac) ac.Stand.Occupant = null;
        ac.Stand = null;
        ac.Phase = Phase.GoAround;   // climbs out, then approach brings it back (re-entry like a go-around)
        ac.ClearRequest();
        Pilot(ac, $"PAN PAN, PAN PAN, PAN PAN, {Station}, {ac.Callsign}, bird strike on departure, engines normal, request to return for landing",
            $"Pan pan, pan pan, pan pan, {Station}, {ac.Spoken}, bird strike on departure, request to return for landing", 1.5);
        Sys($"VOGELSCHLAG: {ac.Callsign} kehrt zur Landung zurück (PAN PAN).", MsgKind.Warning);
        RequestInspection(rwy, $"Vogelschlag {ac.Callsign}");
    }

    /// <summary>Runway vacated: the armed debris report comes from this landing.</summary>
    void MaybeDebris(Aircraft ac)
    {
        if (_armedEvent != 2 || ac.Rwy == null) return;
        _armedEvent = 0;
        Pilot(ac, $"{Station}, {ac.Callsign}, be advised, we saw debris on runway {ac.Rwy.Ident} during the landing roll",
            $"{Station}, {ac.Spoken}, be advised, debris on the runway during our landing roll", 2.5);
        RequestInspection(ac.Rwy.Rwy, $"Fremdkörper, gemeldet von {ac.Callsign}");
    }

    void RequestInspectionSilent(Runway r, string reason, double at)
    {
        var v = new Aircraft { Id = -1000 - Checks.Count, Callsign = "RUNWAY 1", Spoken = "Runway one", Type = VehicleType, Phase = Phase.TaxiOut, VoiceSeed = 4242 };
        Checks.Add(new RunwayCheck { Rwy = r, Reason = reason, RequestedAt = at, Vehicle = v });
    }

    public void RequestInspection(Runway r, string reason)
    {
        if (Checks.Any(c => c.Rwy == r)) return;
        RequestInspectionSilent(r, reason, T);
        // departures heading for it go to another departure runway, if there is one
        if (OpenDepEnds.Any(e => e.Rwy != r)) ReassignDepartures(e => e.Rwy == r, "due to runway inspection", "Pistenkontrolle");
        Sys($"Pistenkontrolle {r.Name} angefordert ({reason}) – Piste freihalten: keine Starts, Landungen nur noch bis das Fahrzeug auffährt.", MsgKind.Warning);
    }

    void UpdateInspections(float dt)
    {
        for (int i = Checks.Count - 1; i >= 0; i--)
        {
            var c = Checks[i];
            var e = c.Rwy.E1;
            if (!c.Active)
            {
                // the vehicle waits until nobody uses the runway and no arrival is close
                bool free = RunwayBlocker(c.Rwy, null) == null && RunwayAssigned(c.Rwy, null!) == null &&
                            !Traffic.Any(o => o.Phase == Phase.Final && o.Rwy?.Rwy == c.Rwy);   // the arrivals already on final land first
                if (!free) continue;
                c.Active = true; c.Along = 0;
                c.Vehicle.Pos = e.Start; c.Vehicle.Heading = e.Heading;
                Log.Add(new RadioMsg { Time = T, From = "RUNWAY 1", Text = $"{Station}, Runway 1, entering runway {c.Rwy.Name} for inspection", Speech = $"{Station}, runway one, entering the runway for inspection", Kind = MsgKind.Pilot });
                Voice.Say($"{Station}, runway one, entering the runway for inspection", Voice.PilotVoice(7), 2, atc: false, seed: 4242, station: "RUNWAY 1");
                Sys($"Pistenkontrolle: RUNWAY 1 auf {c.Rwy.Name} – Piste gesperrt.", MsgKind.Warning);
                continue;
            }
            c.Along += RunwayCheck.Speed * dt;
            c.Vehicle.Pos = e.Start + e.Dir * MathF.Min(c.Along, c.Rwy.Length);
            c.Vehicle.Speed = RunwayCheck.Speed;
            if (c.Along < c.Rwy.Length) continue;
            Checks.RemoveAt(i);
            Log.Add(new RadioMsg { Time = T, From = "RUNWAY 1", Text = $"{Station}, Runway 1, inspection runway {c.Rwy.Name} complete, nothing found, runway vacated", Speech = $"{Station}, runway one, inspection complete, nothing found, runway vacated", Kind = MsgKind.Pilot });
            Voice.Say($"{Station}, runway one, inspection complete, nothing found, runway vacated", Voice.PilotVoice(7), 2, atc: false, seed: 4242, station: "RUNWAY 1");
            Sys($"Piste {c.Rwy.Name} nach der Kontrolle wieder frei.", MsgKind.Good);
            Bonus(10, "Pistenkontrolle abgewickelt");
        }
    }
}
