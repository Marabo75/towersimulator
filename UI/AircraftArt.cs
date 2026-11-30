using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>
/// Top-down aircraft drawing from the type's real proportions: fuselage with nose and tail cone, swept wings with a
/// trailing-edge kink, tailplane and fin, and the engines where the type has them (under the wings, at the rear
/// fuselage, propellers on the wings or the nose, the MD-11's centre engine). Navigation, beacon and strobe lights
/// at closer zoom.
/// </summary>
public static class AircraftArt
{
    /// <summary>Draws the aircraft. <paramref name="map"/> turns local metres (x right, y forward) into screen points.</summary>
    /// <param name="solid">one colour for everything (shadow, outline)</param>
    /// <param name="pxPerM">screen pixels per metre (details only when big enough)</param>
    public static void Draw(AircraftType t, Func<Vector2, Vector2> map, float k, Color col, bool solid, float pxPerM, Phase phase, double time, bool moving)
    {
        float L = t.LengthM * k, S = t.SpanM * k;
        var (mount, engines) = AircraftDb.EnginesOf(t);
        bool small = t.LengthM < 16, prop = !t.Jet;
        float hw = L * (small ? 0.075f : prop ? 0.055f : 0.05f);

        Color body = solid ? col : Ui.Lerp(col, Color.White, 0.22f);
        Color wing = solid ? col : Ui.Lerp(col, Color.Black, 0.12f);
        Color eng = solid ? col : Ui.Lerp(col, Color.Black, 0.55f);
        Color fin = solid ? col : Ui.Lerp(col, Color.Black, 0.35f);

        // ---------------- wings
        float yR, cR, sweep, taper;
        if (mount == EngineMount.NoseProp) { yR = L * 0.16f; cR = L * 0.17f; sweep = 0; taper = 0.75f; }
        else if (prop) { yR = L * 0.10f; cR = L * 0.10f; sweep = 2; taper = 0.6f; }
        else if (mount == EngineMount.Rear) { yR = L * 0.04f; cR = L * 0.17f; sweep = 26; taper = 0.32f; }
        else { yR = L * 0.10f; cR = L * 0.18f; sweep = t.Wake >= Wake.H ? 31 : 26; taper = 0.27f; }
        float tan = MathF.Tan(sweep * MathF.PI / 180);
        float semi = S / 2;
        float LE(float x) => yR - (x - hw) * tan;
        float xk = hw + 0.34f * (semi - hw);
        float cT = cR * taper;
        float cK = cR + (cT - cR) * 0.34f * (prop ? 1 : 0.55f);   // jets: deep inner chord up to the kink
        foreach (int s in new[] { -1, 1 })
        {
            Vector2 W(float x, float y) => map(new Vector2(s * x, y));
            Quad(W(hw, LE(hw)), W(xk, LE(xk)), W(xk, LE(xk) - cK), W(hw, LE(hw) - cR), wing);
            Quad(W(xk, LE(xk)), W(semi, LE(semi)), W(semi, LE(semi) - cT), W(xk, LE(xk) - cK), wing);
        }

        // ---------------- tailplane
        float hsY = mount == EngineMount.Rear ? -L * 0.40f : prop ? -L * 0.37f : -L * 0.35f;
        float hsSemi = S * (prop ? 0.14f : 0.175f), hsC = L * (small ? 0.13f : 0.10f), hsTan = MathF.Tan((prop ? 5 : 32) * MathF.PI / 180);
        foreach (int s in new[] { -1, 1 })
        {
            Vector2 H(float x, float y) => map(new Vector2(s * x, y));
            float tipLE = hsY - (hsSemi - hw * 0.5f) * hsTan;
            Quad(H(hw * 0.5f, hsY), H(hsSemi, tipLE), H(hsSemi, tipLE - hsC * 0.45f), H(hw * 0.5f, hsY - hsC), wing);
        }

        // ---------------- engines under the wings (drawn before the fuselage so the pylons disappear under it)
        float nr = L * (prop ? 0.028f : 0.029f), nl = L * (prop ? 0.30f : 0.14f);
        if (mount is EngineMount.Wing or EngineMount.WingAndTail)
        {
            float[] at = engines == 4 ? new[] { 0.36f, 0.64f } : new[] { 0.34f };
            foreach (float f in at)
                foreach (int s in new[] { -1, 1 })
                {
                    float x = s * (hw + f * (semi - hw));
                    float cy = LE(MathF.Abs(x)) + nl * 0.30f;   // most of the nacelle hangs ahead of the leading edge
                    Capsule(map, new Vector2(x, cy), nl, nr, eng);
                    if (!solid && pxPerM * nr > 1.4f) Intake(map, new Vector2(x, cy + nl / 2), nr, Ui.Lerp(eng, Color.Black, 0.5f));
                }
        }
        if (mount == EngineMount.WingProp)
            foreach (int s in new[] { -1, 1 })
            {
                float x = s * (hw + 0.30f * (semi - hw));
                float cy = yR - cR * 0.35f;
                Capsule(map, new Vector2(x, cy), nl, nr * 1.15f, eng);
                if (!solid) Propeller(map, new Vector2(x, cy + nl / 2 + 0.2f * k), S * 0.073f, moving || phase is not (Phase.Parked or Phase.AtStand), time, pxPerM);
            }

        // ---------------- fuselage
        var fus = new List<Vector2>();
        float nose = L / 2;
        void Side(int s)
        {
            var pts = new[]
            {
                new Vector2(hw * 0.30f, nose - hw * 0.15f), new Vector2(hw * 0.62f, nose - hw * 0.55f), new Vector2(hw * 0.85f, nose - hw * 1.2f),
                new Vector2(hw * 0.97f, nose - hw * 2.1f), new Vector2(hw, nose - hw * 3.2f), new Vector2(hw, -L * 0.20f),
                new Vector2(hw * 0.80f, -L * 0.33f), new Vector2(hw * 0.50f, -L * 0.44f), new Vector2(hw * 0.22f, -L * 0.50f),
            };
            if (s > 0) foreach (var p in pts) fus.Add(p);
            else for (int i = pts.Length - 1; i >= 0; i--) fus.Add(new Vector2(-pts[i].X, pts[i].Y));
        }
        fus.Add(new Vector2(0, nose));
        Side(1);
        Side(-1);
        Fan(map, new Vector2(0, 0), fus, body);

        // ---------------- engines at the rear fuselage and in the tail
        if (mount == EngineMount.Rear)
        {
            float rl = L * (small ? 0.17f : 0.13f), rr = L * (small ? 0.045f : 0.034f);
            foreach (int s in new[] { -1, 1 })
            {
                var c = new Vector2(s * (hw * 0.85f + rr * 1.15f), -L * 0.29f);
                Capsule(map, c, rl, rr, eng);
                if (!solid && pxPerM * rr > 1.4f) Intake(map, c + new Vector2(0, rl / 2), rr, Ui.Lerp(eng, Color.Black, 0.5f));
            }
        }
        // fin seen from above: a narrow ridge along the tail
        Quad(map(new Vector2(-hw * 0.18f, -L * 0.27f)), map(new Vector2(hw * 0.18f, -L * 0.27f)), map(new Vector2(hw * 0.10f, -L * 0.50f)), map(new Vector2(-hw * 0.10f, -L * 0.50f)), fin);
        if ((mount == EngineMount.Rear && engines == 3) || mount == EngineMount.WingAndTail)
        {
            var c = new Vector2(0, mount == EngineMount.WingAndTail ? -L * 0.40f : -L * 0.31f);
            Capsule(map, c, L * 0.12f, L * 0.03f, eng);
        }
        if (mount == EngineMount.NoseProp && !solid)
            Propeller(map, new Vector2(0, nose + 0.15f * k), S * 0.085f, moving || phase is not (Phase.Parked or Phase.AtStand), time, pxPerM);
        if (solid) return;

        // ---------------- details at closer zoom
        if (pxPerM * hw > 2.2f)
        {
            // cockpit windscreen
            var wc = Ui.Lerp(col, Color.Black, 0.7f);
            Quad(map(new Vector2(-hw * 0.62f, nose - hw * 0.62f)), map(new Vector2(hw * 0.62f, nose - hw * 0.62f)),
                 map(new Vector2(hw * 0.80f, nose - hw * 1.05f)), map(new Vector2(-hw * 0.80f, nose - hw * 1.05f)), wc);
        }
        if (pxPerM * L > 30)
        {
            float lr = MathF.Max(1.4f, MathF.Min(3f, pxPerM * 0.45f));
            var tipY = LE(semi) - cT * 0.5f;
            Raylib.DrawCircleV(map(new Vector2(-semi, tipY)), lr, new Color(255, 60, 60, 255));    // left: red
            Raylib.DrawCircleV(map(new Vector2(semi, tipY)), lr, new Color(60, 255, 120, 255));    // right: green
            Raylib.DrawCircleV(map(new Vector2(0, -L * 0.5f)), lr * 0.8f, new Color(240, 240, 240, 230));
            bool running = phase is not (Phase.Parked or Phase.AtStand);
            if (running && (time * 1.1) % 1.0 < 0.18) Raylib.DrawCircleV(map(new Vector2(0, -L * 0.05f)), lr * 1.3f, new Color(255, 40, 40, 255));   // beacon
            bool strobes = phase is Phase.LinedUp or Phase.TakeoffRoll or Phase.Landing or Phase.Final or Phase.Airborne or Phase.GoAround;
            if (strobes && (time * 1.0) % 1.0 < 0.07)
            {
                Raylib.DrawCircleV(map(new Vector2(-semi, tipY - 0.3f)), lr * 1.8f, Color.White);
                Raylib.DrawCircleV(map(new Vector2(semi, tipY - 0.3f)), lr * 1.8f, Color.White);
            }
        }
    }

