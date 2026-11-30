using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>
/// Aircraft seen from above. Each type is rendered once into a high-resolution sprite from its real proportions, with
/// a real livery look: white fuselage shaded like a cylinder, grey wings with darker flaps, nacelles with dark intakes
/// and exhausts, windscreen, fin, thin dark outline. Mipmaps and trilinear filtering keep it smooth at every zoom. On
/// the map the sprite is turned to the heading; the controller's colour code is a coloured rim around the aircraft.
/// Propellers, navigation lights, beacon and strobes are drawn live on top.
/// </summary>
public static class AircraftArt
{
    sealed class Sprite { public RenderTexture2D Paint, Mask; public float Ppm; public int W, H; }
    static readonly Dictionary<string, Sprite> Cache = new();
    const int MaxPx = 420;

    /// <summary>Renders the sprites of these types if they are new. Call outside of scissor mode.</summary>
    public static void Ensure(IEnumerable<AircraftType> types)
    {
        foreach (var t in types)
            if (!Cache.ContainsKey(t.Icao)) Cache[t.Icao] = Render(t);
    }

    /// <summary>All types side by side on one image (test aid, --art-sheet path).</summary>
    public static void ExportSheet(string path)
    {
        var types = AircraftDb.Types.Values.OrderByDescending(t => t.SpanM).ToList();
        Ensure(types);
        const int cell = 150, cols = 12;
        int rows = (types.Count + cols - 1) / cols;
        var rt = Raylib.LoadRenderTexture(cell * cols, cell * rows);
        Raylib.BeginTextureMode(rt);
        Raylib.ClearBackground(new Color(52, 56, 64, 255));
        for (int i = 0; i < types.Count; i++)
        {
            var t = types[i];
            var c = new Vector2((i % cols + 0.5f) * cell, (i / cols + 0.5f) * cell - 6);
            float ppx = (cell - 34) / MathF.Max(t.SpanM, t.LengthM);
            DrawShadow(t, c + new Vector2(3, 4), 0, ppx, new Color(0, 0, 0, 90));
            DrawBody(t, c, 0, ppx, new Color(90, 200, 140, 255));
            Ui.Text(t.Icao, c.X - cell / 2 + 6, c.Y + cell / 2 - 14, 12, Ui.Text1, FontKind.MonoBold);
        }
        Raylib.EndTextureMode();
        var img = Raylib.LoadImageFromTexture(rt.Texture);
        Raylib.ImageFlipVertical(ref img);
        Raylib.ExportImage(img, path);
        Raylib.UnloadImage(img);
        Raylib.UnloadRenderTexture(rt);
    }

    // ------------------------------------------------------------------ drawing on the map

    /// <summary>Shadow of the aircraft at screen point <paramref name="p"/> (<paramref name="ppx"/> = screen px per metre).</summary>
    public static void DrawShadow(AircraftType t, Vector2 p, float heading, float ppx, Color col)
    {
        if (!Cache.TryGetValue(t.Icao, out var s)) return;
        // soft edge: the mask a few times, slightly spread, each with part of the opacity
        float spread = Math.Clamp(ppx * 0.6f, 1f, 3f);
        var part = new Color((int)col.R, (int)col.G, (int)col.B, col.A / 3);
        Blit(s.Mask.Texture, s, p, heading, ppx, part);
        for (int i = 0; i < 4; i++)
        {
            float a = i * MathF.PI / 2 + MathF.PI / 4;
            Blit(s.Mask.Texture, s, p + new Vector2(MathF.Cos(a), MathF.Sin(a)) * spread, heading, ppx, new Color((int)col.R, (int)col.G, (int)col.B, col.A / 4));
        }
    }

