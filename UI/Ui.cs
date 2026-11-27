using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>Small immediate-mode GUI on top of raylib.</summary>
public static class Ui
{
    static readonly Dictionary<(int, bool), Font> _fonts = new();
    static int[]? _codepoints;
    static string? _sans, _mono;

    /// <summary>"0.2.0 (e3d8205)" – version from the csproj, plus the git commit when the SDK embedded it.</summary>
    public static readonly string Version = BuildVersion();

    static string BuildVersion()
    {
        var asm = typeof(Ui).Assembly;
        string info = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion
            ?? asm.GetName().Version?.ToString(3) ?? "?";
        int plus = info.IndexOf('+');
        if (plus < 0) return info;
        string sha = info[(plus + 1)..];
        return $"{info[..plus]} ({sha[..Math.Min(7, sha.Length)]})";
    }

    public static readonly Color Bg = new(18, 22, 28, 255);
    public static readonly Color Panel = new(26, 31, 39, 255);
    public static readonly Color PanelHi = new(36, 43, 54, 255);
    public static readonly Color Border = new(55, 64, 78, 255);
    public static readonly Color Text1 = new(225, 230, 238, 255);
    public static readonly Color Text2 = new(150, 160, 175, 255);
    public static readonly Color Accent = new(80, 170, 255, 255);
    public static readonly Color Good = new(110, 220, 140, 255);
    public static readonly Color Warn = new(255, 175, 60, 255);
    public static readonly Color Bad = new(255, 90, 80, 255);
    public static readonly Color Yellow = new(255, 220, 70, 255);

    public static bool MouseBlocked;      // true when the pointer is over a panel
    public static bool ClickConsumed;

    public static void Init()
    {
        string fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        foreach (var f in new[] { "segoeui.ttf", "arial.ttf" })
            if (File.Exists(Path.Combine(fonts, f))) { _sans = Path.Combine(fonts, f); break; }
        foreach (var f in new[] { "consola.ttf", "cour.ttf" })
            if (File.Exists(Path.Combine(fonts, f))) { _mono = Path.Combine(fonts, f); break; }
        var cps = new List<int>();
        for (int i = 32; i < 256; i++) cps.Add(i);
        cps.AddRange(new[] { 0x2013, 0x2014, 0x2026, 0x2212, 0x2192, 0x2190, 0x2191, 0x2193, 0x2022, 0x20AC, 0x25B2, 0x25BC, 0x201C, 0x201D, 0x201E, 0x2018, 0x2019 });
        _codepoints = cps.ToArray();
    }

    public static Font F(int size, bool mono = false)
    {
        if (_fonts.TryGetValue((size, mono), out var f)) return f;
        string? path = mono ? _mono ?? _sans : _sans;
        if (path == null) f = Raylib.GetFontDefault();
        else
        {
            f = Raylib.LoadFontEx(path, size, _codepoints!, _codepoints!.Length);
            Raylib.SetTextureFilter(f.Texture, TextureFilter.Bilinear);
        }
        _fonts[(size, mono)] = f;
        return f;
    }

    public static void Text(string s, float x, float y, int size, Color c, bool mono = false) =>
        Raylib.DrawTextEx(F(size, mono), s, new Vector2(MathF.Round(x), MathF.Round(y)), size, 0, c);

    public static Vector2 Measure(string s, int size, bool mono = false) => Raylib.MeasureTextEx(F(size, mono), s, size, 0);

    public static void TextCentered(string s, Rectangle r, int size, Color c, bool mono = false)
    {
        var m = Measure(s, size, mono);
        Text(s, r.X + (r.Width - m.X) / 2, r.Y + (r.Height - m.Y) / 2, size, c, mono);
    }

    public static string Fit(string s, float width, int size)
    {
        if (Measure(s, size).X <= width) return s;
        while (s.Length > 1 && Measure(s + "…", size).X > width) s = s[..^1];
        return s + "…";
    }

    public static bool MouseIn(Rectangle r) => Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), r);

    public static void PanelRect(Rectangle r, Color? c = null)
    {
        Raylib.DrawRectangleRec(r, c ?? Panel);
        Raylib.DrawRectangleLinesEx(r, 1, Border);
        if (MouseIn(r)) MouseBlocked = true;
    }

    public static bool Button(Rectangle r, string label, bool primary = false, bool danger = false, bool enabled = true, int size = 15, string? key = null, bool active = false)
    {
        bool hover = enabled && MouseIn(r);
        Color bg = !enabled ? new Color(30, 34, 40, 255)
            : active ? new Color(40, 90, 150, 255)
            : primary ? (hover ? new Color(50, 120, 200, 255) : new Color(36, 96, 170, 255))
            : danger ? (hover ? new Color(150, 50, 45, 255) : new Color(110, 38, 36, 255))
            : hover ? new Color(52, 60, 74, 255) : new Color(40, 46, 57, 255);
        Raylib.DrawRectangleRounded(r, 0.18f, 6, bg);
        if (hover) Raylib.DrawRectangleRoundedLinesEx(r, 0.18f, 6, 1, new Color(120, 140, 170, 255));
        var col = enabled ? Text1 : Text2;
        if (key != null && key.Length > 0)
        {
            var kr = new Rectangle(r.X + 6, r.Y + (r.Height - 18) / 2, 20, 18);
            Raylib.DrawRectangleRounded(kr, 0.3f, 4, new Color(0, 0, 0, 90));
            TextCentered(key, kr, 12, Text2, true);
            Text(Fit(label, r.Width - 36, size), r.X + 32, r.Y + (r.Height - Measure(label, size).Y) / 2, size, col);
        }
        else TextCentered(Fit(label, r.Width - 10, size), r, size, col);
        if (hover) MouseBlocked = true;
        if (hover && Raylib.IsMouseButtonPressed(MouseButton.Left) && !ClickConsumed)
        {
            ClickConsumed = true;
            return true;
        }
        return false;
    }

    public static Color Alpha(Color c, float a) => new(c.R, c.G, c.B, (byte)Math.Clamp(a * 255, 0, 255));
    public static Color Lerp(Color a, Color b, float t) => new(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));
}
