using System.Runtime.InteropServices;

namespace TowerSim;

/// <summary>
/// The Windows title bar in the colours of the program: dark caption, light text, a quiet border (Windows 11; on
/// Windows 10 at least the dark mode). Does nothing elsewhere or if the system refuses.
/// </summary>
public static class TitleBar
{
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("user32.dll")] static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string title);

    const int DarkMode = 20, BorderColor = 34, CaptionColor = 35, TextColor = 36;

    static int Rgb(int r, int g, int b) => r | (g << 8) | (b << 16);   // COLORREF 0x00BBGGRR

    /// <summary>Call right after the window was created (with its current title).</summary>
    public static void Apply(string title)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var hwnd = GetActiveWindow();
            if (hwnd == IntPtr.Zero) hwnd = FindWindow(null, title);
            if (hwnd == IntPtr.Zero) return;
            int on = 1;
            DwmSetWindowAttribute(hwnd, DarkMode, ref on, 4);
            int caption = Rgb(13, 16, 22), text = Rgb(226, 230, 236), border = Rgb(42, 47, 56);
            DwmSetWindowAttribute(hwnd, CaptionColor, ref caption, 4);
            DwmSetWindowAttribute(hwnd, TextColor, ref text, 4);
            DwmSetWindowAttribute(hwnd, BorderColor, ref border, 4);
        }
        catch { /* older Windows: keep the default title bar */ }
    }
}
