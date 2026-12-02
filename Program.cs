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
        if (ArgVal(args, "--radio-test") is string radioDir) { RadioTest(radioDir); return; }
        if (args.Length > 0 && args[0] == "--check-update")
        {
            // headless: check, download and unpack (no install) – for testing the updater
            Updater.CheckInBackground();
            while (Updater.Status == Updater.State.Checking) Thread.Sleep(100);
            Console.WriteLine($"installed {Updater.Current}, latest {Updater.Latest?.Tag ?? "-"}, status {Updater.Status} {Updater.Error}");
            if (Updater.Status == Updater.State.Available && args.Contains("--download"))
            {
                Updater.DownloadInBackground();
                while (Updater.Status == Updater.State.Downloading) Thread.Sleep(200);
                Console.WriteLine($"download: {Updater.Status} {Updater.Error}");
                if (args.Contains("--install") && Updater.LaunchInstaller()) Console.WriteLine("installer started");
            }
            return;
        }

        Raylib.SetTraceLogLevel(TraceLogLevel.Warning);
        Raylib.SetConfigFlags(ConfigFlags.ResizableWindow | ConfigFlags.Msaa4xHint | ConfigFlags.VSyncHint);
        var settings = Settings.Load();
        bool persist = args.Length == 0;   // test and screenshot runs leave the player's settings alone
        int winW = persist ? Math.Max(1280, settings.WindowW) : 1600, winH = persist ? Math.Max(760, settings.WindowH) : 920;
        Raylib.InitWindow(winW, winH, "TowerSim – Tower-Simulator");
        if (!Raylib.IsWindowReady())
        {
            // some graphics drivers (virtual machines, older Macs) offer no multisampled OpenGL context: try without
            Raylib.SetConfigFlags(ConfigFlags.ResizableWindow | ConfigFlags.VSyncHint);
            Raylib.InitWindow(winW, winH, "TowerSim – Tower-Simulator");
            if (!Raylib.IsWindowReady()) { Console.Error.WriteLine("TowerSim: kein Fenster mit OpenGL 3.3 möglich (Grafiktreiber?)"); Environment.Exit(1); }
        }
        if (settings.Maximized && persist) Raylib.MaximizeWindow();
        Raylib.SetWindowMinSize(1280, 760);
        Raylib.SetExitKey(KeyboardKey.Null);
        Raylib.SetTargetFPS(60);
        Rlgl.DisableBackfaceCulling();
        Ui.Init();
        if (!args.Contains("--selftest")) Raylib.InitAudioDevice();   // radio voices
        if (ArgVal(args, "--make-icon") is string icoPath) { Logo.WriteIco(icoPath, 16, 24, 32, 48, 64, 128, 256); Raylib.CloseWindow(); return; }
        if (ArgVal(args, "--make-icns") is string icnsPath) { Logo.WriteIcns(icnsPath); Raylib.CloseWindow(); return; }
        if (ArgVal(args, "--make-wizard") is string wizDir) { Logo.WriteWizardImages(wizDir); Raylib.CloseWindow(); return; }
        if (ArgVal(args, "--art-sheet") is string artPath) { Raylib.BeginDrawing(); AircraftArt.ExportSheet(artPath); Raylib.EndDrawing(); Raylib.CloseWindow(); return; }
        { var icon = Logo.Render(64); Raylib.SetWindowIcon(icon); Raylib.UnloadImage(icon); }
        Raylib.SetWindowTitle($"TowerSim {Ui.Version.Split(' ')[0]}");
        TitleBar.Apply($"TowerSim {Ui.Version.Split(' ')[0]}");   // dark title bar in the colours of the program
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
        Density loadDensity = Density.Medium;
        bool loadTutorial = false;
        CancellationTokenSource? cts = null;
        string? error = null;
        string? autoIcao = ArgVal(args, "--auto");
        string? autoLoad = ArgVal(args, "--load");
        string? shot = ArgVal(args, "--shot");
        double shotAfter = double.TryParse(ArgVal(args, "--after"), System.Globalization.CultureInfo.InvariantCulture, out var sa) ? sa : 8;
        double screenStart = 0;
        Screen lastScreen = Screen.Boot;

        bool quit = false;
        while (!quit && !Raylib.WindowShouldClose())
        {
            voice.Update();   // radio: next transmission when the frequency is free
            Raylib.BeginDrawing();
            switch (screen)
            {
                case Screen.Boot:
                    bool skip = Raylib.GetKeyPressed() != 0 || Raylib.IsMouseButtonPressed(MouseButton.Left) || (args.Length > 0 && !args.Contains("--boot"));
                    if (bootTask!.IsCompleted && (Raylib.GetTime() > 2.8 || skip || bootTask.IsFaulted))
                    {
                        if (bootTask.IsFaulted) { error = bootTask.Exception?.GetBaseException().Message; DrawStatus("Fehler beim Laden der Grunddaten: " + error + "\nInternetverbindung prüfen und neu starten.", false); break; }
                        worldScreen = new WorldMapScreen(db!, world!, persist ? settings : null);
                        if (ArgVal(args, "--pick") is string pk && db!.Airports.FirstOrDefault(a => a.Code == pk) is { } pa) worldScreen.Focus(pa);
                        screen = Screen.World;
                        goto case Screen.World;
                    }
                    DrawSplash(bootTask.IsCompleted ? "Bereit" : GetStatus());
                    break;

                case Screen.World:
                    worldScreen!.Frame();
                    if (worldScreen.InstallRequested && Updater.LaunchInstaller()) { quit = true; break; }
                    if (worldScreen.StartRequested != null)
                    {
                        var apt = worldScreen.StartRequested;
                        worldScreen.StartRequested = null;
                        cts = new CancellationTokenSource();
                        var density = worldScreen.Density; bool force = worldScreen.ForceReload; bool live = worldScreen.LiveWeather;
                        // the introduction: calm traffic and no surprises
                        bool tut = loadTutorial = worldScreen.TutorialRequested || args.Contains("--tutorial");
                        worldScreen.TutorialRequested = false;
                        if (tut) density = Density.Low;
                        worldScreen.ForceReload = false;
                        error = null;
                        loadDensity = density;
                        if (persist) { worldScreen.Store(settings); settings.Save(); }
                        loadTask = Task.Run(() => LoadAirport(apt, db!, density, force, live, worldScreen.Events && !tut, worldScreen.WeatherChanges && !tut, !tut && (worldScreen.LiveTraffic || args.Contains("--live")), !tut && (worldScreen.DailyPattern || args.Contains("--daily")), voice, cts.Token));
                        screen = Screen.Loading;
                    }
                    else if (worldScreen.LoadRequested != null)
                    {
                        string path = worldScreen.LoadRequested;
                        worldScreen.LoadRequested = null;
                        cts = new CancellationTokenSource();
                        error = null;
                        SaveGame? head = null;
                        try { head = SaveGame.Read(path); } catch (Exception ex) { error = "Spielstand unlesbar: " + ex.Message; }
                        loadDensity = head != null ? (Density)head.Density : Density.Medium;
                        loadTask = head == null ? Task.FromException<Simulation>(new InvalidDataException(error))
                            : Task.Run(() => LoadSaved(head, db!, voice, cts.Token));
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
                        tower = new TowerScreen(loadTask.Result, loadDensity);
                        voice.Enabled = (persist && settings.Voice || args.Contains("--voice")) && voice.Available;
                        if (persist) { voice.Volume = Math.Clamp(settings.RadioVolume, 0f, 1f); voice.HearAtc = settings.HearTower; }
                        if (ArgVal(args, "--speed") is string sp) tower.DebugSpeed(float.Parse(sp, System.Globalization.CultureInfo.InvariantCulture));
                        if (loadTutorial) { tower.StartTutorial(); if (persist && !settings.TutorialSeen) { settings.TutorialSeen = true; worldScreen!.TutorialSeen = true; settings.Save(); } }
                        if (args.Contains("--tutorial-go")) tower.DebugTutorialGo();
                        if (args.Contains("--menu")) tower.DebugMenu();
                        if (args.Contains("--plan")) tower.DebugPlan(0.5f);
                        if (ArgVal(args, "--wxnow") is string wn && wn.Split('/') is [var wnd, var wns]) { loadTask.Result.WeatherChanges = true; loadTask.Result.NewTrend(int.Parse(wnd), int.Parse(wns), 1); }
                        if (args.Contains("--fognow")) { loadTask.Result.WeatherChanges = true; loadTask.Result.StartFog(400, 30, 0.5); }
                        if (ArgVal(args, "--night") is string nm) tower.DebugNight(int.Parse(nm));
                        if (ArgVal(args, "--parked") is string pz) tower.DebugFocusParked(float.Parse(pz, System.Globalization.CultureInfo.InvariantCulture));
                        if (args.Contains("--inspect") && loadTask.Result.DepEnds.FirstOrDefault() is { } ie) loadTask.Result.RequestInspection(ie.Rwy, "Test");
                        if (ArgVal(args, "--focus") is string fcs) tower.DebugFocusOn(fcs, 1.4f);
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
                        if (persist) { settings.Voice = voice.Enabled; settings.RadioVolume = voice.Volume; settings.HearTower = voice.HearAtc; settings.Save(); }
                        voice.Enabled = false;
                        tower.Close();
                        tower = null;
                        screen = Screen.World;
                    }
                    break;
            }
            if (screen != lastScreen)
            {
                lastScreen = screen; screenStart = Raylib.GetTime();
                string ver = Ui.Version.Split(' ')[0];
                Raylib.SetWindowTitle(screen switch
                {
                    Screen.Tower when tower != null => $"TowerSim {ver}  ·  {tower.Title}",
                    Screen.World => $"TowerSim {ver}  ·  Weltkarte – Flughafen wählen",
                    Screen.Loading => $"TowerSim {ver}  ·  lädt …",
                    _ => $"TowerSim {ver}",
                });
            }
            if (Raylib.IsKeyPressed(KeyboardKey.F12)) Raylib.TakeScreenshot($"towersim_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            bool finalScreen = args.Contains("--boot") ? screen == Screen.Boot : autoIcao == null && ArgVal(args, "--load") == null ? screen == Screen.World : screen == Screen.Tower;
            if (shot != null && finalScreen && Raylib.GetTime() - screenStart > shotAfter) { Rlgl.DrawRenderBatchActive(); Raylib.TakeScreenshot(shot); Raylib.EndDrawing(); break; }
            if (autoLoad != null && screen == Screen.World && worldScreen != null && loadTask == null && Raylib.GetTime() - screenStart > 0.5) { worldScreen.LoadRequested = autoLoad; autoLoad = null; }
            if (autoIcao != null && screen == Screen.World && worldScreen != null && worldScreen.StartRequested == null && lastScreen == Screen.World && Raylib.GetTime() - screenStart > 0.5 && tower == null && loadTask == null)
            {
                var a = db!.Airports.FirstOrDefault(x => x.Code.Equals(autoIcao, StringComparison.OrdinalIgnoreCase));
                if (a != null) { worldScreen.Focus(a); worldScreen.StartRequested = a; }
            }
            Raylib.EndDrawing();
        }
        if (persist)
        {
            worldScreen?.Store(settings);
            if (tower != null) { settings.Voice = voice.Enabled; settings.RadioVolume = voice.Volume; settings.HearTower = voice.HearAtc; }
            settings.Maximized = Raylib.IsWindowMaximized();
            if (!settings.Maximized) { settings.WindowW = Raylib.GetScreenWidth(); settings.WindowH = Raylib.GetScreenHeight(); }
            settings.Save();
        }
        voice.Dispose();
        if (Raylib.IsAudioDeviceReady()) Raylib.CloseAudioDevice();
        Raylib.CloseWindow();
    }

    static string? ArgVal(string[] a, string k) { int i = Array.IndexOf(a, k); return i >= 0 && i + 1 < a.Length ? a[i + 1] : null; }

    /// <summary>Test aid: a tower and two pilot transmissions through the radio chain, written as WAV files (no window).</summary>
    static void RadioTest(string dir)
    {
        using var engine = SpeechEngine.Create();
        if (engine == null) { Console.WriteLine(SpeechEngine.MissingHint); return; }
        Console.WriteLine("voices: " + string.Join(", ", engine.Voices));
        Directory.CreateDirectory(dir);
        var lines = new[] { ("atc", "Lufthansa four seven two, runway two five left, cleared to land, wind two five zero degrees, eight knots", true, 0),
                            ("pilot1", "Cleared to land runway two five left, Lufthansa four seven two", false, 11),
                            ("pilot2", "Frankfurt Tower, Speedbird five five Charlie Lima, established I L S two five left, ten miles", false, 734) };
        foreach (var (name, text, atc, seed) in lines)
        {
            var (pcm, sr) = RadioFx.ReadWav(engine.Wav(text, atc ? engine.Voices[0] : engine.Voices[^1], 2));
            var fx = RadioFx.Process(pcm, sr, atc, seed);
            File.WriteAllBytes(Path.Combine(dir, name + ".wav"), RadioFx.Wav(fx, sr));
            Console.WriteLine($"{name}: {pcm.Length} samples at {sr} Hz -> {fx.Length} samples ({fx.Length / (double)sr:0.0} s)");
        }
    }

    /// <summary>Rebuilds the saved airport's layout from the OSM cache and restores the shift onto it.</summary>
    static async Task<Simulation> LoadSaved(SaveGame g, AirportDatabase db, VoiceOutput voice, CancellationToken ct)
    {
        var apt = db.Airports.FirstOrDefault(a => a.Code == g.Airport) ?? throw new InvalidDataException($"Flughafen {g.Airport} nicht in der Datenbank");
        SetStatus($"{apt.Code} – {apt.Name}\nLade gespeicherte Schicht vom {g.SavedAt:dd.MM.yyyy HH:mm} …");
        var osm = await OsmLoader.LoadAsync(apt, BoundingBox(apt), false, s => SetStatus($"{apt.Code} – {apt.Name}\n{s}"), ct);
        var layout = LayoutBuilder.Build(apt, osm);
        if (!SaveGame.LayoutMatches(g, layout))
            throw new InvalidDataException("Das Flughafen-Layout hat sich seit dem Speichern geändert (neue OSM-Daten oder neue Version) – der Spielstand passt nicht mehr.");
        SetStatus($"{apt.Code} – {apt.Name}\nStelle Verkehr wieder her …");
        return new Simulation(layout, db, voice, g) { RadioQuirks = true };
    }

    static async Task<Simulation> LoadAirport(AirportInfo apt, AirportDatabase db, Density density, bool force, bool live, bool events, bool weather, bool liveTraffic, bool daily, VoiceOutput voice, CancellationToken ct)
    {
        var rng = new Random();
        SetStatus($"{apt.Code} – {apt.Name}\nHole aktuelles Wetter (METAR) …");
        Weather wx = live ? await Weather.FetchAsync(apt.Code, rng) : Weather.Simulated(apt.Code, rng);
        var bbox = BoundingBox(apt);
        var osm = await OsmLoader.LoadAsync(apt, bbox, force, s => SetStatus($"{apt.Code} – {apt.Name}\n{s}"), ct);
        if (osm == null) SetStatus($"{apt.Code}: OSM nicht erreichbar – erzeuge vereinfachtes Layout aus Pistendaten …");
        SetStatus($"{apt.Code} – {apt.Name}\nBaue Rollweg-Netz und Parkpositionen …");
        var layout = LayoutBuilder.Build(apt, osm);
        LiveTraffic? feed = null;
        if (liveTraffic)
        {
            SetStatus($"{apt.Code} – {apt.Name}\nHole Live-Verkehr (ADS-B, adsb.lol) …");
            List<LiveAc>? first = null;
            try { first = await LiveTraffic.FetchAsync(apt.Lat, apt.Lon, 60, ct); } catch (Exception) when (!ct.IsCancellationRequested) { }
            feed = new LiveTraffic(apt.Lat, apt.Lon, 60, first);
        }
        SetStatus($"{apt.Code} – {apt.Name}\nErzeuge Verkehr …");
        return new Simulation(layout, db, wx, density, voice, null, feed) { EventsEnabled = events, WeatherChanges = weather, RadioQuirks = true, DailyPattern = daily };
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

    /// <summary>Start screen: the logo fades in with a turning radar sweep while the base data loads.</summary>
    static void DrawSplash(string status)
    {
        int W = Raylib.GetScreenWidth(), H = Raylib.GetScreenHeight();
        float t = (float)Raylib.GetTime();
        Raylib.ClearBackground(Ui.Bg);
        // soft radial glow behind the badge
        var c = new Vector2(W / 2f, H / 2f - 70);
        for (int i = 24; i >= 1; i--) Raylib.DrawCircleV(c, 60 + i * 12, new Color(77, 163, 255, 2 + (24 - i) / 3));
        float a = Math.Clamp(t / 0.9f, 0, 1);
        float ease = 1 - MathF.Pow(1 - a, 3);
        Logo.Draw(c + new Vector2(0, (1 - ease) * 16), 190, ease, (t * 120) % 180);
        // wordmark
        int fs = 54;
        float tw = Ui.Measure("TOWER", fs, FontKind.Display).X, sw = Ui.Measure("SIM", fs, FontKind.Display).X;
        float wa = Math.Clamp((t - 0.4f) / 0.8f, 0, 1);
        float x = W / 2f - (tw + sw) / 2, y = c.Y + 120;
        Ui.Text("TOWER", x, y, fs, Ui.Alpha(Ui.Text1, wa), FontKind.Display, 2);
        Ui.Text("SIM", x + tw + 2, y, fs, Ui.Alpha(Ui.Yellow, wa), FontKind.Display, 2);
        string tag = "Tower-Simulator mit echten Flughäfen";
        Ui.Text(tag, W / 2f - Ui.Measure(tag, 16).X / 2, y + 66, 16, Ui.Alpha(Ui.Text2, wa));
        // status and indeterminate progress line
        float sa = Math.Clamp((t - 0.8f) / 0.6f, 0, 1);
        var bar = new Rectangle(W / 2f - 160, y + 112, 320, 3);
        Ui.Round(bar, 1.5f, Ui.Alpha(Ui.Surface, sa));
        float p = (t * 0.6f) % 1f, seg = bar.Width * 0.3f, x0 = bar.X + (bar.Width + seg) * p - seg;
        float s0 = MathF.Max(bar.X, x0), s1 = MathF.Min(bar.X + bar.Width, x0 + seg);
        if (s1 > s0) Ui.Round(new Rectangle(s0, bar.Y, s1 - s0, bar.Height), 1.5f, Ui.Alpha(Ui.Accent, sa));
        string line = status.Split('\n')[0];
        Ui.Text(line, W / 2f - Ui.Measure(line, 13).X / 2, bar.Y + 14, 13, Ui.Alpha(Ui.Text3, sa));
        Ui.TextRight(Ui.Version, W - 16, H - 24, 12, Ui.Alpha(Ui.Text3, sa), FontKind.Mono);
        Ui.Text("Daten: OurAirports · OpenStreetMap · Natural Earth · NOAA", 16, H - 24, 12, Ui.Alpha(Ui.Text3, sa * 0.8f));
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
