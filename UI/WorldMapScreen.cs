using System.Numerics;
using Raylib_cs;

namespace TowerSim;

public sealed class WorldMapScreen
{
    readonly AirportDatabase _db;
    readonly WorldMapData _map;
    Vector2 _center = new(10, 35);   // lon, mercator-y (degrees)
    float _zoom = 4.5f;               // pixels per degree
    AirportInfo? _hover, _selected;
    string _search = "";
    List<AirportInfo> _results = new();
    bool _dragging; Vector2 _dragStart, _dragCenter;
    public Density Density = Density.Medium;
    public bool ForceReload;
    public bool LiveWeather = true;
    public bool Events = true;          // emergencies during the shift
    public bool WeatherChanges = true;  // wind shifts and fronts during the shift
    public bool LiveTraffic;           // real inbound traffic from live ADS-B data
    public bool DailyPattern;          // traffic follows the local time, night curfews

    public AirportInfo? StartRequested;
    public bool TutorialRequested, TutorialSeen;
    public string? LoadRequested;        // path of a saved shift to load
    List<(string path, SaveGame head)> _saves = new();
    double _savesAt = -99;
    string? _confirmDelete;

    public WorldMapScreen(AirportDatabase db, WorldMapData map, Settings? s = null)
    {
        _db = db; _map = map;
        _center = new Vector2(10, MercY(48));
        _zoom = 6;
        if (s != null)
        {
            Density = s.Density; LiveWeather = s.LiveWeather; Events = s.Events; WeatherChanges = s.WeatherChanges; LiveTraffic = s.LiveTraffic; DailyPattern = s.DailyPattern; TutorialSeen = s.TutorialSeen;
            if (!float.IsNaN(s.MapY)) { _center = new Vector2(s.MapLon, s.MapY); _zoom = Math.Clamp(s.MapZoom, 2.2f, 4000f); }
            _selected = db.Airports.FirstOrDefault(a => a.Code == s.LastAirport);
        }
        Updater.CheckInBackground();
    }

    /// <summary>Writes the map view and choices back into the settings.</summary>
    public void Store(Settings s)
    {
        s.Density = Density; s.LiveWeather = LiveWeather; s.Events = Events; s.WeatherChanges = WeatherChanges; s.LiveTraffic = LiveTraffic; s.DailyPattern = DailyPattern;
        s.MapLon = _center.X; s.MapY = _center.Y; s.MapZoom = _zoom;
        s.LastAirport = _selected?.Code ?? "";
    }

    static float MercY(float lat)
    {
        lat = Math.Clamp(lat, -85, 85);
        return MathF.Log(MathF.Tan(MathF.PI / 4 + lat * MathF.PI / 360f)) * 180f / MathF.PI;
    }

    Vector2 ToScreen(float lon, float lat)
    {
        float w = Raylib.GetScreenWidth(), h = Raylib.GetScreenHeight();
        float dx = lon - _center.X;
        if (dx > 180) dx -= 360; else if (dx < -180) dx += 360;
        return new Vector2(w / 2 + dx * _zoom, h / 2 - (MercY(lat) - _center.Y) * _zoom);
    }

    Vector2 ToGeo(Vector2 s)
    {
        float w = Raylib.GetScreenWidth(), h = Raylib.GetScreenHeight();
        float lon = _center.X + (s.X - w / 2) / _zoom;
        float my = _center.Y - (s.Y - h / 2) / _zoom;
        float lat = (2 * MathF.Atan(MathF.Exp(my * MathF.PI / 180)) - MathF.PI / 2) * 180 / MathF.PI;
        return new Vector2(lon, lat);
    }

    public void Focus(AirportInfo a, float zoom = 120)
    {
        _center = new Vector2((float)a.Lon, MercY((float)a.Lat));
        _zoom = MathF.Max(_zoom, zoom);
        _selected = a;
    }