    /// <summary>The aircraft with a rim in the status colour.</summary>
    public static void DrawBody(AircraftType t, Vector2 p, float heading, float ppx, Color rim, float night = 0)
    {
        if (!Cache.TryGetValue(t.Icao, out var s)) return;
        float o = Math.Clamp(ppx * 0.55f, 1.3f, 2.4f);
        for (int i = 0; i < 8; i++)
        {
            float a = i * MathF.PI / 4;
            Blit(s.Mask.Texture, s, p + new Vector2(MathF.Cos(a), MathF.Sin(a)) * o, heading, ppx, rim);
        }
        // small on screen: tint towards the status colour so the colour code stays readable in the overview
        float lenPx = s.H / s.Ppm * ppx;
        float mix = Math.Clamp((34 - lenPx) / 26f, 0, 0.7f);
        var tint = Ui.Lerp(Color.White, rim, mix);
        if (night > 0) tint = Ui.Lerp(tint, new Color(78, 88, 116, 255), night * 0.6f);   // in the dark only the lights are bright
        Blit(s.Paint.Texture, s, p, heading, ppx, tint);
    }

    static void Blit(Texture2D tex, Sprite s, Vector2 p, float heading, float ppx, Color tint)
    {
        float k = ppx / s.Ppm;
        var dst = new Rectangle(p.X, p.Y, s.W * k, s.H * k);
        Raylib.DrawTexturePro(tex, new Rectangle(0, 0, s.W, -s.H), dst, new Vector2(dst.Width / 2, dst.Height / 2), heading, tint);
    }

    /// <summary>Live parts on top of the sprite: turning propellers and the lights. <paramref name="map"/> turns local metres (x right, y forward) into screen points.</summary>
    public static void DrawOverlay(AircraftType t, Func<Vector2, Vector2> map, float k, float ppx, Phase phase, double time, bool moving, float night = 0)
    {
        var g = Geo(t, k);
        bool running = phase is not (Phase.Parked or Phase.AtStand);
        foreach (var (hub, r) in g.Props) Propeller(map, hub, r, running || moving, time, ppx);
        if (ppx * g.L < (night > 0.3f ? 10 : 30)) return;   // at night the lights are what you see
        float lr = MathF.Max(1.3f, MathF.Min(2.6f, ppx * 0.4f));
        var tipL = new Vector2(-g.Semi, g.TipY); var tipR = new Vector2(g.Semi, g.TipY);
        Glow(map(tipL), lr, new Color(255, 50, 50, 255));
        Glow(map(tipR), lr, new Color(40, 255, 110, 255));
        Glow(map(new Vector2(0, -g.L * 0.5f)), lr * 0.8f, new Color(245, 245, 245, 255));
        if (running && (time * 1.1) % 1.0 < 0.16) Glow(map(new Vector2(0, -g.L * 0.06f)), lr * 1.3f, new Color(255, 30, 30, 255));   // beacon
        bool strobes = phase is Phase.LinedUp or Phase.TakeoffRoll or Phase.Landing or Phase.Final or Phase.Airborne or Phase.GoAround;
        if (strobes && time % 1.0 < 0.06) { Glow(map(tipL), lr * 1.9f, Color.White); Glow(map(tipR), lr * 1.9f, Color.White); }
    }

    /// <summary>
    /// Landing and taxi lights at night: a soft cone on the ground ahead – long on final, in the take-off and landing roll,
    /// short while taxiing. Drawn under the aircraft.
    /// </summary>
    public static void DrawLightCone(AircraftType t, Func<Vector2, Vector2> map, float k, Phase phase, float alt, bool moving, float night)
    {
        if (night < 0.1f) return;
        float len, wid;
        if (phase is Phase.Final or Phase.Landing or Phase.TakeoffRoll or Phase.LinedUp or Phase.GoAround || (phase == Phase.Airborne && alt < 2500)) { len = 260; wid = 90; }
        else if (moving && phase is Phase.TaxiIn or Phase.TaxiOut or Phase.Vacated) { len = 70; wid = 32; }
        else return;
        float nose = t.LengthM * k / 2;
        var o = map(new Vector2(0, nose));
        var l1 = map(new Vector2(-wid * 0.35f, nose + len * 0.45f)); var r1 = map(new Vector2(wid * 0.35f, nose + len * 0.45f));
        var l2 = map(new Vector2(-wid / 2, nose + len)); var r2 = map(new Vector2(wid / 2, nose + len));
        var bright = new Color(255, 244, 210, (int)(70 * night)); var faint = new Color(255, 244, 210, (int)(30 * night));
        Tri(o, l1, r1, bright);
        Tri(l1, l2, r2, faint); Tri(l1, r2, r1, faint);
    }

