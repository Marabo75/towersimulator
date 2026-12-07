using System.Numerics;
using System.Text.Json;

namespace TowerSim;

/// <summary>
/// Saved shift: the complete simulation state as JSON. Layout objects (runways, stands, nodes, exits) are stored by name or
/// index; the layout itself is rebuilt from the OSM cache and checked against a fingerprint.
/// </summary>
public sealed class SaveGame
{
    public int Format = 1;
    public bool Auto;   // rolling autosave (one per airport)
    public string GameVersion = "";
    public DateTime SavedAt;
    public string Airport = "", AirportName = "";
    public int Nodes, Edges, StandCount;
    public int Density;

    public double T;
    public DateTime StartUtc;
    public int Score, Landings, Departures, GoArounds, Incidents;
    public string Station = "", DepFreq = "", AppFreq = "";
    public char Atis;
    public float ArrPerHour, DepPerHour;
    public double NextArr, NextDep;
    public int NextId;
    public List<string> UsedCallsigns = new();
    public WxDto Wx = new();
    public Dictionary<string, RunwayUse> RunwayUse = new();
    public Dictionary<string, double[]> LastTakeoff = new();   // runway name -> [t, wake]
    public List<AcDto> Aircraft = new();
    public List<double[]> Reentry = new();                     // [t, aircraft id]
    public List<MsgDto> Log = new(), Pending = new();
    public Dictionary<int, int> StandOccupant = new();          // stand index -> aircraft id
    public List<float[]> Splits = new();                        // runtime edge splits: [edge, x, y]
    public ShiftStats Stats = new();
    public bool EventsEnabled; public double NextEvent = -1;
    public bool WeatherChanges; public float[] Wind = Array.Empty<float>(); public double NextTrend; public bool Front; public string WindTrend = ""; public int RunwayChanges; public float[] Sky = Array.Empty<float>();
    public List<CheckDto> Checks = new(); public double NextRwyEvent = -1; public int ArmedEvent;
    public bool DailyPattern;
    public sealed class CheckDto { public string Rwy = "", Reason = ""; public double RequestedAt; public bool Active; public float Along, X, Y; }

    public sealed class WxDto
    {
        public int Dir, Spd, Gust, Qnh; public bool Variable, Live; public string Visibility = "", Raw = ""; public float TempC;
    }

    public sealed class MsgDto
    {
        public double Time; public string From = "", Text = "", Speech = ""; public MsgKind Kind; public int Ac = -1; public string? Voice;
    }

    public sealed class HoldDto { public float S; public string Rwy = ""; public bool LineUp, Cleared, Requested; }

    public sealed class RouteDto
    {
        public float[] Pts = Array.Empty<float>();
        public List<int> NodeIds = new();
        public float[] Cum = Array.Empty<float>(), SegCap = Array.Empty<float>(), VertexLimit = Array.Empty<float>();
        public bool[] SegRunway = Array.Empty<bool>();
        public List<HoldDto> Holds = new();
        public string Via = "";
        public int EndNode = -1, EndPrev = -1, StartPrev = -1;
    }

    public sealed class AcDto
    {
        public int Id; public string Callsign = "", Spoken = "", Airline = "", Type = "", OtherAirport = "", Squawk = "";
        public bool IsArrival; public Phase Phase; public float X, Y, Heading, Speed, Alt;
        public string Rwy = ""; public int Stand = -1;
        public RouteDto? Route, PlannedOut; public float S; public bool Reverse; public int AtNode, BehindNode; public bool HoldPos;
        public List<int> Via = new();
        public bool LandClr, LineUpClr, TakeoffClr, TaxiInClr, Vacated; public string? ExitReq; public string ExitRwy = ""; public int ExitIdx = -1;
        public float Dist, TdDist; public Req Request; public double RequestTime; public bool Standby; public double NextWaitPenalty, Timer;
        public bool Reminded, Handed, Collided, Aborting; public double TurnaroundAt, SpawnTime, LinedUpAt; public int VoiceSeed; public float RollStartAlong;
        public int Blocker = -1, FlowWaitFor = -1, GiveWayFor = -1, LineUpBehind = -1; public double BlockedSince; public bool BlockReported;
        public double LastReroute, LastExitCheck; public bool Returning; public int AutoReroutes; public float GiveWayS; public double GiveWaySince;
        public Emergency Emergency; public bool EmergencyStopped; public double StopUntil;
        public bool TaxiPlanned; public string PlanEnd = ""; public int PlanEntry = -1;
    }

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = false };

    public static string Folder => Path.Combine(DataStore.Root, "saves");

    public void Write(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, true);
    }

    public static string ToJson(SaveGame g) => JsonSerializer.Serialize(g, Json);

    public static SaveGame Read(string path) => JsonSerializer.Deserialize<SaveGame>(File.ReadAllText(path), Json) ?? throw new InvalidDataException("Leerer Spielstand");

    /// <summary>Saved shifts, newest first (only the header fields are needed for the list, but the files are small).</summary>
    public static List<(string path, SaveGame head)> List()
    {
        var res = new List<(string, SaveGame)>();
        if (!Directory.Exists(Folder)) return res;
        foreach (var f in Directory.GetFiles(Folder, "*.json"))
        {
            try { res.Add((f, Read(f))); } catch { /* unreadable – skip */ }
        }
        return res.OrderByDescending(x => x.Item2.SavedAt).ToList();
    }

    /// <summary>The freshly built layout is the one the shift was saved on (before its runtime splits are replayed).</summary>
    public static bool LayoutMatches(SaveGame g, AirportLayout L) =>
        g.Nodes - g.Splits.Count == L.Nodes.Count && g.Edges - g.Splits.Count == L.Edges.Count && g.StandCount == L.Stands.Count;
}

