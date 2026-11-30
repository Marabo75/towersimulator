namespace TowerSim;

/// <summary>
/// Daily pattern for simulated traffic (world map option "Tagesgang"): the amount of traffic follows the local time –
/// quiet at night, banks in the morning, at midday and in the early evening – and airports with a night curfew have
/// no traffic (Frankfurt, Zurich, Stuttgart …) or only very little (Heathrow) during it. Off: the density stays constant.
/// </summary>
public sealed partial class Simulation
{
    public bool DailyPattern;

    // traffic relative to the chosen density, per local hour 0..23
    static readonly float[] Hourly =
    {
        0.15f, 0.10f, 0.08f, 0.08f, 0.12f, 0.35f, 0.80f, 1.15f, 1.20f, 1.00f, 0.95f, 1.00f,
        1.10f, 1.05f, 0.95f, 1.00f, 1.10f, 1.20f, 1.15f, 1.00f, 0.85f, 0.65f, 0.45f, 0.25f,
    };

    // night curfews: from / to (local hours) and what is still allowed then
    static readonly Dictionary<string, (double from, double to, float factor)> Curfews = new()
    {
        ["EDDF"] = (23, 5, 0), ["LSZH"] = (23.5, 6, 0), ["EDDS"] = (23.5, 6, 0), ["EDDL"] = (23, 6, 0.05f), ["EDDH"] = (23, 6, 0.05f),
        ["EGLL"] = (23.5, 4.5, 0.05f), ["LFPO"] = (23.5, 6, 0), ["LSGG"] = (0, 6, 0), ["EDDM"] = (22, 6, 0.1f), ["EHAM"] = (23, 6, 0.15f),
    };

    public DateTime LocalNow => LocalTime.At(Apt, Utc);

    /// <summary>The curfew in force right now, as text ("Nachtflugverbot 23:00–05:00"), or null.</summary>
    public string? CurfewNow
    {
        get
        {
            if (!DailyPattern || !Curfews.TryGetValue(Apt.Code, out var c)) return null;
            double h = LocalNow.TimeOfDay.TotalHours;
            bool on = c.from > c.to ? h >= c.from || h < c.to : h >= c.from && h < c.to;
            if (!on) return null;
            static string Hm(double x) => $"{(int)x:00}:{(int)Math.Round((x - (int)x) * 60):00}";
            return (c.factor <= 0 ? "Nachtflugverbot " : "Nachtbeschränkung ") + $"{Hm(c.from)}–{Hm(c.to)}";
        }
    }

    /// <summary>Share of the chosen traffic density right now (1 without the daily pattern).</summary>
    public float TrafficFactor()
    {
        if (!DailyPattern) return 1;
        double h = LocalNow.TimeOfDay.TotalHours;
        int i = (int)h % 24;
        float f = Hourly[i] + (Hourly[(i + 1) % 24] - Hourly[i]) * (float)(h - Math.Floor(h));
        if (CurfewNow != null && Curfews.TryGetValue(Apt.Code, out var c)) f = MathF.Min(f, c.factor);
        return f;
    }

    /// <summary>Interval to the next movement; with the daily pattern at most 15 minutes, so the morning picks up in time.</summary>
    double NextIntervalNow(float perHour, float factor)
    {
        double s = NextInterval(perHour * factor);
        return DailyPattern ? Math.Min(900, s) : s;
    }
}