    static void Glow(Vector2 p, float r, Color c)
    {
        Raylib.DrawCircleV(p, r * 2.4f, new Color((int)c.R, (int)c.G, (int)c.B, 45));
        Raylib.DrawCircleV(p, r, c);
    }

    static void Propeller(Func<Vector2, Vector2> map, Vector2 hub, float r, bool turning, double time, float ppx)
    {
        var a = map(hub + new Vector2(-r, 0)); var b = map(hub + new Vector2(r, 0));
        float w = MathF.Max(1, ppx * 0.3f);
        if (turning)
        {
            Raylib.DrawLineEx(a, b, w * 2.4f, new Color(215, 220, 228, 60));
            float ph = (float)(time * 7 % 1);
            Raylib.DrawLineEx(Vector2.Lerp(a, b, ph * 0.5f), Vector2.Lerp(a, b, 0.5f + ph * 0.5f), w, new Color(35, 38, 44, 150));
        }
        else Raylib.DrawLineEx(a, b, w, new Color(35, 38, 44, 230));
    }

    // ------------------------------------------------------------------ geometry

    /// <summary>Key dimensions in metres (x right, y forward, origin at the centre of the length).</summary>
    sealed class Shape
    {
        public float L, S, Semi, Hw, YR, CR, CT, Tan, Xk, CK, TipY;
        public EngineMount Mount; public int Engines; public bool Prop, Small;
        public float LE(float x) => YR - (x - Hw) * Tan;
        public List<(Vector2 hub, float r)> Props = new();
    }

    static Shape Geo(AircraftType t, float k)
    {
        var g = new Shape { L = t.LengthM * k, S = t.SpanM * k };
        (g.Mount, g.Engines) = AircraftDb.EnginesOf(t);
        g.Prop = !t.Jet; g.Small = t.LengthM < 16;
        g.Semi = g.S / 2;
        g.Hw = g.L * (g.Small ? 0.07f : g.Prop ? 0.052f : 0.048f);
        float sweep, taper;
        if (g.Mount == EngineMount.NoseProp) { g.YR = g.L * 0.14f; g.CR = g.L * 0.17f; sweep = 0; taper = 0.72f; }
        else if (g.Prop) { g.YR = g.L * 0.09f; g.CR = g.L * 0.095f; sweep = 1; taper = 0.6f; }
        else if (g.Mount == EngineMount.Rear) { g.YR = g.L * 0.03f; g.CR = g.L * 0.16f; sweep = 27; taper = 0.33f; }
        else { g.YR = g.L * 0.11f; g.CR = g.L * 0.19f; sweep = t.Wake >= Wake.H ? 31 : 26; taper = 0.24f; }
        g.Tan = MathF.Tan(sweep * MathF.PI / 180);
        g.Xk = g.Hw + 0.34f * (g.Semi - g.Hw);
        g.CT = g.CR * taper;
        g.CK = g.CR + (g.CT - g.CR) * 0.34f * (g.Prop ? 1 : 0.5f);
        g.TipY = g.LE(g.Semi) - g.CT * 0.5f;
        float nl = g.L * 0.30f;
        if (g.Mount == EngineMount.WingProp)
            foreach (int s in new[] { -1, 1 })
            {
                float x = s * (g.Hw + 0.30f * (g.Semi - g.Hw));
                g.Props.Add((new Vector2(x, g.YR - g.CR * 0.35f + nl / 2 + 0.15f * k), g.S * 0.073f));
            }
        if (g.Mount == EngineMount.NoseProp) g.Props.Add((new Vector2(0, g.L / 2 + 0.12f * k), g.S * 0.085f));
        return g;
    }

    // ------------------------------------------------------------------ sprite rendering

