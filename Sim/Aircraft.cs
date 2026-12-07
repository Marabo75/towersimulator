using System.Numerics;

namespace TowerSim;

public enum Phase
{
    Final, Landing, Vacated, TaxiIn, Parked,
    AtStand, Pushback, ReadyTaxi, TaxiOut, LinedUp, TakeoffRoll, Airborne,
    GoAround, Gone
}

public enum Req { None, Landing, Pushback, Taxi, TaxiIn, Crossing, Departure }

public sealed class Aircraft
{
    public int Id;
    public string Callsign = "";
    public string Spoken = "";
    public Airline? Airline;
    public AircraftType Type = null!;
    public bool IsArrival;
    public string OtherAirport = "";
    public string Squawk = "";

    public Phase Phase;
    public Vector2 Pos;
    public float Heading, Speed, Alt;   // Alt: feet above airport
    public RunwayEnd? Rwy;
    public Stand? Stand;

    public GroundRoute? Route;
    public float S;
    public bool Reverse;
    public int AtNode = -1, BehindNode = -1;
    public bool HoldPos;
    public List<int> Via = new();

    public bool LandClr, LineUpClr, TakeoffClr, TaxiInClr, Vacated;
    public string? ExitReq;
    public RunwayExit? Exit;
    public float Dist;       // final: distance to threshold (m), negative after crossing it
    public float TdDist;

    public Req Request;
    public double RequestTime;
    public bool Standby;
    public double NextWaitPenalty;
    public double Timer;
    public bool Reminded, Handed, Collided, Aborting;
    public double TurnaroundAt, SpawnTime, LinedUpAt;
    public int VoiceSeed;
    public float RollStartAlong;
    public Aircraft? Blocker, FlowWaitFor;
    public double BlockedSince = -1;
    public bool BlockReported;
    public double LastReroute = -1e9, LastExitCheck = -1e9;
    public bool Returning;     // pushback reversed: being pulled forward back onto the stand
    public int AutoReroutes;   // automatic detours / turn-arounds so far (capped, then the controller has to help)
    /// <summary>Expected taxi route after the pushback – announced to the head-on avoidance before the clearance exists.</summary>
    public GroundRoute? PlannedOut;
    /// <summary>Taxi route planned by the controller during the pushback; issued when the push is complete.</summary>
    public bool TaxiPlanned;
    public RunwayEnd? PlanEnd;
    public int PlanEntry = -1;
    /// <summary>Conditional line-up: lines up as soon as this aircraft (landing or departing on our runway) has passed.</summary>
    public Aircraft? LineUpBehind;
    public Emergency Emergency;
    public bool EmergencyStopped;
    public double StopUntil;   // MAYDAY: standing on the runway for the fire services until then (-1 once released)
    /// <summary>Giving way in a side branch: wait at route position <see cref="GiveWayS"/> until this aircraft has passed.</summary>
    public Aircraft? GiveWayFor;
    public float GiveWayS;
    public double GiveWaySince;

    public bool IsGround => Phase is not (Phase.Final or Phase.Airborne or Phase.GoAround or Phase.Gone);
    public bool Airborne => !IsGround;
    public float SpeedKt => Speed / Geo.Kt;
    public bool Moving => Speed > 0.3f;
    public string AirlineName => Airline?.Name ?? "Allgemeine Luftfahrt";

    public void Ask(Req r, double now)
    {
        Request = r; RequestTime = now; Standby = false; NextWaitPenalty = now + 120;
    }

    public void ClearRequest() { Request = Req.None; Standby = false; }
}

public sealed record Cmd(string Label, string Key, Action Run, bool Primary = false, bool Danger = false);
