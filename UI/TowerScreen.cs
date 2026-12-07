using System.Numerics;
using Raylib_cs;

namespace TowerSim;

public sealed partial class TowerScreen
{
    readonly Simulation _sim;
    readonly AirportLayout L;
    Vector2 _cam;
    float _scale = 0.25f;          // px per metre
    Rectangle _map;
    Aircraft? _sel, _hover;
    float _speed = 1;
    bool _paused;
    bool _dragging; Vector2 _dragStart, _dragCam;
    float _stripScroll;
    GroundRoute? _preview; double _previewAt; int _previewKey;
    bool _confirmExit, _confirmJustOpened;
    public bool ExitRequested;

    /// <summary>Leaving the tower: stop polling live traffic.</summary>
    public void Close() => _sim.LiveFeed?.Dispose();

    const int TopH = 56, LeftW = 320, RightW = 344, BottomH = 196;

    readonly Density _density;
    string? _toast; bool _toastErr; double _toastAt;

    public TowerScreen(Simulation sim, Density density = Density.Medium)
    {
        _sim = sim; L = sim.L; _density = density; _lastAutosave = sim.T;
        ResetView();
    }

    public string Title => $"{_sim.Apt.Code} {_sim.Station}{(_sim.LiveFeed != null ? " · Echtverkehr" : "")}";

    public void DebugSpeed(float s) => _speed = s;
    public void DebugMenu() { _confirmExit = true; _confirmJustOpened = true; }
    /// <summary>Test: select the first aircraft that can be planned and open the planner.</summary>
    public void DebugPlan(float scale) { var a = _sim.Traffic.FirstOrDefault(x => CanPlan(x) && !x.IsArrival) ?? _sim.Traffic.FirstOrDefault(CanPlan); if (a == null) return; _sel = a; _cam = a.Pos; _scale = scale; StartPlan(); }
    public void DebugFocusOn(string cs, float scale) { var a = _sim.Traffic.FirstOrDefault(x => x.Callsign == cs); if (a != null) { _cam = a.Pos; _scale = scale; _sel = a; } }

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
        UpdateNight(dt);
        UpdateTutorial();
        if (_sim.T - _lastAutosave > AutosaveEvery) SaveShift(auto: true);
        if (_sel != null && _sel.Phase == Phase.Gone) _sel = null;

        HandleKeys();
        HandleMap();

        AircraftArt.Ensure(_sim.Traffic.Select(a => a.Type).Distinct());   // new types: render their sprites (outside scissor mode)
        Raylib.ClearBackground(Ui.Bg);
        Raylib.BeginScissorMode((int)_map.X, (int)_map.Y, (int)_map.Width, (int)_map.Height);
        DrawAirport();
        DrawHaze();
        DrawNight();
        DrawAirportLabels();
        DrawApproaches();
        DrawRoutes();
        DrawTraffic();
        DrawMapOverlay();
        Raylib.EndScissorMode();
        DrawAlerts();
        DrawSequence();
        DrawPlanBar();
        DrawTutorial();