    static Sprite Render(AircraftType t)
    {
        float ext = MathF.Max(t.SpanM, t.LengthM * 1.08f);
        float ppm = MathF.Min(14, (MaxPx - 12) / ext);
        int w = (int)MathF.Ceiling(t.SpanM * ppm) + 12, h = (int)MathF.Ceiling(t.LengthM * 1.08f * ppm) + 12;
        var c = new Vector2(w / 2f, h / 2f);
        var g = Geo(t, 1);
        var s = new Sprite { Ppm = ppm, W = w, H = h };
        // drawn at three times the size and scaled down: smooth, anti-aliased edges (render textures have no MSAA)
        const int SS = 3;
        var cs = c * SS; float pps = ppm * SS;
        s.Mask = Supersampled(w, h, SS, () => Paint(g, v => cs + new Vector2(v.X, -v.Y) * pps, pps, Color.White));
        s.Paint = Supersampled(w, h, SS, () =>
        {
            var outline = new Color(58, 64, 74, 255);
            float o = MathF.Max(1.4f * SS, pps * 0.085f);
            for (int i = 0; i < 12; i++)
            {
                float a = i * MathF.PI / 6;
                var off = new Vector2(MathF.Cos(a), MathF.Sin(a)) * o;
                Paint(g, v => cs + off + new Vector2(v.X, -v.Y) * pps, pps, outline);
            }
            Paint(g, v => cs + new Vector2(v.X, -v.Y) * pps, pps, null);
        });
        return s;
    }

    /// <summary>Renders at <paramref name="ss"/>× the size, then copies it down with mipmapped filtering.</summary>
    static RenderTexture2D Supersampled(int w, int h, int ss, Action draw)
    {
        var big = Raylib.LoadRenderTexture(w * ss, h * ss);
        Raylib.BeginTextureMode(big);
        Raylib.ClearBackground(new Color(0, 0, 0, 0));
        draw();
        Raylib.EndTextureMode();
        var bt = big.Texture; Raylib.GenTextureMipmaps(ref bt); Raylib.SetTextureFilter(bt, TextureFilter.Trilinear);

        var rt = Raylib.LoadRenderTexture(w, h);
        Raylib.BeginTextureMode(rt);
        Raylib.ClearBackground(new Color(0, 0, 0, 0));
        // copy colour and alpha as they are (normal blending would square the alpha at the edges)
        Rlgl.SetBlendFactors(1, 0, 0x8006);   // GL_ONE, GL_ZERO, GL_FUNC_ADD
        Raylib.BeginBlendMode(BlendMode.Custom);
        Raylib.DrawTexturePro(bt, new Rectangle(0, 0, w * ss, -h * ss), new Rectangle(0, 0, w, h), Vector2.Zero, 0, Color.White);
        Raylib.EndBlendMode();
        Raylib.EndTextureMode();
        Raylib.UnloadRenderTexture(big);

        // smooth at every zoom: mipmaps with trilinear filtering
        var t = rt.Texture; Raylib.GenTextureMipmaps(ref t); Raylib.SetTextureFilter(t, TextureFilter.Trilinear); rt.Texture = t;
        return rt;
    }

    static readonly Color Body = new(240, 242, 246, 255), BodyEdge = new(196, 202, 212, 255), BodyTop = new(252, 252, 254, 255);
    static readonly Color Wing = new(204, 209, 217, 255), Flap = new(178, 184, 195, 255), WingLE = new(226, 230, 236, 255);
    static readonly Color Nacelle = new(168, 173, 182, 255), NacelleTop = new(198, 202, 210, 255), Intake = new(38, 42, 50, 255), Exhaust = new(96, 100, 108, 255);
    static readonly Color Glass = new(36, 46, 66, 255), FinCol = new(214, 219, 227, 255);