public sealed partial class Simulation
{
    public SaveGame ToSave(Density density)
    {
        var g = new SaveGame
        {
            GameVersion = Ui.Version, SavedAt = DateTime.Now, Airport = Apt.Code, AirportName = Apt.Name,
            Nodes = L.Nodes.Count, Edges = L.Edges.Count, StandCount = L.Stands.Count, Density = (int)density,
            T = T, StartUtc = StartUtc, Score = Score, Landings = Landings, Departures = Departures, GoArounds = GoArounds, Incidents = Incidents,
            Station = Station, DepFreq = DepFreq, AppFreq = AppFreq, Atis = Atis, ArrPerHour = ArrPerHour, DepPerHour = DepPerHour,
            NextArr = _nextArr, NextDep = _nextDep, NextId = _nextId, UsedCallsigns = _usedCallsigns.ToList(),
            Wx = new SaveGame.WxDto { Dir = Wx.Dir, Spd = Wx.Spd, Gust = Wx.Gust, Qnh = Wx.Qnh, Variable = Wx.Variable, Live = Wx.Live, Visibility = Wx.Visibility, Raw = Wx.Raw, TempC = Wx.TempC },
        };
        g.Stats = Stats; g.EventsEnabled = EventsEnabled; g.NextEvent = _nextEvent;
        g.WeatherChanges = WeatherChanges; g.NextTrend = _nextTrend; g.Front = _front; g.WindTrend = WindTrend; g.RunwayChanges = RunwayChanges;
        g.NextRwyEvent = _nextRwyEvent; g.ArmedEvent = _armedEvent;
        g.DailyPattern = DailyPattern;
        foreach (var c in Checks) g.Checks.Add(new SaveGame.CheckDto { Rwy = c.Rwy.Name, Reason = c.Reason, RequestedAt = c.RequestedAt, Active = c.Active, Along = c.Along, X = c.Vehicle.Pos.X, Y = c.Vehicle.Pos.Y });
        if (!float.IsNaN(_wDir)) g.Wind = new[] { _wDir, _wSpd, _tDir, _tSpd, _rDir, _rSpd, _pubDir, _pubSpd, (float)Math.Min(T - _pubT, 1e6) };
        if (!float.IsNaN(_vis)) g.Sky = new[] { _vis, _visT, _ceil, _ceilT, _rVis, _rCeil, (float)Math.Max(-1, _fogEnd - T), _pubVis, _pubCeil, _rain ? 1 : 0 };
        foreach (var (ei, p) in L.Splits) g.Splits.Add(new[] { ei, p.X, p.Y });
        foreach (var e in L.AllEnds) g.RunwayUse[e.Ident] = e.Use;
        foreach (var (r, v) in _lastTakeoff) g.LastTakeoff[r.Name] = new[] { v.t, (double)(int)v.w };
        var all = Traffic.Concat(_reentry.Select(x => x.ac)).Distinct().ToList();
        foreach (var a in all) g.Aircraft.Add(ToDto(a));
        foreach (var (t, ac) in _reentry) g.Reentry.Add(new[] { t, ac.Id });
        foreach (var m in Log.TakeLast(200)) g.Log.Add(ToDto(m));
        foreach (var m in _pending) g.Pending.Add(ToDto(m));
        for (int i = 0; i < L.Stands.Count; i++) if (L.Stands[i].Occupant is { } o && all.Contains(o)) g.StandOccupant[i] = o.Id;
        var ids = all.Select(a => a.Id).ToHashSet();
        foreach (var m in g.Log.Concat(g.Pending)) if (!ids.Contains(m.Ac)) m.Ac = -1;   // aircraft that have left
        return g;
    }

