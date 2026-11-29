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
        // faint runway-like stripes as backdrop
        for (int i = -6; i < W / 40 + 6; i++)
        {
            float x = i * 80 + (float)(Raylib.GetTime() * 12 % 80);
            Raylib.DrawLineEx(new Vector2(x, H), new Vector2(x + H * 0.6f, 0), 1, new Color(255, 255, 255, 5));
        }
        var lines = text.Split('\n');
        float cardH = 150 + lines.Length * 26;
        var card = new Rectangle(W / 2 - 300, H / 2 - cardH / 2, 600, cardH);
        Ui.Shadow(card, 12, 6);
        Ui.Card(card, Ui.Panel, Ui.Border, 12);
        Ui.Round(new Rectangle(card.X, card.Y, card.Width, 4), 2, Ui.Yellow);
        float y = card.Y + 26;
        var tm = Ui.Measure("TOWERSIM", 34, FontKind.Display);
        Ui.Text("TOWERSIM", W / 2 - tm.X / 2, y, 34, Ui.Yellow, FontKind.Display);
        y += 42;
        string sub = "Tower-Simulator mit echten Flughäfen";
        Ui.Text(sub, W / 2 - Ui.Measure(sub, 14).X / 2, y, 14, Ui.Text2);
        y += 34;
        Ui.HLine(card.X + 30, card.X + card.Width - 30, y - 10);
        foreach (var line in lines)
        {
            bool hint = line.StartsWith('[');
            var k = hint ? FontKind.Sans : FontKind.Semi;
            int size = hint ? 13 : 16;
            var m = Ui.Measure(line, size, k);
            Ui.Text(line, W / 2 - m.X / 2, y, size, hint ? Ui.Text3 : Ui.Text1, k);
            y += 26;
        }
        if (spinner)
        {
            // indeterminate progress bar
            var bar = new Rectangle(card.X + 40, card.Y + card.Height - 28, card.Width - 80, 4);
            Ui.Round(bar, 2, Ui.Surface);
            float t = (float)(Raylib.GetTime() * 0.7 % 1.0);
            float seg = bar.Width * 0.28f;
            float x0 = bar.X + (bar.Width + seg) * t - seg;
            float a = MathF.Max(bar.X, x0), b = MathF.Min(bar.X + bar.Width, x0 + seg);
            if (b > a) Ui.Round(new Rectangle(a, bar.Y, b - a, bar.Height), 2, Ui.Accent);
        }
        Ui.TextRight(Ui.Version, W - 16, H - 24, 12, Ui.Text3, FontKind.Mono);
    }
}
