namespace TowerSim;

public enum Wake { L, M, H, J }

public enum EngineMount { Wing, Rear, WingProp, NoseProp, WingAndTail }

public sealed record AircraftType(
    string Icao, string Name, Wake Wake,
    float SpanM, float LengthM,
    float VappKt, float VrKt,
    float TakeoffAccel,   // m/s² mean acceleration during the take-off roll
    float ClimbFpm,       // initial climb rate
    bool Jet)
{
    public float Radius => 0.3f * MathF.Max(SpanM, LengthM);
    public string WakeLetter => Wake.ToString();
    public string Engine => Jet ? "Jet" : "Prop";
}

/// <summary>Real aircraft types with published dimensions and typical speeds.</summary>
public static class AircraftDb
{
    public static readonly Dictionary<string, AircraftType> Types = new List<AircraftType>
    {
        // Airbus narrowbody
        new("A319", "Airbus A319",          Wake.M, 35.8f, 33.8f, 131, 140, 2.0f, 2800, true),
        new("A320", "Airbus A320",          Wake.M, 35.8f, 37.6f, 136, 145, 1.9f, 2600, true),
        new("A321", "Airbus A321",          Wake.M, 35.8f, 44.5f, 142, 152, 1.8f, 2400, true),
        new("A20N", "Airbus A320neo",       Wake.M, 35.8f, 37.6f, 134, 143, 2.0f, 2800, true),
        new("A21N", "Airbus A321neo",       Wake.M, 35.8f, 44.5f, 140, 150, 1.9f, 2500, true),
        new("BCS1", "Airbus A220-100",      Wake.M, 35.1f, 35.0f, 125, 130, 2.1f, 3000, true),
        new("BCS3", "Airbus A220-300",      Wake.M, 35.1f, 38.7f, 130, 135, 2.0f, 2900, true),
        // Airbus widebody
        new("A332", "Airbus A330-200",      Wake.H, 60.3f, 58.8f, 137, 150, 1.7f, 2300, true),
        new("A333", "Airbus A330-300",      Wake.H, 60.3f, 63.7f, 140, 155, 1.6f, 2100, true),
        new("A339", "Airbus A330-900neo",   Wake.H, 64.0f, 63.7f, 138, 155, 1.6f, 2200, true),
        new("A359", "Airbus A350-900",      Wake.H, 64.8f, 66.8f, 140, 155, 1.7f, 2500, true),
        new("A35K", "Airbus A350-1000",     Wake.H, 64.8f, 73.8f, 145, 160, 1.6f, 2300, true),
        new("A388", "Airbus A380-800",      Wake.J, 79.8f, 72.7f, 138, 155, 1.4f, 1800, true),
        // Boeing narrowbody
        new("B738", "Boeing 737-800",       Wake.M, 35.8f, 39.5f, 145, 150, 1.9f, 2500, true),
        new("B739", "Boeing 737-900ER",     Wake.M, 35.8f, 42.1f, 150, 155, 1.8f, 2300, true),
        new("B38M", "Boeing 737 MAX 8",     Wake.M, 35.9f, 39.5f, 145, 150, 2.0f, 2700, true),
        new("B39M", "Boeing 737 MAX 9",     Wake.M, 35.9f, 42.2f, 148, 153, 1.9f, 2500, true),
        new("B752", "Boeing 757-200",       Wake.M, 38.0f, 47.3f, 137, 145, 2.1f, 3200, true),
        // Boeing widebody
        new("B763", "Boeing 767-300ER",     Wake.H, 47.6f, 54.9f, 140, 155, 1.7f, 2500, true),
        new("B744", "Boeing 747-400",       Wake.H, 64.4f, 70.7f, 155, 165, 1.5f, 1800, true),
        new("B748", "Boeing 747-8",         Wake.H, 68.4f, 76.3f, 155, 170, 1.5f, 1800, true),
        new("B772", "Boeing 777-200",       Wake.H, 60.9f, 63.7f, 140, 160, 1.6f, 2200, true),
        new("B77L", "Boeing 777F / -200LR", Wake.H, 64.8f, 63.7f, 150, 165, 1.5f, 2000, true),
        new("B77W", "Boeing 777-300ER",     Wake.H, 64.8f, 73.9f, 150, 170, 1.5f, 2000, true),
        new("B788", "Boeing 787-8",         Wake.H, 60.1f, 56.7f, 140, 155, 1.8f, 2500, true),
        new("B789", "Boeing 787-9",         Wake.H, 60.1f, 62.8f, 145, 160, 1.7f, 2400, true),
        new("B78X", "Boeing 787-10",        Wake.H, 60.1f, 68.3f, 150, 165, 1.6f, 2200, true),
        new("MD11", "McDonnell Douglas MD-11", Wake.H, 51.7f, 61.6f, 158, 170, 1.5f, 1900, true),
        // Regional
        new("E75L", "Embraer 175",          Wake.M, 26.0f, 31.7f, 125, 130, 2.1f, 2800, true),
        new("E190", "Embraer 190",          Wake.M, 28.7f, 36.2f, 128, 135, 2.0f, 2700, true),
        new("E195", "Embraer 195",          Wake.M, 28.7f, 38.7f, 132, 138, 1.9f, 2600, true),
        new("E295", "Embraer 195-E2",       Wake.M, 35.1f, 41.5f, 132, 138, 2.0f, 2700, true),
        new("CRJ9", "Bombardier CRJ900",    Wake.M, 24.9f, 36.4f, 135, 140, 2.0f, 2800, true),
        new("SU95", "Sukhoi Superjet 100",  Wake.M, 27.8f, 29.9f, 130, 135, 2.0f, 2700, true),
        new("DH8D", "De Havilland Dash 8-400", Wake.M, 28.4f, 32.8f, 115, 115, 2.1f, 1900, false),
        new("AT76", "ATR 72-600",           Wake.M, 27.1f, 27.2f, 110, 110, 1.9f, 1500, false),
        // Business / GA
        new("C56X", "Cessna Citation Excel", Wake.M, 17.2f, 15.8f, 115, 110, 2.3f, 3500, true),
        new("CL35", "Bombardier Challenger 350", Wake.M, 21.0f, 20.9f, 120, 120, 2.3f, 3500, true),
        new("GLF6", "Gulfstream G650",      Wake.M, 30.4f, 30.4f, 125, 125, 2.2f, 3500, true),
        new("PC12", "Pilatus PC-12",        Wake.L, 16.3f, 14.4f, 85, 80, 2.0f, 1500, false),
        new("C172", "Cessna 172",           Wake.L, 11.0f, 8.3f, 65, 55, 1.6f, 700, false),
        new("P28A", "Piper PA-28",          Wake.L, 10.7f, 7.3f, 65, 60, 1.6f, 650, false),
        // more types seen in live traffic (not in the simulated airline fleets)
        new("A318", "Airbus A318",          Wake.M, 34.1f, 31.4f, 125, 135, 2.1f, 3000, true),
        new("A19N", "Airbus A319neo",       Wake.M, 35.8f, 33.8f, 128, 138, 2.1f, 3000, true),
        new("A306", "Airbus A300-600",      Wake.H, 44.8f, 54.1f, 135, 150, 1.7f, 2200, true),
        new("A310", "Airbus A310",          Wake.H, 43.9f, 46.7f, 135, 150, 1.7f, 2300, true),
        new("A343", "Airbus A340-300",      Wake.H, 60.3f, 63.7f, 140, 155, 1.5f, 1800, true),
        new("A346", "Airbus A340-600",      Wake.H, 63.5f, 75.4f, 150, 165, 1.4f, 1700, true),
        new("B736", "Boeing 737-600",       Wake.M, 34.3f, 31.2f, 130, 140, 2.0f, 2800, true),
        new("B737", "Boeing 737-700",       Wake.M, 35.8f, 33.6f, 135, 145, 2.0f, 2800, true),
        new("B733", "Boeing 737-300",       Wake.M, 28.9f, 33.4f, 135, 145, 1.9f, 2400, true),
        new("B734", "Boeing 737-400",       Wake.M, 28.9f, 36.4f, 138, 148, 1.9f, 2300, true),
        new("B37M", "Boeing 737 MAX 7",     Wake.M, 35.9f, 35.6f, 140, 145, 2.1f, 2900, true),
        new("B3XM", "Boeing 737 MAX 10",    Wake.M, 35.9f, 43.8f, 150, 155, 1.8f, 2300, true),
        new("B753", "Boeing 757-300",       Wake.M, 38.0f, 54.4f, 142, 150, 1.9f, 2800, true),
        new("B762", "Boeing 767-200",       Wake.H, 47.6f, 48.5f, 135, 150, 1.8f, 2600, true),
        new("B764", "Boeing 767-400ER",     Wake.H, 51.9f, 61.4f, 145, 160, 1.6f, 2300, true),
        new("B712", "Boeing 717-200",       Wake.M, 28.4f, 37.8f, 135, 140, 2.0f, 2700, true),
        new("MD82", "McDonnell Douglas MD-82", Wake.M, 32.9f, 45.1f, 135, 145, 1.8f, 2300, true),
        new("MD83", "McDonnell Douglas MD-83", Wake.M, 32.9f, 45.1f, 135, 145, 1.8f, 2300, true),
        new("E170", "Embraer 170",          Wake.M, 26.0f, 29.9f, 125, 130, 2.1f, 2800, true),
        new("E290", "Embraer 190-E2",       Wake.M, 33.7f, 36.2f, 128, 135, 2.1f, 2800, true),
        new("E145", "Embraer ERJ-145",      Wake.M, 20.0f, 29.9f, 130, 135, 2.0f, 2600, true),
        new("E135", "Embraer ERJ-135",      Wake.M, 20.0f, 26.3f, 125, 130, 2.1f, 2700, true),
        new("CRJ2", "Bombardier CRJ200",    Wake.M, 21.2f, 26.8f, 140, 140, 2.0f, 2600, true),
        new("CRJ7", "Bombardier CRJ700",    Wake.M, 23.2f, 32.5f, 135, 140, 2.0f, 2700, true),
        new("CRJX", "Bombardier CRJ1000",   Wake.M, 26.2f, 39.1f, 138, 145, 1.9f, 2600, true),
        new("F100", "Fokker 100",           Wake.M, 28.1f, 35.5f, 130, 135, 1.9f, 2400, true),
        new("F70",  "Fokker 70",            Wake.M, 28.1f, 30.9f, 125, 130, 2.0f, 2500, true),
        new("B462", "BAe 146-200",          Wake.M, 26.3f, 28.6f, 115, 120, 1.7f, 1800, true),
        new("RJ85", "Avro RJ85",            Wake.M, 26.3f, 28.6f, 115, 120, 1.8f, 1900, true),
        new("RJ1H", "Avro RJ100",           Wake.M, 26.3f, 31.0f, 120, 125, 1.7f, 1800, true),
        new("AT72", "ATR 72",               Wake.M, 27.1f, 27.2f, 110, 110, 1.8f, 1400, false),
        new("AT75", "ATR 72-500",           Wake.M, 27.1f, 27.2f, 110, 110, 1.8f, 1400, false),
        new("AT45", "ATR 42-500",           Wake.M, 24.6f, 22.7f, 105, 105, 2.0f, 1600, false),
        new("AT43", "ATR 42-300",           Wake.M, 24.6f, 22.7f, 105, 105, 1.9f, 1500, false),
        new("DH8A", "De Havilland Dash 8-100", Wake.M, 25.9f, 22.3f, 100, 100, 2.0f, 1600, false),
        new("DH8C", "De Havilland Dash 8-300", Wake.M, 27.4f, 25.7f, 105, 105, 2.0f, 1600, false),
        new("SF34", "Saab 340",             Wake.M, 21.4f, 19.7f, 110, 110, 2.0f, 1800, false),
        new("D328", "Dornier 328",          Wake.M, 21.0f, 21.3f, 110, 110, 2.0f, 1800, false),
        new("BE20", "Beechcraft King Air 200", Wake.L, 16.6f, 13.4f, 100, 95, 2.2f, 2400, false),
        new("B350", "Beechcraft King Air 350", Wake.L, 17.7f, 14.2f, 100, 95, 2.2f, 2400, false),
        new("C208", "Cessna 208 Caravan",   Wake.L, 15.9f, 12.7f, 75, 70, 1.8f, 1000, false),
        new("TBM9", "Daher TBM 940",        Wake.L, 12.8f, 10.7f, 85, 90, 2.3f, 2000, false),
        new("SR22", "Cirrus SR22",          Wake.L, 11.7f, 7.9f, 80, 70, 1.8f, 1200, false),
        new("DA40", "Diamond DA40",         Wake.L, 11.9f, 8.1f, 70, 60, 1.6f, 900, false),
        new("DA42", "Diamond DA42",         Wake.L, 13.6f, 8.6f, 80, 70, 1.8f, 1300, false),
        new("C25A", "Cessna Citation CJ2",  Wake.L, 15.1f, 14.3f, 110, 105, 2.4f, 3500, true),
        new("C25B", "Cessna Citation CJ3",  Wake.L, 16.3f, 15.6f, 110, 105, 2.4f, 3500, true),
        new("C25C", "Cessna Citation CJ4",  Wake.M, 15.5f, 16.3f, 115, 110, 2.4f, 3800, true),
        new("C68A", "Cessna Citation Latitude", Wake.M, 22.1f, 19.0f, 110, 110, 2.3f, 3800, true),
        new("C700", "Cessna Citation Longitude", Wake.M, 21.0f, 22.3f, 115, 115, 2.3f, 3800, true),
        new("E50P", "Embraer Phenom 100",   Wake.L, 12.3f, 12.8f, 105, 100, 2.4f, 3000, true),
        new("E55P", "Embraer Phenom 300",   Wake.M, 16.2f, 15.9f, 110, 105, 2.4f, 3500, true),
        new("PC24", "Pilatus PC-24",        Wake.M, 17.0f, 16.9f, 105, 100, 2.4f, 3500, true),
        new("CL60", "Bombardier Challenger 650", Wake.M, 19.6f, 20.9f, 125, 125, 2.2f, 3500, true),
        new("GLF4", "Gulfstream IV",        Wake.M, 23.7f, 26.9f, 130, 130, 2.2f, 3500, true),
        new("GLF5", "Gulfstream V",         Wake.M, 28.5f, 29.4f, 130, 130, 2.2f, 3500, true),
        new("GL5T", "Bombardier Global 5000", Wake.M, 28.7f, 29.5f, 125, 125, 2.2f, 3500, true),
        new("GLEX", "Bombardier Global Express", Wake.M, 28.7f, 30.3f, 125, 125, 2.2f, 3500, true),
        new("GL7T", "Bombardier Global 7500", Wake.M, 31.7f, 33.8f, 125, 125, 2.2f, 3500, true),
        new("FA7X", "Dassault Falcon 7X",   Wake.M, 26.2f, 23.2f, 115, 115, 2.3f, 3500, true),
        new("F2TH", "Dassault Falcon 2000", Wake.M, 21.4f, 20.2f, 115, 115, 2.3f, 3500, true),
        new("F900", "Dassault Falcon 900",  Wake.M, 19.3f, 20.2f, 115, 115, 2.3f, 3500, true),
        new("LJ35", "Learjet 35",           Wake.M, 12.0f, 14.8f, 130, 130, 2.4f, 4000, true),
        new("LJ45", "Learjet 45",           Wake.M, 14.6f, 17.7f, 125, 125, 2.4f, 4000, true),
        new("LJ75", "Learjet 75",           Wake.M, 15.5f, 17.7f, 125, 125, 2.4f, 4000, true),
    }.ToDictionary(t => t.Icao);

