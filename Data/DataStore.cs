using System.Net;
using System.Text;

namespace TowerSim;

/// <summary>Downloads data files once and keeps them in %LOCALAPPDATA%\TowerSim.</summary>
public static class DataStore
{
    public static readonly string Root =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TowerSim");

    public static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var h = new HttpClient(new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(240)
        };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("TowerSim/1.0 (desktop ATC simulator)");
        return h;
    }

    public static string PathFor(string fileName)
    {
        string p = Path.Combine(Root, fileName);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        return p;
    }

    public static async Task<string> GetCachedAsync(string url, string fileName, TimeSpan maxAge)
    {
        string path = PathFor(fileName);
        if (File.Exists(path) && DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < maxAge)
            return await File.ReadAllTextAsync(path, Encoding.UTF8);
        try
        {
            string text = await Http.GetStringAsync(url);
            await File.WriteAllTextAsync(path, text, Encoding.UTF8);
            return text;
        }
        catch when (File.Exists(path))
        {
            // offline: use the stale copy
            return await File.ReadAllTextAsync(path, Encoding.UTF8);
        }
    }
}

public static class Csv
{
    /// <summary>RFC-4180-ish parser (quoted fields, embedded commas / newlines).</summary>
    public static List<string[]> Parse(string text)
    {
        var rows = new List<string[]>(80000);
        var row = new List<string>(24);
        var sb = new StringBuilder();
        bool inQ = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (inQ)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                    else inQ = false;
                }
                else sb.Append(c);
            }
            else if (c == '"') inQ = true;
            else if (c == ',') { row.Add(sb.ToString()); sb.Clear(); }
            else if (c == '\n' || c == '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                row.Add(sb.ToString()); sb.Clear();
                rows.Add(row.ToArray()); row.Clear();
            }
            else sb.Append(c);
        }
        if (sb.Length > 0 || row.Count > 0) { row.Add(sb.ToString()); rows.Add(row.ToArray()); }
        return rows;
    }
}
