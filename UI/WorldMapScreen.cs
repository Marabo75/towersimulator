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

    public AirportInfo? StartRequested;

    public WorldMapScreen(AirportDatabase db, WorldMapData map)
    {
        _db = db; _map = map;
        _center = new Vector2(10, MercY(48));
        _zoom = 6;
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
        var searchRect = new Rectangle(16, 16, 380, 40 + (_results.Count > 0 ? _results.Count * 30 + 6 : 0));
        var infoRect = new Rectangle(W - 420, 16, 404, 470);
        bool overUi = Raylib.CheckCollisionPointRec(mouse, searchRect) || (_selected != null && Raylib.CheckCollisionPointRec(mouse, infoRect));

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
        Raylib.ClearBackground(new Color(9, 18, 30, 255));
        DrawGraticule(W, H);
        DrawLines(_map.Borders, new Color(48, 66, 84, 255), W, H);
        DrawLines(_map.Coast, new Color(72, 130, 160, 255), W, H);

        _hover = null;
        float bestD = 12;
        foreach (var a in _db.Airports)
        {
            bool large = a.Large, medium = a.Type == "medium_airport";
            if (!large && !(medium && _zoom > 9) && !(_zoom > 40)) continue;
            var p = ToScreen((float)a.Lon, (float)a.Lat);
            if (p.X < -10 || p.Y < -10 || p.X > W + 10 || p.Y > H + 10) continue;
            float r = large ? 3.6f : medium ? 2.4f : 1.8f;
            Color c = large ? new Color(255, 170, 60, 255) : medium ? new Color(220, 210, 120, 220) : new Color(160, 170, 180, 200);
            Raylib.DrawCircleV(p, r, c);
            if ((large && _zoom > 35) || (medium && _zoom > 120) || _zoom > 400)
                Ui.Text(a.Code, p.X + 6, p.Y - 7, 13, Ui.Alpha(Ui.Text1, 0.85f));
            float d = Vector2.Distance(p, mouse);
            if (!overUi && d < bestD) { bestD = d; _hover = a; }
        }
        if (_selected != null)
        {
            var p = ToScreen((float)_selected.Lon, (float)_selected.Lat);
            float pulse = 9 + MathF.Sin((float)Raylib.GetTime() * 5) * 2;
            Raylib.DrawCircleLinesV(p, pulse, Ui.Accent);
            Raylib.DrawCircleLinesV(p, pulse + 1, Ui.Accent);
        }
        if (_hover != null)
        {
            var p = ToScreen((float)_hover.Lon, (float)_hover.Lat);
            Raylib.DrawCircleLinesV(p, 7, Color.White);
            string t = $"{_hover.Code}{(_hover.Iata.Length > 0 ? " / " + _hover.Iata : "")}  {_hover.Name}";
            string t2 = $"{_hover.City}, {_hover.CountryName}";
            var m = Ui.Measure(t, 15);
            var box = new Rectangle(p.X + 12, p.Y + 10, MathF.Max(m.X, Ui.Measure(t2, 13).X) + 16, 44);
            Raylib.DrawRectangleRec(box, new Color(10, 14, 20, 230));
            Raylib.DrawRectangleLinesEx(box, 1, Ui.Border);
            Ui.Text(t, box.X + 8, box.Y + 5, 15, Ui.Text1);
            Ui.Text(t2, box.X + 8, box.Y + 24, 13, Ui.Text2);
        }

        DrawSearch(searchRect);
        if (_selected != null) DrawInfo(infoRect);

        Ui.Text("Mausrad: Zoom  ·  Ziehen: Verschieben  ·  Klick: Flughafen wählen  ·  Tippen: Suche (ICAO/IATA/Stadt)", 16, H - 26, 14, Ui.Text2);
        string credits = "Daten: OurAirports · OpenStreetMap-Mitwirkende (ODbL) · Natural Earth · NOAA AWC";
        string ver = "TowerSim " + Ui.Version;
        float cw = Ui.Measure(credits, 13).X, vw = Ui.Measure(ver, 13).X;
        Raylib.DrawRectangleRec(new Rectangle(W - 24 - MathF.Max(cw, vw), H - 50, MathF.Max(cw, vw) + 24, 50), new Color(10, 14, 20, 200));
        Ui.Text(credits, W - 16 - cw, H - 26, 13, Ui.Alpha(Ui.Text2, 0.7f));
        Ui.Text(ver, W - 16 - vw, H - 46, 13, Ui.Alpha(Ui.Text2, 0.7f));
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

    void DrawSearch(Rectangle r)
    {
        Ui.PanelRect(r, new Color(16, 22, 30, 235));
        string shown = _search.Length == 0 ? "Flughafen suchen (z. B. EDDF, LHR, Zürich) …" : _search + ((int)(Raylib.GetTime() * 2) % 2 == 0 ? "|" : "");
        Ui.Text(shown, r.X + 12, r.Y + 10, 17, _search.Length == 0 ? Ui.Text2 : Ui.Text1);
        for (int i = 0; i < _results.Count; i++)
        {
            var a = _results[i];
            var rr = new Rectangle(r.X + 6, r.Y + 42 + i * 30, r.Width - 12, 28);
            bool hov = Ui.MouseIn(rr);
            if (hov) Raylib.DrawRectangleRec(rr, Ui.PanelHi);
            Ui.Text(a.Code, rr.X + 6, rr.Y + 5, 15, Ui.Yellow, true);
            Ui.Text(Ui.Fit($"{a.Name} – {a.City}", rr.Width - 70, 14), rr.X + 60, rr.Y + 6, 14, Ui.Text1);
            if (hov && Raylib.IsMouseButtonPressed(MouseButton.Left))
            {
                Focus(a); _search = ""; _results.Clear(); Ui.ClickConsumed = true; break;
            }
        }
    }

    void DrawInfo(Rectangle r)
    {
        var a = _selected!;
        Ui.PanelRect(r, new Color(16, 22, 30, 240));
        float x = r.X + 16, y = r.Y + 14;
        Ui.Text(a.Code + (a.Iata.Length > 0 ? "  ·  " + a.Iata : ""), x, y, 26, Ui.Yellow, true); y += 34;
        Ui.Text(Ui.Fit(a.Name, r.Width - 32, 17), x, y, 17, Ui.Text1); y += 24;
        Ui.Text($"{a.City}, {a.CountryName}", x, y, 14, Ui.Text2); y += 20;
        Ui.Text($"Elevation {a.ElevFt:0} ft  ·  {(a.Large ? "Großflughafen" : a.Type == "medium_airport" ? "Regionalflughafen" : "Kleiner Flughafen")}", x, y, 14, Ui.Text2); y += 28;
        Ui.Text("Pisten", x, y, 14, Ui.Text2); y += 20;
        foreach (var rw in a.Runways.Take(6))
        {
            Ui.Text($"{rw.LeIdent}/{rw.HeIdent}", x, y, 15, Ui.Text1, true);
            Ui.Text($"{rw.LengthFt * Geo.Ft:0} × {rw.WidthFt * Geo.Ft:0} m  {rw.Surface}", x + 100, y, 14, Ui.Text2);
            y += 20;
        }
        y = MathF.Max(y + 8, r.Y + 250);
        bool cached = File.Exists(OsmLoader.CachePath(a.Code));
        Ui.Text(cached ? "Layout (OSM) bereits heruntergeladen" : "Layout wird aus OpenStreetMap geladen", x, y, 13, cached ? Ui.Good : Ui.Text2); y += 24;

        Ui.Text("Verkehrsaufkommen", x, y, 14, Ui.Text2); y += 22;
        string[] names = { "Gering", "Mittel", "Hoch" };
        for (int i = 0; i < 3; i++)
        {
            var br = new Rectangle(x + i * 124, y, 118, 30);
            if (Ui.Button(br, names[i], active: (int)Density == i)) Density = (Density)i;
        }
        y += 40;
        if (Ui.Button(new Rectangle(x, y, 182, 28), LiveWeather ? "Echtwetter (METAR): an" : "Echtwetter: aus", active: LiveWeather, size: 13)) LiveWeather = !LiveWeather;
        if (cached && Ui.Button(new Rectangle(x + 190, y, 182, 28), ForceReload ? "Layout neu laden: ja" : "Layout neu laden: nein", active: ForceReload, size: 13)) ForceReload = !ForceReload;
        y += 40;
        if (Ui.Button(new Rectangle(x, r.Y + r.Height - 56, r.Width - 32, 42), "Tower übernehmen  (Enter)", primary: true, size: 18))
            StartRequested = a;
    }
}
