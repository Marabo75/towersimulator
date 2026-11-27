using System.Numerics;
using Raylib_cs;

namespace TowerSim;

public static class Program
{
    enum Screen { Boot, World, Loading, Tower }

    static string _status = "Starte …";
    static readonly object _lock = new();
    static void SetStatus(string s) { lock (_lock) _status = s; }
    static string GetStatus() { lock (_lock) return _status; }

    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--selftest") { SelfTest.Run(args.Skip(1).ToArray()); return; }

        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.SetConfigFlags(ConfigFlags.ResizableWindow | ConfigFlags.Msaa4xHint | ConfigFlags.VSyncHint);
        Raylib.InitWindow(1600, 920, "TowerSim – Tower-Simulator");
        Raylib.SetWindowMinSize(1280, 760);
        Raylib.SetExitKey(KeyboardKey.Null);
        Raylib.SetTargetFPS(60);
        Rlgl.DisableBackfaceCulling();
        Ui.Init();
        using var voice = new VoiceOutput();

        var screen = Screen.Boot;
        AirportDatabase? db = null;
        WorldMapData? world = null;
        WorldMapScreen? worldScreen = null;
        TowerScreen? tower = null;
        Task? bootTask = Task.Run(async () =>
        {
            var w = await WorldMapData.LoadAsync(SetStatus);
            var d = await AirportDatabase.LoadAsync(SetStatus);
            world = w; db = d;
        });
        Task<Simulation>? loadTask = null;
        CancellationTokenSource? cts = null;
        string? error = null;
        string? autoIcao = ArgVal(args, "--auto");
        string? shot = ArgVal(args, "--shot");
        double shotAfter = double.TryParse(ArgVal(args, "--after"), System.Globalization.CultureInfo.InvariantCulture, out var sa) ? sa : 8;
        double screenStart = 0;
        Screen lastScreen = Screen.Boot;

        while (!Raylib.WindowShouldClose())
        {
            Raylib.BeginDrawing();
            switch (screen)
            {
                case Screen.Boot:
                    if (bootTask!.IsCompleted)
                    {
                        if (bootTask.IsFaulted) { error = bootTask.Exception?.GetBaseException().Message; DrawStatus("Fehler beim Laden der Grunddaten: " + error + "\nInternetverbindung prüfen und neu starten.", false); break; }
                        worldScreen = new WorldMapScreen(db!, world!);
                        screen = Screen.World;
                        goto case Screen.World;
                    }
                    DrawStatus(GetStatus(), true);
                    break;

                case Screen.World:
                    worldScreen!.Frame();
                    if (worldScreen.StartRequested != null)
                    {
                        var apt = worldScreen.StartRequested;
                        worldScreen.StartRequested = null;
                        cts = new CancellationTokenSource();
                        var density = worldScreen.Density; bool force = worldScreen.ForceReload; bool live = worldScreen.LiveWeather;
                        worldScreen.ForceReload = false;
                        error = null;
                        loadTask = Task.Run(() => LoadAirport(apt, db!, density, force, live, voice, cts.Token));
                        screen = Screen.Loading;
                    }
                    break;

                case Screen.Loading:
                    if (loadTask!.IsCompleted)
                    {
                        if (loadTask.IsFaulted || loadTask.IsCanceled)
                        {
                            error ??= loadTask.IsCanceled ? "Abgebrochen." : loadTask.Exception?.GetBaseException().Message;
                            DrawStatus("Flughafen konnte nicht geladen werden:\n" + error + "\n\n[Esc] zurück zur Weltkarte", false);
                            if (Raylib.IsKeyPressed(KeyboardKey.Escape)) screen = Screen.World;
                            break;
                        }
                        tower = new TowerScreen(loadTask.Result);
                        if (ArgVal(args, "--speed") is string sp) tower.DebugSpeed(float.Parse(sp, System.Globalization.CultureInfo.InvariantCulture));
                        if (ArgVal(args, "--zoom") is string z) tower.DebugFocus(float.Parse(z, System.Globalization.CultureInfo.InvariantCulture), args.Contains("--select"));
                        screen = Screen.Tower;
                        goto case Screen.Tower;
                    }
                    DrawStatus(GetStatus() + "\n\n[Esc] abbrechen", true);
                    if (Raylib.IsKeyPressed(KeyboardKey.Escape)) cts?.Cancel();
                    break;

                case Screen.Tower:
                    tower!.Frame();
                    if (tower.ExitRequested)
                    {
                        voice.Enabled = false;
                        tower = null;
                        screen = Screen.World;
                    }
                    break;
            }
            if (screen != lastScreen) { lastScreen = screen; screenStart = Raylib.GetTime(); }
            if (Raylib.IsKeyPressed(KeyboardKey.F12)) Raylib.TakeScreenshot($"towersim_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            bool finalScreen = autoIcao == null ? screen == Screen.World : screen == Screen.Tower;
            if (shot != null && finalScreen && Raylib.GetTime() - screenStart > shotAfter) { Rlgl.DrawRenderBatchActive(); Raylib.TakeScreenshot(shot); Raylib.EndDrawing(); break; }
            if (autoIcao != null && screen == Screen.World && worldScreen != null && worldScreen.StartRequested == null && lastScreen == Screen.World && Raylib.GetTime() - screenStart > 0.5 && tower == null && loadTask == null)
            {
                var a = db!.Airports.FirstOrDefault(x => x.Code.Equals(autoIcao, StringComparison.OrdinalIgnoreCase));
                if (a != null) { worldScreen.Focus(a); worldScreen.StartRequested = a; }
            }
            Raylib.EndDrawing();
        }
        Raylib.CloseWindow();
    }