    /// <summary>Draws the aircraft in local metres; with <paramref name="solid"/> everything in one colour (outline, mask).</summary>
    static void Paint(Shape g, Func<Vector2, Vector2> m, float ppm, Color? solid)
    {
        Color C(Color c) => solid ?? c;
        float L = g.L, hw = g.Hw;

        // wings: one rounded outline per side (soft tip and kink); the flaps show as the darker rear part
        float xr = hw * 0.6f;
        List<Vector2> WingOutline(int s, float chordShare) => Rounded(new List<Vector2>
        {
            new(s * xr, g.LE(hw) + g.CR * 0.05f), new(s * g.Xk, g.LE(g.Xk)), new(s * g.Semi, g.LE(g.Semi)),
            new(s * g.Semi, g.LE(g.Semi) - g.CT * chordShare), new(s * g.Xk, g.LE(g.Xk) - g.CK * chordShare), new(s * xr, g.LE(hw) - g.CR * chordShare),
        }, new[] { 0f, g.CR * 0.5f, g.CT * 0.45f, g.CT * 0.3f, g.CR * 0.35f, 0f });
        foreach (int s in new[] { -1, 1 })
        {
            var full = WingOutline(s, 1);
            Fan(m, Centroid(full), full, C(Flap));
            if (solid != null) continue;
            var front = WingOutline(s, 0.76f);
            Fan(m, Centroid(front), front, Wing);
            // a softly lighter leading edge
            var le = WingOutline(s, 0.22f);
            Fan(m, Centroid(le), le, Ui.Lerp(Wing, WingLE, 0.7f));
            // flap track fairings along the trailing edge (jets)
            if (!g.Prop && !g.Small)
                foreach (float f in new[] { 0.22f, 0.45f, 0.68f })
                {
                    float x = hw + f * (g.Semi - hw);
                    float chord = x < g.Xk ? g.CR + (g.CK - g.CR) * (x - hw) / MathF.Max(0.01f, g.Xk - hw) : g.CK + (g.CT - g.CK) * (x - g.Xk) / MathF.Max(0.01f, g.Semi - g.Xk);
                    float te = g.LE(x) - chord;
                    var fc = new Vector2(s * x, te + chord * 0.05f);
                    Fan(m, fc, Capsule(fc, chord * 0.42f, chord * 0.045f), Flap with { R = 160, G = 166, B = 177 });
                }
        }
        // wing-body fairing: the bulge where the wings meet the fuselage
        {
            var fc = new Vector2(0, g.LE(hw) - g.CR * 0.45f);
            Fan(m, fc, Ellipse(fc, hw * 1.22f, g.CR * 0.62f, 20), C(Ui.Lerp(BodyEdge, Wing, 0.5f)));
        }

        // tailplane: rounded tips
        float hsY = g.Mount == EngineMount.Rear ? -L * 0.40f : g.Prop ? -L * 0.37f : -L * 0.35f;
        float hsSemi = g.S * (g.Prop ? 0.14f : 0.17f), hsC = L * (g.Small ? 0.13f : 0.105f), hsTan = MathF.Tan((g.Prop ? 6 : 33) * MathF.PI / 180);
        foreach (int s in new[] { -1, 1 })
        {
            float tipLE = hsY - (hsSemi - hw * 0.5f) * hsTan;
            List<Vector2> Stab(float share) => Rounded(new List<Vector2>
            {
                new(s * hw * 0.4f, hsY), new(s * hsSemi, tipLE), new(s * hsSemi, tipLE - hsC * 0.42f * share), new(s * hw * 0.4f, hsY - hsC * share),
            }, new[] { 0f, hsC * 0.22f, hsC * 0.15f, 0f });
            var st = Stab(1);
            Fan(m, Centroid(st), st, C(Flap));
            if (solid == null) { var sf = Stab(0.72f); Fan(m, Centroid(sf), sf, Wing); }
        }

        // engines under the wings (before the fuselage: pylons vanish under it)
        float nr = L * (g.Prop ? 0.028f : 0.029f), nl = L * (g.Prop ? 0.30f : 0.14f);
        if (g.Mount is EngineMount.Wing or EngineMount.WingAndTail)
        {
            float[] at = g.Engines == 4 ? new[] { 0.36f, 0.64f } : new[] { 0.34f };
            foreach (float f in at)
                foreach (int s in new[] { -1, 1 })
                {
                    float x = s * (hw + f * (g.Semi - hw));
                    Engine(m, new Vector2(x, g.LE(MathF.Abs(x)) + nl * 0.30f), nl, nr, solid);
                }
        }
        if (g.Mount == EngineMount.WingProp)
            foreach (int s in new[] { -1, 1 })
            {
                float x = s * (hw + 0.30f * (g.Semi - hw));
                Engine(m, new Vector2(x, g.YR - g.CR * 0.35f), nl, nr * 1.15f, solid, prop: true);
            }

        // fuselage: edge colour, then lighter towards the top – reads like a cylinder
        var fus = Fuselage(g);
        Fan(m, Vector2.Zero, fus, C(BodyEdge));
        if (solid == null)
        {
            // five bands from the edge to the top: a smooth cylinder
            float[] wx = { 0.88f, 0.74f, 0.58f, 0.40f, 0.22f };
            for (int i = 0; i < wx.Length; i++)
            {
                var col = Ui.Lerp(BodyEdge, BodyTop, (i + 1) / (float)wx.Length);
                float f = wx[i], fy = 1 - (1 - f) * 0.02f;
                Fan(m, Vector2.Zero, fus.Select(p => new Vector2(p.X * f, p.Y * fy)).ToList(), col);
            }
        }

        // rear engines
        if (g.Mount == EngineMount.Rear)
        {
            float rl = L * (g.Small ? 0.17f : 0.13f), rr = L * (g.Small ? 0.045f : 0.034f);
            foreach (int s in new[] { -1, 1 }) Engine(m, new Vector2(s * (hw * 0.85f + rr * 1.15f), -L * 0.29f), rl, rr, solid);
        }
        // fin: a narrow ridge along the tail
        var fin = new List<Vector2> { new(0, -L * 0.25f), new(hw * 0.2f, -L * 0.30f), new(hw * 0.14f, -L * 0.50f), new(-hw * 0.14f, -L * 0.50f), new(-hw * 0.2f, -L * 0.30f) };
        Fan(m, new Vector2(0, -L * 0.38f), fin, C(FinCol));
        if (solid == null) Raylib.DrawLineEx(m(new Vector2(0, -L * 0.27f)), m(new Vector2(0, -L * 0.495f)), MathF.Max(1, ppm * 0.12f), BodyEdge);
        // centre engine (MD-11 in the fin, Falcon 7X / 900 on top of the tail)
        if ((g.Mount == EngineMount.Rear && g.Engines == 3) || g.Mount == EngineMount.WingAndTail)
            Engine(m, new Vector2(0, g.Mount == EngineMount.WingAndTail ? -L * 0.40f : -L * 0.31f), L * 0.12f, L * 0.03f, solid);

        if (solid != null) return;
        // windscreen: two dark panes behind the nose
        float ny = L / 2;
        Quad(m(new Vector2(-hw * 0.66f, ny - hw * 0.70f)), m(new Vector2(-hw * 0.05f, ny - hw * 0.62f)), m(new Vector2(-hw * 0.05f, ny - hw * 1.02f)), m(new Vector2(-hw * 0.82f, ny - hw * 1.10f)), Glass);
        Quad(m(new Vector2(hw * 0.05f, ny - hw * 0.62f)), m(new Vector2(hw * 0.66f, ny - hw * 0.70f)), m(new Vector2(hw * 0.82f, ny - hw * 1.10f)), m(new Vector2(hw * 0.05f, ny - hw * 1.02f)), Glass);
        Raylib.DrawLineEx(m(new Vector2(-hw * 0.5f, ny - hw * 0.35f)), m(new Vector2(hw * 0.5f, ny - hw * 0.35f)), MathF.Max(1, ppm * 0.08f), BodyEdge);
    }