    public static AircraftType Get(string icao) => Types.TryGetValue(icao, out var t) ? t : Types["A320"];

    static readonly HashSet<string> RearJets = new() { "CRJ2", "CRJ7", "CRJ9", "CRJX", "E135", "E145", "C56X", "CL35", "CL60", "GLF4", "GLF5", "GLF6",
        "GL5T", "GLEX", "GL7T", "FA7X", "F2TH", "F900", "LJ35", "LJ45", "LJ75", "C25A", "C25B", "C25C", "C68A", "C700", "E50P", "E55P", "PC24",
        "F100", "F70", "MD82", "MD83", "B712" };
    static readonly HashSet<string> NoseProps = new() { "PC12", "C172", "P28A", "C208", "TBM9", "SR22", "DA40" };
    static readonly HashSet<string> Quads = new() { "A388", "B744", "B748", "A343", "A346", "B462", "RJ85", "RJ1H" };
    static readonly HashSet<string> HighWing = new() { "AT72", "AT75", "AT76", "AT45", "AT43", "DH8A", "DH8C", "DH8D", "C172", "C208", "B462", "RJ85", "RJ1H", "D328" };

    /// <summary>Where the engines sit, and how many (for drawing).</summary>
    public static (EngineMount mount, int count) EnginesOf(AircraftType t)
    {
        if (t.Icao == "MD11") return (EngineMount.WingAndTail, 3);
        if (t.Icao is "FA7X" or "F900") return (EngineMount.Rear, 3);
        if (RearJets.Contains(t.Icao)) return (EngineMount.Rear, 2);
        if (NoseProps.Contains(t.Icao)) return (EngineMount.NoseProp, 1);
        if (!t.Jet) return (EngineMount.WingProp, 2);
        return (EngineMount.Wing, Quads.Contains(t.Icao) ? 4 : 2);
    }