    public void Frame()
    {
        int W = Raylib.GetScreenWidth(), H = Raylib.GetScreenHeight();
        var mouse = Raylib.GetMousePosition();
        Ui.MouseBlocked = false; Ui.ClickConsumed = false;
        var searchRect = new Rectangle(20, 20, 420, 44 + (_results.Count > 0 ? _results.Count * 34 + 10 : 0));
        var infoRect = new Rectangle(W - 444, 20, 424, 640);
        if (Raylib.GetTime() - _savesAt > 3) { _saves = SaveGame.List(); _savesAt = Raylib.GetTime(); }
        var savesRect = new Rectangle(20, searchRect.Y + searchRect.Height + 12, 420, _saves.Count == 0 || _results.Count > 0 ? 0 : 44 + Math.Min(6, _saves.Count) * 52);
        bool updVisible = Updater.Status is Updater.State.Available or Updater.State.Downloading or Updater.State.Ready or Updater.State.Failed;
        bool overUi = (updVisible && Raylib.CheckCollisionPointRec(mouse, new Rectangle(W - 400, H - 160, 380, 112))) || Raylib.CheckCollisionPointRec(mouse, searchRect) || Raylib.CheckCollisionPointRec(mouse, savesRect) || (_selected != null && Raylib.CheckCollisionPointRec(mouse, infoRect));

        // ---- input
        if (!overUi)
        {
            float wheel = Raylib.GetMouseWheelMove();
            if (wheel != 0)
            {
                var before = ToGeo(mouse);
                _zoom = Math.Clamp(_zoom * MathF.Pow(1.25f, wheel), 2.2f, 4000f);
                var after = ToGeo(mouse);
                _center.X += before.X - after.X;
                _center.Y += MercY(before.Y) - MercY(after.Y);
            }
            if (Raylib.IsMouseButtonPressed(MouseButton.Left) || Raylib.IsMouseButtonPressed(MouseButton.Right))
            {
                _dragging = true; _dragStart = mouse; _dragCenter = _center;
            }
        }
        if (_dragging && (Raylib.IsMouseButtonDown(MouseButton.Left) || Raylib.IsMouseButtonDown(MouseButton.Right)))
        {
            var d = mouse - _dragStart;
            _center = _dragCenter + new Vector2(-d.X / _zoom, d.Y / _zoom);
            _center.Y = Math.Clamp(_center.Y, -150, 150);
        }
        if (_dragging && (Raylib.IsMouseButtonReleased(MouseButton.Left) || Raylib.IsMouseButtonReleased(MouseButton.Right)))
        {
            bool click = Vector2.Distance(mouse, _dragStart) < 4;
            _dragging = false;
            if (click && Raylib.IsMouseButtonReleased(MouseButton.Left))
            {
                if (_hover != null) _selected = _hover;
            }
        }
        if (_center.X > 180) _center.X -= 360;
        if (_center.X < -180) _center.X += 360;

        // keyboard search
        int ch;
        bool changed = false;
        while ((ch = Raylib.GetCharPressed()) != 0)
        {
            if (ch >= 32 && _search.Length < 30) { _search += char.ConvertFromUtf32(ch); changed = true; }
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace) || Raylib.IsKeyPressedRepeat(KeyboardKey.Backspace))
            if (_search.Length > 0) { _search = _search[..^1]; changed = true; }
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) { _search = ""; changed = true; }
        if (changed) _results = _search.Length >= 2 ? _db.Search(_search).Take(8).ToList() : new();
        if (Raylib.IsKeyPressed(KeyboardKey.Enter))
        {
            if (_results.Count > 0) { Focus(_results[0]); _search = ""; _results.Clear(); }
            else if (_selected != null) StartRequested = _selected;
        }

        // ---- draw
        Raylib.ClearBackground(new Color(7, 14, 24, 255));
        DrawGraticule(W, H);
        DrawLines(_map.Borders, new Color(42, 60, 80, 255), W, H);
        DrawLines(_map.Coast, new Color(64, 128, 164, 255), W, H);

        _hover = null;
        float bestD = 12;
        foreach (var a in _db.Airports)
        {
            bool large = a.Large, medium = a.Type == "medium_airport";
            if (!large && !(medium && _zoom > 9) && !(_zoom > 40)) continue;
            var p = ToScreen((float)a.Lon, (float)a.Lat);
            if (p.X < -10 || p.Y < -10 || p.X > W + 10 || p.Y > H + 10) continue;
            float r = large ? 3.4f : medium ? 2.3f : 1.7f;
            Color c = large ? new Color(255, 176, 64, 255) : medium ? new Color(222, 212, 128, 220) : new Color(160, 170, 182, 200);
            if (large) Raylib.DrawCircleV(p, r + 3, Ui.Alpha(c, 0.18f));
            Raylib.DrawCircleV(p, r, c);
            if ((large && _zoom > 35) || (medium && _zoom > 120) || _zoom > 400)
                Ui.Text(a.Code, p.X + 7, p.Y - 7, 12, Ui.Alpha(Ui.Text1, 0.85f), FontKind.Semi);
            float d = Vector2.Distance(p, mouse);
            if (!overUi && d < bestD) { bestD = d; _hover = a; }
        }
        if (_selected != null)
        {
            var p = ToScreen((float)_selected.Lon, (float)_selected.Lat);
            float pulse = Ui.Pulse(0.8f);
            Raylib.DrawCircleLinesV(p, 8 + pulse * 10, Ui.Alpha(Ui.Accent, 1 - pulse));
            Raylib.DrawRing(p, 7, 9, 0, 360, 32, Ui.Accent);
        }
        if (_hover != null)
        {
            var p = ToScreen((float)_hover.Lon, (float)_hover.Lat);
            Raylib.DrawCircleLinesV(p, 7, Color.White);
            string t = $"{_hover.Code}{(_hover.Iata.Length > 0 ? " · " + _hover.Iata : "")}";
            string t1 = _hover.Name;
            string t2 = $"{_hover.City}, {_hover.CountryName}";
            float bw = MathF.Max(Ui.Measure(t, 15, FontKind.Display).X, MathF.Max(Ui.Measure(t1, 13, FontKind.Semi).X, Ui.Measure(t2, 12).X)) + 20;
            var box = new Rectangle(p.X + 14, p.Y + 12, bw, 62);
            if (box.X + box.Width > W - 8) box.X = p.X - 14 - bw;
            Ui.Shadow(box, 6, 3);
            Ui.Round(box, 6, new Color(10, 14, 20, 240));
            Ui.RoundLines(box, 6, 1, Ui.BorderHi);
            Ui.Text(t, box.X + 10, box.Y + 6, 15, Ui.Yellow, FontKind.Display);
            Ui.Text(t1, box.X + 10, box.Y + 25, 13, Ui.Text1, FontKind.Semi);
            Ui.Text(t2, box.X + 10, box.Y + 42, 12, Ui.Text2);
        }

        DrawSearch(searchRect);
        if (savesRect.Height > 0) DrawSaves(savesRect);
        DrawUpdate(W, H);
        if (_selected != null) DrawInfo(infoRect);

        // bottom bar: hints left, credits right
        var bar = new Rectangle(0, H - 34, W, 34);
        Raylib.DrawRectangleRec(bar, new Color(8, 11, 16, 225));
        Ui.HLine(0, W, H - 34);
        float hx = 16;
        foreach (var (k, t) in new[] { ("Rad", "Zoom"), ("Ziehen", "Verschieben"), ("Klick", "Flughafen wählen"), ("Tippen", "Suche ICAO / IATA / Stadt"), ("Enter", "Tower übernehmen") })
        {
            float kw = Ui.Measure(k, 11, FontKind.MonoBold).X + 12;
            Ui.KeyCap(k, new Rectangle(hx, H - 26, kw, 18));
            hx += kw + 6;
            Ui.Text(t, hx, H - 26, 13, Ui.Text2);
            hx += Ui.Measure(t, 13).X + 18;
        }
        string credits = "OurAirports · © OpenStreetMap-Mitwirkende (ODbL) · Natural Earth · NOAA AWC";
        float cw = Ui.Measure(credits, 12).X;
        if (hx + cw + 40 < W) Ui.Text(credits, W - 16 - cw, H - 25, 12, Ui.Alpha(Ui.Text2, 0.7f));
        if (_selected == null)
        {
            Logo.Wordmark(W - 20 - Logo.WordmarkWidth(24), 16, 24);
            Ui.TextRight(Ui.Version, W - 20, 50, 12, Ui.Text3, FontKind.Mono);
        }
    }

    void DrawGraticule(int W, int H)
    {
        int step = _zoom > 60 ? 5 : _zoom > 15 ? 10 : 30;
        var c = new Color(22, 36, 52, 255);
        for (int lon = -180; lon <= 180; lon += step)
        {
            var a = ToScreen(lon, -80); var b = ToScreen(lon, 80);
            if (a.X >= 0 && a.X <= W) Raylib.DrawLineV(new Vector2(a.X, MathF.Max(0, b.Y)), new Vector2(a.X, MathF.Min(H, a.Y)), c);
        }
        for (int lat = -80; lat <= 80; lat += step)
        {
            var a = ToScreen(_center.X - 179, lat);
            if (a.Y >= 0 && a.Y <= H) Raylib.DrawLineV(new Vector2(0, a.Y), new Vector2(W, a.Y), c);
        }
    }

    void DrawLines(List<WorldMapData.Line> lines, Color col, int W, int H)
    {
        var tl = ToGeo(new Vector2(0, 0)); var br = ToGeo(new Vector2(W, H));
        float spanLon = (W / _zoom);
        foreach (var l in lines)
        {
            if (l.MaxLat < br.Y - 1 || l.MinLat > tl.Y + 1) continue;
            if (spanLon < 300)
            {
                float lo = _center.X - spanLon / 2 - 1, hi = _center.X + spanLon / 2 + 1;
                bool vis = !(l.MaxLon < lo || l.MinLon > hi) || !(l.MaxLon - 360 < lo || l.MinLon - 360 > hi) || !(l.MaxLon + 360 < lo || l.MinLon + 360 > hi);
                if (!vis) continue;
            }
            Vector2 prev = ToScreen(l.Pts[0].X, l.Pts[0].Y);
            for (int i = 1; i < l.Pts.Length; i++)
            {
                var p = ToScreen(l.Pts[i].X, l.Pts[i].Y);
                if (MathF.Abs(p.X - prev.X) > W * 0.5f) { prev = p; continue; } // dateline wrap
                if (Vector2.DistanceSquared(p, prev) < 2.5f && i < l.Pts.Length - 1) continue;
                if (!((p.X < 0 && prev.X < 0) || (p.X > W && prev.X > W) || (p.Y < 0 && prev.Y < 0) || (p.Y > H && prev.Y > H)))
                    Raylib.DrawLineV(prev, p, col);
                prev = p;
            }
        }
    }


    public bool InstallRequested;

    /// <summary>Update notice bottom right: new version on GitHub, download progress, install and restart.</summary>
    void DrawUpdate(int W, int H)
    {
        var st = Updater.Status;
        if (st is Updater.State.Idle or Updater.State.Checking or Updater.State.UpToDate) return;
        var rel = Updater.Latest;
        var r = new Rectangle(W - 400, H - 34 - 14 - 112, 380, 112);
        Ui.Shadow(r, 10, 4);
        Ui.Card(r, new Color(14, 19, 27, 245), Ui.Alpha(st == Updater.State.Failed ? Ui.Bad : Ui.Good, 0.6f), 10);
        float x = r.X + 16, y = r.Y + 14;
        if (st == Updater.State.Failed)
        {
            Ui.Text("Update fehlgeschlagen", x, y, 15, Ui.Bad, FontKind.Semi);
            Ui.Text(Ui.Fit(Updater.Error, r.Width - 32, 12), x, y + 24, 12, Ui.Text2);
            if (Ui.Button(new Rectangle(x, r.Y + r.Height - 42, 140, 30), "Erneut prüfen", size: 13)) Updater.CheckInBackground();
            return;
        }
        Ui.Text("Neue Version verfügbar", x, y, 15, Ui.Text1, FontKind.Semi);
        Ui.Badge(rel!.Tag, x + Ui.Measure("Neue Version verfügbar", 15, FontKind.Semi).X + 10, y, Ui.Good);
        Ui.Text($"installiert: {Updater.Current}  ·  {rel.ZipSize / 1048576.0:0.0} MB", x, y + 22, 12, Ui.Text2);
        var br = new Rectangle(x, r.Y + r.Height - 44, r.Width - 32, 32);
        if (Updater.DevBuild)
        {
            Ui.Text("Entwickler-Build: bitte per git aktualisieren.", x, br.Y + 8, 12, Ui.Text3);
            return;
        }
        switch (st)
        {
            case Updater.State.Available:
                if (Ui.Button(br, "Herunterladen und installieren", primary: true, size: 14, tip: "Lädt das Release von GitHub; installiert wird beim Neustart")) Updater.DownloadInBackground();
                break;
            case Updater.State.Downloading:
                Ui.Round(br, 6, Ui.Surface);
                Ui.Round(new Rectangle(br.X, br.Y, br.Width * Updater.Progress, br.Height), 6, Ui.Alpha(Ui.Accent, 0.6f));
                Ui.TextCentered($"Lade … {Updater.Progress * 100:0} %", br, 13, Ui.Text1, FontKind.Semi);
                break;
            case Updater.State.Ready:
                if (Ui.Button(br, "Jetzt neu starten und installieren", primary: true, size: 14)) InstallRequested = true;
                break;
        }
    }

    /// <summary>Saved shifts, newest first: click loads, × deletes (with confirmation).</summary>
    void DrawSaves(Rectangle r)
    {
        Ui.Shadow(r, 10, 4);
        Ui.Card(r, new Color(14, 19, 27, 242), Ui.Border, 10);
        Ui.Caption("Gespeicherte Schichten", r.X + 16, r.Y + 14);
        Ui.TextRight($"{_saves.Count}", r.X + r.Width - 16, r.Y + 12, 12, Ui.Text3, FontKind.Semi);
        float y = r.Y + 38;
        foreach (var (path, g) in _saves.Take(6))
        {
            var rr = new Rectangle(r.X + 6, y, r.Width - 12, 48);
            var del = new Rectangle(rr.X + rr.Width - 34, rr.Y + 12, 24, 24);
            bool hovDel = Ui.MouseIn(del), hov = Ui.MouseIn(rr) && !hovDel;
            bool confirm = _confirmDelete == path;
            if (hov || hovDel || confirm) Ui.Round(rr, 6, confirm ? Ui.Alpha(Ui.Bad, 0.15f) : Ui.Surface);
            Ui.Text(g.Airport, rr.X + 10, rr.Y + 6, 17, Ui.Yellow, FontKind.Display);
            Ui.Text(Ui.Fit(g.AirportName, rr.Width - 150, 13, FontKind.Semi), rr.X + 66, rr.Y + 5, 13, Ui.Text1, FontKind.Semi);
            if (g.Auto) Ui.Badge("AUTO", del.X - 50, rr.Y + 6, Ui.Accent, null, 10, 16);
            string sub = confirm ? "Nochmal × klicken zum Löschen"
                : $"{g.SavedAt:dd.MM. HH:mm} · {(int)(g.T / 60)} min · {g.Score} Punkte · {g.Aircraft.Count} Lfz";
            Ui.Text(Ui.Fit(sub, rr.Width - 110, 11), rr.X + 66, rr.Y + 25, 11, confirm ? Ui.Bad : Ui.Text2);
            Ui.Round(del, 5, hovDel ? Ui.Alpha(Ui.Bad, 0.3f) : new Color(0, 0, 0, 0));
            Ui.TextCentered("×", del, 16, hovDel || confirm ? Ui.Bad : Ui.Text3, FontKind.Semi);
            if (hovDel) Ui.Tip("Spielstand löschen");
            else if (hov) Ui.Tip("Schicht fortsetzen");
            if (Raylib.IsMouseButtonPressed(MouseButton.Left) && !Ui.ClickConsumed)
            {
                if (hovDel)
                {
                    Ui.ClickConsumed = true;
                    if (confirm) { try { File.Delete(path); } catch { } _confirmDelete = null; _savesAt = -99; }
                    else _confirmDelete = path;
                }
                else if (hov) { Ui.ClickConsumed = true; LoadRequested = path; _confirmDelete = null; }
            }
            y += 52;
        }
    }

    void DrawSearch(Rectangle r)
    {
        Ui.Shadow(r, 10, 4);
        Ui.Card(r, new Color(14, 19, 27, 242), _search.Length > 0 ? Ui.Alpha(Ui.Accent, 0.7f) : Ui.Border, 10);
        // magnifier glyph
        var c = new Vector2(r.X + 24, r.Y + 22);
        Raylib.DrawRing(c, 6, 8, 0, 360, 24, Ui.Text2);
        Raylib.DrawLineEx(c + new Vector2(5.5f, 5.5f), c + new Vector2(11, 11), 2.5f, Ui.Text2);
        string shown = _search.Length == 0 ? "Flughafen suchen – z. B. EDDF, LHR, Zürich" : _search + (Ui.Pulse(1) > 0.5f ? "|" : "");
        Ui.Text(shown, r.X + 44, r.Y + 12, 17, _search.Length == 0 ? Ui.Text3 : Ui.Text1);
        if (_results.Count > 0) Ui.HLine(r.X + 8, r.X + r.Width - 8, r.Y + 45);
        for (int i = 0; i < _results.Count; i++)
        {
            var a = _results[i];
            var rr = new Rectangle(r.X + 6, r.Y + 50 + i * 34, r.Width - 12, 32);
            bool hov = Ui.MouseIn(rr);
            if (hov) Ui.Round(rr, 6, Ui.Surface);
            else if (i == 0) Ui.Round(rr, 6, Ui.Alpha(Ui.Surface, 0.45f));
            Ui.Text(a.Code, rr.X + 8, rr.Y + 7, 15, Ui.Yellow, FontKind.Display);
            Ui.Text(Ui.Fit(a.Name, rr.Width - 130, 13, FontKind.Semi), rr.X + 62, rr.Y + 2, 13, Ui.Text1, FontKind.Semi);
            Ui.Text(Ui.Fit($"{a.City}, {a.CountryName}", rr.Width - 130, 11), rr.X + 62, rr.Y + 17, 11, Ui.Text2);
            if (i == 0) Ui.KeyCap("Enter", new Rectangle(rr.X + rr.Width - 52, rr.Y + 7, 46, 18));
            if (hov && Raylib.IsMouseButtonPressed(MouseButton.Left))
            {
                Focus(a); _search = ""; _results.Clear(); Ui.ClickConsumed = true; break;
            }
        }
    }

    void DrawInfo(Rectangle r)
    {
        var a = _selected!;
        Ui.Shadow(r, 10, 5);
        Ui.Card(r, new Color(14, 19, 27, 245), Ui.Border, 10);
        float x = r.X + 20, w = r.Width - 40, y = r.Y + 18;
        Ui.Text(a.Code, x, y, 32, Ui.Yellow, FontKind.Display);
        float cx = x + Ui.Measure(a.Code, 32, FontKind.Display).X + 12;
        if (a.Iata.Length > 0) Ui.Badge(a.Iata, cx, y + 10, Ui.Text2, Ui.Surface, 12, 20, FontKind.MonoBold);
        string kind = a.Large ? "Großflughafen" : a.Type == "medium_airport" ? "Regionalflughafen" : "Kleiner Flughafen";
        float kw = Ui.Measure(kind, 11, FontKind.Semi).X + 12;
        Ui.Badge(kind, x + w - kw, y + 11, a.Large ? Ui.Warn : Ui.Text2);
        y += 42;
        Ui.Text(Ui.Fit(a.Name, w, 17, FontKind.Semi), x, y, 17, Ui.Text1, FontKind.Semi); y += 24;
        Ui.Text(Ui.Fit($"{a.City}, {a.CountryName}  ·  Elevation {a.ElevFt:0} ft", w, 13), x, y, 13, Ui.Text2); y += 28;

        Ui.Caption("Pisten", x, y); y += 18;
        foreach (var rw in a.Runways.Take(6))
        {
            var rr = new Rectangle(x - 6, y, w + 12, 24);
            Ui.Round(rr, 5, Ui.Alpha(Ui.Surface, 0.5f));
            Ui.Text($"{rw.LeIdent}/{rw.HeIdent}", x + 2, y + 4, 15, Ui.Text1, FontKind.Display);
            Ui.Text($"{rw.LengthFt * Geo.Ft:0} × {rw.WidthFt * Geo.Ft:0} m", x + 96, y + 5, 13, Ui.Text2, FontKind.Mono);
            Ui.TextRight(Ui.Fit(rw.Surface, 90, 12), x + w - 2, y + 5, 12, Ui.Text3);
            y += 28;
        }
        if (a.Runways.Count > 6) { Ui.Text($"+ {a.Runways.Count - 6} weitere", x, y, 12, Ui.Text3); y += 18; }
        y = MathF.Max(y + 10, r.Y + 270);

        Ui.HLine(r.X + 1, r.X + r.Width - 1, y - 4);
        y += 8;
        bool cached = File.Exists(OsmLoader.CachePath(a.Code));
        Raylib.DrawCircleV(new Vector2(x + 4, y + 8), 4, cached ? Ui.Good : Ui.Text3);
        Ui.Text(cached ? "Layout (OSM) liegt lokal vor" : "Layout wird aus OpenStreetMap geladen", x + 14, y, 13, cached ? Ui.Good : Ui.Text2);
        if (Records.Load().Of(a.Code) is { } rec) Ui.TextRight($"Bestwert {rec.Score} Pkt · Note {rec.Grade}", x + w, y, 12, Ui.Yellow, FontKind.Semi);
        y += 26;

        Ui.Caption("Verkehrsaufkommen", x, y); y += 18;
        string[] names = { "Gering", "Mittel", "Hoch" };
        var seg = new Rectangle(x, y, w, 34);
        Ui.Round(seg, 7, new Color(0, 0, 0, 90));
        float sw = (w - 8) / 3;
        for (int i = 0; i < 3; i++)
            if (Ui.Segment(new Rectangle(x + 3 + i * (sw + 1), y + 3, sw, 28), names[i], (int)Density == i, Ui.Accent, 13)) Density = (Density)i;
        y += 46;
        Ui.Caption("Verkehr", x, y); y += 18;
        var seg2 = new Rectangle(x, y, w, 34);
        Ui.Round(seg2, 7, new Color(0, 0, 0, 90));
        float hw = (w - 8) / 2;
        if (Ui.Segment(new Rectangle(x + 3, y + 3, hw, 28), "Simuliert", !LiveTraffic, Ui.Accent, 13, "Erfundene Flüge in der gewählten Dichte – funktioniert immer")) LiveTraffic = false;
        if (Ui.Segment(new Rectangle(x + 4 + hw, y + 3, hw, 28), "Echt (live)", LiveTraffic, Ui.Good, 13,
                       "Echte Anflüge mit Rufzeichen und Typ aus Live-ADS-B-Daten (adsb.lol, ODbL); ab 10 NM übernimmst du. Ohne Daten (Nacht, Nachtflugverbot) wird simuliert aufgefüllt."))
            LiveTraffic = true;
        y += 46;
        Ui.Caption("Optionen", x, y); y += 18;
        float ow = (w - 6) / 2;
        if (Ui.Segment(new Rectangle(x, y, ow, 28), LiveWeather ? "Echtwetter" : "Sim. Wetter", LiveWeather, Ui.Good, 12, LiveWeather ? "Aktuelles METAR von NOAA AWC (klicken: simuliertes Wetter)" : "Simuliertes Wetter (klicken: aktuelles METAR)")) LiveWeather = !LiveWeather;
        if (Ui.Segment(new Rectangle(x + ow + 6, y, ow, 28), "Wetterwechsel", WeatherChanges, Ui.Accent, 12, "Wind, Sicht und Wolken ändern sich: Fronten drehen den Wind (Pistenwechsel), Nebel bringt LVP-Betrieb")) WeatherChanges = !WeatherChanges;
        y += 34;
        if (Ui.Segment(new Rectangle(x, y, ow, 28), "Notfälle", Events, Ui.Bad, 12, "Gelegentliche PAN-PAN- und MAYDAY-Notfälle im Anflug")) Events = !Events;
        if (cached && Ui.Segment(new Rectangle(x + ow + 6, y, ow, 28), "Neu laden", ForceReload, Ui.Warn, 12, "Flughafen-Layout erneut aus OpenStreetMap laden")) ForceReload = !ForceReload;
        y += 34;
        if (Ui.Segment(new Rectangle(x, y, ow, 28), "Tagesgang", DailyPattern, Ui.Accent, 12, "Simulierter Verkehr folgt der Ortszeit: nachts ruhig, Spitzen morgens und abends, Nachtflugverbote (z. B. Frankfurt 23–5 Uhr)")) DailyPattern = !DailyPattern;
        // the introduction: calm traffic, step-by-step hints (pulses until it has been tried once)
        float tw = MathF.Round(w * 0.34f);
        var tr = new Rectangle(x, r.Y + r.Height - 62, tw, 44);
        if (!TutorialSeen) Ui.RoundLines(new Rectangle(tr.X - 3, tr.Y - 3, tr.Width + 6, tr.Height + 6), 9, 2, Ui.Alpha(Ui.Yellow, 0.35f + 0.5f * Ui.Pulse(1.2f)));
        if (Ui.Button(tr, "Einführung", size: 15, tip: "Geführter Einstieg: wenig Verkehr, keine Notfälle – jeder Schritt wird erklärt"))
        { StartRequested = a; TutorialRequested = true; }
        if (Ui.Button(new Rectangle(x + tw + 8, r.Y + r.Height - 62, w - tw - 8, 44), "Tower übernehmen", primary: true, size: 17, key: "Enter"))
            StartRequested = a;
    }
}