        DrawTopBar(W);
        DrawStrips(new Rectangle(0, TopH, LeftW, H - TopH));
        DrawRightPanel(new Rectangle(W - RightW, TopH, RightW, H - TopH));
        DrawRadio(new Rectangle(LeftW, H - BottomH, W - LeftW - RightW, BottomH));
        DrawToast(W, H);
        if (_confirmExit) DrawConfirm(W, H);
        Ui.DrawTip();
    }

    // ======================================================================== input

    void HandleKeys()
    {
        if (_confirmExit) return;
        if (HandlePlanKeys()) return;
        if (Raylib.IsKeyPressed(KeyboardKey.Space)) _paused = !_paused;
        if (Raylib.IsKeyPressed(KeyboardKey.One)) _speed = 1;
        if (Raylib.IsKeyPressed(KeyboardKey.Two)) _speed = 2;
        if (Raylib.IsKeyPressed(KeyboardKey.Three)) _speed = 4;
        if (Raylib.IsKeyPressed(KeyboardKey.Four)) _speed = 8;
        if (Raylib.IsKeyPressed(KeyboardKey.Home)) ResetView();
        if (Raylib.IsKeyPressed(KeyboardKey.F) && _sel != null) _cam = _sel.Pos;
        if (Raylib.IsKeyPressed(KeyboardKey.F2)) _sim.Voice.Enabled = !_sim.Voice.Enabled;
        if (Raylib.IsKeyPressed(KeyboardKey.F5)) SaveShift();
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
        bool inMap = Raylib.CheckCollisionPointRec(m, _map) && !_confirmExit && !_alertRects.Any(Ui.MouseIn) && !Ui.MouseIn(_tutCard) && !Ui.MouseIn(_seqCard) && !Ui.MouseIn(_planBar);
        _hover = inMap && !_dragging ? Pick(m) : null;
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
            if (Vector2.Distance(m, _dragStart) < 4 && _plan && Raylib.IsMouseButtonReleased(MouseButton.Right)) PlanUndo();
            else if (Vector2.Distance(m, _dragStart) < 4 && Raylib.IsMouseButtonReleased(MouseButton.Left))
                { if (_plan) PlanClick(m); else MapClick(m); }
        }
    }

    Aircraft? Pick(Vector2 m)
    {
        Aircraft? best = null; float bd = 18;
        foreach (var a in _sim.Traffic)
        {
            float d = Vector2.Distance(W2S(a.Pos), m);
            float r = MathF.Max(10, a.Type.LengthM * 0.5f * _scale);
            if (d < MathF.Max(bd, r) && (best == null || d < Vector2.Distance(W2S(best.Pos), m))) { best = a; bd = d; }
        }
        return best;
    }

    void MapClick(Vector2 m)
    {
        bool ctrl = Raylib.IsKeyDown(KeyboardKey.LeftControl) || Raylib.IsKeyDown(KeyboardKey.RightControl) || Raylib.IsKeyDown(KeyboardKey.LeftShift);
        if (ctrl && _sel != null && _sel.IsGround)
        {
            var w = S2W(m);
            int n = L.NearestNode(w);
            if (n >= 0 && Vector2.Distance(W2S(L.Nodes[n].P), m) < 40)
            {
                _sel.Via.Add(n);
                _previewAt = 0;
            }
            return;
        }
        _sel = Pick(m);
        _previewAt = 0;
    }

    // ======================================================================== map drawing

    static readonly Color Grass = new(23, 31, 27, 255);
    static readonly Color Apron = new(50, 54, 61, 255);
    static readonly Color ApronEdge = new(64, 69, 78, 255);
    static readonly Color Taxi = new(66, 70, 79, 255);
    static readonly Color TaxiEdge = new(88, 92, 100, 255);
    static readonly Color RwyCol = new(58, 60, 67, 255);
    static readonly Color RwyShoulder = new(40, 44, 46, 255);
    static readonly Color Marking = new(232, 234, 238, 255);
    static readonly Color Building = new(46, 57, 74, 255);
    static readonly Color BuildingEdge = new(84, 104, 132, 255);
    static readonly Color CenterYellow = new(214, 174, 42, 255);

    void Tri(Vector2 a, Vector2 b, Vector2 c, Color col) => Raylib.DrawTriangle(W2S(a), W2S(b), W2S(c), col);

    /// <summary>Filled world-space rectangle centred on c, oriented along dir.</summary>
    void Quad(Vector2 c, Vector2 dir, float len, float wid, Color col)
    {
        var f = dir * (len / 2); var n = new Vector2(-dir.Y, dir.X) * (wid / 2);
        Vector2 a = c - f + n, b = c + f + n, d = c - f - n, e = c + f - n;
        Tri(a, b, e, col); Tri(a, e, d, col);
    }

    void DrawAirport()
    {
        Raylib.DrawRectangleRec(_map, Grass);
        foreach (var p in L.Aprons)
        {
            for (int i = 0; i + 2 < p.Tris.Count; i += 3) Tri(p.Tris[i], p.Tris[i + 1], p.Tris[i + 2], Apron);
            for (int i = 0; i + 2 < p.HoleTris.Count; i += 3) Tri(p.HoleTris[i], p.HoleTris[i + 1], p.HoleTris[i + 2], Grass);
            if (_scale > 0.08f)
                for (int i = 0; i < p.Outer.Count; i++) Raylib.DrawLineV(W2S(p.Outer[i]), W2S(p.Outer[(i + 1) % p.Outer.Count]), ApronEdge);
        }
        // taxiway pavement: edge pass, then surface
        for (int pass = 0; pass < 2; pass++)
            foreach (var w in L.Ways)
            {
                if (w.Kind == EdgeKind.Stand) continue;
                bool lane = w.Kind == EdgeKind.Taxilane;
                if (pass == 0 && (lane || _scale < 0.06f)) continue;
                float px = MathF.Max(1.2f, w.Width * _scale) + (pass == 0 ? MathF.Max(1.5f, 1.5f * _scale) : 0);
                var col = pass == 0 ? TaxiEdge : lane ? Apron : Taxi;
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
        if (_scale > 0.2f)
        {
            float lw = Math.Clamp(0.3f * _scale, 1, 2);
            foreach (var w in L.Ways)
            {
                var col = w.Kind == EdgeKind.Stand ? Ui.Alpha(CenterYellow, 0.4f) : Ui.Alpha(CenterYellow, 0.75f);
                for (int i = 1; i < w.Pts.Length; i++) Raylib.DrawLineEx(W2S(w.Pts[i - 1]), W2S(w.Pts[i]), lw, col);
            }
        }
        // buildings with a small cast shadow
        var sh = new Vector2(3, 4) * Math.Clamp(_scale * 6, 0.5f, 2.5f);
        foreach (var p in L.Buildings)
            for (int i = 0; i + 2 < p.Tris.Count; i += 3)
                Raylib.DrawTriangle(W2S(p.Tris[i]) + sh, W2S(p.Tris[i + 1]) + sh, W2S(p.Tris[i + 2]) + sh, new Color(0, 0, 0, 70));
        foreach (var p in L.Buildings)
        {
            for (int i = 0; i + 2 < p.Tris.Count; i += 3) Tri(p.Tris[i], p.Tris[i + 1], p.Tris[i + 2], Building);
            for (int i = 0; i < p.Outer.Count; i++)
                Raylib.DrawLineV(W2S(p.Outer[i]), W2S(p.Outer[(i + 1) % p.Outer.Count]), BuildingEdge);
        }
        // runway holding positions: solid + dashed pair, as painted
        if (_scale > 0.2f)
            foreach (var (a, b) in L.HoldBars)
            {
                float lw = MathF.Max(1.5f, 0.8f * _scale);
                var d = b - a; float len = d.Length(); if (len < 1) continue;
                var n = new Vector2(-d.Y, d.X) / len * MathF.Max(1.2f, 1.6f);
                Raylib.DrawLineEx(W2S(a), W2S(b), lw, new Color(240, 196, 40, 235));
                if (_scale > 0.6f) Raylib.DrawLineEx(W2S(a + n), W2S(b + n), lw, new Color(240, 196, 40, 150));
                Raylib.DrawLineEx(W2S(a - n), W2S(b - n), MathF.Max(1, lw * 0.6f), new Color(235, 70, 60, 200));
            }

        // stands
        if (_scale > 0.35f)
            foreach (var s in L.Stands)
            {
                var p = W2S(s.P);
                if (!Raylib.CheckCollisionPointRec(p, _map)) continue;
                bool occ = s.Occupant != null;
                var col = s.Bad ? new Color(120, 80, 80, 140) : occ ? new Color(150, 150, 120, 120) : new Color(225, 210, 120, 200);
                Raylib.DrawCircleV(p, 2.4f, col);
                if (_scale > 0.7f && !occ) Ui.Text(s.Ref, p.X + 4, p.Y + 3, 11, Ui.Alpha(col, 0.85f), FontKind.Semi);
            }
    }

    /// <summary>Signs and runway designators – drawn after the night layer, they are lit.</summary>
    void DrawAirportLabels()
    {
        foreach (var rw in L.Runways)
            foreach (var e in rw.Ends) DrawRunwayTag(e);
        // taxiway labels: yellow on black, as on the signs
        if (_scale > 0.22f)
            foreach (var lb in L.TaxiLabels)
            {
                var p = W2S(lb.P);
                if (!Raylib.CheckCollisionPointRec(p, _map)) continue;
                var ms = Ui.Measure(lb.Text, 12, FontKind.MonoBold);
                var r = new Rectangle(p.X - ms.X / 2 - 4, p.Y - ms.Y / 2 - 1, ms.X + 8, ms.Y + 2);
                Ui.Round(r, 3, new Color(12, 12, 12, 225));
                Ui.RoundLines(r, 3, 1, new Color(240, 200, 40, 90));
                Ui.Text(lb.Text, r.X + 4, r.Y + 1, 12, Ui.Yellow, FontKind.MonoBold);
            }
    }

    void DrawRunway(Runway r)
    {
        // shoulders, pavement, edge lines
        Quad((r.P1 + r.P2) / 2, r.Dir, r.Length + 4, r.Width + 14, RwyShoulder);
        Quad((r.P1 + r.P2) / 2, r.Dir, r.Length, r.Width, RwyCol);
        var n = new Vector2(-r.Dir.Y, r.Dir.X) * (r.Width / 2 - 1);
        float lw = MathF.Max(1, 0.9f * _scale);
        var edge = Ui.Alpha(Marking, 0.75f);
        Raylib.DrawLineEx(W2S(r.P1 + n), W2S(r.P2 + n), lw, edge);
        Raylib.DrawLineEx(W2S(r.P1 - n), W2S(r.P2 - n), lw, edge);
        // dashed centre line
        if (_scale > 0.05f)
            for (float s = 60; s < r.Length - 60; s += 50)
                Raylib.DrawLineEx(W2S(r.P1 + r.Dir * s), W2S(r.P1 + r.Dir * MathF.Min(s + 30, r.Length)), MathF.Max(1, 0.9f * _scale), Ui.Alpha(Marking, 0.7f));
        foreach (var e in r.Ends)
        {
            var perp = new Vector2(-e.Dir.Y, e.Dir.X);
            if (_scale > 0.2f)
            {
                // threshold piano keys and aiming point markings
                int keys = r.Width >= 44 ? 6 : r.Width >= 29 ? 4 : 3;
                float kw = 1.8f, gap = (r.Width / 2 - 3) / keys;
                for (int i = 0; i < keys; i++)
                    foreach (int sd in new[] { -1, 1 })
                        Quad(e.Threshold + e.Dir * 21 + perp * sd * (2.5f + gap * (i + 0.5f)), e.Dir, 30, kw, Marking);
                if (r.Length > 1500)
                    foreach (int sd in new[] { -1, 1 })
                        Quad(e.Threshold + e.Dir * 400 + perp * sd * (r.Width >= 44 ? 11 : 7), e.Dir, 45, r.Width >= 44 ? 8 : 5, Ui.Alpha(Marking, 0.9f));
                // painted designator, readable from the approach
                int fs = (int)(18 * _scale);
                if (fs >= 9)
                {
                    var font = Ui.F(64, FontKind.Display);
                    var ms = Raylib.MeasureTextEx(font, e.Ident, fs, 0);
                    var sp = W2S(e.Threshold + e.Dir * 52);
                    float rot = MathF.Atan2(e.Dir.X, e.Dir.Y) * 180 / MathF.PI;
                    Raylib.DrawTextPro(font, e.Ident, sp, new Vector2(ms.X / 2, ms.Y), rot, fs, 0, Ui.Alpha(Marking, 0.9f));
                }
            }
            else Raylib.DrawLineEx(W2S(e.Threshold + perp * (r.Width / 2 - 1)), W2S(e.Threshold - perp * (r.Width / 2 - 1)), MathF.Max(1.5f, 3 * _scale), Marking);
        }
    }

    /// <summary>Designator tag beyond the pavement end, colour-coded by use.</summary>
    void DrawRunwayTag(RunwayEnd e)
    {
        {
            var col = e.Use switch
            {
                RunwayUse.Both => Ui.Yellow,
                RunwayUse.Arr => Ui.Accent,
                RunwayUse.Dep => Ui.Good,
                _ => Ui.Text3
            };
            string use = e.Use switch { RunwayUse.Both => "ARR/DEP", RunwayUse.Arr => "ARR", RunwayUse.Dep => "DEP", _ => "" };
            int tfs = 15;
            var ms2 = Ui.Measure(e.Ident, tfs, FontKind.Display);
            float uw = use.Length > 0 ? Ui.Measure(use, 10, FontKind.Semi).X + 8 : 0;
            float bw = ms2.X + 12 + uw, bh = 22;
            var c0 = W2S(e.Start) - Vector2.Normalize(new Vector2(e.Dir.X, -e.Dir.Y)) * (bw * 0.5f + 14);
            var box = new Rectangle(c0.X - bw / 2, c0.Y - bh / 2, bw, bh);
            Ui.Round(box, 4, new Color(8, 10, 14, 220));
            Ui.RoundLines(box, 4, 1, Ui.Alpha(col, e.Use == RunwayUse.Off ? 0.3f : 0.8f));
            Ui.Text(e.Ident, box.X + 6, box.Y + (bh - ms2.Y) / 2, tfs, e.Use == RunwayUse.Off ? Ui.Text2 : Ui.Text1, FontKind.Display);
            if (use.Length > 0) Ui.Text(use, box.X + ms2.X + 12, box.Y + 5, 10, col, FontKind.Semi);
        }
    }

    void DrawApproaches()
    {
        foreach (var e in _sim.ArrEnds)
        {
            var thr = e.Threshold;
            var col = Ui.Alpha(Ui.Accent, 0.35f);
            var perp = new Vector2(-e.Dir.Y, e.Dir.X);
            float len = Simulation.SpawnDistNm * 1.15f * Geo.Nm;
            for (float s = 0; s < len; s += 600)
                Raylib.DrawLineEx(W2S(thr - e.Dir * s), W2S(thr - e.Dir * MathF.Min(s + 380, len)), 1.2f, col);
            for (int nm = 1; nm <= 11; nm++)
            {
                var p = thr - e.Dir * nm * Geo.Nm;
                float tl = nm % 5 == 0 ? 320 : 150;
                Raylib.DrawLineEx(W2S(p + perp * tl), W2S(p - perp * tl), nm % 5 == 0 ? 1.5f : 1, col);
                if (nm % 5 == 0 && _scale < 0.4f)
                {
                    var lp = W2S(p + perp * 420);
                    Ui.Text($"{nm}", lp.X - 4, lp.Y - 7, 11, Ui.Alpha(Ui.Accent, 0.6f), FontKind.Semi);
                }
            }
            var lab = W2S(thr - e.Dir * 11.5f * Geo.Nm);
            Ui.Text($"ILS {e.Ident}", lab.X - 18, lab.Y - 7, 11, Ui.Alpha(Ui.Accent, 0.75f), FontKind.Semi);
        }
        foreach (var e in _sim.DepEnds)
        {
            var end = e.Opp.Start;
            for (float s = 0; s < 2500; s += 300)
                Raylib.DrawLineEx(W2S(end + e.Dir * s), W2S(end + e.Dir * (s + 180)), 1, Ui.Alpha(Ui.Good, 0.3f));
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
                Raylib.DrawLineEx(prev, p, 6, Ui.Alpha(Ui.Cyan, 0.18f));
                Raylib.DrawLineEx(prev, p, 2.5f, Ui.Alpha(Ui.Cyan, 0.9f));
                prev = p;
            }
            if (r.Pts.Count > 0) Raylib.DrawCircleV(W2S(r.Pts[^1]), 4, Ui.Cyan);
            foreach (var h in r.Holds)
            {
                if (h.S < _sel.S) continue;
                var hp = r.PointAt(h.S); var d = r.DirAt(h.S);
                var n = new Vector2(-d.Y, d.X) * 14;
                Raylib.DrawLineEx(W2S(hp + n), W2S(hp - n), 4, h.Cleared ? Ui.Good : Ui.Bad);
            }
        }
        if (_plan) { DrawPlan(); return; }
        if (_sel.TaxiPlanned && _sel.PlannedOut is { } po)
        {
            // route planned during the pushback, issued when the push ends
            for (int i = 1; i < po.Pts.Count; i++)
                Raylib.DrawLineEx(W2S(po.Pts[i - 1]), W2S(po.Pts[i]), 2.5f, Ui.Alpha(Ui.Magenta, i % 2 == 0 ? 0.9f : 0.45f));
            return;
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
            float off = (float)(Raylib.GetTime() * 40 % 24);
            var pts = _preview.Pts;
            // marching dashes along the whole preview
            float acc = 0;
            for (int i = 1; i < pts.Count; i++)
            {
                var a = W2S(pts[i - 1]); var b = W2S(pts[i]);
                float seg = Vector2.Distance(a, b); if (seg < 0.1f) continue;
                Raylib.DrawLineEx(a, b, 1.2f, Ui.Alpha(Ui.Magenta, 0.5f));
                var dir = (b - a) / seg;
                for (float s = -((acc + 24 - off) % 24); s < seg; s += 24)
                {
                    float s0 = MathF.Max(0, s), s1 = MathF.Min(seg, s + 12);
                    if (s1 > s0) Raylib.DrawLineEx(a + dir * s0, a + dir * s1, 3, Ui.Magenta);
                }
                acc += seg;
            }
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
            Raylib.DrawCircleV(p, 6, Ui.Magenta);
            Raylib.DrawCircleLinesV(p, 6, Color.White);
        }
    }

    Color AcColor(Aircraft a)
    {
        if (a.Collided) return Ui.Bad;
        if (a == _sel) return Ui.Yellow;
        if (a.Phase is Phase.Parked) return new Color(118, 124, 136, 255);
        if (a.Phase is Phase.AtStand && a.Request == Req.None) return new Color(150, 168, 156, 255);
        return a.IsArrival ? new Color(98, 178, 255, 255) : new Color(92, 222, 150, 255);
    }

    /// <summary>
    /// Lit stop bars at runway holding points in use: red in front of an aircraft without clearance, green lead-on lights
    /// once it is cleared – as in a real tower at night (only the holds aircraft are taxiing towards are lit).
    /// </summary>
    /// <summary>Mist and fog veil the airport below the traffic: the picture is the ground radar, the haze shows what the tower sees.</summary>
    void DrawHaze()
    {
        int vis = _sim.Wx.VisM;
        if (vis >= 5000) return;
        float k = Math.Clamp((5000 - vis) / 4600f, 0, 1);   // 0 at 5 km, 1 at 400 m
        Raylib.DrawRectangleRec(_map, new Color(150, 160, 175, (int)(18 + 72 * k)));
        // drifting banks: a few soft, slowly moving blobs
        float t = (float)_sim.T;
        for (int i = 0; i < 6; i++)
        {
            float px = _map.X + _map.Width * (((i * 0.37f + t * 0.002f * (1 + i % 3)) % 1.2f) - 0.1f);
            float py = _map.Y + _map.Height * (0.15f + 0.14f * i);
            Raylib.DrawCircleGradient(new Vector2(px, py), 160 + 60 * (i % 3), new Color(170, 178, 190, (int)(40 * k)), new Color(170, 178, 190, 0));
        }
    }

    void DrawStopbars()
    {
        if (_scale < 0.12f) return;
        float glow = 0.55f + 0.45f * Ui.Pulse(0.7f);
        foreach (var a in _sim.Traffic)
        {
            if (!a.IsGround || a.Route == null || a.Phase is Phase.Parked or Phase.AtStand or Phase.TakeoffRoll or Phase.Landing) continue;
            var r = a.Route;
            float nose = a.Type.LengthM * 0.5f + 3;
            foreach (var h in r.Holds)
            {
                if (h.S < a.S + nose - 5 || h.S > a.S + 350) continue;
                var p = r.PointAt(h.S); var d = r.DirAt(h.S); var n = new Vector2(-d.Y, d.X);
                var col = h.Cleared ? Ui.Good : Ui.Bad;
                float rad = Math.Clamp(0.9f * _scale, 1.5f, 4f);
                for (int i = -3; i <= 3; i++)
                {
                    var q = W2S(p + n * (i * 3.6f));
                    Raylib.DrawCircleV(q, rad * 2.6f, Ui.Alpha(col, 0.16f * glow));
                    Raylib.DrawCircleV(q, rad, Ui.Alpha(Ui.Lerp(col, Color.White, 0.35f), glow));
                }
                if (h.Cleared)
                    // green lead-on lights along the centre line onto the runway
                    for (float s = 8; s < 70; s += 10)
                        Raylib.DrawCircleV(W2S(r.PointAt(h.S + s)), rad * 0.8f, Ui.Alpha(Ui.Good, 0.75f * glow));
                break;   // only the next hold ahead
            }
        }
    }

    /// <summary>Fire engines around a MAYDAY aircraft standing on the runway, blue lights flashing.</summary>
    /// <summary>Runway inspections: the runway tinted (amber while requested, red while closed) and the vehicle driving along it.</summary>
    void DrawInspections()
    {
        float blink = (float)(Raylib.GetTime() % 0.8 < 0.4 ? 1 : 0);
        foreach (var c in _sim.Checks)
        {
            var r = c.Rwy;
            var n = new Vector2(-r.Dir.Y, r.Dir.X) * (r.Width / 2);
            var col = c.Active ? Ui.Bad : Ui.Warn;
            var a = W2S(r.P1 + n); var b = W2S(r.P2 + n); var d = W2S(r.P1 - n); var e = W2S(r.P2 - n);
            var fill = Ui.Alpha(col, c.Active ? 0.22f : 0.12f);
            Raylib.DrawTriangle(a, d, b, fill); Raylib.DrawTriangle(b, d, e, fill);
            Raylib.DrawTriangle(a, b, d, fill); Raylib.DrawTriangle(b, e, d, fill);
            Raylib.DrawLineEx(a, b, 1.5f, Ui.Alpha(col, 0.8f)); Raylib.DrawLineEx(d, e, 1.5f, Ui.Alpha(col, 0.8f));
            if (!c.Active) continue;
            // the vehicle: a small yellow car with a flashing amber beacon
            var v = c.Vehicle;
            var p = W2S(v.Pos);
            var f = Geo.HeadingVec(v.Heading); var s = new Vector2(f.Y, -f.X);
            float lm = MathF.Max(5f, 9f / _scale), wm = lm * 0.45f;
            Vector2 Q(float x, float y) => W2S(v.Pos + s * x + f * y);
            var c1 = Q(-wm / 2, lm / 2); var c2 = Q(wm / 2, lm / 2); var c3 = Q(wm / 2, -lm / 2); var c4 = Q(-wm / 2, -lm / 2);
            var car = new Color(245, 196, 40, 255);
            Raylib.DrawTriangle(c1, c3, c2, car); Raylib.DrawTriangle(c1, c4, c3, car);
            Raylib.DrawTriangle(c1, c2, c3, car); Raylib.DrawTriangle(c1, c3, c4, car);
            Raylib.DrawLineEx(c1, c2, 1, Color.Black); Raylib.DrawLineEx(c2, c3, 1, Color.Black); Raylib.DrawLineEx(c3, c4, 1, Color.Black); Raylib.DrawLineEx(c4, c1, 1, Color.Black);
            if (blink > 0) { Raylib.DrawCircleV(p, 9, new Color(255, 150, 20, 60)); Raylib.DrawCircleV(p, 3, new Color(255, 160, 30, 255)); }
            Ui.Badge("RUNWAY 1", p.X + 10, p.Y - 22, new Color(245, 196, 40, 255), new Color(8, 10, 14, 210), 10, 16, FontKind.MonoBold);
        }
    }

    void DrawFireServices()
    {
        bool blink = (int)(Raylib.GetTime() * 4) % 2 == 0;
        foreach (var a in _sim.Traffic)
        {
            if (!a.EmergencyStopped || a.StopUntil <= _sim.T) continue;
            var f = Geo.HeadingVec(a.Heading); var rt = new Vector2(f.Y, -f.X);
            float rr = a.Type.Radius * 1.15f + 6;
            int i = 0;
            foreach (float ang in new[] { 35f, 145f, 215f, 325f })
            {
                float rad = ang * MathF.PI / 180;
                var p = a.Pos + (f * MathF.Cos(rad) + rt * MathF.Sin(rad)) * rr;
                var dir = Vector2.Normalize(a.Pos - p);
                Quad(p, dir, 11, 4.5f, new Color(200, 30, 30, 255));
                var light = W2S(p + dir * 3);
                Raylib.DrawCircleV(light, MathF.Max(2, 1.2f * _scale), (blink ^ (i++ % 2 == 0)) ? new Color(90, 160, 255, 255) : new Color(40, 60, 120, 200));
            }
        }
    }

    void DrawTraffic()
    {
        DrawStopbars();
        DrawInspections();
        DrawGroundVehicles();
        DrawFireServices();
        float pulse = Ui.Pulse(1.4f);
        // parked first, then ground, then airborne
        foreach (var a in _sim.Traffic.OrderBy(a => a.Phase == Phase.Parked ? 0 : a.IsGround ? 1 : 2))
        {
            var col = AcColor(a);
            float k = 1;
            float lenPx = a.Type.LengthM * _scale;
            if (lenPx < 11) k = 11 / lenPx;
            var p = W2S(a.Pos);
            if (p.X < _map.X - 80 || p.Y < _map.Y - 80 || p.X > _map.X + _map.Width + 80 || p.Y > _map.Y + _map.Height + 80) continue;
            // speed vector: 60 s ahead in the air, 15 s on the ground
            if (a.Moving && a.Phase != Phase.Parked)
            {
                float secs = a.Airborne ? 60 : 15;
                var tip = W2S(a.Pos + Geo.HeadingVec(a.Heading) * a.Speed * secs);
                Raylib.DrawLineEx(p, tip, 1, Ui.Alpha(col, 0.45f));
            }
            // shadow: grows with height
            float sh = a.Airborne ? Math.Clamp(a.Alt / 250f, 3, 14) : MathF.Max(1.5f, 0.6f * _scale);
            float ppx = _scale * k;
            float dk = MathF.Max(0, _dark);
            AircraftArt.DrawLightCone(a.Type, LocalMap(a), k, a.Phase, a.Alt, a.Moving, dk);
            AircraftArt.DrawShadow(a.Type, p + new Vector2(sh, sh * 1.2f), a.Heading, ppx, new Color(0, 0, 0, (int)((a.Airborne ? 60 : 90) * (1 - 0.75f * dk))));
            AircraftArt.DrawBody(a.Type, p, a.Heading, ppx, col, dk);
            DrawOverlay(a, k);
            if (a.Request != Req.None && !a.Standby)
            {
                float rr = MathF.Max(12, lenPx * k * 0.7f) + pulse * 4;
                Raylib.DrawCircleLinesV(p, rr, Ui.Alpha(Ui.Warn, 0.4f + 0.6f * pulse));
            }
            if (a == _sel)
            {
                float rr = MathF.Max(15, lenPx * k * 0.78f);
                Raylib.DrawRing(p, rr, rr + 2, 0, 360, 48, Ui.Alpha(Ui.Yellow, 0.9f));
            }
            else if (a == _hover) Raylib.DrawCircleLinesV(p, MathF.Max(14, lenPx * k * 0.75f), Ui.Alpha(Color.White, 0.6f));
        }
        // data blocks
        foreach (var a in _sim.Traffic.OrderBy(a => a == _sel ? 1 : 0))
        {
            if (a.Phase == Phase.Parked && a != _sel && a != _hover && _scale < 0.8f) continue;
            var p = W2S(a.Pos);
            if (!Raylib.CheckCollisionPointRec(p, _map)) continue;
            var col = AcColor(a);
            string l1 = a.Callsign;
            string l2 = a.Airborne
                ? $"{a.Type.Icao}/{a.Type.WakeLetter}  {(int)((a.Alt + _sim.Apt.ElevFt) / 100):000}  {a.SpeedKt:0}"
                : $"{a.Type.Icao}/{a.Type.WakeLetter}{(a.Speed > 0.5f ? "  " + a.SpeedKt.ToString("0") + " kt" : "")}";
            bool req = a.Request != Req.None && !a.Standby;
            var w1 = Ui.Measure(l1, 13, FontKind.MonoBold).X; var w2 = Ui.Measure(l2, 11, FontKind.Mono).X;
            var box = new Rectangle(p.X + 16, p.Y - 38, MathF.Max(w1 + (req ? 14 : 0), w2) + 14, 30);
            Raylib.DrawLineEx(p, new Vector2(box.X, box.Y + box.Height), 1, Ui.Alpha(col, 0.55f));
            Ui.Round(box, 4, new Color(8, 10, 14, a == _sel ? 235 : 185));
            Raylib.DrawRectangleRec(new Rectangle(box.X, box.Y + 3, 2, box.Height - 6), col);
            if (a == _sel) Ui.RoundLines(box, 4, 1, Ui.Alpha(Ui.Yellow, 0.7f));
            Ui.Text(l1, box.X + 7, box.Y + 2, 13, col, FontKind.MonoBold);
            Ui.Text(l2, box.X + 7, box.Y + 16, 11, Ui.Text2, FontKind.Mono);
            if (req) Raylib.DrawCircleV(new Vector2(box.X + 7 + w1 + 8, box.Y + 9), 3.5f, Ui.Alpha(Ui.Warn, 0.5f + 0.5f * pulse));
            if (a.Emergency != Emergency.None)
            {
                string em = a.Emergency == Emergency.Mayday ? "MAYDAY" : "PAN";
                Ui.Badge(em, box.X, box.Y - 18, Color.White, Ui.Alpha(Ui.Bad, 0.6f + 0.4f * pulse), 10, 16, FontKind.MonoBold);
            }
        }
        if (_hover != null && _hover != _sel && !Ui.MouseBlocked)
            Ui.Tip($"{_hover.Callsign} · {_hover.Type.Name} · {_sim.StatusOf(_hover)}");
    }

    /// <summary>Propellers and lights on top of the aircraft sprite (see <see cref="AircraftArt"/>).</summary>
    /// <summary>Local metres of an aircraft (x right, y forward) to the screen.</summary>
    Func<Vector2, Vector2> LocalMap(Aircraft a)
    {
        var f = Geo.HeadingVec(a.Heading);
        var r = new Vector2(f.Y, -f.X);
        return v => W2S(a.Pos + r * v.X + f * v.Y);
    }

    void DrawOverlay(Aircraft a, float k)
    {
        var f = Geo.HeadingVec(a.Heading);
        var r = new Vector2(f.Y, -f.X);
        Vector2 Map(Vector2 v) => W2S(a.Pos + r * v.X + f * v.Y);
        AircraftArt.DrawOverlay(a.Type, Map, k, _scale * k, a.Phase, Raylib.GetTime() + a.Id * 0.37, a.Moving, MathF.Max(0, _dark));
    }

    /// <summary>Scale bar, wind rose, pause banner and attribution on top of the map.</summary>
    void DrawMapOverlay()
    {
        // scale bar
        float[] opts = { 50, 100, 200, 500, 1000, 2000, 5000, 10000, 20000 };
        float m = opts.FirstOrDefault(o => o * _scale > 80, 20000);
        float px = m * _scale;
        var p = new Vector2(_map.X + 18, _map.Y + _map.Height - 20);
        var sb = new Rectangle(p.X - 8, p.Y - 20, px + 70, 30);
        Ui.Round(sb, 6, new Color(8, 10, 14, 170));
        Raylib.DrawRectangleRec(new Rectangle(p.X, p.Y - 3, px / 2, 4), Ui.Text1);
        Raylib.DrawRectangleRec(new Rectangle(p.X + px / 2, p.Y - 3, px / 2, 4), Ui.Text3);
        Raylib.DrawRectangleLinesEx(new Rectangle(p.X, p.Y - 3, px, 4), 1, Ui.Text2);
        Ui.Text(m >= 1000 ? $"{m / 1000:0} km" : $"{m:0} m", p.X + px + 8, p.Y - 10, 12, Ui.Text1, FontKind.Semi);

        // wind rose (map is north-up)
        var c = new Vector2(_map.X + _map.Width - 58, _map.Y + 62);
        Raylib.DrawCircleV(c, 44, new Color(8, 10, 14, 175));
        Raylib.DrawCircleLinesV(c, 34, Ui.Alpha(Ui.Text2, 0.45f));
        for (int d = 0; d < 360; d += 30)
        {
            var v = Geo.HeadingVec(d); var vs = new Vector2(v.X, -v.Y);
            Raylib.DrawLineEx(c + vs * (d % 90 == 0 ? 28 : 31), c + vs * 34, 1, Ui.Alpha(Ui.Text2, 0.6f));
        }
        Ui.TextCentered("N", new Rectangle(c.X - 8, c.Y - 46, 16, 12), 11, Ui.Text1, FontKind.Semi);
        foreach (var e in L.AllEnds.Where(e => e.Use != RunwayUse.Off))
        {
            var v = new Vector2(e.Dir.X, -e.Dir.Y);
            Raylib.DrawLineEx(c - v * 24, c + v * 24, 3, Ui.Alpha(e.Arr ? Ui.Accent : Ui.Good, 0.35f));
        }
        var wx = _sim.Wx;
        if (!wx.Variable && wx.Spd > 0)
        {
            // arrow flies from where the wind comes from
            var from = Geo.HeadingVec(wx.Dir); var fs = new Vector2(from.X, -from.Y);
            var tail = c + fs * 30; var head = c - fs * 22;
            var nrm = new Vector2(-fs.Y, fs.X);
            Raylib.DrawLineEx(tail, head, 2.5f, Ui.Yellow);
            Raylib.DrawTriangle(head - fs * 10, head + nrm * 6, head - nrm * 6, Ui.Yellow);
            Raylib.DrawTriangle(head - fs * 10, head - nrm * 6, head + nrm * 6, Ui.Yellow);
        }
        string wt = wx.Variable ? $"VRB {wx.Spd:00} kt" : $"{wx.Dir:000}° {wx.Spd:00}{(wx.Gust > 0 ? "G" + wx.Gust : "")} kt";
        var wm = Ui.Measure(wt, 12, FontKind.MonoBold);
        var wr = new Rectangle(c.X - wm.X / 2 - 6, c.Y + 48, wm.X + 12, 18);
        Ui.Round(wr, 4, new Color(8, 10, 14, 200));
        Ui.Text(wt, wr.X + 6, wr.Y + 2, 12, Ui.Text1, FontKind.MonoBold);

        string credit = "© OpenStreetMap-Mitwirkende (ODbL)" + (_sim.LiveFeed != null ? " · " + LiveTraffic.Attribution : "");
        Ui.TextRight(credit, _map.X + _map.Width - 10, _map.Y + _map.Height - 18, 11, Ui.Alpha(Ui.Text2, 0.6f));
        if (_paused)
        {
            var pr = new Rectangle(_map.X + _map.Width / 2 - 110, _map.Y + 14, 220, 34);
            Ui.Shadow(pr, 8);
            Ui.Round(pr, 8, Ui.Alpha(new Color(60, 40, 8, 255), 0.92f));
            Ui.RoundLines(pr, 8, 1, Ui.Warn);
            Ui.TextCentered("PAUSIERT  ·  Leertaste", pr, 15, Ui.Warn, FontKind.Semi);
        }
    }

    // ======================================================================== arrival sequence

    readonly List<(Rectangle r, Aircraft a)> _seqHits = new();
    Rectangle _seqCard;

    /// <summary>
    /// Arrival manager strip, top left of the map: one 6-minute time line per landing runway with every aircraft on final
    /// at its time over the threshold. Green = cleared to land, orange = clearance due, blue = later; the gap to the one
    /// ahead is shown when it gets tight.
    /// </summary>
    void DrawSequence()
    {
        _seqHits.Clear();
        var ends = _sim.ArrEnds.ToList();
        if (ends.Count == 0) return;
        const float Span = 360;
        float w = 360, rowH = 34;
        var depQ = _sim.DepEnds.Select(e => (e, q: _sim.DepartureQueue(e))).ToList();
        float depH = depQ.Count > 0 ? 22 + depQ.Count * 26 : 0;
        var card = new Rectangle(_map.X + 12, _map.Y + 12, w, 26 + ends.Count * rowH + 16 + depH);
        _seqCard = card;
        Ui.Round(card, 8, new Color(8, 10, 14, 200));
        Ui.RoundLines(card, 8, 1, Ui.Border);
        Ui.Caption("Anflugsequenz", card.X + 10, card.Y + 8);
        float tx0 = card.X + 52, tx1 = card.X + w - 12;
        float X(float sec) => tx0 + (tx1 - tx0) * Math.Clamp(sec / Span, 0, 1);
        float y = card.Y + 26;
        foreach (var e in ends)
        {
            Ui.Text(e.Ident, card.X + 10, y + 9, 15, Ui.Text1, FontKind.Display);
            float ly = y + 22;
            Raylib.DrawLineEx(new Vector2(tx0, ly), new Vector2(tx1, ly), 1, Ui.Border);
            for (int m = 0; m <= 6; m++) Raylib.DrawLineEx(new Vector2(X(m * 60), ly - 3), new Vector2(X(m * 60), ly + 3), 1, Ui.Text3);
            var arr = _sim.Traffic.Where(a => a.Phase == Phase.Final && a.Rwy == e).Select(a => (a, eta: _sim.EtaSeconds(a))).OrderBy(x => x.eta).ToList();
            float lastLabelX = -999; float? prevEta = null;
            int row = 0;
            foreach (var (a, eta) in arr)
            {
                float px = X(eta);
                var col = a.LandClr ? Ui.Good : eta < 75 ? Ui.Warn : Ui.Accent;
                if (a == _sel) col = Ui.Yellow;
                // gap to the aircraft ahead, flagged when under 70 s
                if (prevEta is float pe && eta - pe < 70)
                {
                    float gx = (X(pe) + px) / 2;
                    Raylib.DrawLineEx(new Vector2(X(pe), ly), new Vector2(px, ly), 2, Ui.Alpha(Ui.Bad, 0.7f));
                    Ui.Text($"{eta - pe:0}s", gx - 8, ly + 3, 9, Ui.Bad, FontKind.Mono);
                }
                Raylib.DrawTriangle(new Vector2(px, ly - 1), new Vector2(px - 5, ly - 9), new Vector2(px + 5, ly - 9), col);
                // labels alternate between two heights when they would overlap
                row = px - lastLabelX < 52 ? 1 - row : 0;
                string lab = a.Callsign;
                float lw = Ui.Measure(lab, 10, FontKind.MonoBold).X;
                float lyy = ly - 20 - row * 10;
                Ui.Text(lab, px - lw / 2, lyy, 10, col, FontKind.MonoBold);
                lastLabelX = px;
                _seqHits.Add((new Rectangle(px - lw / 2 - 2, lyy - 2, lw + 4, ly - lyy + 4), a));
                prevEta = eta;
            }
            if (arr.Count == 0) Ui.Text("keine Anflüge", tx0 + 6, ly - 15, 10, Ui.Text3);
            y += rowH;
        }
        // minute scale under the last time line
        for (int m = 0; m <= 6; m++)
        {
            string t = m == 6 ? "6 min" : $"{m}";
            float tw = Ui.Measure(t, 10, FontKind.Mono).X;
            Ui.Text(t, m == 6 ? X(m * 60) - tw + 3 : X(m * 60) - tw / 2, y - 6, 10, Ui.Text3, FontKind.Mono);
        }
        // departure order per runway: who goes next and when the take-off becomes possible
        if (depQ.Count > 0)
        {
            y += 12;
            Ui.HLine(card.X + 8, card.X + w - 8, y - 4);
            Ui.Caption("Abflugfolge", card.X + 10, y + 2);
            y += 20;
            foreach (var (e, q) in depQ)
            {
                Ui.Text(e.Ident, card.X + 10, y + 3, 15, Ui.Good, FontKind.Display);
                float cx = tx0;
                if (q.Count == 0) Ui.Text("–", cx, y + 5, 11, Ui.Text3);
                foreach (var (a, at, why) in q)
                {
                    string time = at < 1 ? "jetzt" : $"{(int)at / 60}:{(int)at % 60:00}";
                    var col = a == _sel ? Ui.Yellow : at < 1 ? Ui.Good : Ui.Warn;
                    float cw1 = Ui.Measure(a.Callsign, 11, FontKind.MonoBold).X, cw2 = Ui.Measure(time, 10, FontKind.Mono).X;
                    var chip = new Rectangle(cx, y + 2, cw1 + cw2 + 16, 20);
                    if (chip.X + chip.Width > card.X + w - 8) { Ui.Text("…", cx, y + 4, 12, Ui.Text3); break; }
                    Ui.Round(chip, 4, Ui.Alpha(col, a.TakeoffClr ? 0.28f : 0.12f));
                    if (a.TakeoffClr || a.LineUpClr) Ui.RoundLines(chip, 4, 1, Ui.Alpha(col, 0.7f));
                    Ui.Text(a.Callsign, chip.X + 5, chip.Y + 3, 11, col, FontKind.MonoBold);
                    Ui.Text(time, chip.X + cw1 + 11, chip.Y + 4, 10, Ui.Alpha(col, 0.85f), FontKind.Mono);
                    string tipWhy = a.TakeoffClr ? "Startfreigabe erteilt" : at < 1 ? "Start jetzt möglich" : $"frühestens in {time} – {why}";
                    _seqHits.Add((chip, a));
                    if (Ui.MouseIn(chip)) Ui.Tip($"{a.Callsign} · {a.Type.Icao}/{a.Type.WakeLetter} · {tipWhy}");
                    cx += chip.Width + 4;
                }
                y += 26;
            }
        }
        var mouse = Raylib.GetMousePosition();
        foreach (var (r, a) in _seqHits)
            if (Raylib.CheckCollisionPointRec(mouse, r))
            {
                if (a.Phase == Phase.Final) Ui.Tip($"{a.Callsign} · {a.Type.Icao}/{a.Type.WakeLetter} · {_sim.EtaSeconds(a):0} s bis zur Schwelle · {(a.LandClr ? "Landefreigabe erteilt" : "ohne Landefreigabe")}");
                if (Raylib.IsMouseButtonPressed(MouseButton.Left) && !Ui.ClickConsumed) { Ui.ClickConsumed = true; _sel = a; _previewAt = 0; }
                break;
            }
    }

    // ======================================================================== alerts

    sealed record Alert(Aircraft? Ac, string Title, string Detail, bool Severe, double Order, Action? Click = null);
    readonly List<Rectangle> _alertRects = new();

    /// <summary>
    /// What is about to cost points or block traffic: missing landing clearance short of the threshold, a cleared landing
    /// onto an occupied runway, mutual blocks on the ground and aircraft stuck for a long time.
    /// </summary>
    List<Alert> CollectAlerts()
    {
        var list = new List<Alert>();
        // emergencies first: one inbound, and runways closed for the fire services
        foreach (var a in _sim.Traffic.Where(a => a.Emergency != Emergency.None && a.Phase == Phase.Final))
            list.Add(new Alert(a, $"{(a.Emergency == Emergency.Mayday ? "MAYDAY" : "PAN PAN")} {a.Callsign} im Anflug {a.Rwy?.Ident}",
                a.Emergency == Emergency.Mayday ? $"{a.Dist / Geo.Nm:0.0} NM – Triebwerksausfall, bleibt nach der Landung stehen{(a.LandClr ? "" : " · Landefreigabe fehlt")}"
                                                : $"{a.Dist / Geo.Nm:0.0} NM – medizinischer Notfall, Vorrang{(a.LandClr ? "" : " · Landefreigabe fehlt")}", true, -100 + a.Dist / Geo.Nm));
        foreach (var rw in L.Runways)
            if (_sim.RunwayClosedBy(rw) is var (ea, left))
                list.Add(new Alert(ea, $"Piste {rw.Name} gesperrt – Feuerwehr bei {ea.Callsign}", $"noch etwa {(int)left / 60}:{(int)left % 60:00} – Anflüge umplanen oder durchstarten lassen", true, -90));
        foreach (var ck in _sim.Checks)
            list.Add(ck.Active
                ? new Alert(null, $"Piste {ck.Rwy.Name} gesperrt – Pistenkontrolle", $"{ck.Reason} · noch etwa {(int)ck.SecondsLeft / 60}:{(int)ck.SecondsLeft % 60:00} – Anflüge gehen auf andere Pisten", true, -88)
                : new Alert(null, $"Pistenkontrolle {ck.Rwy.Name} angefordert", $"{ck.Reason} – keine Starts mehr freigeben, das Fahrzeug fährt auf, sobald die Piste frei ist", false, -70));
        foreach (var a in _sim.Traffic)
        {
            if (a.Phase == Phase.Final && a.Rwy != null)
            {
                float nm = a.Dist / Geo.Nm;
                if (!a.LandClr && nm < 2.5f && nm > 0)
                    list.Add(new Alert(a, $"{a.Callsign}: Landefreigabe fehlt", $"{nm:0.0} NM vor {a.Rwy.Ident} – sonst Durchstarten", nm < 1.2f, nm));
                else if (a.LandClr && nm < 3f && nm > 0)
                {
                    var occ = _sim.RunwayBlocker(a.Rwy.Rwy, a) ?? _sim.RunwayAssigned(a.Rwy.Rwy, a);
                    if (occ != null)
                        list.Add(new Alert(a, $"Piste {a.Rwy.Ident} nicht frei", $"{a.Callsign} landet ({nm:0.0} NM) – {occ.Callsign}: {_sim.StatusOf(occ)}", nm < 1.5f, nm - 10));
                }
            }
            if (!a.IsGround || a.Blocker == null || a.Moving || a.BlockedSince < 0) continue;
            double since = _sim.T - a.BlockedSince;
            var b = a.Blocker;
            if (b.Blocker == a && a.Id < b.Id && since > 20)
                list.Add(new Alert(a, $"Blockade {a.Callsign} ↔ {b.Callsign}", "Gegenseitig blockiert – einer muss ausweichen (E) oder wenden", true, -20));
            else if (b.Blocker != a && since > 90)
                list.Add(new Alert(a, $"{a.Callsign} steht seit {(int)since / 60}:{(int)since % 60:00}", $"wartet auf {b.Callsign} ({_sim.StatusOf(b)})", false, 50 - since / 100));
        }
        if (_sim.RunwayChangeAdvice() is { } adv)
            list.Add(new Alert(null, $"Pistenwechsel empfohlen – {adv}", $"Klick wechselt: {_sim.AdvicePlan}", false, -60, () => _sim.ChangeRunways()));
        else if (_sim.WindTrend.Length > 0)
            list.Add(new Alert(null, $"Front: Wind {_sim.WindTrend}", "Pistenrichtung beobachten – Wechsel, sobald die Rückenwindgrenze (5 kt) überschritten ist", false, 40));
        return list.OrderBy(x => x.Severe ? 0 : 1).ThenBy(x => x.Order).Take(4).ToList();
    }

    void DrawAlerts()
    {
        _alertRects.Clear();
        var alerts = CollectAlerts();
        if (alerts.Count == 0) return;
        // free band between the arrival sequence (top left) and the wind rose (top right); below the sequence if too narrow
        float left = _seqCard.Width > 0 ? _seqCard.X + _seqCard.Width + 12 : _map.X + 12, right = _map.X + _map.Width - 116;
        float w = MathF.Min(460, right - left);
        float x = left + (right - left - w) / 2, y = _map.Y + (_paused ? 56 : 12);
        if (w < 280) { w = MathF.Min(460, _map.Width - 140); x = _map.X + 12; y = _seqCard.Y + _seqCard.Height + 8; }
        float pulse = Ui.Pulse(1.6f);
        foreach (var al in alerts)
        {
            var c = al.Severe ? Ui.Bad : Ui.Warn;
            var r = new Rectangle(x, y, w, 42);
            _alertRects.Add(r);
            bool hov = Ui.MouseIn(r);
            Ui.Shadow(r, 8, 3);
            Ui.Round(r, 8, Ui.Lerp(new Color(14, 17, 23, 240), c, hov ? 0.22f : 0.12f));
            Ui.RoundLines(r, 8, al.Severe ? 1.5f : 1, Ui.Alpha(c, al.Severe ? 0.55f + 0.45f * pulse : 0.7f));
            // warning triangle
            var t = new Vector2(r.X + 20, r.Y + 21);
            Raylib.DrawTriangle(t + new Vector2(0, -9), t + new Vector2(-9, 7), t + new Vector2(9, 7), c);
            Ui.TextCentered("!", new Rectangle(t.X - 5, t.Y - 5, 10, 12), 12, new Color(14, 17, 23, 255), FontKind.Semi);
            Ui.Text(Ui.Fit(al.Title, w - 50, 14, FontKind.Semi), r.X + 38, r.Y + 4, 14, Ui.Text1, FontKind.Semi);
            Ui.Text(Ui.Fit(al.Detail, w - 50, 12), r.X + 38, r.Y + 22, 12, Ui.Lerp(Ui.Text2, c, 0.35f));
            if (hov)
            {
                Ui.MouseBlocked = true;
                if (al.Click != null) Ui.Tip("Klick: Pistenwechsel durchführen – rollende Abflüge erhalten neue Routen, Anflüge im Endteil landen noch in alter Richtung");
                if (Raylib.IsMouseButtonPressed(MouseButton.Left) && !Ui.ClickConsumed)
                {
                    Ui.ClickConsumed = true;
                    if (al.Click != null) al.Click();
                    else if (al.Ac != null) { _sel = al.Ac; _cam = al.Ac.Pos; _previewAt = 0; }
                }
            }
            y += 48;
        }
    }

    // ======================================================================== panels

    /// <summary>METAR body without the "METAR" keyword and the "(simuliert)" marker.</summary>
    static string MetarBody(Weather wx)
    {
        string s = wx.Raw.Trim();
        if (s.StartsWith("METAR ")) s = s[6..];
        if (s.StartsWith("SPECI ")) s = s[6..];
        return s.Replace(" (simuliert)", "").Replace("(simuliert) ", "");
    }

    /// <summary>VMC/IMC from visibility and the lowest broken/overcast layer (or vertical visibility).</summary>
    static (string rule, Color col) FlightRule(Weather wx)
    {
        string r = wx.Rule;
        return (r, r == "LVP" ? Ui.Bad : r == "IMC" ? Ui.Warn : Ui.Good);
    }

    void DrawTopBar(int W)
    {
        var r = new Rectangle(0, 0, W, TopH);
        Ui.PanelRect(r, new Color(13, 16, 22, 255));
        Raylib.DrawRectangleRec(new Rectangle(0, TopH - 1, W, 1), Ui.Alpha(Ui.Yellow, 0.25f));
        float x = 14;
        // brand badge, then the station
        Logo.Draw(new Vector2(x + 18, TopH / 2f), 36, 1, 35);
        x += 46;
        Ui.Text(_sim.Apt.Code, x, 9, 28, Ui.Yellow, FontKind.Display);
        x += Ui.Measure(_sim.Apt.Code, 28, FontKind.Display).X + 12;
        float nameW = Math.Clamp(W * 0.11f, 120, 200);
        Ui.Text(Ui.Fit(_sim.Station, nameW, 14, FontKind.Semi), x, 10, 14, Ui.Text1, FontKind.Semi);
        if (_sim.LiveFeed is { } feed)
        {
            // live traffic: badge instead of the airport name, status as tooltip
            bool on = _sim.LiveActive;
            float bw = Ui.Badge(on ? "  LIVE" : "LIVE · simuliert", x, 28, on ? Ui.Good : Ui.Warn, null, 10, 16, FontKind.MonoBold);
            if (on) Raylib.DrawCircleV(new Vector2(x + 9, 36), 3f, Ui.Alpha(Ui.Good, 0.5f + 0.5f * Ui.Pulse(1.2f)));
            if (Ui.MouseIn(new Rectangle(x, 26, bw, 20)))
                Ui.Tip($"Echtverkehr: {feed.Status}. Live-Anflüge bisher {_sim.LiveArrivals}, eingeplant {_sim.LiveQueued}." +
                       (on ? "" : " Gerade keine Live-Anflüge – simulierter Verkehr füllt auf.") + $" {LiveTraffic.Attribution}");
        }
        else Ui.Text(Ui.Fit(_sim.Apt.Name, nameW, 12), x, 29, 12, Ui.Text2);
        x += nameW + 14;
        void Sep() { Raylib.DrawLineEx(new Vector2(x, 12), new Vector2(x, TopH - 12), 1, Ui.Border); x += 16; }
        void Field(string cap, string val, Color c, FontKind k = FontKind.Display, int size = 18, string? tip = null)
        {
            float w = MathF.Max(Ui.Measure(val, size, k).X, Ui.Measure(cap, 11, FontKind.Semi, 1.2f).X);
            Ui.Caption(cap, x, 8);
            Ui.Text(val, x, 23, size, c, k);
            if (tip != null && Ui.MouseIn(new Rectangle(x, 4, w, TopH - 8))) Ui.Tip(tip);
            x += w + 20;
        }
        Sep();
        Field("UTC", _sim.Utc.ToString("HH:mm:ss"), Ui.Text1, FontKind.Display, 22);
        {
            string curfew = _sim.CurfewNow ?? "";
            Field(curfew.Length > 0 ? "Nachtruhe" : "Ortszeit", _sim.LocalNow.ToString("HH:mm"), curfew.Length > 0 ? Ui.Warn : Ui.Text2, FontKind.Display, 18,
                  curfew.Length > 0 ? $"{curfew} – kein (oder kaum) simulierter Verkehr" : _sim.DailyPattern ? "Verkehr folgt dem Tagesgang (Ortszeit)" : "Ortszeit am Flughafen");
        }
        int mins = (int)(_sim.T / 60);
        Field("Dienst", $"{mins / 60}:{mins % 60:00}", Ui.Text2, FontKind.Display, 18, "Dauer der Schicht (Simulationszeit)");
        Sep();
        // ATIS letter and flight rules
        Ui.Caption("ATIS", x, 8);
        var ab = new Rectangle(x, 23, 26, 24);
        Ui.Round(ab, 4, Ui.Alpha(Ui.Accent, 0.18f));
        Ui.RoundLines(ab, 4, 1, Ui.Alpha(Ui.Accent, 0.7f));
        Ui.TextCentered(_sim.Atis.ToString(), ab, 16, Ui.Accent, FontKind.Display);
        var (rule, rc) = FlightRule(_sim.Wx);
        float rw = Ui.Badge(rule, x + 32, 26, rc, null, 11, 18, FontKind.MonoBold);
        if (Ui.MouseIn(new Rectangle(x + 32, 24, rw, 22)))
            Ui.Tip(rule == "VMC" ? "Sichtwetterbedingungen" : rule == "IMC" ? "Instrumentenwetter (Sicht < 5 km oder Wolkenuntergrenze < 1500 ft)" : "Low Visibility Procedures (Sicht < 1500 m oder Wolken < 500 ft)");
        x += 32 + rw + 20;
        var wx = _sim.Wx;
        Field(_sim.WindTrend.Length > 0 ? "Wind · Front" : "Wind", wx.Variable ? $"VRB/{wx.Spd}" : $"{wx.Dir:000}°/{wx.Spd}{(wx.Gust > 0 ? "G" + wx.Gust : "")}", _sim.WindTrend.Length > 0 ? Ui.Warn : Ui.Text1,
              tip: _sim.WindTrend.Length > 0 ? $"Front zieht durch: Wind {_sim.WindTrend}" : _sim.WeatherChanges ? "Wind kann sich während der Schicht ändern" : null);
        Field("QNH", $"{wx.Qnh}", Ui.Text1);
        Field("Temp", $"{wx.TempC:0}°", Ui.Text1);
        // daylight from the real sun at the airport; click: automatic → day → night
        {
            string val = NightLabel, cap = _nightMode == 0 ? "Licht · auto" : "Licht · fest";
            float w = MathF.Max(Ui.Measure(val, 18, FontKind.Display).X, Ui.Measure(cap, 11, FontKind.Semi, 1.2f).X);
            var hit = new Rectangle(x, 4, w, TopH - 8);
            Ui.Caption(cap, x, 8);
            Ui.Text(val, x, 23, 18, _dark > 0.5f ? new Color(150, 170, 255, 255) : _dark > 0.15f ? Ui.Warn : Ui.Text1, FontKind.Display);
            if (Ui.MouseIn(hit))
            {
                double el = Daylight.SunElevation(_sim.Utc, _sim.Apt.Lat, _sim.Apt.Lon);
                Ui.Tip($"Sonnenstand {el:0}° – {(_nightMode == 0 ? "automatisch nach Uhrzeit" : _nightMode == 1 ? "fest auf Tag" : "fest auf Nacht")}. Klick: Automatik → Tag → Nacht");
                if (Raylib.IsMouseButtonPressed(MouseButton.Left) && !Ui.ClickConsumed) { _nightMode = (_nightMode + 1) % 3; Ui.ClickConsumed = true; }
            }
            x += w + 20;
        }

        // right side: KPIs and time controls
        float bx = W - 16 - 5 * 46 + 4;
        float kx = bx - 24;
        void Kpi(string cap, string val, Color c, string tip)
        {
            float w = MathF.Max(Ui.Measure(val, 20, FontKind.Display).X, Ui.Measure(cap, 11, FontKind.Semi, 1.2f).X);
            kx -= w;
            Ui.Caption(cap, kx, 8);
            Ui.Text(val, kx, 22, 20, c, FontKind.Display);
            if (Ui.MouseIn(new Rectangle(kx, 4, w, TopH - 8))) Ui.Tip(tip);
            kx -= 22;
        }
        Kpi("G/A", $"{_sim.GoArounds}", _sim.GoArounds > 0 ? Ui.Warn : Ui.Text1, "Durchstartende Anflüge");
        Kpi("Abflüge", $"{_sim.Departures}", Ui.Good, "Gestartete Flugzeuge");
        Kpi("Landungen", $"{_sim.Landings}", Ui.Accent, "Gelandete Flugzeuge");
        Kpi("Punkte", $"{_sim.Score}", _sim.Score >= 0 ? Ui.Text1 : Ui.Bad, "Punktestand der Schicht");
        Raylib.DrawLineEx(new Vector2(kx + 4, 12), new Vector2(kx + 4, TopH - 12), 1, Ui.Border);
        // METAR fills what is left; full text as tooltip
        float mx0 = x + 2, mx1 = kx - 8;
        if (mx1 - mx0 > 120)
        {
            Ui.Caption(wx.Live ? "METAR" : "METAR · simuliert", mx0, 8);
            string body = MetarBody(wx);
            string fit = Ui.Fit(body, mx1 - mx0, 12, FontKind.Mono);
            Ui.Text(fit, mx0, 26, 12, Ui.Text2, FontKind.Mono);
            if (Ui.MouseIn(new Rectangle(mx0, 4, mx1 - mx0, TopH - 8))) Ui.Tip(body);
        }
        Raylib.DrawLineEx(new Vector2(bx - 12, 12), new Vector2(bx - 12, TopH - 12), 1, Ui.Border);
        // segmented time control
        var seg = new Rectangle(bx - 4, 12, 5 * 46 - 2, 32);
        Ui.Round(seg, 7, new Color(0, 0, 0, 90));
        if (Ui.Segment(new Rectangle(bx, 15, 42, 26), _paused ? "▶" : "II", _paused, Ui.Warn, 13, "Pause (Leertaste)")) _paused = !_paused;
        float[] sp = { 1, 2, 4, 8 };
        for (int i = 0; i < 4; i++)
            if (Ui.Segment(new Rectangle(bx + 46 + i * 46, 15, 42, 26), $"{sp[i]}×", _speed == sp[i] && !_paused, Ui.Accent, 13, $"Zeitraffer {sp[i]}× (Taste {i + 1})")) { _speed = sp[i]; _paused = false; }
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
        int nArr = list.Count(a => a.IsArrival), nDep = list.Count - nArr;
        int nReq = list.Count(a => a.Request != Req.None && !a.Standby);
        // header
        Ui.Caption("Kontrollstreifen", r.X + 14, r.Y + 12);
        if (nReq > 0) Ui.Badge($"{nReq} Anfrage{(nReq > 1 ? "n" : "")}", r.X + r.Width - 14 - Ui.Measure($"{nReq} Anfrage{(nReq > 1 ? "n" : "")}", 11, FontKind.Semi).X - 12, r.Y + 9, Ui.Warn);
        Ui.HLine(r.X, r.X + r.Width, r.Y + 34);
        var body = new Rectangle(r.X, r.Y + 35, r.Width, r.Height - 35);

        if (Ui.MouseIn(body)) _stripScroll = MathF.Max(0, _stripScroll - Raylib.GetMouseWheelMove() * 40);
        float y = body.Y + 8 - _stripScroll;
        Raylib.BeginScissorMode((int)body.X, (int)body.Y, (int)body.Width, (int)body.Height);
        bool arrHeader = false, depHeader = false;
        float pulse = Ui.Pulse(1.2f);
        foreach (var a in list)
        {
            void Header(string t, int n, Color c)
            {
                Raylib.DrawRectangleRec(new Rectangle(r.X + 10, y + 4, 3, 11), c);
                Ui.Caption(t, r.X + 19, y + 3, c);
                Ui.Text($"{n}", r.X + 19 + Ui.Measure(t.ToUpperInvariant(), 11, FontKind.Semi, 1.2f).X + 8, y + 2, 12, Ui.Text3, FontKind.Semi);
                y += 22;
            }
            if (a.IsArrival && !arrHeader) { Header("Ankunft", nArr, Ui.Accent); arrHeader = true; }
            if (!a.IsArrival && !depHeader) { y += 6; Header("Abflug", nDep, Ui.Good); depHeader = true; }
            var sr = new Rectangle(r.X + 8, y, r.Width - 16, 62);
            if (sr.Y + sr.Height > body.Y && sr.Y < body.Y + body.Height) DrawStrip(a, sr, body, pulse);
            y += 68;
        }
        if (list.Count == 0) Ui.Text("Kein Verkehr", r.X + 14, y + 6, 13, Ui.Text3);
        Raylib.EndScissorMode();
        float total = y + _stripScroll - body.Y;
        _stripScroll = Math.Clamp(_stripScroll, 0, MathF.Max(0, total - body.Height + 20));
    }

    void DrawStrip(Aircraft a, Rectangle sr, Rectangle clip, float pulse)
    {
        bool req = a.Request != Req.None && !a.Standby;
        bool sel = a == _sel;
        bool hov = Ui.MouseIn(sr) && Ui.MouseIn(clip);
        var side = a.IsArrival ? Ui.Accent : Ui.Good;
        Color bg = sel ? new Color(46, 44, 24, 255) : hov ? Ui.Surface : Ui.PanelHi;
        Ui.Round(sr, 6, bg);
        if (sel) Ui.RoundLines(sr, 6, 1, Ui.Alpha(Ui.Yellow, 0.75f));
        else if (req) Ui.RoundLines(sr, 6, 1.5f, Ui.Alpha(Ui.Warn, 0.35f + 0.55f * pulse));
        else Ui.RoundLines(sr, 6, 1, Ui.Border);
        Ui.Round(new Rectangle(sr.X + 3, sr.Y + 6, 3, sr.Height - 12), 1.5f, a.Phase == Phase.Parked ? Ui.Text3 : side);

        float x = sr.X + 14;
        Ui.Text(a.Callsign, x, sr.Y + 5, 16, a.Collided ? Ui.Bad : Ui.Text1, FontKind.MonoBold);
        float cw = Ui.Measure(a.Callsign, 16, FontKind.MonoBold).X;
        Ui.Text($"{a.Type.Icao}", x + cw + 10, sr.Y + 8, 12, Ui.Text2, FontKind.Mono);
        float tw = Ui.Measure(a.Type.Icao, 12, FontKind.Mono).X;
        var wc = a.Type.WakeLetter switch { "H" or "J" => Ui.Warn, "L" => Ui.Text3, _ => Ui.Text2 };
        Ui.Text(a.Type.WakeLetter, x + cw + 14 + tw, sr.Y + 8, 12, wc, FontKind.MonoBold);

        // runway tag top right
        float rx = sr.X + sr.Width - 8;
        if (a.Rwy != null)
        {
            var m = Ui.Measure(a.Rwy.Ident, 14, FontKind.Display);
            var rb = new Rectangle(rx - m.X - 12, sr.Y + 6, m.X + 12, 20);
            Ui.Round(rb, 4, Ui.Alpha(side, 0.16f));
            Ui.Text(a.Rwy.Ident, rb.X + 6, rb.Y + 2, 14, side, FontKind.Display);
            rx = rb.X - 6;
        }
        if (a.Emergency != Emergency.None)
        {
            string em = a.Emergency == Emergency.Mayday ? "MAYDAY" : "PAN";
            float ew = Ui.Measure(em, 10, FontKind.MonoBold).X + 12;
            Ui.Badge(em, rx - ew, sr.Y + 7, Color.White, Ui.Alpha(Ui.Bad, 0.55f + 0.45f * pulse), 10, 18, FontKind.MonoBold);
            rx -= ew + 6;
        }
        if (req)
        {
            double wait = _sim.T - a.RequestTime;
            string t = wait >= 60 ? $"{(int)wait / 60}:{(int)wait % 60:00}" : $"{(int)wait}s";
            float bw = Ui.Measure(t, 11, FontKind.MonoBold).X + 12;
            Ui.Badge(t, rx - bw, sr.Y + 7, wait > 90 ? Ui.Bad : Ui.Warn, null, 11, 18, FontKind.MonoBold);
        }

        string other = a.OtherAirport.Length > 0 ? a.OtherAirport : "—";
        string route = a.IsArrival ? $"{other} → {_sim.Apt.Code}" : $"{_sim.Apt.Code} → {other}";
        if (a.Stand != null) route += $"   Stand {a.Stand.Ref}";
        Ui.Text(Ui.Fit(route, sr.Width - 24, 12, FontKind.Mono), x, sr.Y + 25, 12, Ui.Text3, FontKind.Mono);
        string st = _sim.StatusOf(a);
        if (a.TaxiPlanned && a.Phase == Phase.Pushback) st += $" · Route geplant ({a.PlanEnd?.Ident})";
        if (!a.IsArrival && !a.TakeoffClr && (a.Request == Req.Departure || a.Phase == Phase.LinedUp))
        {
            var (ow, owhy) = _sim.TakeoffOutlook(a);
            st += ow < 1 ? " · Start jetzt möglich" : $" · frei in {(int)ow / 60}:{(int)ow % 60:00} ({owhy})";
        }
        if (a.Request == Req.Crossing)
        {
            var (xwait, xwhy) = _sim.CrossingOutlook(a);
            st += xwait < 1 ? " · Kreuzen jetzt möglich" : $" · Kreuzen in {(int)xwait / 60}:{(int)xwait % 60:00} ({xwhy})";
        }
        Ui.Text(Ui.Fit(st, sr.Width - 24, 14, req ? FontKind.Semi : FontKind.Sans), x, sr.Y + 40, 14, req ? Ui.Warn : Ui.Text1, req ? FontKind.Semi : FontKind.Sans);
        if (hov && Raylib.IsMouseButtonPressed(MouseButton.Left))
        {
            if (_sel == a) _cam = a.Pos;
            _sel = a; _previewAt = 0;
        }
    }

    void DrawRightPanel(Rectangle r)
    {
        Ui.PanelRect(r);
        float x = r.X + 14, w = r.Width - 28;
        // bottom-up: footer, runway table, then the selection fills the rest
        float footY = r.Y + r.Height - 46;
        Ui.HLine(r.X, r.X + r.Width, footY - 8);
        float fw = (w - 12) / 3;
        if (Ui.Button(new Rectangle(x, footY, fw, 32), _sim.Voice.Enabled ? "Funk an" : "Funk aus", active: _sim.Voice.Enabled, enabled: _sim.Voice.Available, size: 13, key: "F2",
                tip: _sim.Voice.Available ? "Funk hörbar (Sprachausgabe mit Funkklang) an/aus" : SpeechEngine.MissingHint))
            _sim.Voice.Enabled = !_sim.Voice.Enabled;
        if (Ui.Button(new Rectangle(x + fw + 6, footY, fw, 32), "Sichern", size: 13, key: "F5", tip: "Schicht speichern (laden auf der Weltkarte)")) SaveShift();
        if (Ui.Button(new Rectangle(x + 2 * fw + 12, footY, fw, 32), "Menü", size: 13, key: "Esc", tip: "Pause, Speichern, Schicht beenden")) { _confirmExit = true; _confirmJustOpened = true; }

        var ends = L.AllEnds.Where(e => e.Usable).OrderBy(e => e.Use == RunwayUse.Off ? 1 : 0).ThenBy(e => e.Use == RunwayUse.Off ? -_sim.Wx.Headwind(e.Heading) : 0).ThenBy(e => e.Ident).ToList();
        float rwyTop = footY - 16 - 40 - ends.Sum(e => RunwayRowH(e)) - (ends.Any(e => e.Use == RunwayUse.Off) ? 18 : 0);
        rwyTop = MathF.Max(rwyTop, r.Y + r.Height * 0.45f);
        DrawRunwayTable(new Rectangle(r.X, rwyTop, r.Width, footY - 8 - rwyTop), ends);

        float y = r.Y + 12;
        float maxY = rwyTop - 10;
        if (_sel != null) DrawSelection(_sel, x, y, w, maxY);
        else DrawHelp(x, y, w, maxY);
    }

    void DrawSelection(Aircraft a, float x, float y, float w, float maxY)
    {
        var side = a.IsArrival ? Ui.Accent : Ui.Good;
        // short of room for all instructions (small window, many runways): the card shrinks to name, type and one data line
        var cmds = _sim.Commands(a);
        bool small = y + 170 + 46 + (CanPlan(a) ? 39 : 0) + cmds.Count * 28 > maxY;
        var card = new Rectangle(x - 4, y, w + 8, small ? 72 : 160);
        Ui.Round(card, 8, Ui.PanelHi);
        Ui.RoundLines(card, 8, 1, Ui.Border);
        Ui.Round(new Rectangle(card.X, card.Y, card.Width, 4), 2, side);
        float cy = y + 12;
        Ui.Text(a.Callsign, x + 6, cy, 26, Ui.Yellow, FontKind.Display);
        string kind = a.IsArrival ? "ANKUNFT" : "ABFLUG";
        float bw = Ui.Measure(kind, 11, FontKind.Semi).X + 12;
        Ui.Badge(kind, x + w - bw - 4, cy + 6, side);
        cy += 32;
        if (small)
        {
            Ui.Text(Ui.Fit($"{a.Type.Name} · {(a.IsArrival ? "von" : "nach")} {(a.OtherAirport.Length > 0 ? a.OtherAirport : "?")} · {a.Rwy?.Ident ?? "–"} · {a.SpeedKt:0} kt · {a.Type.WakeLetter}",
                w - 12, 13, FontKind.Semi), x + 6, cy, 13, Ui.Text1, FontKind.Semi);
            y = card.Y + card.Height + 10;
        }
        else
        {
            Ui.Text(Ui.Fit($"„{a.Spoken}“", w - 12, 12), x + 6, cy, 12, Ui.Text2); cy += 18;
            Ui.Text(Ui.Fit($"{a.AirlineName} · {a.Type.Name}", w - 12, 13, FontKind.Semi), x + 6, cy, 13, Ui.Text1, FontKind.Semi); cy += 24;
            // data grid
            float cw = (w - 12) / 3;
            void Cell(int col, int row, string cap, string val)
            {
                float cx = x + 6 + col * cw, yy = cy + row * 34;
                Ui.Caption(cap, cx, yy);
                Ui.Text(Ui.Fit(val, cw - 6, 14, FontKind.MonoBold), cx, yy + 14, 14, Ui.Text1, FontKind.MonoBold);
            }
            Cell(0, 0, a.IsArrival ? "Von" : "Nach", a.OtherAirport.Length > 0 ? a.OtherAirport : "unbekannt");
            Cell(1, 0, "Piste", a.Rwy?.Ident ?? "–");
            Cell(2, 0, "Stand", a.Stand?.Ref ?? "–");
            Cell(0, 1, a.Airborne ? "Höhe" : "Squawk", a.Airborne ? $"{a.Alt + _sim.Apt.ElevFt:0}" : a.Squawk);
            Cell(1, 1, "Speed", $"{a.SpeedKt:0} kt");
            Cell(2, 1, "Wake", $"{a.Type.WakeLetter} · {a.Type.SpanM:0} m");
            y = card.Y + card.Height + 10;
        }

        // status line
        bool req = a.Request != Req.None && !a.Standby;
        var stc = req ? Ui.Warn : Ui.Good;
        var sr = new Rectangle(x - 4, y, w + 8, 34);
        Ui.Round(sr, 6, Ui.Alpha(stc, 0.12f));
        Ui.RoundLines(sr, 6, 1, Ui.Alpha(stc, 0.45f));
        Raylib.DrawCircleV(new Vector2(sr.X + 14, sr.Y + 17), 4, stc);
        Ui.Text(Ui.Fit(_sim.StatusOf(a), w - 30, 14, FontKind.Semi), sr.X + 26, sr.Y + 8, 14, stc, FontKind.Semi);
        y += 46;

        if (_plan && _planAc == a)
        {
            var pr = new Rectangle(x - 4, y, w + 8, 46);
            Ui.Round(pr, 6, Ui.Alpha(Ui.Magenta, 0.12f));
            Ui.RoundLines(pr, 6, 1, Ui.Alpha(Ui.Magenta, 0.6f));
            Ui.Text("Route wird geplant", x + 6, y + 6, 14, Ui.Magenta, FontKind.Semi);
            Ui.Text("Karte anklicken · Enter gibt frei · Esc bricht ab", x + 6, y + 25, 12, Ui.Text2);
            return;
        }
        if (CanPlan(a))
        {
            if (Ui.Button(new Rectangle(x - 4, y, w + 8, 34), a.IsArrival ? "Route zum Stand selbst planen" : "Route zur Piste selbst planen", key: "K",
                    tip: "Rollweg festlegen: Rollwege anklicken, Startbahn/Einstieg anklicken, Enter gibt frei")) StartPlan();
            y += 39;
        }
        if (cmds.Count == 0) { Ui.Text("Keine Anweisung nötig.", x, y + 2, 13, Ui.Text3); y += 22; }
        // many instructions (a departure at the holding point): smaller buttons, so that all of them stay visible
        bool compact = cmds.Count * 39 > maxY - 34 - y;
        float bh = compact ? 25 : 34, step = compact ? 28 : 39;
        foreach (var c in cmds)
        {
            if (y + bh > maxY - 34) break;
            var br = new Rectangle(x - 4, y, w + 8, bh);
            if (Ui.Button(br, c.Label, c.Primary, c.Danger, size: compact ? 13 : 14, key: c.Key.Length > 0 ? c.Key : null, tip: c.Primary ? "Empfohlen – auch mit Enter" : null)) { c.Run(); _previewAt = 0; }
            y += step;
        }
        if (a.IsGround && a.Phase is not (Phase.Parked or Phase.AtStand or Phase.TakeoffRoll) && y + 34 < maxY)
        {
            y += 2;
            Ui.Text("K: Route selbst planen  ·  Strg+Klick: einzelner Wegpunkt", x, y, 11, Ui.Text3); y += 16;
            if (a.Via.Count > 0) Ui.Text($"{a.Via.Count} Wegpunkt(e) – mit Rollanweisung übernehmen", x, y, 11, Ui.Magenta);
        }
    }

    void DrawHelp(float x, float y, float w, float maxY)
    {
        Ui.Text("Kein Luftfahrzeug ausgewählt", x, y + 2, 16, Ui.Text1, FontKind.Semi); y += 26;
        Ui.Text("Flugzeug oder Kontrollstreifen anklicken.", x, y, 13, Ui.Text2); y += 30;
        Ui.Caption("Tastatur", x, y); y += 20;
        (string k, string t)[] help =
        {
            ("Tab", "nächste offene Anfrage"),
            ("Enter", "empfohlene Anweisung"),
            ("A–Z", "Befehl per Kürzel"),
            ("K", "Rollroute selbst planen"),
            ("Strg", "+ Klick: Rollweg-Wegpunkt"),
            ("Space", "Pause"),
            ("1–4", "Zeitraffer 1× / 2× / 4× / 8×"),
            ("F", "Auswahl zentrieren"),
            ("Pos1", "Gesamtübersicht"),
            ("F2", "Sprachausgabe"),
            ("Esc", "Auswahl lösen / Menü"),
        };
        foreach (var (k, t) in help)
        {
            if (y + 24 > maxY) break;
            float kw = MathF.Max(26, Ui.Measure(k, 11, FontKind.MonoBold).X + 12);
            Ui.KeyCap(k, new Rectangle(x, y, kw, 20));
            Ui.Text(t, x + 62, y + 1, 14, Ui.Text1);
            y += 26;
        }
        if (y + 40 < maxY)
        {
            y += 8;
            Ui.Caption("Maus", x, y); y += 20;
            Ui.Text("Rad: Zoom  ·  Ziehen: Karte verschieben", x, y, 13, Ui.Text2);
        }
    }

    void DrawRunwayTable(Rectangle r, List<RunwayEnd> ends)
    {
        float x = r.X + 14, w = r.Width - 28, y = r.Y + 6;
        Ui.HLine(r.X, r.X + r.Width, r.Y - 2);
        Ui.Caption("Pistenbetrieb", x, y + 5);
        if (_sim.Lvp)
        {
            float bw = Ui.Badge("LVP", x + Ui.Measure("PISTENBETRIEB", 11, FontKind.Semi, 1.2f).X + 10, y + 3, Ui.Bad, null, 10, 16, FontKind.MonoBold);
            if (Ui.MouseIn(new Rectangle(x, y, 140 + bw, 22))) Ui.Tip("Low Visibility Procedures: Anflüge mit mindestens 6 NM Abstand, Rollen höchstens 10 kt, Kreuzen nur bis 3 NM, Line-up bis 2 NM und Startfreigabe bis 3 NM vor einem Anflug");
        }
        var advice = _sim.RunwayChangeAdvice();
        if (Ui.Button(new Rectangle(x + w - 110, y, 110, 22), advice != null ? "Pistenwechsel" : "nach Wind", primary: advice != null, size: 12,
                      tip: advice != null ? $"{advice} – {_sim.AdvicePlan}" : "Pisten nach aktuellem Wind neu einteilen (rollende Abflüge erhalten neue Routen)")) _sim.ChangeRunways();
        y += 32;
        bool inactiveHeader = false;
        foreach (var e in ends)
        {
            bool on = e.Use != RunwayUse.Off;
            if (!on && !inactiveHeader)
            {
                inactiveHeader = true;
                if (y + 18 + RunwayRowH(e) > r.Y + r.Height) break;
                Ui.Caption("Inaktiv", x, y + 2);
                y += 18;
            }
            if (y + RunwayRowH(e) - 4 > r.Y + r.Height) break;
            float hw = _sim.Wx.Headwind(e.Heading), xw = _sim.Wx.Crosswind(e.Heading);
            bool tail = hw < -0.5f;
            float wx = x + 46;
            float segH = on ? 22 : 20;
            if (on)
            {
                Ui.Text(e.Ident, x, y + 3, 17, Ui.Text1, FontKind.Display);
                Ui.Text($"{(tail ? "Rückenwind" : "Gegenwind")} {MathF.Abs(hw):0} kt", wx, y - 1, 12, tail ? Ui.Warn : Ui.Good, FontKind.Semi);
                Ui.Text($"Seitenwind {MathF.Abs(xw):0} kt", wx, y + 13, 11, MathF.Abs(xw) > 20 ? Ui.Warn : Ui.Text2);
            }
            else
            {
                Ui.Text(e.Ident, x, y + 2, 15, Ui.Text2, FontKind.Display);
                int last = _sim.Traffic.Count(o => o.Phase is Phase.Final or Phase.Landing && o.Rwy == e);
                if (last > 0) Ui.Text($"auslaufend · noch {last} Landung{(last > 1 ? "en" : "")}", wx, y + 4, 11, Ui.Warn, FontKind.Semi);
                else Ui.Text($"{(tail ? "Rücken" : "Gegen")} {MathF.Abs(hw):0} · Seite {MathF.Abs(xw):0} kt", wx, y + 4, 11, tail && hw < -5 ? Ui.Warn : Ui.Text3);
            }
            bool arr = e.Arr, dep = e.Dep;
            var seg = new Rectangle(x + w - 118, y, 118, segH + 4);
            Ui.Round(seg, 6, new Color(0, 0, 0, 80));
            if (Ui.Segment(new Rectangle(seg.X + 2, y + 2, 56, segH), "ARR", arr, Ui.Accent, 11, $"Landungen auf {e.Ident}"))
                e.Use = (!arr, dep) switch { (true, true) => RunwayUse.Both, (true, false) => RunwayUse.Arr, (false, true) => RunwayUse.Dep, _ => RunwayUse.Off };
            if (Ui.Segment(new Rectangle(seg.X + 60, y + 2, 56, segH), "DEP", dep, Ui.Good, 11, $"Starts von {e.Ident}"))
                e.Use = (arr, !dep) switch { (true, true) => RunwayUse.Both, (true, false) => RunwayUse.Arr, (false, true) => RunwayUse.Dep, _ => RunwayUse.Off };
            if (on) DrawRunwayStatus(e, new Rectangle(x - 4, y + 30, w + 8, 20));
            y += RunwayRowH(e);
        }
    }

    static float RunwayRowH(RunwayEnd e) => e.Use != RunwayUse.Off ? 58 : 28;


    /// <summary>One-line runway status: who occupies or holds a clearance for it, next landing, time since the last take-off.</summary>
    void DrawRunwayStatus(RunwayEnd e, Rectangle r)
    {
        var occ = _sim.RunwayBlocker(e.Rwy, null);
        var asg = occ == null ? _sim.RunwayAssigned(e.Rwy, null!) : null;
        string left; Color c;
        var chk = _sim.CheckOf(e.Rwy);
        if (chk != null) { left = chk.Active ? $"GESPERRT  Kontrolle {(int)chk.SecondsLeft / 60}:{(int)chk.SecondsLeft % 60:00}" : "KONTROLLE ANGEFORDERT"; c = chk.Active ? Ui.Bad : Ui.Warn; occ = null; asg = null; }
        else if (_sim.RunwayClosedBy(e.Rwy) is var (fa, _)) { left = $"GESPERRT  Feuerwehr {fa.Callsign}"; c = Ui.Bad; occ = fa; }
        else if (occ != null) { left = $"BELEGT  {occ.Callsign}"; c = Ui.Bad; }
        else if (asg != null) { left = $"FREIGABE  {asg.Callsign}"; c = Ui.Warn; }
        else { left = "FREI"; c = Ui.Good; }
        Ui.Round(r, 5, Ui.Alpha(c, 0.10f));
        Raylib.DrawCircleV(new Vector2(r.X + 10, r.Y + r.Height / 2), 3.5f, c);
        Ui.Text(left, r.X + 19, r.Y + 3, 12, c, FontKind.MonoBold);
        bool hov = Ui.MouseIn(r) && (occ ?? asg) != null;
        if (hov && Raylib.IsMouseButtonPressed(MouseButton.Left) && !Ui.ClickConsumed) { _sel = occ ?? asg; _previewAt = 0; Ui.ClickConsumed = true; }
        if (hov) Ui.Tip($"{(occ ?? asg)!.Callsign}: {_sim.StatusOf((occ ?? asg)!)} – Klick wählt aus");
        // right: next landing countdown (arrival runways) or time since the last departure (departure runways)
        string right = "";
        Color rc = Ui.Text2;
        if (e.Arr && _sim.NextArrival(e) is var (na, eta))
        {
            right = $"Ldg {na.Callsign} {(int)eta / 60}:{(int)eta % 60:00}";
            rc = eta < 60 ? Ui.Warn : Ui.Accent;
        }
        else if (e.Dep && _sim.IsDependent(e))
        {
            // dependent runway: departures only in gaps of the approach whose final crosses the departure path
            var probe = new Aircraft { Rwy = e };
            if (_sim.DependentConflict(probe, 60) is { } conflict) { right = $"Anflug {conflict.Callsign}"; rc = Ui.Warn; }
            else { right = "Lücke – Start frei"; rc = Ui.Good; }
            if (Ui.MouseIn(r) && occ == null && asg == null)
                Ui.Tip($"Abhängige Piste: der Abflugweg von {e.Ident} kreuzt einen Endanflug. Starts nur in Lücken des Anflugs (sonst Strafpunkte).");
        }
        else if (e.Dep && _sim.SinceTakeoff(e.Rwy) is double since && since < 600)
            right = $"Start vor {(int)since / 60}:{(int)since % 60:00}";
        if (right.Length > 0) Ui.TextRight(right, r.X + r.Width - 8, r.Y + 3, 12, rc, FontKind.Mono);
    }

    void DrawRadio(Rectangle r)
    {
        Ui.PanelRect(r, new Color(11, 14, 19, 255));
        Ui.Caption("Funk", r.X + 14, r.Y + 9);
        Ui.Text(_sim.Station, r.X + 56, r.Y + 7, 12, Ui.Text2, FontKind.Semi);
        // on air: who is transmitting (RX = a pilot, TX = the tower)
        float ax = r.X + 62 + Ui.Measure(_sim.Station, 12, FontKind.Semi).X;
        string onAir = _sim.Voice.OnAir;
        if (onAir.Length > 0)
        {
            bool tx = _sim.Voice.OnAirAtc;
            var oc = tx ? Ui.Warn : Ui.Good;
            float bw = Ui.Badge(tx ? "  TX  TOWER" : $"  RX  {onAir}", ax, r.Y + 5, oc, null, 10, 16, FontKind.MonoBold);
            Raylib.DrawCircleV(new Vector2(ax + 8, r.Y + 13), 3f, Ui.Alpha(oc, 0.5f + 0.5f * Ui.Pulse(3f)));
            // a little level meter next to it
            for (int i = 0; i < 5; i++)
            {
                float lv = 0.35f + 0.65f * MathF.Abs(MathF.Sin((float)Raylib.GetTime() * (7 + i * 3) + i));
                Raylib.DrawRectangleRec(new Rectangle(ax + bw + 6 + i * 4, r.Y + 21 - 12 * lv, 3, 12 * lv), Ui.Alpha(oc, 0.8f));
            }
        }
        else if (_sim.Voice.Enabled) Ui.Badge("FUNK", ax, r.Y + 5, Ui.Text3, null, 10, 16, FontKind.MonoBold);
        // right: volume and whether the tower's own transmissions are heard
        if (_sim.Voice.Available)
        {
            var v = _sim.Voice;
            float rx = r.X + r.Width - 12;
            var plus = new Rectangle(rx - 22, r.Y + 4, 22, 20);
            var minus = new Rectangle(rx - 22 - 4 - 22 - 40, r.Y + 4, 22, 20);
            if (Ui.Button(plus, "+", size: 13, enabled: v.Enabled && v.Volume < 1, tip: "Funk lauter")) v.Volume = MathF.Min(1, v.Volume + 0.1f);
            Ui.TextCentered($"{(int)MathF.Round(v.Volume * 100)} %", new Rectangle(minus.X + 22, r.Y + 4, 48, 20), 11, v.Enabled ? Ui.Text2 : Ui.Text3, FontKind.Mono);
            if (Ui.Button(minus, "-", size: 13, enabled: v.Enabled && v.Volume > 0.05f, tip: "Funk leiser")) v.Volume = MathF.Max(0, v.Volume - 0.1f);
            var twr = new Rectangle(minus.X - 8 - 96, r.Y + 4, 96, 20);
            if (Ui.Segment(twr, "TWR mithören", v.HearAtc, Ui.Accent, 11, "Eigene Anweisungen (Tower) ebenfalls hören – aus: nur die Piloten")) v.HearAtc = !v.HearAtc;
        }
        Ui.HLine(r.X, r.X + r.Width, r.Y + 28);
        float lh = 19;
        int lines = (int)((r.Height - 36) / lh);
        int first = Math.Max(0, _sim.Log.Count - lines);
        var msgs = _sim.Log.Skip(first).ToList();
        float y = r.Y + 33;
        for (int i = 0; i < msgs.Count; i++)
        {
            var m = msgs[i];
            var c = m.Kind switch
            {
                MsgKind.Atc => Ui.Text1,
                MsgKind.Pilot => new Color(130, 200, 255, 255),
                MsgKind.Warning => Ui.Bad,
                MsgKind.Good => Ui.Good,
                _ => Ui.Warn
            };
            var row = new Rectangle(r.X + 4, y - 1, r.Width - 8, lh);
            bool last = i == msgs.Count - 1;
            bool hov = m.Ac != null && m.Ac.Phase != Phase.Gone && Ui.MouseIn(row);
            if (hov) Ui.Round(row, 4, Ui.Surface);
            else if (last) Ui.Round(row, 4, new Color(255, 255, 255, 10));
            else if ((first + i) % 2 == 0) Raylib.DrawRectangleRec(row, new Color(255, 255, 255, 4));
            string ts = _sim.StartUtc.AddSeconds(m.Time).ToString("HH:mm:ss");
            Ui.Text(ts, r.X + 12, y + 1, 12, Ui.Text3, FontKind.Mono);
            string who = m.Kind == MsgKind.Atc ? "TWR" : m.Kind == MsgKind.Pilot ? "PLT" : "SYS";
            var wc = m.Kind == MsgKind.Atc ? Ui.Yellow : m.Kind == MsgKind.Pilot ? Ui.Accent : c;
            var wb = new Rectangle(r.X + 82, y + 1, 32, 15);
            Ui.Round(wb, 3, Ui.Alpha(wc, 0.15f));
            Ui.TextCentered(who, wb, 10, wc, FontKind.MonoBold);
            Ui.Text(Ui.Fit(m.Text, r.Width - 142, 14), r.X + 124, y - 1, 14, c);
            if (hov && Raylib.IsMouseButtonPressed(MouseButton.Left)) _sel = m.Ac;
            y += lh;
        }
    }

    void SaveShift(bool auto = false)
    {
        try
        {
            // one rolling autosave per airport; manual saves get a time stamp
            string name = auto ? $"{_sim.Apt.Code}_autosave.json" : $"{_sim.Apt.Code}_{DateTime.Now:yyyyMMdd_HHmmss}.json";
            var g = _sim.ToSave(_density);
            g.Auto = auto;
            g.Write(Path.Combine(SaveGame.Folder, name));
            _lastAutosave = _sim.T;
            if (!auto) Toast($"Schicht gespeichert – {_sim.Apt.Code}, {_sim.Utc:HH:mm}Z, {_sim.Score} Punkte", false);
        }
        catch (Exception ex) { Toast("Speichern fehlgeschlagen: " + ex.Message, true); }
    }

    double _lastAutosave;
    const double AutosaveEvery = 300;   // simulated seconds

    void Toast(string s, bool error) { _toast = s; _toastErr = error; _toastAt = Raylib.GetTime(); }

    void DrawToast(int W, int H)
    {
        if (_toast == null) return;
        double age = Raylib.GetTime() - _toastAt;
        if (age > 4) { _toast = null; return; }
        float a = (float)Math.Min(1, Math.Min(age * 6, (4 - age) * 2));
        var m = Ui.Measure(_toast, 14, FontKind.Semi);
        var r = new Rectangle(_map.X + (_map.Width - m.X - 44) / 2, _map.Y + _map.Height - 64, m.X + 44, 36);
        var c = _toastErr ? Ui.Bad : Ui.Good;
        Ui.Shadow(r, 8, 3);
        Ui.Round(r, 8, Ui.Alpha(new Color(14, 17, 23, 255), 0.95f * a));
        Ui.RoundLines(r, 8, 1, Ui.Alpha(c, 0.8f * a));
        Raylib.DrawCircleV(new Vector2(r.X + 18, r.Y + 18), 4, Ui.Alpha(c, a));
        Ui.Text(_toast, r.X + 32, r.Y + 8, 14, Ui.Alpha(Ui.Text1, a), FontKind.Semi);
    }

    /// <summary>Shift menu (Esc) with the shift report: key figures, penalty points by cause, waiting times per request type.</summary>
    /// <summary>Shift over: enter it into the best shifts of this airport (from ten minutes on).</summary>
    void SubmitRecord()
    {
        if (_sim.Grade() is var (g, _, _)) Records.Load().Submit(_sim.Apt.Code, _sim.Score, g, _sim.Landings + _sim.Departures, _sim.T / 3600);
    }

    void DrawConfirm(int W, int H)
    {
        Raylib.DrawRectangle(0, 0, W, H, new Color(0, 0, 0, 170));
        var st = _sim.Stats;
        float rw = MathF.Min(820, W - 80), rh = MathF.Min(556, H - 80);
        var r = new Rectangle(W / 2 - rw / 2, H / 2 - rh / 2, rw, rh);
        Ui.Shadow(r, 12, 6);
        Ui.Card(r, Ui.Panel, Ui.BorderHi, 12);
        Ui.Round(new Rectangle(r.X, r.Y, r.Width, 4), 2, Ui.Yellow);
        float x = r.X + 28, y = r.Y + 22, w = r.Width - 56;
        Ui.Text("Schichtbericht", x, y, 22, Ui.Text1, FontKind.Semi);
        Ui.TextRight($"{_sim.Station} · {_sim.Utc:HH:mm}Z · {(int)(_sim.T / 3600)}:{(int)(_sim.T / 60) % 60:00} h im Dienst", x + w, y + 6, 13, Ui.Text2);
        y += 44;

        // key figures
        int pen = st.Penalties.Values.Sum(), bon = st.Bonuses.Values.Sum();
        var grade = _sim.Grade();
        var gradeCol = grade is var (gn, _, _) ? (gn <= 2 ? Ui.Good : gn <= 4 ? Ui.Warn : Ui.Bad) : Ui.Text3;
        (string c, string v, Color col)[] kp =
        {
            ("Note", grade is var (g1, _, _) ? $"{g1}" : "–", gradeCol),
            ("Punkte", $"{_sim.Score}", _sim.Score >= 0 ? Ui.Text1 : Ui.Bad),
            ("Landungen", $"{_sim.Landings}", Ui.Accent), ("Abflüge", $"{_sim.Departures}", Ui.Good),
            ("Durchstarter", $"{_sim.GoArounds}", _sim.GoArounds > 0 ? Ui.Warn : Ui.Text1),
            ("Bonus", $"+{bon}", Ui.Good), ("Abzüge", $"-{pen}", pen > 0 ? Ui.Bad : Ui.Text1),
        };
        float cw = w / kp.Length;
        var kr = new Rectangle(x, y, w, 58);
        Ui.Round(kr, 8, Ui.PanelHi);
        for (int i = 0; i < kp.Length; i++)
        {
            var cr = new Rectangle(x + i * cw, y + 8, cw, 44);
            Ui.TextCentered(kp[i].c.ToUpperInvariant(), cr with { Height = 14 }, 11, Ui.Text3, FontKind.Semi);
            Ui.TextCentered(kp[i].v, cr with { Y = cr.Y + 16, Height = 26 }, 22, kp[i].col, FontKind.Display);
            if (i > 0) Raylib.DrawLineEx(new Vector2(cr.X, y + 12), new Vector2(cr.X, y + 46), 1, Ui.Border);
        }
        y += 66;
        // grade in words with the main reason, and the best shift so far at this airport
        string gline = grade is var (gn2, gw2, gwhy2) ? $"Note {gn2} ({gw2}) – {gwhy2}" : "Note ab 10 Minuten Dienst";
        Ui.Text(Ui.Fit(gline, w * 0.62f, 13), x, y, 13, gradeCol);
        var rec = Records.Load().Of(_sim.Apt.Code);
        string best = rec == null ? "Noch kein Bestwert für diesen Flughafen" : $"Bestwert {_sim.Apt.Code}: {rec.Score} Punkte · beste Note {rec.Grade} · {rec.When:dd.MM.yyyy}";
        bool newBest = rec == null || _sim.Score > rec.Score;
        if (newBest && grade != null && _sim.Score > 0) best = "Neuer Bestwert! " + best;
        Ui.TextRight(Ui.Fit(best, w * 0.38f, 12), x + w, y + 1, 12, newBest && grade != null && _sim.Score > 0 ? Ui.Yellow : Ui.Text3);
        y += 28;

        // penalty points by cause (left) and waiting times (right)
        float colW = (w - 24) / 2, lx = x, rx = x + colW + 24, top = y, bottom = r.Y + r.Height - 80;
        Ui.Caption("Abzüge nach Ursache", lx, y);
        y += 20;
        var causes = st.Penalties.OrderByDescending(kv => kv.Value).ToList();
        if (causes.Count == 0) Ui.Text("Keine Abzüge – saubere Schicht.", lx, y + 4, 14, Ui.Good);
        int maxPts = causes.Count > 0 ? causes[0].Value : 1;
        foreach (var (cause, pts) in causes)
        {
            if (y + 34 > bottom) break;
            int n = st.PenaltyCount.GetValueOrDefault(cause);
            Ui.Text(Ui.Fit(cause, colW - 80, 13), lx, y, 13, Ui.Text1);
            Ui.TextRight($"−{pts}", lx + colW, y, 13, Ui.Bad, FontKind.MonoBold);
            var bar = new Rectangle(lx, y + 18, colW, 6);
            Ui.Round(bar, 3, Ui.Surface);
            Ui.Round(bar with { Width = MathF.Max(6, colW * pts / maxPts) }, 3, Ui.Alpha(Ui.Bad, 0.75f));
            Ui.TextRight($"{n}×", lx + colW - 52, y + 1, 11, Ui.Text3, FontKind.Mono);
            y += 34;
        }

        y = top;
        Ui.Caption("Wartezeit bis zur Antwort", rx, y);
        y += 20;
        Ui.Text("Anfrage", rx, y, 11, Ui.Text3, FontKind.Semi);
        Ui.TextRight("Anzahl", rx + colW - 150, y, 11, Ui.Text3, FontKind.Semi);
        Ui.TextRight("Ø", rx + colW - 76, y, 11, Ui.Text3, FontKind.Semi);
        Ui.TextRight("max", rx + colW, y, 11, Ui.Text3, FontKind.Semi);
        y += 18;
        Ui.HLine(rx, rx + colW, y - 3);
        string Fmt(double s) => s >= 60 ? $"{(int)s / 60}:{(int)s % 60:00}" : $"{s:0} s";
        Color Rate(double s) => s > 90 ? Ui.Bad : s > 40 ? Ui.Warn : Ui.Good;
        var waits = st.Waits.Where(kv => kv.Value.N > 0).OrderBy(kv => kv.Key).ToList();
        if (waits.Count == 0) Ui.Text("Noch keine beantworteten Anfragen.", rx, y + 4, 13, Ui.Text3);
        foreach (var (req, wt) in waits)
        {
            if (y + 26 > bottom) break;
            Ui.Text(ShiftStats.Name(req), rx, y + 4, 13, Ui.Text1);
            Ui.TextRight($"{wt.N}", rx + colW - 150, y + 4, 13, Ui.Text2, FontKind.Mono);
            Ui.TextRight(Fmt(wt.Mean), rx + colW - 76, y + 4, 13, Rate(wt.Mean), FontKind.MonoBold);
            Ui.TextRight(Fmt(wt.Max), rx + colW, y + 4, 13, Rate(wt.Max), FontKind.Mono);
            y += 26;
        }
        if (waits.Count > 0 && y + 40 < bottom)
            Ui.Text("Ab 2 Minuten ohne Antwort kostet jede Minute 2 Punkte (Standby hält das an).", rx, y + 8, 11, Ui.Text3);

        float bw = (w - 16) / 3, by = r.Y + r.Height - 62;
        if (Ui.Button(new Rectangle(x, by, bw, 40), "Weiter", primary: true, key: "Esc")) _confirmExit = false;
        if (Ui.Button(new Rectangle(x + bw + 8, by, bw, 40), "Speichern", key: "F5")) SaveShift();
        if (Ui.Button(new Rectangle(x + 2 * bw + 16, by, bw, 40), "Schicht beenden", danger: true, tip: "Zurück zur Weltkarte – der Stand bleibt als Autosave erhalten")) { SaveShift(auto: true); SubmitRecord(); ExitRequested = true; }
        if (Raylib.IsKeyPressed(KeyboardKey.F5)) SaveShift();
        if (_confirmJustOpened) _confirmJustOpened = false;
        else if (Raylib.IsKeyPressed(KeyboardKey.Escape)) _confirmExit = false;
    }
}