    static SaveGame.MsgDto ToDto(RadioMsg m) => new() { Time = m.Time, From = m.From, Text = m.Text, Speech = m.Speech, Kind = m.Kind, Ac = m.Ac?.Id ?? -1, Voice = m.Voice };

    static SaveGame.RouteDto? ToDto(GroundRoute? r) => r == null ? null : new()
    {
        Pts = r.Pts.SelectMany(p => new[] { p.X, p.Y }).ToArray(), NodeIds = r.NodeIds.ToList(), Cum = r.Cum, SegCap = r.SegCap, VertexLimit = r.VertexLimit,
        SegRunway = r.SegRunway, Via = r.Via, EndNode = r.EndNode, EndPrev = r.EndPrev, StartPrev = r.StartPrev,
        Holds = r.Holds.Select(h => new SaveGame.HoldDto { S = h.S, Rwy = h.Rwy.Name, LineUp = h.LineUp, Cleared = h.Cleared, Requested = h.Requested }).ToList(),
    };

    SaveGame.AcDto ToDto(Aircraft a)
    {
        var d = new SaveGame.AcDto
        {
            Id = a.Id, Callsign = a.Callsign, Spoken = a.Spoken, Airline = a.Airline?.Icao ?? "", Type = a.Type.Icao, OtherAirport = a.OtherAirport, Squawk = a.Squawk,
            IsArrival = a.IsArrival, Phase = a.Phase, X = a.Pos.X, Y = a.Pos.Y, Heading = a.Heading, Speed = a.Speed, Alt = a.Alt,
            Rwy = a.Rwy?.Ident ?? "", Stand = a.Stand != null ? L.Stands.IndexOf(a.Stand) : -1,
            Route = ToDto(a.Route), PlannedOut = ToDto(a.PlannedOut), S = a.S, Reverse = a.Reverse, AtNode = a.AtNode, BehindNode = a.BehindNode, HoldPos = a.HoldPos,
            Via = a.Via.ToList(), LandClr = a.LandClr, LineUpClr = a.LineUpClr, TakeoffClr = a.TakeoffClr, TaxiInClr = a.TaxiInClr, Vacated = a.Vacated, ExitReq = a.ExitReq,
            Dist = a.Dist, TdDist = a.TdDist, Request = a.Request, RequestTime = a.RequestTime, Standby = a.Standby, NextWaitPenalty = a.NextWaitPenalty, Timer = a.Timer,
            Reminded = a.Reminded, Handed = a.Handed, Collided = a.Collided, Aborting = a.Aborting, TurnaroundAt = a.TurnaroundAt, SpawnTime = a.SpawnTime, LinedUpAt = a.LinedUpAt,
            VoiceSeed = a.VoiceSeed, RollStartAlong = a.RollStartAlong, Blocker = a.Blocker?.Id ?? -1, FlowWaitFor = a.FlowWaitFor?.Id ?? -1, GiveWayFor = a.GiveWayFor?.Id ?? -1, LineUpBehind = a.LineUpBehind?.Id ?? -1,
            BlockedSince = a.BlockedSince, BlockReported = a.BlockReported, LastReroute = a.LastReroute, LastExitCheck = a.LastExitCheck, Returning = a.Returning,
            AutoReroutes = a.AutoReroutes, GiveWayS = a.GiveWayS, GiveWaySince = a.GiveWaySince,
            Emergency = a.Emergency, EmergencyStopped = a.EmergencyStopped, StopUntil = a.StopUntil,
            TaxiPlanned = a.TaxiPlanned, PlanEnd = a.PlanEnd?.Ident ?? "", PlanEntry = a.PlanEntry,
        };
        if (a.Exit != null)
            foreach (var r in L.Runways)
            {
                int i = r.Exits.IndexOf(a.Exit);
                if (i >= 0) { d.ExitRwy = r.Name; d.ExitIdx = i; break; }
            }
        return d;
    }

