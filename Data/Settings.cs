using System.Text.Json;

namespace TowerSim;

/// <summary>User preferences kept between sessions in %LOCALAPPDATA%\TowerSim\settings.json.</summary>
public sealed class Settings
{
    public Density Density = Density.Medium;
    public bool LiveWeather = true;
    public bool Events = true;
    public bool WeatherChanges = true;
    public bool LiveTraffic;
    public bool DailyPattern;
    public bool Voice = true;   // radio voices on by default
    public float RadioVolume = 0.9f;
    public bool HearTower = true;
    public float MapLon = 10, MapY = float.NaN, MapZoom = 6;
    public string LastAirport = "";
    public int WindowW = 1600, WindowH = 920;
    public bool Maximized;
    /// <summary>Settings format: 1 = radio switched on once for everybody (it used to default to off).</summary>
    public int Revision;
    public bool TutorialSeen;

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true, WriteIndented = true, NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowNamedFloatingPointLiterals };
    static string Path => DataStore.PathFor("settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(Path) && JsonSerializer.Deserialize<Settings>(File.ReadAllText(Path), Json) is { } s)
            {
                if (s.Revision < 1) { s.Voice = true; s.Revision = 1; }   // radio on by default from 0.18 on
                return s;
            }
        }
        catch { /* broken file: start with defaults */ }
        return new Settings { Revision = 1 };
    }

    public void Save()
    {
        try { File.WriteAllText(Path, JsonSerializer.Serialize(this, Json)); }
        catch { /* not worth bothering the player */ }
    }
}
