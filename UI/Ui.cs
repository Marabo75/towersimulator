using System.Numerics;
using Raylib_cs;

namespace TowerSim;

public enum FontKind { Sans, Semi, Mono, MonoBold, Display }

/// <summary>Small immediate-mode GUI on top of raylib, with one shared visual theme.</summary>
public static class Ui
{
    static readonly Dictionary<(int, FontKind), Font> _fonts = new();
    static int[]? _codepoints;
    static readonly Dictionary<FontKind, string?> _paths = new();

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

    // ---- theme
    public static readonly Color Bg = new(10, 13, 18, 255);
    public static readonly Color Panel = new(17, 21, 28, 255);
    public static readonly Color PanelHi = new(25, 30, 39, 255);
    public static readonly Color Surface = new(32, 38, 49, 255);
    public static readonly Color SurfaceHi = new(42, 49, 62, 255);
    public static readonly Color Border = new(40, 47, 60, 255);
    public static readonly Color BorderHi = new(70, 82, 102, 255);
    public static readonly Color Text1 = new(230, 235, 242, 255);
    public static readonly Color Text2 = new(140, 151, 168, 255);
    public static readonly Color Text3 = new(92, 102, 118, 255);
    public static readonly Color Accent = new(77, 163, 255, 255);    // arrivals, links
    public static readonly Color Good = new(64, 205, 135, 255);      // departures, ok
    public static readonly Color Warn = new(255, 172, 46, 255);      // requests
    public static readonly Color Bad = new(255, 82, 82, 255);
    public static readonly Color Yellow = new(255, 212, 40, 255);    // selection, designators
    public static readonly Color Cyan = new(60, 222, 240, 255);      // cleared route
    public static readonly Color Magenta = new(240, 100, 220, 255);  // route preview

    public static bool MouseBlocked;      // true when the pointer is over a panel
    public static bool ClickConsumed;
    static string? _tip; static Vector2 _tipAt;

    public static void Init()
    {
        var files = SystemFonts();
        string? Find(params string[] names) => names.Select(n => files.GetValueOrDefault(n)).FirstOrDefault(p => p != null);
        // Windows, then macOS (Supplemental), then the usual Linux families
        _paths[FontKind.Sans] = Find("segoeui.ttf", "arial.ttf", "NotoSans-Regular.ttf", "DejaVuSans.ttf", "LiberationSans-Regular.ttf", "Ubuntu-R.ttf");
        _paths[FontKind.Semi] = Find("seguisb.ttf", "segoeuib.ttf", "arialbd.ttf", "Arial Bold.ttf", "NotoSans-SemiBold.ttf", "NotoSans-Bold.ttf",
                                     "DejaVuSans-Bold.ttf", "LiberationSans-Bold.ttf", "Ubuntu-B.ttf") ?? _paths[FontKind.Sans];
        _paths[FontKind.Mono] = Find("consola.ttf", "cour.ttf", "Courier New.ttf", "DejaVuSansMono.ttf", "LiberationMono-Regular.ttf",
                                     "NotoSansMono-Regular.ttf", "UbuntuMono-R.ttf") ?? _paths[FontKind.Sans];
        _paths[FontKind.MonoBold] = Find("consolab.ttf", "courbd.ttf", "Courier New Bold.ttf", "DejaVuSansMono-Bold.ttf", "LiberationMono-Bold.ttf",
                                         "NotoSansMono-Bold.ttf", "UbuntuMono-B.ttf") ?? _paths[FontKind.Mono];
        _paths[FontKind.Display] = Find("bahnschrift.ttf", "DejaVuSansCondensed-Bold.ttf") ?? _paths[FontKind.Semi];
        var cps = new List<int>();
        for (int i = 32; i < 256; i++) cps.Add(i);
        cps.AddRange(new[] { 0x2013, 0x2014, 0x2026, 0x2212, 0x2192, 0x2190, 0x2191, 0x2193, 0x2022, 0x20AC, 0x25B2, 0x25BC, 0x25B6, 0x201C, 0x201D, 0x201E, 0x2018, 0x2019, 0x2009, 0x21C4, 0x2194 });
        _codepoints = cps.ToArray();
    }

