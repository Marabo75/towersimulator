namespace TowerSim;

/// <summary>
/// Local time at an airport: Windows time zones for the common countries (daylight saving included), otherwise the
/// nautical estimate from the longitude (15° per hour).
/// </summary>
public static class LocalTime
{
    static readonly Dictionary<string, string> Zones = new()
    {
        ["GB"] = "GMT Standard Time", ["IE"] = "GMT Standard Time", ["PT"] = "GMT Standard Time", ["IS"] = "Greenwich Standard Time",
        ["DE"] = "W. Europe Standard Time", ["AT"] = "W. Europe Standard Time", ["CH"] = "W. Europe Standard Time", ["IT"] = "W. Europe Standard Time",
        ["NL"] = "W. Europe Standard Time", ["BE"] = "Romance Standard Time", ["FR"] = "Romance Standard Time", ["ES"] = "Romance Standard Time",
        ["DK"] = "Romance Standard Time", ["SE"] = "W. Europe Standard Time", ["NO"] = "W. Europe Standard Time", ["LU"] = "W. Europe Standard Time",
        ["PL"] = "Central European Standard Time", ["CZ"] = "Central Europe Standard Time", ["HU"] = "Central Europe Standard Time",
        ["SK"] = "Central Europe Standard Time", ["SI"] = "Central Europe Standard Time", ["HR"] = "Central European Standard Time", ["RS"] = "Central Europe Standard Time",
        ["GR"] = "GTB Standard Time", ["RO"] = "GTB Standard Time", ["BG"] = "FLE Standard Time", ["FI"] = "FLE Standard Time", ["EE"] = "FLE Standard Time",
        ["LV"] = "FLE Standard Time", ["LT"] = "FLE Standard Time", ["UA"] = "FLE Standard Time", ["CY"] = "GTB Standard Time", ["IL"] = "Israel Standard Time",
        ["TR"] = "Turkey Standard Time", ["RU"] = "Russian Standard Time", ["EG"] = "Egypt Standard Time", ["MA"] = "Morocco Standard Time",
        ["AE"] = "Arabian Standard Time", ["QA"] = "Arab Standard Time", ["SA"] = "Arab Standard Time", ["IN"] = "India Standard Time",
        ["CN"] = "China Standard Time", ["HK"] = "China Standard Time", ["SG"] = "Singapore Standard Time", ["JP"] = "Tokyo Standard Time",
        ["KR"] = "Korea Standard Time", ["TH"] = "SE Asia Standard Time", ["ZA"] = "South Africa Standard Time", ["BR"] = "E. South America Standard Time",
    };

    /// <summary>Offset of local time from UTC at that moment.</summary>
    public static TimeSpan Offset(AirportInfo apt, DateTime utc)
    {
        string? id = Zones.GetValueOrDefault(apt.Country);
        if (id == null && apt.Country is "US" or "CA")
            id = apt.Lon > -82.5 ? "Eastern Standard Time" : apt.Lon > -97.5 ? "Central Standard Time" : apt.Lon > -114 ? "Mountain Standard Time" : "Pacific Standard Time";
        if (id == null && apt.Country == "AU")
            id = apt.Lon > 141 ? "AUS Eastern Standard Time" : apt.Lon > 129 ? "Cen. Australia Standard Time" : "W. Australia Standard Time";
        if (id != null)
        {
            try { return TimeZoneInfo.FindSystemTimeZoneById(id).GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)); }
            catch { /* unknown on this system – estimate */ }
        }
        return TimeSpan.FromHours(Math.Round(apt.Lon / 15));
    }

    public static DateTime At(AirportInfo apt, DateTime utc) => utc + Offset(apt, utc);
}