    /// <summary>Fuselage outline: elliptic nose, straight cabin, tail cone.</summary>
    static List<Vector2> Fuselage(Shape g)
    {
        float L = g.L, hw = g.Hw, nose = L / 2, noseLen = hw * (g.Small ? 2.0f : 3.4f), tail0 = -L * 0.18f, tailEnd = -L / 2;
        var right = new List<Vector2>();
        for (int i = 0; i <= 8; i++)
        {
            float a = MathF.PI / 2 * i / 8;   // 0 = tip
            right.Add(new Vector2(hw * MathF.Sin(a), nose - noseLen * (1 - MathF.Cos(a))));
        }
        for (int i = 1; i <= 8; i++)
        {
            float u = i / 8f;
            float x = hw * (1 - 0.78f * u * u * (1.2f - 0.2f * u));
            right.Add(new Vector2(x, tail0 + (tailEnd - tail0) * u));
        }
        var all = new List<Vector2>(right);
        for (int i = right.Count - 1; i >= 0; i--) all.Add(new Vector2(-right[i].X, right[i].Y));
        return all;
    }

    /// <summary>Nacelle: grey tube, lighter on top, dark intake in front, exhaust behind (props: spinner instead).</summary>
    static void Engine(Func<Vector2, Vector2> m, Vector2 c, float len, float r, Color? solid, bool prop = false)
    {
        Fan(m, c, Capsule(c, len, r), solid ?? Nacelle);
        if (solid != null) return;
        Fan(m, c, Capsule(c + new Vector2(0, len * 0.02f), len * 0.9f, r * 0.45f), NacelleTop);
        float front = c.Y + len / 2;
        if (prop)
        {
            var sp = new Vector2(c.X, front - r * 0.4f);
            Fan(m, sp, Capsule(sp, r * 1.2f, r * 0.55f), Exhaust);   // spinner
            return;
        }
        Quad(m(new Vector2(c.X - r * 0.82f, front - r * 0.12f)), m(new Vector2(c.X + r * 0.82f, front - r * 0.12f)),
             m(new Vector2(c.X + r * 0.82f, front - r * 0.42f)), m(new Vector2(c.X - r * 0.82f, front - r * 0.42f)), Intake);
        float back = c.Y - len / 2;
        Quad(m(new Vector2(c.X - r * 0.55f, back + r * 0.5f)), m(new Vector2(c.X + r * 0.55f, back + r * 0.5f)),
             m(new Vector2(c.X + r * 0.35f, back)), m(new Vector2(c.X - r * 0.35f, back)), Exhaust);
    }

