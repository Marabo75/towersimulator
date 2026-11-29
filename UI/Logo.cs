using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>The TowerSim logo – a control tower in a radar scope – drawn as vectors so it works at any size.</summary>
public static class Logo
{
    /// <summary>Badge of edge length <paramref name="s"/> centred on <paramref name="c"/>; <paramref name="sweep"/> turns the radar line (degrees).</summary>
    public static void Draw(Vector2 c, float s, float alpha = 1, float sweep = 35, bool background = true)
    {
        Color A(Color col, float a = 1) => Ui.Alpha(col, a * alpha * col.A / 255f);
        var yellow = Ui.Yellow;
        var blue = Ui.Accent;
        if (background)
        {
            var r = new Rectangle(c.X - s / 2, c.Y - s / 2, s, s);
            Ui.Round(r, s * 0.22f, A(new Color(14, 20, 30, 255)));
            Ui.RoundLines(r, s * 0.22f, MathF.Max(1, s / 64), A(yellow, 0.55f));
        }
        // radar scope: rings and a sweep with a fading trail, centred low so the tower stands in it
        var rc = c + new Vector2(0, s * 0.27f);
        float R = s * 0.40f;
        for (int i = 1; i <= 3; i++)
            Raylib.DrawRing(rc, R * i / 3 - MathF.Max(0.6f, s / 160), R * i / 3, 180, 360, 48, A(blue, 0.35f + 0.1f * i));
        for (int k = 0; k < 14; k++)
        {
            float a0 = sweep - k * 3;
            Raylib.DrawCircleSector(rc, R, 180 + a0 - 3, 180 + a0, 6, A(blue, 0.22f * (1 - k / 14f)));
        }
        var dir = new Vector2(MathF.Cos((180 + sweep) * MathF.PI / 180), MathF.Sin((180 + sweep) * MathF.PI / 180));
        Raylib.DrawLineEx(rc, rc + dir * R, MathF.Max(1, s / 48), A(blue, 0.9f));
        Raylib.DrawLineEx(rc - new Vector2(R, 0), rc + new Vector2(R, 0), MathF.Max(1, s / 64), A(blue, 0.5f));

        // tower: shaft, cab (wider at the top), glazing, roof and antenna
        float baseY = rc.Y, shaftW = s * 0.10f, shaftTop = c.Y + s * 0.03f;
        Raylib.DrawRectangleRec(new Rectangle(c.X - shaftW / 2, shaftTop, shaftW, baseY - shaftTop), A(yellow));
        Raylib.DrawTriangle(new Vector2(c.X - shaftW * 0.9f, baseY), new Vector2(c.X + shaftW * 0.9f, baseY), new Vector2(c.X, baseY - s * 0.12f), A(yellow));
        float cabB = shaftTop, cabT = cabB - s * 0.15f, wB = s * 0.24f, wT = s * 0.34f;
        Vector2 bl = new(c.X - wB / 2, cabB), br = new(c.X + wB / 2, cabB), tl = new(c.X - wT / 2, cabT), tr = new(c.X + wT / 2, cabT);
        Raylib.DrawTriangle(tl, bl, br, A(yellow)); Raylib.DrawTriangle(tl, br, tr, A(yellow));
        // glazing band
        float gT = cabT + s * 0.035f, gB = cabB - s * 0.04f;
        float wAt(float y) => wB + (wT - wB) * (cabB - y) / (cabB - cabT);
        var g1 = new Vector2(c.X - wAt(gT) / 2 + s * 0.03f, gT); var g2 = new Vector2(c.X + wAt(gT) / 2 - s * 0.03f, gT);
        var g3 = new Vector2(c.X + wAt(gB) / 2 - s * 0.03f, gB); var g4 = new Vector2(c.X - wAt(gB) / 2 + s * 0.03f, gB);
        var glass = A(new Color(14, 20, 30, 255));
        Raylib.DrawTriangle(g1, g4, g3, glass); Raylib.DrawTriangle(g1, g3, g2, glass);
        for (int i = 1; i < 4; i++)
        {
            float t = i / 4f;
            Raylib.DrawLineEx(Vector2.Lerp(g1, g2, t), Vector2.Lerp(g4, g3, t), MathF.Max(1, s / 90), A(yellow, 0.8f));
        }
        // roof and antenna
        Raylib.DrawRectangleRec(new Rectangle(c.X - wT * 0.42f, cabT - s * 0.03f, wT * 0.84f, s * 0.03f), A(yellow));
        Raylib.DrawLineEx(new Vector2(c.X, cabT - s * 0.03f), new Vector2(c.X, cabT - s * 0.12f), MathF.Max(1, s / 70), A(yellow));
        Raylib.DrawCircleV(new Vector2(c.X, cabT - s * 0.125f), MathF.Max(1, s / 50), A(Ui.Bad));
    }

    /// <summary>Wordmark "TOWERSIM" with the badge to its left; returns the total width.</summary>
    public static float Wordmark(float x, float y, int size, float alpha = 1)
    {
        float s = size * 1.25f;
        Draw(new Vector2(x + s / 2, y + size * 0.55f), s, alpha);
        Ui.Text("TOWER", x + s + size * 0.35f, y, size, Ui.Alpha(Ui.Text1, alpha), FontKind.Display);
        float tw = Ui.Measure("TOWER", size, FontKind.Display).X;
        Ui.Text("SIM", x + s + size * 0.35f + tw, y, size, Ui.Alpha(Ui.Yellow, alpha), FontKind.Display);
        return s + size * 0.35f + tw + Ui.Measure("SIM", size, FontKind.Display).X;
    }

    public static float WordmarkWidth(int size) => size * 1.25f + size * 0.35f + Ui.Measure("TOWER", size, FontKind.Display).X + Ui.Measure("SIM", size, FontKind.Display).X;

    /// <summary>Renders the badge into an image (for the window icon and the .ico file).</summary>
    public static Image Render(int px)
    {
        var rt = Raylib.LoadRenderTexture(px, px);
        Raylib.BeginTextureMode(rt);
        Raylib.ClearBackground(Color.Blank);
        Draw(new Vector2(px / 2f, px / 2f), px - 2);
        Raylib.EndTextureMode();
        var img = Raylib.LoadImageFromTexture(rt.Texture);
        Raylib.ImageFlipVertical(ref img);
        Raylib.UnloadRenderTexture(rt);
        return img;
    }

    /// <summary>Writes a Windows .ico with PNG-compressed images (supported since Vista).</summary>
    public static void WriteIco(string path, params int[] sizes)
    {
        var pngs = new List<byte[]>();
        foreach (int px in sizes)
        {
            var img = Render(px);
            string tmp = Path.Combine(Path.GetTempPath(), $"towersim-icon-{px}.png");
            Raylib.ExportImage(img, tmp);
            Raylib.UnloadImage(img);
            pngs.Add(File.ReadAllBytes(tmp));
            File.Delete(tmp);
        }
        using var w = new BinaryWriter(File.Create(path));
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }
}