    // ------------------------------------------------------------------ primitives

    /// <summary>Triangle in either winding (raylib culls one of them).</summary>
    static void Tri(Vector2 a, Vector2 b, Vector2 c, Color col)
    {
        if ((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X) < 0) (b, c) = (c, b);
        Raylib.DrawTriangle(a, b, c, col);
    }

    static void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color col) { Tri(a, b, c, col); Tri(a, c, d, col); }

    static void Fan(Func<Vector2, Vector2> map, Vector2 center, List<Vector2> pts, Color col)
    {
        var c = map(center);
        for (int i = 0; i < pts.Count; i++) Tri(c, map(pts[i]), map(pts[(i + 1) % pts.Count]), col);
    }

    /// <summary>Nacelle: a rounded tube of length <paramref name="len"/> along the aircraft axis.</summary>
    static void Capsule(Func<Vector2, Vector2> map, Vector2 c, float len, float r, Color col)
    {
        var pts = new List<Vector2>();
        float half = MathF.Max(0, len / 2 - r);
        for (int i = 0; i <= 6; i++) { float a = MathF.PI * i / 6; pts.Add(c + new Vector2(r * MathF.Cos(a), half + r * 0.6f * MathF.Sin(a))); }
        for (int i = 0; i <= 6; i++) { float a = MathF.PI + MathF.PI * i / 6; pts.Add(c + new Vector2(r * MathF.Cos(a), -half + r * 0.9f * MathF.Sin(a))); }
        Fan(map, c, pts, col);
    }

    /// <summary>Dark intake lip at the front of a nacelle.</summary>
    static void Intake(Func<Vector2, Vector2> map, Vector2 front, float r, Color col)
    {
        Raylib.DrawLineEx(map(front + new Vector2(-r * 0.8f, 0)), map(front + new Vector2(r * 0.8f, 0)), MathF.Max(1, r * 0.35f), col);
    }

    /// <summary>Propeller disc seen from above: a thin bar across the axis, blurred while turning.</summary>
    static void Propeller(Func<Vector2, Vector2> map, Vector2 hub, float r, bool turning, double time, float pxPerM)
    {
        var a = map(hub + new Vector2(-r, 0)); var b = map(hub + new Vector2(r, 0));
        float w = MathF.Max(1, pxPerM * 0.35f);
        if (turning)
        {
            Raylib.DrawLineEx(a, b, w * 2.2f, new Color(200, 205, 215, 70));
            float ph = (float)(time * 9 % 1);   // flicker of the blades
            Raylib.DrawLineEx(Vector2.Lerp(a, b, ph * 0.5f), Vector2.Lerp(a, b, 0.5f + ph * 0.5f), w, new Color(30, 32, 36, 160));
        }
        else Raylib.DrawLineEx(a, b, w, new Color(30, 32, 36, 230));
    }
}
