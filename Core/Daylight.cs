namespace TowerSim;

/// <summary>Sun elevation (low-precision almanac, good to a few tenths of a degree) and how dark it is.</summary>
public static class Daylight
{
    /// <summary>Elevation of the sun above the horizon in degrees.</summary>
    public static double SunElevation(DateTime utc, double lat, double lon)
    {
        double d = (utc - new DateTime(2000, 1, 1, 12, 0, 0, DateTimeKind.Utc)).TotalDays;
        double rad = Math.PI / 180;
        double g = (357.529 + 0.98560028 * d) * rad;
        double q = 280.459 + 0.98564736 * d;
        double L = (q + 1.915 * Math.Sin(g) + 0.020 * Math.Sin(2 * g)) * rad;
        double e = (23.439 - 0.00000036 * d) * rad;
        double ra = Math.Atan2(Math.Cos(e) * Math.Sin(L), Math.Cos(L));
        double dec = Math.Asin(Math.Sin(e) * Math.Sin(L));
        double gmst = (18.697374558 + 24.06570982441908 * d) % 24;
        double h = (gmst * 15 + lon) * rad - ra;   // hour angle
        double la = lat * rad;
        return Math.Asin(Math.Sin(la) * Math.Sin(dec) + Math.Cos(la) * Math.Cos(dec) * Math.Cos(h)) / rad;
    }

    /// <summary>0 = day (sun above 2°), 1 = night (below −8°), in between dusk / dawn.</summary>
    public static float Darkness(DateTime utc, double lat, double lon) =>
        (float)Math.Clamp((2 - SunElevation(utc, lat, lon)) / 10, 0, 1);
}