    public static bool IsHighWing(AircraftType t) => HighWing.Contains(t.Icao);
}

public sealed record Airline(string Icao, string Callsign, string Name, string Country, string Continent, string[] Fleet, bool Global = false, bool Cargo = false);

/// <summary>Real airline ICAO designators and radio telephony callsigns.</summary>
public static class AirlineDb
{
    public static readonly List<Airline> All = new()
    {
        // Europe
        new("DLH", "Lufthansa", "Lufthansa", "DE", "EU", new[] { "A20N", "A21N", "A319", "A320", "A321", "A333", "A359", "A388", "B748", "B744", "B789" }, true),
        new("CLH", "Hansaline", "Lufthansa CityLine", "DE", "EU", new[] { "CRJ9", "E190", "E195", "A319" }),
        new("EWG", "Eurowings", "Eurowings", "DE", "EU", new[] { "A319", "A320", "A20N", "B38M" }),
        new("CFG", "Condor", "Condor", "DE", "EU", new[] { "A20N", "A21N", "A339", "A320" }),
        new("TUI", "Tuijet", "TUIfly", "DE", "EU", new[] { "B738", "B38M" }),
        new("GEC", "Lufthansa Cargo", "Lufthansa Cargo", "DE", "EU", new[] { "B77L" }, true, true),
        new("BOX", "German Cargo", "AeroLogic", "DE", "EU", new[] { "B77L" }, false, true),
        new("AUA", "Austrian", "Austrian Airlines", "AT", "EU", new[] { "A320", "A20N", "A321", "B763", "B788", "E195" }),
        new("SWR", "Swiss", "Swiss", "CH", "EU", new[] { "A20N", "A21N", "BCS1", "BCS3", "A333", "B77W" }, true),
        new("EDW", "Edelweiss", "Edelweiss Air", "CH", "EU", new[] { "A320", "A359" }),
        new("BAW", "Speedbird", "British Airways", "GB", "EU", new[] { "A319", "A320", "A20N", "A21N", "A388", "B772", "B77W", "B788", "B789", "B78X", "A35K" }, true),
        new("EZY", "Easy", "easyJet", "GB", "EU", new[] { "A319", "A320", "A20N", "A21N" }),
        new("EJU", "Alpine", "easyJet Europe", "AT", "EU", new[] { "A320", "A20N" }),
        new("VIR", "Virgin", "Virgin Atlantic", "GB", "EU", new[] { "A339", "A35K", "B789" }, true),
        new("EXS", "Channex", "Jet2", "GB", "EU", new[] { "B738", "A21N" }),
        new("TOM", "Tomson", "TUI Airways", "GB", "EU", new[] { "B738", "B38M", "B788", "B789" }),
        new("RYR", "Ryanair", "Ryanair", "IE", "EU", new[] { "B738", "B38M" }),
        new("EIN", "Shamrock", "Aer Lingus", "IE", "EU", new[] { "A320", "A20N", "A21N", "A332", "A333" }),
        new("AFR", "Airfrans", "Air France", "FR", "EU", new[] { "A20N", "A320", "A321", "A359", "B77W", "B772", "B789", "BCS3" }, true),
        new("KLM", "KLM", "KLM", "NL", "EU", new[] { "B738", "B739", "B772", "B77W", "B789", "B78X", "E190", "E295", "A21N", "A332" }, true),
        new("TRA", "Transavia", "Transavia", "NL", "EU", new[] { "B738", "A20N" }),
        new("IBE", "Iberia", "Iberia", "ES", "EU", new[] { "A320", "A20N", "A21N", "A332", "A333", "A359" }, true),
        new("VLG", "Vueling", "Vueling", "ES", "EU", new[] { "A320", "A20N", "A321" }),
        new("ITY", "Itarrow", "ITA Airways", "IT", "EU", new[] { "A20N", "A21N", "A320", "A339", "A359" }),
        new("SAS", "Scandinavian", "SAS", "SE", "EU", new[] { "A20N", "A21N", "A333", "A359", "CRJ9" }),
        new("NOZ", "Nordic", "Norwegian", "NO", "EU", new[] { "B738", "B38M" }),
        new("FIN", "Finnair", "Finnair", "FI", "EU", new[] { "A320", "A321", "A359", "A333", "AT76", "E190" }),
        new("LOT", "Pollot", "LOT Polish Airlines", "PL", "EU", new[] { "B738", "B38M", "B788", "B789", "E195", "E75L", "DH8D" }),
        new("TAP", "Air Portugal", "TAP Air Portugal", "PT", "EU", new[] { "A20N", "A21N", "A339", "A320" }),
        new("BEL", "Beeline", "Brussels Airlines", "BE", "EU", new[] { "A319", "A320", "A333" }),
        new("AEE", "Aegean", "Aegean Airlines", "GR", "EU", new[] { "A20N", "A21N", "A320", "A321" }),
        new("CTN", "Croatia", "Croatia Airlines", "HR", "EU", new[] { "A20N", "DH8D", "BCS3" }),
        new("WZZ", "Wizz Air", "Wizz Air", "HU", "EU", new[] { "A320", "A321", "A21N" }),
        new("THY", "Turkish", "Turkish Airlines", "TR", "EU", new[] { "A321", "A21N", "A333", "A359", "B738", "B38M", "B77W", "B789" }, true),
        new("PGT", "Sunturk", "Pegasus", "TR", "EU", new[] { "A20N", "A21N", "B738" }),
        new("SXS", "Sunexpress", "SunExpress", "TR", "EU", new[] { "B738", "B38M" }),
        new("CLX", "Cargolux", "Cargolux", "LU", "EU", new[] { "B744", "B748" }, true, true),
        new("AFL", "Aeroflot", "Aeroflot", "RU", "EU", new[] { "A320", "A321", "A333", "B77W", "SU95" }),
        // Middle East / Africa
        new("UAE", "Emirates", "Emirates", "AE", "AS", new[] { "A388", "B77W" }, true),
        new("QTR", "Qatari", "Qatar Airways", "QA", "AS", new[] { "A359", "A35K", "A388", "B77W", "B788", "B789", "A320", "B38M" }, true),
        new("ETD", "Etihad", "Etihad Airways", "AE", "AS", new[] { "B789", "B78X", "B77W", "A35K", "A321" }, true),
        new("SVA", "Saudia", "Saudia", "SA", "AS", new[] { "A20N", "A21N", "A333", "B77W", "B789" }),
        new("ELY", "Elal", "El Al", "IL", "AS", new[] { "B738", "B739", "B788", "B789", "B77W" }),
        new("RJA", "Jordanian", "Royal Jordanian", "JO", "AS", new[] { "A320", "A321", "B788" }),
        new("GFA", "Gulf Air", "Gulf Air", "BH", "AS", new[] { "A20N", "A21N", "B789" }),
        new("OMA", "Oman Air", "Oman Air", "OM", "AS", new[] { "B738", "B38M", "B788", "B789" }),
        new("ETH", "Ethiopian", "Ethiopian Airlines", "ET", "AF", new[] { "B38M", "B788", "B789", "B77W", "A359", "DH8D" }, true),
        new("MSR", "Egyptair", "EgyptAir", "EG", "AF", new[] { "A20N", "A21N", "B738", "B77W", "B789", "A333" }),
        new("RAM", "Royalair Maroc", "Royal Air Maroc", "MA", "AF", new[] { "B738", "B38M", "B788", "B789", "E190" }),
        new("SAA", "Springbok", "South African Airways", "ZA", "AF", new[] { "A320", "A333", "A359" }),
        new("KQA", "Kenya", "Kenya Airways", "KE", "AF", new[] { "B788", "E190", "B738" }),
        // North America
        new("AAL", "American", "American Airlines", "US", "NA", new[] { "A321", "A21N", "B738", "B38M", "B772", "B77W", "B788", "B789", "E75L", "CRJ9" }, true),
        new("DAL", "Delta", "Delta Air Lines", "US", "NA", new[] { "A319", "A320", "A321", "A21N", "A339", "A359", "B739", "B752", "B763", "BCS1", "BCS3", "E75L", "CRJ9" }, true),
        new("UAL", "United", "United Airlines", "US", "NA", new[] { "A319", "A320", "A21N", "B738", "B739", "B38M", "B39M", "B752", "B763", "B772", "B77W", "B788", "B789", "B78X" }, true),
        new("SWA", "Southwest", "Southwest Airlines", "US", "NA", new[] { "B738", "B38M" }),
        new("JBU", "JetBlue", "JetBlue", "US", "NA", new[] { "A320", "A321", "A21N", "BCS3" }),
        new("ASA", "Alaska", "Alaska Airlines", "US", "NA", new[] { "B739", "B39M", "B738" }),
        new("SKW", "Skywest", "SkyWest", "US", "NA", new[] { "E75L", "CRJ9" }),
        new("RPA", "Brickyard", "Republic Airways", "US", "NA", new[] { "E75L" }),
        new("FFT", "Frontier Flight", "Frontier", "US", "NA", new[] { "A20N", "A21N" }),
        new("NKS", "Spirit Wings", "Spirit", "US", "NA", new[] { "A20N", "A21N", "A320" }),
        new("FDX", "FedEx", "FedEx Express", "US", "NA", new[] { "B77L", "MD11", "B763", "B752" }, true, true),
        new("UPS", "UPS", "UPS Airlines", "US", "NA", new[] { "B744", "B748", "MD11", "B763", "B752" }, true, true),
        new("ACA", "Air Canada", "Air Canada", "CA", "NA", new[] { "BCS3", "A320", "A321", "B38M", "B77W", "B788", "B789", "A333" }, true),
        new("JZA", "Jazz", "Air Canada Jazz", "CA", "NA", new[] { "DH8D", "CRJ9" }),
        new("WJA", "Westjet", "WestJet", "CA", "NA", new[] { "B738", "B38M", "B789" }),
        new("AMX", "Aeromexico", "Aeromexico", "MX", "NA", new[] { "B738", "B38M", "B788", "B789", "E190" }),
        new("VOI", "Volaris", "Volaris", "MX", "NA", new[] { "A20N", "A21N", "A320" }),
        // South America
        new("LAN", "LAN", "LATAM Chile", "CL", "SA", new[] { "A320", "A321", "A20N", "B763", "B788", "B789" }),
        new("TAM", "TAM", "LATAM Brasil", "BR", "SA", new[] { "A320", "A321", "A20N", "B77W", "B763" }),
        new("GLO", "Gol Transporte", "Gol", "BR", "SA", new[] { "B738", "B38M" }),
        new("AZU", "Azul", "Azul", "BR", "SA", new[] { "A20N", "E195", "E295", "AT76", "A339" }),
        new("AVA", "Avianca", "Avianca", "CO", "SA", new[] { "A320", "A20N", "B788" }),
        new("ARG", "Argentina", "Aerolineas Argentinas", "AR", "SA", new[] { "B738", "B38M", "A332" }),
        // Asia / Oceania
        new("JAL", "Japanair", "Japan Airlines", "JP", "AS", new[] { "B788", "B789", "B77W", "A359", "A35K", "B738", "E190" }, true),
        new("ANA", "All Nippon", "All Nippon Airways", "JP", "AS", new[] { "B788", "B789", "B78X", "B77W", "B772", "A20N", "A21N", "B738", "DH8D" }, true),
        new("CPA", "Cathay", "Cathay Pacific", "HK", "AS", new[] { "A333", "A359", "A35K", "B77W", "A21N" }, true),
        new("SIA", "Singapore", "Singapore Airlines", "SG", "AS", new[] { "A359", "A388", "B77W", "B78X", "B38M" }, true),
        new("CCA", "Air China", "Air China", "CN", "AS", new[] { "A320", "A20N", "A321", "A333", "A359", "B738", "B38M", "B77W", "B789", "B748" }, true),
        new("CES", "China Eastern", "China Eastern", "CN", "AS", new[] { "A320", "A20N", "A321", "A333", "A359", "B738", "B77W", "B789" }, true),
        new("CSN", "China Southern", "China Southern", "CN", "AS", new[] { "A320", "A20N", "A321", "A333", "A359", "B738", "B38M", "B77W", "B788", "B789" }, true),
        new("KAL", "Koreanair", "Korean Air", "KR", "AS", new[] { "B738", "B39M", "B77W", "B772", "B789", "B78X", "A333", "A388", "A21N", "BCS3" }, true),
        new("AAR", "Asiana", "Asiana Airlines", "KR", "AS", new[] { "A321", "A21N", "A333", "A359", "B77W" }),
        new("THA", "Thai", "Thai Airways", "TH", "AS", new[] { "A359", "B77W", "B788", "B789", "A20N" }, true),
        new("MAS", "Malaysian", "Malaysia Airlines", "MY", "AS", new[] { "B738", "B38M", "A333", "A359" }),
        new("AXM", "Red Cap", "AirAsia", "MY", "AS", new[] { "A320", "A20N" }),
        new("GIA", "Indonesia", "Garuda Indonesia", "ID", "AS", new[] { "B738", "A333", "B77W" }),
        new("PAL", "Philippine", "Philippine Airlines", "PH", "AS", new[] { "A321", "A21N", "A333", "A359", "B77W" }),
        new("HVN", "Vietnam Airlines", "Vietnam Airlines", "VN", "AS", new[] { "A321", "A21N", "A359", "B789" }),
        new("VJC", "Vietjet", "VietJet Air", "VN", "AS", new[] { "A320", "A321", "A21N" }),
        new("AIC", "Air India", "Air India", "IN", "AS", new[] { "A20N", "A21N", "B788", "B77W", "A359" }, true),
        new("IGO", "Ifly", "IndiGo", "IN", "AS", new[] { "A20N", "A21N", "AT76" }),
        new("QFA", "Qantas", "Qantas", "AU", "OC", new[] { "B738", "A332", "A333", "A388", "B789", "A21N" }, true),
        new("VOZ", "Velocity", "Virgin Australia", "AU", "OC", new[] { "B738", "B38M" }),
        new("JST", "Jetstar", "Jetstar", "AU", "OC", new[] { "A320", "A21N", "B788" }),
        new("ANZ", "New Zealand", "Air New Zealand", "NZ", "OC", new[] { "A20N", "A21N", "B789", "B77W", "AT76" }),
    };

    public static readonly Dictionary<string, string> RegPrefix = new()
    {
        ["DE"] = "D-E", ["AT"] = "OE-", ["CH"] = "HB-", ["GB"] = "G-", ["FR"] = "F-G", ["NL"] = "PH-", ["BE"] = "OO-",
        ["IT"] = "I-", ["ES"] = "EC-", ["US"] = "N", ["CA"] = "C-G", ["SE"] = "SE-", ["NO"] = "LN-", ["DK"] = "OY-",
        ["PL"] = "SP-", ["CZ"] = "OK-", ["AU"] = "VH-", ["NZ"] = "ZK-", ["IE"] = "EI-", ["PT"] = "CS-",
    };
}
