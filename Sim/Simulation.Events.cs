namespace TowerSim;

public enum Emergency { None, Pan, Mayday }

/// <summary>
/// Special events: now and then an arrival declares an emergency. PAN PAN (medical) wants priority; MAYDAY (engine failure)
/// stops on the runway after landing until the fire services are done, which closes that runway for a few minutes.
/// </summary>
public sealed partial class Simulation
{
    public bool EventsEnabled;   // the game switches it on (world map option); off for selftests so matrices stay comparable
    double _nextEvent = -1;

    /// <summary>Called for every new arrival; turns roughly one arrival every 30–60 minutes into an emergency.</summary>
    void MaybeEmergency(Aircraft ac)
    {
        if (!EventsEnabled || ac.Emergency != Emergency.None) return;
        if (_nextEvent < 0) _nextEvent = T + 600 + Rng.Next(0, 900);   // first one after 10–25 minutes
        if (T < _nextEvent) return;
        _nextEvent = T + 1800 + Rng.Next(0, 1800);
        ac.Emergency = Rng.NextDouble() < 0.5 ? Emergency.Pan : Emergency.Mayday;
        var end = ac.Rwy!;
        if (ac.Emergency == Emergency.Pan)
            Pilot(ac, $"PAN PAN, PAN PAN, PAN PAN, {Station}, {ac.Callsign}, medical emergency on board, request priority landing runway {end.Ident} and ambulance at the stand",
                $"Pan pan, pan pan, pan pan, {Station}, {ac.Spoken}, medical emergency on board, request priority landing and ambulance", 1.5);
        else
            Pilot(ac, $"MAYDAY, MAYDAY, MAYDAY, {Station}, {ac.Callsign}, engine failure, continuing ILS {end.Ident}, will stop on the runway, request fire services",
                $"Mayday, mayday, mayday, {Station}, {ac.Spoken}, engine failure, continuing approach, will stop on the runway, request fire services", 1.5);
        Sys(ac.Emergency == Emergency.Pan
            ? $"NOTFALL: {ac.Callsign} meldet einen medizinischen Notfall – Vorrang bei der Landung."
            : $"NOTFALL: {ac.Callsign} meldet Triebwerksausfall – bleibt nach der Landung auf {end.Ident} stehen, Feuerwehr rückt aus.", MsgKind.Warning);
    }

    /// <summary>MAYDAY rollout: stop on the runway for the fire services, then report ready to vacate.</summary>
    void UpdateEmergencyRollout(Aircraft ac)
    {
        if (ac.Emergency != Emergency.Mayday) return;
        if (!ac.EmergencyStopped && ac.Speed < 18)
        {
            ac.EmergencyStopped = true;
            ac.StopUntil = T + 150 + Rng.Next(0, 120);
            Pilot(ac, $"{ac.Callsign}, stopping on runway {ac.Rwy!.Ident}, fire services in attendance",
                $"{ac.Spoken}, stopping on the runway, awaiting fire services", 0.6);
        }
        else if (ac.EmergencyStopped && ac.StopUntil > 0 && T >= ac.StopUntil)
        {
            ac.StopUntil = -1;
            Pilot(ac, $"{ac.Callsign}, fire services checked, no fire, ready to vacate",
                $"{ac.Spoken}, fire services have checked, ready to vacate", 0.6);
        }
    }

    /// <summary>The runway is closed for the fire services of a MAYDAY aircraft; returns it and the seconds left.</summary>
    public (Aircraft ac, double left)? RunwayClosedBy(Runway r)
    {
        foreach (var a in Traffic)
            if (a.Emergency == Emergency.Mayday && a.EmergencyStopped && a.StopUntil > T && a.Rwy?.Rwy == r) return (a, a.StopUntil - T);
        return null;
    }
}
