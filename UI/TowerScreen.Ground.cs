using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>
/// Apron life (drawing only): the pushback tug at the nose wheel during the push, which drives off afterwards, and the
/// turnaround at the stand – ground power unit, fuel truck under the wing, belt loader, baggage train and catering truck.
/// They drive up after the aircraft has parked and leave shortly before the departure calls for pushback. Amber beacons
/// at night. Only drawn when zoomed in.
/// </summary>
public sealed partial class TowerScreen
{
    readonly Dictionary<Aircraft, double> _parkedSince = new();
    readonly Dictionary<Aircraft, Phase> _lastPhase = new();
    readonly List<(Vector2 pos, float hdg, Vector2 dir, double t0)> _tugsLeaving = new();

    static readonly Color TugCol = new(236, 190, 40, 255), GpuCol = new(240, 200, 60, 255), FuelCol = new(232, 236, 240, 255),
        FuelTank = new(196, 54, 46, 255), BeltCol = new(230, 180, 50, 255), CartCol = new(70, 110, 170, 255), CateringCol = new(238, 240, 244, 255),
        CateringBox = new(90, 130, 190, 255), TractorCol = new(220, 170, 40, 255);

    /// <summary>Test aid: zoom onto a parked aircraft with its turnaround vehicles.</summary>
    public void DebugFocusParked(float scale)
    {
        var a = _sim.Traffic.Where(x => x.Phase == Phase.Parked).OrderByDescending(x => x.Type.LengthM).FirstOrDefault();
        if (a == null) return;
        _cam = a.Pos; _scale = scale;
    }

    void DrawGroundVehicles()
    {
        double now = _sim.T;
        // bookkeeping: when did it park, when did a push end (the tug drives off)
        foreach (var a in _sim.Traffic)
        {
            var prev = _lastPhase.GetValueOrDefault(a, a.Phase);
            if (a.Phase == Phase.Parked && !_parkedSince.ContainsKey(a)) _parkedSince[a] = prev == Phase.Parked && now < 5 ? -1e9 : now;
            if (prev == Phase.Pushback && a.Phase != Phase.Pushback)
            {
                var f = Geo.HeadingVec(a.Heading);
                var side = new Vector2(f.Y, -f.X) * ((a.Id & 1) == 0 ? 1 : -1);
                _tugsLeaving.Add((a.Pos + f * (a.Type.LengthM / 2 + 4.5f), a.Heading + 180, Vector2.Normalize(side + f * 0.6f), now));
            }
            _lastPhase[a] = a.Phase;
        }
        foreach (var gone in _parkedSince.Keys.Where(a => a.Phase is not (Phase.Parked or Phase.AtStand)).ToList()) _parkedSince.Remove(gone);
        _tugsLeaving.RemoveAll(t => now - t.t0 > 40 || now < t.t0);
        if (_scale < 0.45f) return;

        bool beacon = _dark > 0.2f && (Raylib.GetTime() * 1.6 % 1.0) < 0.3;
        foreach (var a in _sim.Traffic)
        {
            if (a.Phase == Phase.Pushback) { DrawTug(a, beacon); continue; }
            if (a.Phase is not (Phase.Parked or Phase.AtStand)) continue;
            // 0 → 1 while driving up after parking, 1 → 0 while leaving before the pushback call
            double since = _parkedSince.TryGetValue(a, out var s0) ? now - s0 : 1e9;
            double p = Math.Clamp((since - 20) / 40, 0, 1);
            if (a.Phase == Phase.AtStand) p = a.Timer > 0 ? Math.Min(p, Math.Clamp((a.Timer - now - 15) / 40, 0, 1)) : 0;   // gone once it calls for pushback
            if (p <= 0.001) continue;
            DrawService(a, (float)p, beacon);
        }
        foreach (var (pos, hdg, dir, t0) in _tugsLeaving)
        {
            float t = (float)(now - t0);
            var at = pos + dir * (t * t * 0.08f + t * 1.5f);
            Vehicle(at, hdg, 6.5f, 2.8f, TugCol, beacon);
        }
    }