    /// <summary>The TrueType files in the system's font folders, by file name (case-insensitive; the first one found wins).</summary>
    static Dictionary<string, string> SystemFonts()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirs = new List<string> { Environment.GetFolderPath(Environment.SpecialFolder.Fonts) };
        if (OperatingSystem.IsMacOS())
            dirs.AddRange(new[] { "/System/Library/Fonts/Supplemental", "/System/Library/Fonts", "/Library/Fonts", Path.Combine(home, "Library/Fonts") });
        else if (!OperatingSystem.IsWindows())
            dirs.AddRange(new[] { "/usr/share/fonts", "/usr/local/share/fonts", Path.Combine(home, ".local/share/fonts"), Path.Combine(home, ".fonts") });
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var opt = new EnumerationOptions { RecurseSubdirectories = !OperatingSystem.IsWindows(), IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive };
        foreach (var d in dirs)
        {
            if (string.IsNullOrEmpty(d) || !Directory.Exists(d)) continue;
            try { foreach (var f in Directory.EnumerateFiles(d, "*.ttf", opt)) map.TryAdd(Path.GetFileName(f), f); }
            catch { }
        }
        return map;
    }

    public static Font F(int size, FontKind k)
    {
        if (_fonts.TryGetValue((size, k), out var f)) return f;
        string? path = _paths.GetValueOrDefault(k);
        if (path == null) f = Raylib.GetFontDefault();
        else
        {
            f = Raylib.LoadFontEx(path, size, _codepoints!, _codepoints!.Length);
            Raylib.SetTextureFilter(f.Texture, TextureFilter.Bilinear);
        }
        _fonts[(size, k)] = f;
        return f;
    }
    public static Font F(int size, bool mono = false) => F(size, mono ? FontKind.Mono : FontKind.Sans);

    public static void Text(string s, float x, float y, int size, Color c, bool mono = false) => Text(s, x, y, size, c, mono ? FontKind.Mono : FontKind.Sans);
    public static void Text(string s, float x, float y, int size, Color c, FontKind k, float spacing = 0) =>
        Raylib.DrawTextEx(F(size, k), s, new Vector2(MathF.Round(x), MathF.Round(y)), size, spacing, c);

    public static Vector2 Measure(string s, int size, bool mono = false) => Measure(s, size, mono ? FontKind.Mono : FontKind.Sans);
    public static Vector2 Measure(string s, int size, FontKind k, float spacing = 0) => Raylib.MeasureTextEx(F(size, k), s, size, spacing);

    public static void TextCentered(string s, Rectangle r, int size, Color c, bool mono = false) => TextCentered(s, r, size, c, mono ? FontKind.Mono : FontKind.Sans);
    public static void TextCentered(string s, Rectangle r, int size, Color c, FontKind k)
    {
        var m = Measure(s, size, k);
        Text(s, r.X + (r.Width - m.X) / 2, r.Y + (r.Height - m.Y) / 2, size, c, k);
    }

    /// <summary>Right-aligned text ending at x.</summary>
    public static void TextRight(string s, float x, float y, int size, Color c, FontKind k = FontKind.Sans) => Text(s, x - Measure(s, size, k).X, y, size, c, k);

    public static string Fit(string s, float width, int size, FontKind k = FontKind.Sans)
    {
        if (Measure(s, size, k).X <= width) return s;
        while (s.Length > 1 && Measure(s + "…", size, k).X > width) s = s[..^1];
        return s + "…";
    }

    /// <summary>Small upper-case section caption with letter spacing.</summary>
    public static void Caption(string s, float x, float y, Color? c = null) => Text(s.ToUpperInvariant(), x, y, 11, c ?? Text3, FontKind.Semi, 1.2f);

    public static bool MouseIn(Rectangle r) => Raylib.CheckCollisionPointRec(Raylib.GetMousePosition(), r);

    // ---- shapes
    public static void Round(Rectangle r, float radius, Color c)
    {
        float m = MathF.Min(r.Width, r.Height);
        if (m <= 0) return;
        Raylib.DrawRectangleRounded(r, MathF.Min(1, 2 * radius / m), 8, c);
    }
    public static void RoundLines(Rectangle r, float radius, float thick, Color c)
    {
        float m = MathF.Min(r.Width, r.Height);
        if (m <= 0) return;
        Raylib.DrawRectangleRoundedLinesEx(r, MathF.Min(1, 2 * radius / m), 8, thick, c);
    }
    public static Rectangle Inflate(Rectangle r, float d) => new(r.X - d, r.Y - d, r.Width + 2 * d, r.Height + 2 * d);

    /// <summary>Soft drop shadow under a floating card.</summary>
    public static void Shadow(Rectangle r, float radius = 8, int layers = 4)
    {
        for (int i = layers; i >= 1; i--)
            Round(new Rectangle(r.X - i, r.Y - i + 3, r.Width + 2 * i, r.Height + 2 * i), radius + i, new Color(0, 0, 0, 16));
    }

    public static void PanelRect(Rectangle r, Color? c = null)
    {
        Raylib.DrawRectangleRec(r, c ?? Panel);
        Raylib.DrawRectangleLinesEx(r, 1, Border);
        if (MouseIn(r)) MouseBlocked = true;
    }

    /// <summary>Rounded card with a hairline border.</summary>
    public static void Card(Rectangle r, Color? fill = null, Color? border = null, float radius = 8)
    {
        Round(r, radius, fill ?? PanelHi);
        RoundLines(r, radius, 1, border ?? Border);
        if (MouseIn(r)) MouseBlocked = true;
    }

    public static void HLine(float x1, float x2, float y, Color? c = null) => Raylib.DrawLineEx(new Vector2(x1, y + 0.5f), new Vector2(x2, y + 0.5f), 1, c ?? Border);

    /// <summary>Pill-shaped label; returns its width.</summary>
    public static float Badge(string s, float x, float y, Color fg, Color? bg = null, int size = 11, float h = 18, FontKind k = FontKind.Semi)
    {
        var m = Measure(s, size, k);
        var r = new Rectangle(x, y, m.X + 12, h);
        Round(r, h / 2, bg ?? Alpha(fg, 0.16f));
        Text(s, x + 6, y + (h - m.Y) / 2, size, fg, k);
        return r.Width;
    }

    /// <summary>Keyboard key cap.</summary>
    public static void KeyCap(string key, Rectangle r, bool hover = false)
    {
        Round(r, 4, new Color(0, 0, 0, hover ? 110 : 80));
        RoundLines(r, 4, 1, new Color(255, 255, 255, 28));
        TextCentered(key, r, 11, hover ? Text1 : Text2, FontKind.MonoBold);
    }

    public static bool Button(Rectangle r, string label, bool primary = false, bool danger = false, bool enabled = true, int size = 14, string? key = null, bool active = false, string? tip = null)
    {
        bool hover = enabled && MouseIn(r);
        bool press = hover && Raylib.IsMouseButtonDown(MouseButton.Left);
        Color bg = !enabled ? new Color(24, 28, 35, 255)
            : active ? new Color(30, 74, 128, 255)
            : primary ? (hover ? new Color(52, 132, 230, 255) : new Color(38, 110, 205, 255))
            : danger ? (hover ? new Color(160, 52, 50, 255) : new Color(118, 40, 40, 255))
            : hover ? SurfaceHi : Surface;
        if (press) bg = Lerp(bg, Color.Black, 0.18f);
        Round(r, 6, bg);
        if (active) RoundLines(r, 6, 1, Alpha(Accent, 0.8f));
        else if (hover) RoundLines(r, 6, 1, BorderHi);
        else if (primary) RoundLines(r, 6, 1, new Color(90, 160, 255, 120));
        var col = enabled ? (primary || active || danger ? Color.White : Text1) : Text3;
        var k = primary ? FontKind.Semi : FontKind.Sans;
        if (key != null && key.Length > 0)
        {
            float kw = MathF.Max(20, Measure(key, 11, FontKind.MonoBold).X + 10);
            var kr = new Rectangle(r.X + 7, r.Y + (r.Height - 20) / 2, kw, 20);
            KeyCap(key, kr, hover);
            string l = Fit(label, r.Width - kw - 22, size, k);
            Text(l, kr.X + kw + 9, r.Y + (r.Height - Measure(l, size, k).Y) / 2, size, col, k);
        }
        else TextCentered(Fit(label, r.Width - 12, size, k), r, size, col, k);
        if (hover) { MouseBlocked = true; if (tip != null) Tip(tip); }
        if (hover && Raylib.IsMouseButtonPressed(MouseButton.Left) && !ClickConsumed)
        {
            ClickConsumed = true;
            return true;
        }
        return false;
    }

    /// <summary>Segment of a segmented control (first/last get rounded outer corners from the caller's container).</summary>
    public static bool Segment(Rectangle r, string label, bool on, Color onColor, int size = 12, string? tip = null)
    {
        bool hover = MouseIn(r);
        Color bg = on ? Alpha(onColor, 0.22f) : hover ? SurfaceHi : Surface;
        Round(r, 5, bg);
        if (on) RoundLines(r, 5, 1, Alpha(onColor, 0.85f));
        TextCentered(label, r, size, on ? onColor : hover ? Text1 : Text2, FontKind.Semi);
        if (hover) { MouseBlocked = true; if (tip != null) Tip(tip); }
        if (hover && Raylib.IsMouseButtonPressed(MouseButton.Left) && !ClickConsumed) { ClickConsumed = true; return true; }
        return false;
    }

    /// <summary>Queue a tooltip for the current frame; drawn by <see cref="DrawTip"/>.</summary>
    public static void Tip(string s) { _tip = s; _tipAt = Raylib.GetMousePosition(); }

    public static void DrawTip()
    {
        if (_tip == null) return;
        var m = Measure(_tip, 13);
        float W = Raylib.GetScreenWidth(), H = Raylib.GetScreenHeight();
        var r = new Rectangle(_tipAt.X + 14, _tipAt.Y + 18, m.X + 16, m.Y + 10);
        if (r.X + r.Width > W - 4) r.X = W - 4 - r.Width;
        if (r.Y + r.Height > H - 4) r.Y = _tipAt.Y - r.Height - 6;
        Shadow(r, 6, 3);
        Round(r, 6, new Color(8, 10, 14, 245));
        RoundLines(r, 6, 1, BorderHi);
        Text(_tip, r.X + 8, r.Y + 5, 13, Text1);
        _tip = null;
    }

    public static Color Alpha(Color c, float a) => new(c.R, c.G, c.B, (byte)Math.Clamp(a * 255, 0, 255));
    public static Color Lerp(Color a, Color b, float t) => new(
        (byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t), (byte)(a.A + (b.A - a.A) * t));
    /// <summary>0..1 smooth pulse for attention cues (instead of hard blinking).</summary>
    public static float Pulse(float hz = 1.2f) => 0.5f + 0.5f * MathF.Sin((float)Raylib.GetTime() * hz * MathF.Tau);
}
