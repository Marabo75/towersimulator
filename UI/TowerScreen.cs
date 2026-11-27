using System.Numerics;
using Raylib_cs;

namespace TowerSim;

public sealed class TowerScreen
{
    readonly Simulation _sim;
    readonly AirportLayout L;
    Vector2 _cam;
    float _scale = 0.25f;          // px per metre
    Rectangle _map;
    Aircraft? _sel;
    float _speed = 1;
    bool _paused;
    bool _dragging; Vector2 _dragStart, _dragCam;
    float _stripScroll;
    GroundRoute? _preview; double _previewAt; int _previewKey;
    bool _confirmExit, _confirmJustOpened;
    public bool ExitRequested;

    const int TopH = 44, LeftW = 310, RightW = 330, BottomH = 190;

    public TowerScreen(Simulation sim)
    {
        _sim = sim; L = sim.L;
        ResetView();
    }

    public void DebugSpeed(float s) => _speed = s;

    public void DebugFocus(float scale, bool select)
    {
        var a = _sim.Traffic.Where(x => x.IsGround && x.Phase != Phase.Parked).OrderByDescending(x => x.Request != Req.None).FirstOrDefault() ?? _sim.Traffic.FirstOrDefault();
        if (a == null) return;
        _cam = a.Pos; _scale = scale;
        if (select) _sel = a;
    }

    void ResetView()
    {
        _cam = (L.Min + L.Max) / 2;
        var size = L.Max - L.Min;
        float w = Raylib.GetScreenWidth() - LeftW - RightW, h = Raylib.GetScreenHeight() - TopH - BottomH;
        _scale = MathF.Min(w / MathF.Max(size.X, 500), h / MathF.Max(size.Y, 500)) * 0.92f;
    }

    Vector2 W2S(Vector2 p) => new(_map.X + _map.Width / 2 + (p.X - _cam.X) * _scale, _map.Y + _map.Height / 2 - (p.Y - _cam.Y) * _scale);
    Vector2 S2W(Vector2 s) => new(_cam.X + (s.X - _map.X - _map.Width / 2) / _scale, _cam.Y - (s.Y - _map.Y - _map.Height / 2) / _scale);

    // ======================================================================== frame

    public void Frame()
    {
        int W = Raylib.GetScreenWidth(), H = Raylib.GetScreenHeight();
        _map = new Rectangle(LeftW, TopH, W - LeftW - RightW, H - TopH - BottomH);
        Ui.MouseBlocked = false; Ui.ClickConsumed = false;

        float dt = Raylib.GetFrameTime();
        if (!_paused && !_confirmExit) _sim.Update(MathF.Min(dt, 0.1f) * _speed);
        if (_sel != null && _sel.Phase == Phase.Gone) _sel = null;

        HandleKeys();
        HandleMap();

        Raylib.ClearBackground(Ui.Bg);
        Raylib.BeginScissorMode((int)_map.X, (int)_map.Y, (int)_map.Width, (int)_map.Height);
        DrawAirport();
        DrawApproaches();
        DrawRoutes();
        DrawTraffic();
        Raylib.EndScissorMode();
        DrawScaleBar();

        DrawTopBar(W);
        DrawStrips(new Rectangle(0, TopH, LeftW, H - TopH));
        DrawRightPanel(new Rectangle(W - RightW, TopH, RightW, H - TopH));
        DrawRadio(new Rectangle(LeftW, H - BottomH, W - LeftW - RightW, BottomH));
        if (_confirmExit) DrawConfirm(W, H);
    }

    // ======================================================================== input

