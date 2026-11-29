using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json;

namespace TowerSim;

/// <summary>
/// Checks GitHub for a newer release and installs it: downloads the release ZIP, unpacks it next to the temp folder and
/// lets a small script copy it over the program folder once the game has exited, then restarts the game.
/// Only the public GitHub API is contacted, with a generic user agent and no personal data.
/// </summary>
public static class Updater
{
    public const string Repo = "Marabo75/towersimulator";
    public const string ZipAsset = "TowerSim-win-x64.zip", SetupAsset = "TowerSim-Setup.exe";
    /// <summary>Installed with TowerSim-Setup.exe (Inno Setup uninstaller next to the exe): update by running the new setup silently.</summary>
    public static bool Installed => File.Exists(Path.Combine(AppContext.BaseDirectory, "unins000.exe"));
    static string AssetName => Installed ? SetupAsset : ZipAsset;

    public sealed record Release(Version Version, string Tag, string Name, string Notes, string? ZipUrl, long ZipSize, string PageUrl);

    public enum State { Idle, Checking, UpToDate, Available, Downloading, Ready, Failed }
    public static State Status { get; private set; } = State.Idle;
    public static Release? Latest { get; private set; }
    public static string Error { get; private set; } = "";
    public static float Progress { get; private set; }

    static readonly HttpClient Http = CreateClient();
    static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("TowerSim-Updater");
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    /// <summary>Version of the running build ("0.4.4 (abc1234)" -> 0.4.4).</summary>
    public static Version Current => Version.TryParse(Environment.GetEnvironmentVariable("TS_FAKE_VERSION") ?? Ui.Version.Split(' ')[0], out var v) ? v : new Version(0, 0);

    /// <summary>The program runs from a development build (bin\Debug or bin\Release): updating would overwrite the build output.</summary>
    public static bool DevBuild => AppContext.BaseDirectory.Replace('/', '\\').Contains("\\bin\\", StringComparison.OrdinalIgnoreCase);

    public static void CheckInBackground()
    {
        if (Status is State.Checking or State.Downloading) return;
        Status = State.Checking;
        Task.Run(async () =>
        {
            try
            {
                using var doc = JsonDocument.Parse(await Http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"));
                var r = doc.RootElement;
                string tag = r.GetProperty("tag_name").GetString() ?? "";
                if (!Version.TryParse(tag.TrimStart('v', 'V'), out var v)) { Status = State.UpToDate; return; }
                string? url = null; long size = 0;
                foreach (var a in r.GetProperty("assets").EnumerateArray())
                    if (a.GetProperty("name").GetString() == AssetName) { url = a.GetProperty("browser_download_url").GetString(); size = a.GetProperty("size").GetInt64(); }
                Latest = new Release(v, tag, r.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag,
                    r.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "", url, size, r.GetProperty("html_url").GetString() ?? "");
                Status = v > Current && url != null ? State.Available : State.UpToDate;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound) { Status = State.UpToDate; }
            catch (Exception ex) { Error = ex.Message; Status = State.Failed; }
        });
    }

    static string WorkDir => Path.Combine(Path.GetTempPath(), "TowerSim-update");

    /// <summary>Downloads and unpacks the release; afterwards <see cref="LaunchInstaller"/> finishes the job.</summary>
    public static void DownloadInBackground()
    {
        var rel = Latest;
        if (rel?.ZipUrl == null || Status == State.Downloading) return;
        Status = State.Downloading; Progress = 0;
        Task.Run(async () =>
        {
            try
            {
                Directory.CreateDirectory(WorkDir);
                string zip = Path.Combine(WorkDir, Installed ? $"TowerSim-Setup-{rel.Tag}.exe" : $"{rel.Tag}.zip");
                using (var resp = await Http.GetAsync(rel.ZipUrl, HttpCompletionOption.ResponseHeadersRead))
                {
                    resp.EnsureSuccessStatusCode();
                    long total = resp.Content.Headers.ContentLength ?? rel.ZipSize;
                    await using var src = await resp.Content.ReadAsStreamAsync();
                    await using var dst = File.Create(zip);
                    var buf = new byte[81920]; long done = 0; int n;
                    while ((n = await src.ReadAsync(buf)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n));
                        done += n;
                        if (total > 0) Progress = (float)done / total;
                    }
                }
                if (Installed) { _source = zip; Progress = 1; Status = State.Ready; return; }
                string dir = Path.Combine(WorkDir, rel.Tag);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                ZipFile.ExtractToDirectory(zip, dir);
                // the ZIP may contain the files directly or inside one folder
                var exe = Directory.GetFiles(dir, "TowerSim.exe", SearchOption.AllDirectories).FirstOrDefault()
                          ?? throw new InvalidDataException("TowerSim.exe fehlt im Update-Paket");
                _source = Path.GetDirectoryName(exe)!;
                Progress = 1;
                Status = State.Ready;
            }
            catch (Exception ex) { Error = ex.Message; Status = State.Failed; }
        });
    }

    static string? _source;

    /// <summary>Starts the copy script; the caller must exit the game right after.</summary>
    public static bool LaunchInstaller()
    {
        if (Status != State.Ready || _source == null) return false;
        string target = AppContext.BaseDirectory.TrimEnd('\\', '/');
        string exe = Path.Combine(target, "TowerSim.exe");
        int pid = Environment.ProcessId;
        string script = Path.Combine(WorkDir, "install.cmd");
        File.WriteAllText(script,
            "@echo off\r\n" +
            ":wait\r\n" +
            $"tasklist /FI \"PID eq {pid}\" | find \"{pid}\" >nul && (timeout /t 1 /nobreak >nul & goto wait)\r\n" +
            (Installed
                ? $"\"{_source}\" /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /CURRENTUSER\r\n"   // Inno Setup replaces the files and keeps the shortcuts
                : $"robocopy \"{_source}\" \"{target}\" /E /R:3 /W:1 /NFL /NDL /NJH /NJS /NP >nul\r\n") +
            $"start \"\" \"{exe}\"\r\n");
        Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"") { CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = WorkDir });
        return true;
    }
}