    /// <summary>Tug with tow bar in front of the nose wheel.</summary>
    void DrawTug(Aircraft a, bool beacon)
    {
        var f = Geo.HeadingVec(a.Heading);
        var nose = a.Pos + f * (a.Type.LengthM * 0.5f - 1.5f);
        var tug = a.Pos + f * (a.Type.LengthM * 0.5f + 5f);
        Raylib.DrawLineEx(W2S(nose), W2S(tug - f * 2.5f), MathF.Max(1, 0.25f * _scale), new Color(40, 40, 44, 255));
        Vehicle(tug, a.Heading + 180, 6.5f, 2.8f, TugCol, beacon);
    }

    /// <summary>The turnaround vehicles around a parked aircraft; <paramref name="p"/> = how far they have driven up.</summary>
    void DrawService(Aircraft a, float p, bool beacon)
    {
        var t = a.Type;
        float L = t.LengthM, hw = L * 0.05f, semi = t.SpanM / 2;
        var f = Geo.HeadingVec(a.Heading); var r = new Vector2(f.Y, -f.X);
        Vector2 W(float x, float y) => a.Pos + r * x + f * y;
        float away = (1 - p) * (1 - p) * 70;   // still on the way: further out to the right and behind
        Vector2 Off(Vector2 w) => w + (r * 0.8f - f * 0.6f) * away;
        float hdg = a.Heading;
        bool big = L > 25;

        // ground power unit at the nose, left
        Vehicle(Off(W(-hw - 2.5f, L * 0.40f)), hdg + 90, 3.2f, 1.8f, GpuCol, beacon && big);
        // fuel truck under the right wing, parallel to the fuselage
        var fuel = Off(W(MathF.Min(semi * 0.45f, hw + 9), L * 0.02f));
        Vehicle(fuel, hdg, 10f, 2.6f, FuelCol, beacon, FuelTank);
        if (!big) return;
        // belt loader at the forward hold, angled to the door
        Vehicle(Off(W(hw + 4.5f, L * 0.26f)), hdg + 60, 8f, 2.2f, BeltCol, false);
        // baggage train: tractor and three carts
        var train = Off(W(hw + 14, L * 0.20f));
        Vehicle(train, hdg + 180, 3.2f, 1.8f, TractorCol, beacon);
        for (int i = 1; i <= 3; i++) Vehicle(train + f * (i * 3.8f), hdg + 180, 3.0f, 1.7f, CartCol, false);
        // catering truck at the rear door
        if (L > 32) Vehicle(Off(W(hw + 4f, -L * 0.30f)), hdg + 90, 8f, 2.5f, CateringCol, false, CateringBox);
    }

    /// <summary>A small vehicle seen from above: body, dark cab at the front, optional cargo box, amber beacon at night.</summary>
    void Vehicle(Vector2 pos, float heading, float len, float wid, Color body, bool beacon, Color? cargo = null)
    {
        var f = Geo.HeadingVec(heading); var r = new Vector2(f.Y, -f.X);
        Vector2 P(float x, float y) => W2S(pos + r * x + f * y);
        var c = _dark > 0 ? Ui.Lerp(body, new Color(60, 66, 84, 255), _dark * 0.55f) : body;
        void Q(float x0, float y0, float x1, float y1, Color col)
        {
            var a = P(x0, y1); var b = P(x1, y1); var d = P(x1, y0); var e = P(x0, y0);
            Raylib.DrawTriangle(a, e, d, col); Raylib.DrawTriangle(a, d, b, col);
            Raylib.DrawTriangle(a, d, e, col); Raylib.DrawTriangle(a, b, d, col);
        }
        float hl = len / 2, hwid = wid / 2;
        Q(-hwid - 0.15f, -hl - 0.15f, hwid + 0.15f, hl + 0.15f, new Color(20, 22, 26, 220));   // outline / shadow
        Q(-hwid, -hl, hwid, hl, c);
        if (cargo is { } cg) Q(-hwid * 0.85f, -hl * 0.9f, hwid * 0.85f, hl * 0.25f, _dark > 0 ? Ui.Lerp(cg, new Color(40, 44, 60, 255), _dark * 0.55f) : cg);
        Q(-hwid * 0.8f, hl * 0.45f, hwid * 0.8f, hl * 0.85f, new Color(30, 40, 56, 255));     // cab windscreen
        if (beacon) { var bp = P(0, hl * 0.2f); Raylib.DrawCircleV(bp, 6, new Color(255, 150, 20, 70)); Raylib.DrawCircleV(bp, 2, new Color(255, 170, 40, 255)); }
    }
}