    static List<Vector2> Capsule(Vector2 c, float len, float r)
    {
        var pts = new List<Vector2>();
        float half = MathF.Max(0, len / 2 - r);
        for (int i = 0; i <= 12; i++) { float a = MathF.PI * i / 12; pts.Add(c + new Vector2(r * MathF.Cos(a), half + r * 0.55f * MathF.Sin(a))); }
        for (int i = 0; i <= 12; i++) { float a = MathF.PI + MathF.PI * i / 12; pts.Add(c + new Vector2(r * MathF.Cos(a), -half + r * 0.85f * MathF.Sin(a))); }
        return pts;
    }

    static List<Vector2> Ellipse(Vector2 c, float rx, float ry, int n)
    {
        var pts = new List<Vector2>();
        for (int i = 0; i < n; i++) { float a = MathF.PI * 2 * i / n; pts.Add(c + new Vector2(rx * MathF.Cos(a), ry * MathF.Sin(a))); }
        return pts;
    }

    /// <summary>Convex outline with rounded corners: each corner with a radius &gt; 0 becomes a soft curve.</summary>
    static List<Vector2> Rounded(List<Vector2> p, float[] radius)
    {
        var res = new List<Vector2>();
        for (int i = 0; i < p.Count; i++)
        {
            float r = radius[i];
            var p0 = p[(i + p.Count - 1) % p.Count]; var p1 = p[i]; var p2 = p[(i + 1) % p.Count];
            float l1 = Vector2.Distance(p0, p1), l2 = Vector2.Distance(p2, p1);
            if (r <= 0 || l1 < 1e-3f || l2 < 1e-3f) { res.Add(p1); continue; }
            var a = p1 + (p0 - p1) / l1 * MathF.Min(r, l1 * 0.45f);
            var b = p1 + (p2 - p1) / l2 * MathF.Min(r, l2 * 0.45f);
            for (int k = 0; k <= 6; k++)
            {
                float t = k / 6f;
                res.Add((1 - t) * (1 - t) * a + 2 * (1 - t) * t * p1 + t * t * b);   // quadratic Bézier through the corner
            }
        }
        return res;
    }

    static Vector2 Centroid(List<Vector2> p)
    {
        var s = Vector2.Zero;
        foreach (var v in p) s += v;
        return s / p.Count;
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
}