    static string? ArgVal(string[] a, string k) { int i = Array.IndexOf(a, k); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

    static async Task<Simulation> LoadAirport(AirportInfo apt, AirportDatabase db, Density density, bool force, bool live, VoiceOutput voice, CancellationToken ct)
    {
        var rng = new Random();
        SetStatus($"{apt.Code} – {apt.Name}\nHole aktuelles Wetter (METAR) …");
        Weather wx = live ? await Weather.FetchAsync(apt.Code, rng) : Weather.Simulated(apt.Code, rng);
        var bbox = BoundingBox(apt);
        var osm = await OsmLoader.LoadAsync(apt, bbox, force, s => SetStatus($"{apt.Code} – {apt.Name}\n{s}"), ct);
        if (osm == null) SetStatus($"{apt.Code}: OSM nicht erreichbar – erzeuge vereinfachtes Layout aus Pistendaten …");
        SetStatus($"{apt.Code} – {apt.Name}\nBaue Rollweg-Netz und Parkpositionen …");
        var layout = LayoutBuilder.Build(apt, osm);
        SetStatus($"{apt.Code} – {apt.Name}\nErzeuge Verkehr …");
        return new Simulation(layout, db, wx, density, voice);
    }

    public static (double s, double w, double n, double e) BoundingBox(AirportInfo apt)
    {
        var lats = new List<double> { apt.Lat }; var lons = new List<double> { apt.Lon };
        foreach (var r in apt.Runways.Where(r => r.HasCoords))
        {
            lats.Add(r.LeLat); lats.Add(r.HeLat); lons.Add(r.LeLon); lons.Add(r.HeLon);
        }
        double pad = 0.018; // ~2 km
        double cos = Math.Cos(apt.Lat * Math.PI / 180);
        double s = lats.Min() - pad, n = lats.Max() + pad, w = lons.Min() - pad / cos, e = lons.Max() + pad / cos;
        // never smaller than ±3 km around the reference point
        s = Math.Min(s, apt.Lat - 0.027); n = Math.Max(n, apt.Lat + 0.027);
        w = Math.Min(w, apt.Lon - 0.027 / cos); e = Math.Max(e, apt.Lon + 0.027 / cos);
        return (s, w, n, e);
    }

    static void DrawStatus(string text, bool spinner)
    {
        int W = Raylib.GetScreenWidth(), H = Raylib.GetScreenHeight();
        Raylib.ClearBackground(Ui.Bg);
        Ui.Text("TOWERSIM", W / 2 - Ui.Measure("TOWERSIM", 40, true).X / 2, H / 2 - 140, 40, Ui.Yellow, true);
        Ui.Text("Tower-Simulator mit echten Flughäfen", W / 2 - Ui.Measure("Tower-Simulator mit echten Flughäfen", 16).X / 2, H / 2 - 92, 16, Ui.Text2);
        float y = H / 2 - 30;
        foreach (var line in text.Split('\n'))
        {
            var m = Ui.Measure(line, 17);
            Ui.Text(line, W / 2 - m.X / 2, y, 17, Ui.Text1);
            y += 26;
        }
        if (spinner)
        {
            float t = (float)Raylib.GetTime();
            var c = new Vector2(W / 2, H / 2 - 52);
            for (int i = 0; i < 8; i++)
            {
                float a = t * 4 + i * MathF.PI / 4;
                Raylib.DrawCircleV(c + new Vector2(MathF.Cos(a), MathF.Sin(a)) * 12, 2 + i * 0.3f, Ui.Alpha(Ui.Accent, 0.2f + i * 0.1f));
            }
        }
    }
}