    /// <summary>Restores a saved shift onto a freshly built layout (see <see cref="SaveGame.LayoutMatches"/>).</summary>
    public Simulation(AirportLayout layout, AirportDatabase db, VoiceOutput voice, SaveGame g)
    {
        Rng = new Random();
        L = layout; Apt = layout.Info; Db = db; Voice = voice;
        foreach (var s in g.Splits) L.SplitEdge((int)s[0], new Vector2(s[1], s[2]));
        L.Splits.Clear(); L.Splits.AddRange(g.Splits.Select(s => ((int)s[0], new Vector2(s[1], s[2]))));
        L.RecordSplits = true;
        Wx = new Weather { Dir = g.Wx.Dir, Spd = g.Wx.Spd, Gust = g.Wx.Gust, Qnh = g.Wx.Qnh, Variable = g.Wx.Variable, Live = g.Wx.Live, Visibility = g.Wx.Visibility, Raw = g.Wx.Raw, TempC = g.Wx.TempC };
        Wx.ParseRaw();
        T = g.T; StartUtc = g.StartUtc; Score = g.Score; Landings = g.Landings; Departures = g.Departures; GoArounds = g.GoArounds; Incidents = g.Incidents;
        Station = g.Station; DepFreq = g.DepFreq; AppFreq = g.AppFreq; Atis = g.Atis; ArrPerHour = g.ArrPerHour; DepPerHour = g.DepPerHour;
        _nextArr = g.NextArr; _nextDep = g.NextDep; _nextId = g.NextId;
        Stats = g.Stats ?? new ShiftStats(); EventsEnabled = g.EventsEnabled; _nextEvent = g.NextEvent;
        WeatherChanges = g.WeatherChanges; _nextTrend = g.NextTrend; _front = g.Front; WindTrend = g.WindTrend ?? ""; RunwayChanges = g.RunwayChanges;
        _nextRwyEvent = g.NextRwyEvent; _armedEvent = g.ArmedEvent;
        DailyPattern = g.DailyPattern;
        foreach (var cd in g.Checks ?? new())
            if (L.Runways.FirstOrDefault(x => x.Name == cd.Rwy) is { } crw)
            {
                RequestInspectionSilent(crw, cd.Reason, cd.RequestedAt);
                var ck = Checks[^1]; ck.Active = cd.Active; ck.Along = cd.Along; ck.Vehicle.Pos = new Vector2(cd.X, cd.Y); ck.Vehicle.Heading = crw.E1.Heading;
            }
        if (g.Wind is { Length: 9 } w) { _wDir = w[0]; _wSpd = w[1]; _tDir = w[2]; _tSpd = w[3]; _rDir = w[4]; _rSpd = w[5]; _pubDir = (int)w[6]; _pubSpd = (int)w[7]; _pubT = T - Math.Min(w[8], 1e6f); }
        if (g.Sky is { Length: 10 } k) { _vis = k[0]; _visT = k[1]; _ceil = k[2]; _ceilT = k[3]; _rVis = k[4]; _rCeil = k[5]; _fogEnd = k[6] < 0 ? -1 : T + k[6]; _pubVis = (int)k[7]; _pubCeil = (int)k[8]; _rain = k[9] > 0; }
        foreach (var c in g.UsedCallsigns) _usedCallsigns.Add(c);
        foreach (var e in L.AllEnds) e.Use = g.RunwayUse.GetValueOrDefault(e.Ident, RunwayUse.Off);
        foreach (var (name, v) in g.LastTakeoff)
            if (L.Runways.FirstOrDefault(r => r.Name == name) is { } rw) _lastTakeoff[rw] = (v[0], (Wake)(int)v[1]);

        RunwayEnd? End(string id) => id.Length == 0 ? null : L.AllEnds.FirstOrDefault(e => e.Ident == id);
        GroundRoute? Route(SaveGame.RouteDto? d)
        {
            if (d == null) return null;
            var r = new GroundRoute
            {
                NodeIds = d.NodeIds, Cum = d.Cum, SegCap = d.SegCap, VertexLimit = d.VertexLimit, SegRunway = d.SegRunway, Via = d.Via,
                EndNode = d.EndNode, EndPrev = d.EndPrev, StartPrev = d.StartPrev,
            };
            for (int i = 0; i + 1 < d.Pts.Length; i += 2) r.Pts.Add(new Vector2(d.Pts[i], d.Pts[i + 1]));
            foreach (var h in d.Holds)
                if (L.Runways.FirstOrDefault(x => x.Name == h.Rwy) is { } rw)
                    r.Holds.Add(new RouteHold { S = h.S, Rwy = rw, LineUp = h.LineUp, Cleared = h.Cleared, Requested = h.Requested });
            return r;
        }

        var byId = new Dictionary<int, Aircraft>();
        foreach (var d in g.Aircraft)
        {
            if (!AircraftDb.Types.TryGetValue(d.Type, out var type)) continue;
            var a = new Aircraft
            {
                Id = d.Id, Callsign = d.Callsign, Spoken = d.Spoken, Airline = AirlineDb.All.FirstOrDefault(x => x.Icao == d.Airline), Type = type,
                OtherAirport = d.OtherAirport, Squawk = d.Squawk, IsArrival = d.IsArrival, Phase = d.Phase, Pos = new Vector2(d.X, d.Y),
                Heading = d.Heading, Speed = d.Speed, Alt = d.Alt, Rwy = End(d.Rwy), Stand = d.Stand >= 0 && d.Stand < L.Stands.Count ? L.Stands[d.Stand] : null,
                Route = Route(d.Route), PlannedOut = Route(d.PlannedOut), S = d.S, Reverse = d.Reverse, AtNode = d.AtNode, BehindNode = d.BehindNode, HoldPos = d.HoldPos,
                Via = d.Via, LandClr = d.LandClr, LineUpClr = d.LineUpClr, TakeoffClr = d.TakeoffClr, TaxiInClr = d.TaxiInClr, Vacated = d.Vacated, ExitReq = d.ExitReq,
                Dist = d.Dist, TdDist = d.TdDist, Request = d.Request, RequestTime = d.RequestTime, Standby = d.Standby, NextWaitPenalty = d.NextWaitPenalty, Timer = d.Timer,
                Reminded = d.Reminded, Handed = d.Handed, Collided = d.Collided, Aborting = d.Aborting, TurnaroundAt = d.TurnaroundAt, SpawnTime = d.SpawnTime, LinedUpAt = d.LinedUpAt,
                VoiceSeed = d.VoiceSeed, RollStartAlong = d.RollStartAlong, BlockedSince = d.BlockedSince, BlockReported = d.BlockReported,
                LastReroute = d.LastReroute, LastExitCheck = d.LastExitCheck, Returning = d.Returning, AutoReroutes = d.AutoReroutes, GiveWayS = d.GiveWayS, GiveWaySince = d.GiveWaySince,
                Emergency = d.Emergency, EmergencyStopped = d.EmergencyStopped, StopUntil = d.StopUntil,
                TaxiPlanned = d.TaxiPlanned, PlanEnd = End(d.PlanEnd), PlanEntry = d.PlanEntry,
            };
            if (d.ExitIdx >= 0 && L.Runways.FirstOrDefault(r => r.Name == d.ExitRwy) is { } er && d.ExitIdx < er.Exits.Count) a.Exit = er.Exits[d.ExitIdx];
            byId[a.Id] = a;
        }
        foreach (var d in g.Aircraft)
        {
            if (!byId.TryGetValue(d.Id, out var a)) continue;
            a.Blocker = byId.GetValueOrDefault(d.Blocker);
            a.FlowWaitFor = byId.GetValueOrDefault(d.FlowWaitFor);
            a.GiveWayFor = byId.GetValueOrDefault(d.GiveWayFor);
            a.LineUpBehind = byId.GetValueOrDefault(d.LineUpBehind);
        }
        var reentry = g.Reentry.Select(x => (int)x[1]).ToHashSet();
        // keep the saved order (go-arounds re-enter Traffic later than their id suggests)
        foreach (var d in g.Aircraft) if (!reentry.Contains(d.Id) && byId.TryGetValue(d.Id, out var a)) Traffic.Add(a);
        foreach (var x in g.Reentry) if (byId.TryGetValue((int)x[1], out var a)) _reentry.Add((x[0], a));
        foreach (var (si, id) in g.StandOccupant) if (si < L.Stands.Count) L.Stands[si].Occupant = byId.GetValueOrDefault(id);
        RadioMsg Msg(SaveGame.MsgDto m) => new() { Time = m.Time, From = m.From, Text = m.Text, Speech = m.Speech, Kind = m.Kind, Ac = byId.GetValueOrDefault(m.Ac), Voice = m.Voice };
        foreach (var m in g.Log) Log.Add(Msg(m));
        foreach (var m in g.Pending) _pending.Add(Msg(m));
    }
}
