using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>
/// Night: the map darkens with the real sun elevation at the airport and the lighting comes on – runway edge and centre
/// line lights (yellow caution zone, red/white end sequence), green thresholds and red ends, approach lights with the
/// running "rabbit", green taxiway centre lines, warm floodlight on the aprons and lit terminals. Click the indicator in
/// the top bar to force day or night.
/// </summary>
public sealed partial class TowerScreen
{
    int _nightMode;     // 0 automatic, 1 day, 2 night
    float _dark = -1;   // 0 = day … 1 = night, eased

    float NightTarget => _nightMode switch
    {
        1 => 0,
        2 => 1,
        _ => Daylight.Darkness(_sim.Utc, _sim.Apt.Lat, _sim.Apt.Lon),
    };

    void UpdateNight(float dt)
    {
        float target = NightTarget;
        _dark = _dark < 0 ? target : _dark + (target - _dark) * MathF.Min(1, dt * 2.5f);
    }

    public void DebugNight(int mode) { _nightMode = mode; _dark = NightTarget; }

    string NightLabel => _dark > 0.75f ? "Nacht" : _dark > 0.15f ? "Dämmerung" : "Tag";

    void DrawNight()
    {
        if (_dark < 0.02f) return;
        Raylib.DrawRectangleRec(_map, new Color(3, 7, 18, (int)(190 * _dark)));
        float a = Math.Clamp((_dark - 0.12f) / 0.55f, 0, 1);   // the lights come on at dusk
        if (a <= 0.01f) return;

        // apron floodlights: warm pools of light, and lit terminals
        foreach (var p in L.Aprons)
        {
            if (p.Outer.Count < 3) continue;
            var c = Vector2.Zero; foreach (var v in p.Outer) c += v; c /= p.Outer.Count;
            float rad = 0; foreach (var v in p.Outer) rad = MathF.Max(rad, Vector2.Distance(v, c));
            float px = MathF.Min(rad * 0.8f, 600) * _scale;
            if (px < 4) continue;
            var sp = W2S(c);
            if (sp.X < _map.X - px || sp.X > _map.X + _map.Width + px || sp.Y < _map.Y - px || sp.Y > _map.Y + _map.Height + px) continue;
            Raylib.DrawCircleGradient(sp, px, new Color(255, 214, 150, (int)(46 * a)), new Color(255, 214, 150, 0));
        }
        foreach (var p in L.Buildings)
            for (int i = 0; i + 2 < p.Tris.Count; i += 3) Tri(p.Tris[i], p.Tris[i + 1], p.Tris[i + 2], new Color(255, 196, 120, (int)(30 * a)));

        // taxiway centre lines (green)
        foreach (var w in L.Ways)
        {
            if (w.Kind == EdgeKind.Stand) continue;
            if (_scale < 0.3f)
            {
                for (int i = 1; i < w.Pts.Length; i++)
                    Raylib.DrawLineEx(W2S(w.Pts[i - 1]), W2S(w.Pts[i]), 1.3f, new Color(60, 230, 120, (int)(80 * a)));
                continue;
            }
            float carry = 0;
            for (int i = 1; i < w.Pts.Length; i++)
            {
                var p0 = w.Pts[i - 1]; var d = w.Pts[i] - p0; float len = d.Length();
                if (len < 0.1f) continue;
                d /= len;
                for (float s = carry; s < len; s += 15) Lamp(p0 + d * s, new Color(70, 255, 130, 255), 0.35f, a);
                carry = (carry - len) % 15; if (carry < 0) carry += 15;
            }
        }

        foreach (var r in L.Runways) RunwayLights(r, a);
    }

    void RunwayLights(Runway r, float a)
    {
        var use = r.Ends.FirstOrDefault(e => e.Use != RunwayUse.Off);
        float k = use != null ? a : a * 0.35f;                 // closed / inactive runways dimmed
        var e = use ?? r.E1;                                    // lit for this direction
        var n = new Vector2(-e.Dir.Y, e.Dir.X);
        float len = r.Length, half = r.Width / 2 + 1.5f;
        var white = new Color(255, 250, 235, 255); var yellow = new Color(255, 205, 60, 255); var red = new Color(255, 50, 40, 255); var green = new Color(60, 255, 120, 255);
        // edge lights every 60 m, the last 600 m yellow
        for (float s = 0; s <= len; s += 60)
        {
            var c = len - s < 600 ? yellow : white;
            Lamp(e.Start + e.Dir * s + n * half, c, 0.5f, k);
            Lamp(e.Start + e.Dir * s - n * half, c, 0.5f, k);
        }
        // centre line every 30 m: white, then red/white from 900 m to go, red over the last 300 m
        if (_scale > 0.1f)
            for (float s = 30; s < len; s += 30)
            {
                float togo = len - s;
                var c = togo < 300 ? red : togo < 900 ? ((int)(s / 30) % 2 == 0 ? red : white) : white;
                Lamp(e.Start + e.Dir * s, c, 0.35f, k);
            }
        else Raylib.DrawLineEx(W2S(e.Start), W2S(e.Start + e.Dir * len), 1.2f, new Color(255, 250, 235, (int)(110 * k)));
        // threshold green, far end red
        for (float x = -half; x <= half; x += _scale > 0.3f ? 3 : 9)
        {
            Lamp(e.Threshold + n * x, green, 0.45f, k);
            Lamp(e.Start + e.Dir * (len - 2) + n * x, red, 0.45f, k);
        }
        // approach lights with the sequenced flasher for landing directions
        foreach (var end in r.Ends.Where(x => x.Arr))
        {
            var en = new Vector2(-end.Dir.Y, end.Dir.X);
            for (float s = 30; s <= 900; s += 30)
            {
                var p = end.Threshold - end.Dir * s;
                Lamp(p, white, 0.45f, a);
                if (MathF.Abs(s - 300) < 1)   // the cross bar
                    for (float x = -15; x <= 15; x += _scale > 0.3f ? 3.5f : 7.5f) Lamp(p + en * x, white, 0.4f, a);
            }
            float t = (float)(Raylib.GetTime() * 2 % 1);   // the "rabbit" runs to the threshold twice a second
            var rp = W2S(end.Threshold - end.Dir * (900 - 870 * t));
            Raylib.DrawCircleV(rp, 7, new Color(220, 235, 255, (int)(70 * a)));
            Raylib.DrawCircleV(rp, 2.6f, new Color(240, 248, 255, (int)(255 * a)));
        }
    }

    /// <summary>One light: a bright point with a soft glow (size in metres, at least about a pixel).</summary>
    void Lamp(Vector2 world, Color c, float size, float a)
    {
        var p = W2S(world);
        if (p.X < _map.X - 10 || p.Y < _map.Y - 10 || p.X > _map.X + _map.Width + 10 || p.Y > _map.Y + _map.Height + 10) return;
        float r = Math.Clamp(size * _scale, 0.9f, 3.2f);
        if (_scale > 0.12f) Raylib.DrawCircleV(p, r * 2.8f, new Color((int)c.R, (int)c.G, (int)c.B, (int)(34 * a)));
        Raylib.DrawCircleV(p, r, new Color((int)c.R, (int)c.G, (int)c.B, (int)(255 * a)));
    }
}