    void HandleKeys()
    {
        if (_confirmExit) return;
        if (Raylib.IsKeyPressed(KeyboardKey.Space)) _paused = !_paused;
        if (Raylib.IsKeyPressed(KeyboardKey.One)) _speed = 1;
        if (Raylib.IsKeyPressed(KeyboardKey.Two)) _speed = 2;
        if (Raylib.IsKeyPressed(KeyboardKey.Three)) _speed = 4;
        if (Raylib.IsKeyPressed(KeyboardKey.Four)) _speed = 8;
        if (Raylib.IsKeyPressed(KeyboardKey.Home)) ResetView();
        if (Raylib.IsKeyPressed(KeyboardKey.F) && _sel != null) _cam = _sel.Pos;
        if (Raylib.IsKeyPressed(KeyboardKey.F2)) _sim.Voice.Enabled = !_sim.Voice.Enabled;
        if (Raylib.IsKeyPressed(KeyboardKey.Tab))
        {
            var req = _sim.Traffic.Where(a => a.Request != Req.None && !a.Standby).OrderBy(a => a.RequestTime).ToList();
            if (req.Count > 0)
            {
                int i = _sel != null ? req.IndexOf(_sel) : -1;
                _sel = req[(i + 1) % req.Count];
            }
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Escape))
        {
            if (_sel != null && _sel.Via.Count > 0) _sel.Via.Clear();
            else if (_sel != null) _sel = null;
            else { _confirmExit = true; _confirmJustOpened = true; }
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace) && _sel != null && _sel.Via.Count > 0) _sel.Via.RemoveAt(_sel.Via.Count - 1);

        if (_sel != null)
        {
            var cmds = _sim.Commands(_sel);
            if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter))
            {
                var p = cmds.FirstOrDefault(c => c.Primary);
                p?.Run();
                return;
            }
            foreach (var c in cmds)
            {
                if (c.Key.Length != 1) continue;
                var k = (KeyboardKey)char.ToUpperInvariant(c.Key[0]);
                if (Raylib.IsKeyPressed(k)) { c.Run(); break; }
            }
        }
    }

    void HandleMap()
    {
        var m = Raylib.GetMousePosition();
        bool inMap = Raylib.CheckCollisionPointRec(m, _map) && !_confirmExit;
        if (inMap)
        {
            float wheel = Raylib.GetMouseWheelMove();
            if (wheel != 0)
            {
                var before = S2W(m);
                _scale = Math.Clamp(_scale * MathF.Pow(1.2f, wheel), 0.004f, 12f);
                var after = S2W(m);
                _cam += before - after;
            }
            if (Raylib.IsMouseButtonPressed(MouseButton.Left) || Raylib.IsMouseButtonPressed(MouseButton.Right) || Raylib.IsMouseButtonPressed(MouseButton.Middle))
            {
                _dragging = true; _dragStart = m; _dragCam = _cam;
            }
        }
        bool down = Raylib.IsMouseButtonDown(MouseButton.Left) || Raylib.IsMouseButtonDown(MouseButton.Right) || Raylib.IsMouseButtonDown(MouseButton.Middle);
        if (_dragging && down)
        {
            var d = m - _dragStart;
            if (d.Length() > 4) _cam = _dragCam + new Vector2(-d.X, d.Y) / _scale;
        }
        if (_dragging && !down)
        {
            _dragging = false;
            if (Vector2.Distance(m, _dragStart) < 4 && Raylib.IsMouseButtonReleased(MouseButton.Left))
                MapClick(m);
        }
    }

    void MapClick(Vector2 m)
    {
        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl) || Raylib.IsKeyDown(KeyboardKey.LeftShift);
        if (ctrl && _sel != null && _sel.IsGround)
        {
            var w = S2W(m);
            int n = L.NearestNode(w, x => x.OnRunway == null || true);
            if (n >= 0 && Vector2.Distance(W2S(L.Nodes[n].P), m) < 40)
            {
                _sel.Via.Add(n);
                _previewAt = 0;
            }
            return;
        }
        Aircraft? best = null; float bd = 18;
        foreach (var a in _sim.Traffic)
        {
            float d = Vector2.Distance(W2S(a.Pos), m);
            float r = MathF.Max(10, a.Type.LengthM * 0.5f * _scale);
            if (d < MathF.Max(bd, r) && (best == null || d < Vector2.Distance(W2S(best.Pos), m))) { best = a; bd = d; }
        }
        _sel = best;
        _previewAt = 0;
    }

    // ======================================================================== map drawing

    static readonly Color Grass = new(30, 38, 33, 255);
    static readonly Color Apron = new(58, 62, 68, 255);
    static readonly Color Taxi = new(74, 78, 86, 255);
    static readonly Color RwyCol = new(34, 35, 39, 255);
    static readonly Color Building = new(70, 88, 112, 255);
    static readonly Color CenterYellow = new(200, 165, 40, 255);

    void Tri(Vector2 a, Vector2 b, Vector2 c, Color col) => Raylib.DrawTriangle(W2S(a), W2S(b), W2S(c), col);

    void DrawAirport()
    {
        Raylib.DrawRectangleRec(_map, Grass);
        foreach (var p in L.Aprons)
        {
            for (int i = 0; i + 2 < p.Tris.Count; i += 3) Tri(p.Tris[i], p.Tris[i + 1], p.Tris[i + 2], Apron);
            for (int i = 0; i + 2 < p.HoleTris.Count; i += 3) Tri(p.HoleTris[i], p.HoleTris[i + 1], p.HoleTris[i + 2], Grass);
        }
        // taxiway pavement
        foreach (var w in L.Ways)
        {
            if (w.Kind == EdgeKind.Stand) continue;
            float px = MathF.Max(1.2f, w.Width * _scale);
            var col = w.Kind == EdgeKind.Taxilane ? Apron : Taxi;
            for (int i = 1; i < w.Pts.Length; i++)
            {
                var a = W2S(w.Pts[i - 1]); var b = W2S(w.Pts[i]);
                Raylib.DrawLineEx(a, b, px, col);
                if (px > 3) Raylib.DrawCircleV(b, px / 2, col);
            }
            if (px > 3) Raylib.DrawCircleV(W2S(w.Pts[0]), px / 2, col);
        }
        // runways
        foreach (var r in L.Runways) DrawRunway(r);
        // centre lines
        if (_scale > 0.12f)
        {
            foreach (var w in L.Ways)
            {
                var col = w.Kind == EdgeKind.Stand ? Ui.Alpha(CenterYellow, 0.45f) : Ui.Alpha(CenterYellow, 0.8f);
                for (int i = 1; i < w.Pts.Length; i++) Raylib.DrawLineV(W2S(w.Pts[i - 1]), W2S(w.Pts[i]), col);
            }
        }
        foreach (var p in L.Buildings)
        {
            for (int i = 0; i + 2 < p.Tris.Count; i += 3) Tri(p.Tris[i], p.Tris[i + 1], p.Tris[i + 2], Building);
            for (int i = 0; i < p.Outer.Count; i++)
                Raylib.DrawLineV(W2S(p.Outer[i]), W2S(p.Outer[(i + 1) % p.Outer.Count]), new Color(100, 125, 155, 255));
        }
        if (_scale > 0.2f)
            foreach (var (a, b) in L.HoldBars) Raylib.DrawLineEx(W2S(a), W2S(b), MathF.Max(1.5f, 1.2f * _scale), new Color(230, 70, 60, 230));

        // stands
        if (_scale > 0.35f)
            foreach (var s in L.Stands)
            {
                var p = W2S(s.P);
                if (!Raylib.CheckCollisionPointRec(p, _map)) continue;
                Raylib.DrawCircleV(p, 2.2f, new Color(200, 200, 120, 160));
                if (_scale > 0.7f) Ui.Text(s.Ref, p.X + 4, p.Y + 3, 11, new Color(210, 210, 150, 200));
            }
        // taxiway labels
        if (_scale > 0.22f)
            foreach (var lb in L.TaxiLabels)
            {
                var p = W2S(lb.P);
                if (!Raylib.CheckCollisionPointRec(p, _map)) continue;
                var ms = Ui.Measure(lb.Text, 12, true);
                var r = new Rectangle(p.X - ms.X / 2 - 3, p.Y - ms.Y / 2 - 1, ms.X + 6, ms.Y + 2);
                Raylib.DrawRectangleRec(r, new Color(15, 15, 15, 220));
                Ui.Text(lb.Text, r.X + 3, r.Y + 1, 12, Ui.Yellow, true);
            }
    }

    void DrawRunway(Runway r)
    {
        var n = new Vector2(-r.Dir.Y, r.Dir.X) * (r.Width / 2);
        Vector2 a = r.P1 + n, b = r.P2 + n, c = r.P2 - n, d = r.P1 - n;
        Tri(a, b, c, RwyCol); Tri(a, c, d, RwyCol);
        var edge = new Color(220, 220, 220, 200);
        float lw = MathF.Max(1, 0.9f * _scale);
        Raylib.DrawLineEx(W2S(a), W2S(b), lw, edge);
        Raylib.DrawLineEx(W2S(d), W2S(c), lw, edge);
        // dashed centre line
        if (_scale > 0.05f)
        {
            for (float s = 60; s < r.Length - 60; s += 50)
                Raylib.DrawLineEx(W2S(r.P1 + r.Dir * s), W2S(r.P1 + r.Dir * MathF.Min(s + 30, r.Length)), MathF.Max(1, 0.9f * _scale), new Color(235, 235, 235, 180));
        }
        foreach (var e in r.Ends)
        {
            // threshold bar and designator
            var tn = new Vector2(-e.Dir.Y, e.Dir.X) * (r.Width / 2 - 1);
            Raylib.DrawLineEx(W2S(e.Threshold + tn), W2S(e.Threshold - tn), MathF.Max(1.5f, 3 * _scale), Color.White);
            int fs = (int)Math.Clamp(r.Width * _scale * 0.55f, 12, 26);
            var col = e.Use switch
            {
                RunwayUse.Both => Ui.Yellow,
                RunwayUse.Arr => Ui.Accent,
                RunwayUse.Dep => Ui.Good,
                _ => new Color(200, 200, 200, 200)
            };
            var ms = Ui.Measure(e.Ident, fs, true);
            // designator just outside the pavement end, on the approach side
            var c0 = W2S(e.Start) - Vector2.Normalize(new Vector2(e.Dir.X, -e.Dir.Y)) * (ms.X * 0.6f + 14);
            var box = new Rectangle(c0.X - ms.X / 2 - 3, c0.Y - ms.Y / 2, ms.X + 6, ms.Y);
            Raylib.DrawRectangleRec(box, new Color(10, 12, 16, 200));
            Ui.Text(e.Ident, box.X + 3, box.Y, fs, col, true);
        }
    }

    void DrawApproaches()
    {
        foreach (var e in _sim.ArrEnds)
        {
            var thr = e.Threshold;
            var far = thr - e.Dir * Simulation.SpawnDistNm * 1.15f * Geo.Nm;
            var col = new Color(80, 170, 255, 90);
            Raylib.DrawLineV(W2S(thr), W2S(far), col);
            var perp = new Vector2(-e.Dir.Y, e.Dir.X);
            for (int nm = 1; nm <= 11; nm++)
            {
                var p = thr - e.Dir * nm * Geo.Nm;
                float len = (nm % 5 == 0 ? 300 : 150);
                Raylib.DrawLineV(W2S(p + perp * len), W2S(p - perp * len), col);
            }
        }
        foreach (var e in _sim.DepEnds)
        {
            var end = e.Opp.Start;
            var p2 = end + e.Dir * 2500;
            Raylib.DrawLineV(W2S(end), W2S(p2), new Color(110, 220, 140, 60));
        }
    }

    void DrawRoutes()
    {
        if (_sel == null) return;
        if (_sel.Route != null && _sel.IsGround)
        {
            var r = _sel.Route;
            int si = r.SegIndex(_sel.S);
            Vector2 prev = W2S(_sel.Pos);
            for (int i = si + 1; i < r.Pts.Count; i++)
            {
                var p = W2S(r.Pts[i]);
                Raylib.DrawLineEx(prev, p, 2.5f, new Color(60, 220, 255, 200));
                prev = p;
            }
            foreach (var h in r.Holds)
            {
                if (h.S < _sel.S) continue;
                var hp = r.PointAt(h.S); var d = r.DirAt(h.S);
                var n = new Vector2(-d.Y, d.X) * 14;
                Raylib.DrawLineEx(W2S(hp + n), W2S(hp - n), 4, h.Cleared ? Ui.Good : Ui.Bad);
            }
        }
        // preview of the taxi instruction
        int key = _sel.Id * 1000 + (int)_sel.Phase * 10 + _sel.Via.Count;
        if (_previewKey != key || Raylib.GetTime() - _previewAt > 1.0)
        {
            _preview = _sim.PreviewRoute(_sel);
            _previewAt = Raylib.GetTime();
            _previewKey = key;
        }
        if (_preview != null)
        {
            for (int i = 1; i < _preview.Pts.Count; i++)
            {
                if (i % 2 == 0) continue;
                Raylib.DrawLineEx(W2S(_preview.Pts[i - 1]), W2S(_preview.Pts[i]), 2.5f, new Color(255, 90, 220, 220));
            }
            for (int i = 1; i < _preview.Pts.Count; i++)
                Raylib.DrawLineEx(W2S(_preview.Pts[i - 1]), W2S(_preview.Pts[i]), 1.2f, new Color(255, 90, 220, 160));
            foreach (var h in _preview.Holds)
            {
                var hp = _preview.PointAt(h.S); var d = _preview.DirAt(h.S);
                var n = new Vector2(-d.Y, d.X) * 14;
                Raylib.DrawLineEx(W2S(hp + n), W2S(hp - n), 3, Ui.Warn);
            }
        }
        foreach (int v in _sel.Via)
        {
            var p = W2S(L.Nodes[v].P);
            Raylib.DrawCircleV(p, 6, new Color(255, 90, 220, 255));
            Raylib.DrawCircleLinesV(p, 6, Color.White);
        }
    }

    Color AcColor(Aircraft a)
    {
        if (a.Collided) return Ui.Bad;
        if (a == _sel) return Ui.Yellow;
        if (a.Phase is Phase.Parked) return new Color(125, 130, 140, 255);
        if (a.Phase is Phase.AtStand && a.Request == Req.None) return new Color(150, 165, 150, 255);
        return a.IsArrival ? new Color(95, 175, 255, 255) : new Color(110, 225, 145, 255);
    }

    void DrawTraffic()
    {
        double t = Raylib.GetTime();
        // parked first, then ground, then airborne
        foreach (var a in _sim.Traffic.OrderBy(a => a.Phase == Phase.Parked ? 0 : a.IsGround ? 1 : 2))
        {
            var col = AcColor(a);
            float k = 1;
            float lenPx = a.Type.LengthM * _scale;
            if (lenPx < 11) k = 11 / lenPx;
            DrawShape(a, col, k);
            if (a.Request != Req.None && !a.Standby && (int)(t * 3) % 2 == 0)
                Raylib.DrawCircleLinesV(W2S(a.Pos), MathF.Max(12, lenPx * k * 0.7f), Ui.Warn);
            if (a == _sel) Raylib.DrawCircleLinesV(W2S(a.Pos), MathF.Max(14, lenPx * k * 0.75f), Ui.Yellow);
        }
        // labels
        foreach (var a in _sim.Traffic)
        {
            if (a.Phase == Phase.Parked && a != _sel && _scale < 0.8f) continue;
            var p = W2S(a.Pos);
            if (!Raylib.CheckCollisionPointRec(p, _map)) continue;
            string l1 = a.Callsign;
            string l2 = a.Airborne
                ? $"{a.Type.Icao}/{a.Type.WakeLetter} {(int)((a.Alt + _sim.Apt.ElevFt) / 100):000} {a.SpeedKt:0}"
                : $"{a.Type.Icao}/{a.Type.WakeLetter} {(a.Speed > 0.5f ? a.SpeedKt.ToString("0") + "kt" : "")}";
            var off = new Vector2(14, -30);
            var lp = p + off;
            var w1 = Ui.Measure(l1, 13, true).X; var w2 = Ui.Measure(l2, 11, true).X;
            var box = new Rectangle(lp.X - 2, lp.Y - 1, MathF.Max(w1, w2) + 6, 28);
            Raylib.DrawLineV(p, new Vector2(box.X, box.Y + box.Height), Ui.Alpha(AcColor(a), 0.6f));
            Raylib.DrawRectangleRec(box, new Color(10, 12, 16, a == _sel ? 230 : 170));
            Ui.Text(l1, lp.X + 1, lp.Y, 13, AcColor(a), true);
            Ui.Text(l2, lp.X + 1, lp.Y + 14, 11, Ui.Text2, true);
        }
    }

    void DrawShape(Aircraft a, Color col, float k)
    {
        float Lm = a.Type.LengthM * k, Wm = a.Type.SpanM * k;
        var f = Geo.HeadingVec(a.Heading);
        var r = new Vector2(f.Y, -f.X);
        Vector2 P(float x, float y) => W2S(a.Pos + r * x + f * y);
        float fw = MathF.Max(Lm * 0.055f, 1.2f * k);
        // fuselage
        Raylib.DrawTriangle(P(-fw, 0.5f * Lm - fw * 2.2f), P(0, 0.5f * Lm), P(fw, 0.5f * Lm - fw * 2.2f), col);
        var a1 = P(-fw, 0.5f * Lm - fw * 2.2f); var b1 = P(fw, 0.5f * Lm - fw * 2.2f);
        var c1 = P(fw * 0.6f, -0.5f * Lm); var d1 = P(-fw * 0.6f, -0.5f * Lm);
        Raylib.DrawTriangle(a1, b1, c1, col); Raylib.DrawTriangle(a1, c1, d1, col);
        // wings (swept)
        float rootF = 0.12f * Lm, rootA = -0.06f * Lm, tipF = -0.10f * Lm, tipA = -0.17f * Lm;
        if (!a.Type.Jet) { tipF = 0.08f * Lm; tipA = 0.0f; rootF = 0.12f * Lm; rootA = -0.02f * Lm; }
        foreach (int s in new[] { -1, 1 })
        {
            var w1 = P(s * fw, rootF); var w2 = P(s * Wm / 2, tipF); var w3 = P(s * Wm / 2, tipA); var w4 = P(s * fw, rootA);
            Raylib.DrawTriangle(w1, w2, w3, col); Raylib.DrawTriangle(w1, w3, w4, col);
            var t1 = P(s * fw * 0.6f, -0.36f * Lm); var t2 = P(s * Wm * 0.17f, -0.46f * Lm); var t3 = P(s * Wm * 0.17f, -0.50f * Lm); var t4 = P(s * fw * 0.6f, -0.48f * Lm);
            Raylib.DrawTriangle(t1, t2, t3, col); Raylib.DrawTriangle(t1, t3, t4, col);
        }
    }

    void DrawScaleBar()
    {
        float[] opts = { 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 };
        float m = opts.FirstOrDefault(o => o * _scale > 80, 20000);
        float px = m * _scale;
        var p = new Vector2(_map.X + 16, _map.Y + _map.Height - 22);
        Raylib.DrawLineEx(p, p + new Vector2(px, 0), 2, Ui.Text2);
        Raylib.DrawLineEx(p, p + new Vector2(0, -6), 2, Ui.Text2);
        Raylib.DrawLineEx(p + new Vector2(px, 0), p + new Vector2(px, -6), 2, Ui.Text2);
        Ui.Text(m >= 1000 ? $"{m / 1000:0} km" : $"{m:0} m", p.X + px + 6, p.Y - 9, 12, Ui.Text2);
        // north arrow
        var na = new Vector2(_map.X + _map.Width - 24, _map.Y + 28);
        Raylib.DrawTriangle(na + new Vector2(0, -12), na + new Vector2(-6, 6), na + new Vector2(6, 6), Ui.Text2);
        Ui.Text("N", na.X - 4, na.Y + 8, 12, Ui.Text2);
        Ui.Text("Karte: © OpenStreetMap-Mitwirkende (ODbL)", _map.X + _map.Width - 250, _map.Y + _map.Height - 18, 11, Ui.Alpha(Ui.Text2, 0.7f));
        if (_paused) Ui.Text("PAUSE", _map.X + _map.Width / 2 - 30, _map.Y + 12, 22, Ui.Warn);
    }

    // ======================================================================== panels

    void DrawTopBar(int W)
    {
        var r = new Rectangle(0, 0, W, TopH);
        Ui.PanelRect(r, new Color(14, 17, 22, 255));
        Ui.Text(_sim.Apt.Code, 14, 9, 22, Ui.Yellow, true);
        Ui.Text(Ui.Fit(_sim.Station, 220, 15), 86, 13, 15, Ui.Text1);
        Ui.Text(_sim.Utc.ToString("HH:mm:ss") + "Z", 320, 10, 20, Ui.Text1, true);
        string metar = (_sim.Wx.Live ? "" : "") + _sim.Wx.Raw;
        Ui.Text($"ATIS {_sim.Atis}", 450, 6, 13, Ui.Accent);
        Ui.Text($"QNH {_sim.Wx.Qnh}  {Phrase.WindText(_sim.Wx)}", 450, 22, 13, Ui.Text1);
        Ui.Text(Ui.Fit(metar, W - 1180, 12), 640, 15, 12, Ui.Text2, true);

        float x = W - 520;
        Ui.Text($"Punkte {_sim.Score}", x, 12, 18, _sim.Score >= 0 ? Ui.Good : Ui.Bad);
        Ui.Text($"Ldg {_sim.Landings}  Dep {_sim.Departures}  G/A {_sim.GoArounds}", x + 120, 15, 13, Ui.Text2);
        float bx = W - 260;
        if (Ui.Button(new Rectangle(bx, 8, 44, 28), _paused ? "▶" : "II", active: _paused)) _paused = !_paused;
        float[] sp = { 1, 2, 4, 8 };
        for (int i = 0; i < 4; i++)
            if (Ui.Button(new Rectangle(bx + 50 + i * 48, 8, 44, 28), $"{sp[i]}×", active: _speed == sp[i] && !_paused)) { _speed = sp[i]; _paused = false; }
    }

    IEnumerable<Aircraft> StripOrder()
    {
        var arr = _sim.Traffic.Where(a => a.IsArrival && a.Phase != Phase.Parked)
            .OrderBy(a => a.Phase == Phase.Final ? 1 : 0).ThenBy(a => a.Phase == Phase.Final ? a.Dist : 0);
        var dep = _sim.Traffic.Where(a => !a.IsArrival)
            .OrderByDescending(a => a.Phase).ThenBy(a => a.SpawnTime);
        return arr.Concat(dep);
    }

    void DrawStrips(Rectangle r)
    {
        Ui.PanelRect(r);
        var list = StripOrder().ToList();
        if (Ui.MouseIn(r)) _stripScroll = MathF.Max(0, _stripScroll - Raylib.GetMouseWheelMove() * 40);
        float y = r.Y + 8 - _stripScroll;
        Raylib.BeginScissorMode((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height);
        bool arrHeader = false, depHeader = false;
        double t = Raylib.GetTime();
        foreach (var a in list)
        {
            if (a.IsArrival && !arrHeader) { Ui.Text("ANKUNFT", r.X + 10, y, 13, Ui.Accent); y += 20; arrHeader = true; }
            if (!a.IsArrival && !depHeader) { y += 4; Ui.Text("ABFLUG", r.X + 10, y, 13, Ui.Good); y += 20; depHeader = true; }
            var sr = new Rectangle(r.X + 6, y, r.Width - 12, 52);
            bool req = a.Request != Req.None && !a.Standby;
            Color bg = a == _sel ? new Color(58, 56, 30, 255) : Ui.PanelHi;
            Raylib.DrawRectangleRec(sr, bg);
            Raylib.DrawRectangleRec(new Rectangle(sr.X, sr.Y, 5, sr.Height), a.IsArrival ? new Color(70, 150, 240, 255) : new Color(80, 200, 120, 255));
            if (req) Raylib.DrawRectangleLinesEx(sr, (int)(t * 3) % 2 == 0 ? 2 : 1, Ui.Warn);
            Ui.Text(a.Callsign, sr.X + 12, sr.Y + 4, 16, a.Collided ? Ui.Bad : Ui.Text1, true);
            Ui.Text($"{a.Type.Icao}/{a.Type.WakeLetter}", sr.X + 112, sr.Y + 6, 13, Ui.Text2, true);
            string rw = a.Rwy?.Ident ?? "";
            Ui.Text(rw, sr.X + sr.Width - 40, sr.Y + 4, 15, Ui.Yellow, true);
            string route = a.IsArrival ? $"{a.OtherAirport}→{_sim.Apt.Code}" : $"{_sim.Apt.Code}→{a.OtherAirport}";
            Ui.Text(route, sr.X + 175, sr.Y + 6, 12, Ui.Text2, true);
            string st = _sim.StatusOf(a);
            if (a.Stand != null) st += $"  · {a.Stand.Ref}";
            Ui.Text(Ui.Fit(st, sr.Width - 20, 13), sr.X + 12, sr.Y + 28, 13, req ? Ui.Warn : Ui.Text1);
            if (Ui.MouseIn(sr) && Ui.MouseIn(r) && Raylib.IsMouseButtonPressed(MouseButton.Left))
            {
                if (_sel == a) _cam = a.Pos;
                _sel = a; _previewAt = 0;
            }
            y += 56;
        }
        Raylib.EndScissorMode();
        float total = y + _stripScroll - r.Y;
        _stripScroll = Math.Clamp(_stripScroll, 0, MathF.Max(0, total - r.Height + 20));
    }

    void DrawRightPanel(Rectangle r)
    {
        Ui.PanelRect(r);
        float x = r.X + 12, y = r.Y + 10, w = r.Width - 24;
        if (_sel != null)
        {
            var a = _sel;
            Ui.Text(a.Callsign, x, y, 24, Ui.Yellow, true); y += 30;
            Ui.Text(Ui.Fit($"„{a.Spoken}“", w, 13), x, y, 13, Ui.Text2); y += 18;
            Ui.Text(Ui.Fit($"{a.AirlineName} · {a.Type.Name}", w, 14), x, y, 14, Ui.Text1); y += 20;
            Ui.Text($"Wirbelschleppe {a.Type.WakeLetter} · Spannweite {a.Type.SpanM:0.0} m · Squawk {a.Squawk}", x, y, 12, Ui.Text2); y += 18;
            string from = a.IsArrival ? $"von {a.OtherAirport}" : $"nach {a.OtherAirport}";
            Ui.Text($"{from} · Piste {a.Rwy?.Ident ?? "-"} · Stand {a.Stand?.Ref ?? "-"}", x, y, 13, Ui.Text1); y += 20;
            string fl = a.Airborne ? $"{a.Alt + _sim.Apt.ElevFt:0} ft · {a.SpeedKt:0} kt · Kurs {a.Heading:000}°" : $"{a.SpeedKt:0} kt · Kurs {a.Heading:000}°";
            Ui.Text(fl, x, y, 13, Ui.Text2); y += 20;
            Ui.Text(Ui.Fit(_sim.StatusOf(a), w, 15), x, y, 15, a.Request != Req.None ? Ui.Warn : Ui.Good); y += 26;

            var cmds = _sim.Commands(a);
            foreach (var c in cmds)
            {
                var br = new Rectangle(x, y, w, 32);
                if (Ui.Button(br, c.Label, c.Primary, c.Danger, key: c.Key.Length > 0 ? c.Key : null)) { c.Run(); _previewAt = 0; }
                y += 36;
                if (y > r.Y + r.Height - 330) break;
            }
            if (a.IsGround && a.Phase is not (Phase.Parked or Phase.AtStand or Phase.TakeoffRoll))
            {
                Ui.Text("Strg+Klick: Wegpunkt · Rücktaste: entfernen", x, y + 2, 12, Ui.Text2);
                y += 18;
                if (a.Via.Count > 0) { Ui.Text($"{a.Via.Count} Wegpunkt(e) – Route neu berechnen mit Befehl", x, y + 2, 12, Ui.Accent); y += 18; }
            }
            if (cmds.Count == 0) { Ui.Text("Keine Anweisungen nötig.", x, y, 13, Ui.Text2); y += 20; }
        }
        else
        {
            Ui.Text("Kein Luftfahrzeug ausgewählt", x, y, 16, Ui.Text2); y += 26;
            string[] help =
            {
                "Klick auf Flugzeug/Streifen: auswählen",
                "Tab: nächste offene Anfrage",
                "Enter: empfohlene Anweisung",
                "Buchstaben: Tastenkürzel der Befehle",
                "Strg+Klick: Rollweg-Wegpunkt setzen",
                "Mausrad / Ziehen: Zoom / Verschieben",
                "Leertaste: Pause · 1–4: Zeitraffer",
                "F: Auswahl zentrieren · Pos1: Übersicht",
                "F2: Sprachausgabe · Esc: Menü",
            };
            foreach (var h in help) { Ui.Text(h, x, y, 13, Ui.Text1); y += 19; }
        }

        // runway configuration
        float cy = r.Y + r.Height - 300;
        Raylib.DrawLineV(new Vector2(r.X, cy - 10), new Vector2(r.X + r.Width, cy - 10), Ui.Border);
        Ui.Text("PISTENBETRIEB", x, cy, 13, Ui.Text2);
        if (Ui.Button(new Rectangle(x + w - 120, cy - 4, 120, 22), "nach Wind", size: 12)) _sim.ConfigureRunwaysForWind();
        cy += 24;
        foreach (var e in L.AllEnds.Where(e => e.Usable).Take(10))
        {
            float hw = _sim.Wx.Headwind(e.Heading), xw = _sim.Wx.Crosswind(e.Heading);
            Ui.Text(e.Ident, x, cy + 4, 15, Ui.Text1, true);
            Ui.Text($"{(hw >= 0 ? "Gegen" : "Rücken")} {MathF.Abs(hw):0} · Quer {MathF.Abs(xw):0} kt", x + 48, cy + 6, 11, hw < -2 ? Ui.Warn : Ui.Text2);
            bool arr = e.Arr, dep = e.Dep;
            if (Ui.Button(new Rectangle(x + w - 118, cy, 56, 24), "ARR", active: arr, size: 12))
                e.Use = (!arr, dep) switch { (true, true) => RunwayUse.Both, (true, false) => RunwayUse.Arr, (false, true) => RunwayUse.Dep, _ => RunwayUse.Off };
            if (Ui.Button(new Rectangle(x + w - 58, cy, 56, 24), "DEP", active: dep, size: 12))
                e.Use = (arr, !dep) switch { (true, true) => RunwayUse.Both, (true, false) => RunwayUse.Arr, (false, true) => RunwayUse.Dep, _ => RunwayUse.Off };
            cy += 28;
            if (cy > r.Y + r.Height - 50) break;
        }
        float by = r.Y + r.Height - 40;
        if (_sim.Voice.Available)
        {
            if (Ui.Button(new Rectangle(x, by, w / 2 - 4, 30), _sim.Voice.Enabled ? "Sprache: an (F2)" : "Sprache: aus (F2)", active: _sim.Voice.Enabled, size: 13))
                _sim.Voice.Enabled = !_sim.Voice.Enabled;
        }
        else Ui.Text("Keine TTS-Stimme gefunden", x, by + 8, 12, Ui.Text2);
        if (Ui.Button(new Rectangle(x + w / 2 + 4, by, w / 2 - 4, 30), "Weltkarte (Esc)", size: 13)) _confirmExit = true;
    }

    void DrawRadio(Rectangle r)
    {
        Ui.PanelRect(r, new Color(12, 15, 19, 255));
        Ui.Text($"FUNK  {_sim.Station}", r.X + 10, r.Y + 6, 12, Ui.Text2);
        float lh = 17;
        int lines = (int)((r.Height - 28) / lh);
        var msgs = _sim.Log.Skip(Math.Max(0, _sim.Log.Count - lines)).ToList();
        float y = r.Y + 24;
        foreach (var m in msgs)
        {
            var c = m.Kind switch
            {
                MsgKind.Atc => Ui.Text1,
                MsgKind.Pilot => new Color(120, 210, 255, 255),
                MsgKind.Warning => Ui.Bad,
                MsgKind.Good => Ui.Good,
                _ => Ui.Warn
            };
            string ts = _sim.StartUtc.AddSeconds(m.Time).ToString("HH:mm:ss");
            Ui.Text(ts, r.X + 10, y, 13, Ui.Text2, true);
            string who = m.Kind == MsgKind.Atc ? "TWR" : m.Kind == MsgKind.Pilot ? "PLT" : "SYS";
            Ui.Text(who, r.X + 84, y, 13, Ui.Alpha(c, 0.7f), true);
            Ui.Text(Ui.Fit(m.Text, r.Width - 140, 14), r.X + 120, y - 1, 14, c);
            if (m.Ac != null && Ui.MouseIn(new Rectangle(r.X, y, r.Width, lh)) && Raylib.IsMouseButtonPressed(MouseButton.Left) && m.Ac.Phase != Phase.Gone)
                _sel = m.Ac;
            y += lh;
        }
    }

    void DrawConfirm(int W, int H)
    {
        Raylib.DrawRectangle(0, 0, W, H, new Color(0, 0, 0, 150));
        var r = new Rectangle(W / 2 - 220, H / 2 - 80, 440, 160);
        Ui.PanelRect(r);
        Ui.TextCentered("Schicht beenden und zur Weltkarte?", new Rectangle(r.X, r.Y + 20, r.Width, 30), 18, Ui.Text1);
        Ui.TextCentered($"Punkte: {_sim.Score}  ·  Landungen {_sim.Landings}  ·  Abflüge {_sim.Departures}", new Rectangle(r.X, r.Y + 52, r.Width, 24), 14, Ui.Text2);
        if (Ui.Button(new Rectangle(r.X + 30, r.Y + 100, 180, 36), "Weiter spielen")) _confirmExit = false;
        if (Ui.Button(new Rectangle(r.X + 230, r.Y + 100, 180, 36), "Zur Weltkarte", danger: true)) ExitRequested = true;
        if (_confirmJustOpened) _confirmJustOpened = false;
        else if (Raylib.IsKeyPressed(KeyboardKey.Escape)) _confirmExit = false;
    }
}
