using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;

namespace TowerSim;

/// <summary>
/// Text-to-speech of the operating system, as WAV bytes for the radio chain (<see cref="RadioFx"/>):
/// Windows speech (SAPI), on macOS the built-in <c>say</c>, on Linux <c>espeak-ng</c> / <c>espeak</c> if installed.
/// Not thread-safe: one instance per thread.
/// </summary>
public abstract class SpeechEngine : IDisposable
{
    /// <summary>English voices (the first one is the tower's), empty if none.</summary>
    public readonly List<string> Voices = new();

    /// <summary>A WAV file of the text; <paramref name="rate"/> as in Windows speech (-10 … 10, 0 = normal).</summary>
    public abstract byte[] Wav(string text, string? voice, int rate);

    public virtual void Dispose() { }

    /// <summary>What to install when no voice is there.</summary>
    public static string MissingHint =>
        OperatingSystem.IsWindows() ? "Keine Windows-Stimme (TTS) gefunden" :
        OperatingSystem.IsMacOS() ? "Keine englische Stimme gefunden (Systemeinstellungen › Bedienungshilfen › Gesprochene Inhalte)" :
        "Keine Sprachausgabe gefunden – Paket „espeak-ng“ installieren";

    /// <summary>The engine of this system, or null if there is none.</summary>
    public static SpeechEngine? Create()
    {
        try
        {
            SpeechEngine? e = OperatingSystem.IsWindows() ? new SapiSpeech() : OperatingSystem.IsMacOS() ? new SaySpeech() : EspeakSpeech.TryCreate();
            if (e != null && e.Voices.Count > 0) return e;
            e?.Dispose();
        }
        catch { }
        return null;
    }

    /// <summary>Runs a program without a shell (arguments passed one by one) and returns its standard output.</summary>
    protected static string Run(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException(exe);
        p.ErrorDataReceived += (_, _) => { };
        p.BeginErrorReadLine();
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } throw new TimeoutException(exe); }
        return output;
    }

    /// <summary>Lets a program write a WAV file and returns its bytes.</summary>
    protected static byte[] RunToWav(string exe, Func<string, string[]> args)
    {
        string tmp = Path.Combine(Path.GetTempPath(), $"towersim-tts-{Environment.ProcessId}-{Environment.CurrentManagedThreadId}.wav");
        try
        {
            Run(exe, args(tmp));
            return File.Exists(tmp) ? File.ReadAllBytes(tmp) : Array.Empty<byte>();
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>The program's full path if it is on the PATH.</summary>
    protected static string? Which(string name)
    {
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length == 0) continue;
            string p = Path.Combine(dir, name);
            if (File.Exists(p)) return p;
        }
        return null;
    }
}

[SupportedOSPlatform("windows")]
sealed class SapiSpeech : SpeechEngine
{
    readonly System.Speech.Synthesis.SpeechSynthesizer _synth = new();

    public SapiSpeech()
    {
        foreach (var v in _synth.GetInstalledVoices())
            if (v.Enabled && v.VoiceInfo?.Culture?.TwoLetterISOLanguageName == "en" && v.VoiceInfo.Name != null) Voices.Add(v.VoiceInfo.Name);
        if (Voices.Count == 0)
            foreach (var v in _synth.GetInstalledVoices()) if (v.Enabled && v.VoiceInfo?.Name != null) Voices.Add(v.VoiceInfo.Name);
    }

    public override byte[] Wav(string text, string? voice, int rate)
    {
        using var ms = new MemoryStream();
        _synth.SetOutputToWaveStream(ms);
        if (voice != null) _synth.SelectVoice(voice);
        _synth.Rate = rate;
        _synth.Speak(text);
        _synth.SetOutputToNull();
        return ms.ToArray();
    }

    public override void Dispose() => _synth.Dispose();
}

/// <summary>macOS: <c>say</c> writes 16-bit WAV; the English system voices without the novelty ones.</summary>
sealed class SaySpeech : SpeechEngine
{
    static readonly HashSet<string> Novelty = new(StringComparer.OrdinalIgnoreCase)
    {
        "Albert", "Bad News", "Bahh", "Bells", "Boing", "Bubbles", "Cellos", "Deranged", "Fred", "Good News", "Hysterical", "Jester",
        "Junior", "Kathy", "Organ", "Pipe Organ", "Princess", "Ralph", "Superstar", "Trinoids", "Whisper", "Wobble", "Zarvox",
    };

    public SaySpeech()
    {
        // "Samantha            en_US    # Hello, my name is Samantha."
        var line = new Regex(@"^(?<name>.+?)\s+(?<loc>[a-z]{2,3}[_-][A-Za-z0-9_-]+)\s+#", RegexOptions.Multiline);
        var preferred = new[] { "Samantha", "Daniel", "Alex", "Karen", "Moira", "Tessa", "Rishi", "Fiona", "Tom", "Serena" };
        var found = new List<string>();
        foreach (Match m in line.Matches(Run("/usr/bin/say", "-v", "?")))
        {
            string name = m.Groups["name"].Value.Trim(), loc = m.Groups["loc"].Value;
            if (!loc.StartsWith("en", StringComparison.OrdinalIgnoreCase) || Novelty.Contains(name) || name.Contains("Grand")) continue;
            if (!found.Contains(name)) found.Add(name);
        }
        Voices.AddRange(found.OrderBy(n => Array.IndexOf(preferred, n) is var i && i >= 0 ? i : preferred.Length));
    }

    public override byte[] Wav(string text, string? voice, int rate)
    {
        int wpm = (int)(185 * MathF.Pow(1.1f, rate));
        return RunToWav("/usr/bin/say", tmp => voice == null
            ? new[] { "-r", wpm.ToString(), "-o", tmp, "--file-format=WAVE", "--data-format=LEI16@22050", text }
            : new[] { "-v", voice, "-r", wpm.ToString(), "-o", tmp, "--file-format=WAVE", "--data-format=LEI16@22050", text });
    }
}

/// <summary>Linux: espeak-ng (or the older espeak) with a few English accents and voice variants for the pilots.</summary>
sealed class EspeakSpeech : SpeechEngine
{
    readonly string _exe;

    EspeakSpeech(string exe)
    {
        _exe = exe;
        Voices.AddRange(new[] { "en-us+m3", "en+m1", "en-us+m2", "en+m4", "en-us+m7", "en+f3", "en-us+f2", "en+m5", "en-us+m6" });
    }

    public static EspeakSpeech? TryCreate() => (Which("espeak-ng") ?? Which("espeak")) is string exe ? new EspeakSpeech(exe) : null;

    public override byte[] Wav(string text, string? voice, int rate)
    {
        int wpm = (int)(175 * MathF.Pow(1.1f, rate));
        return RunToWav(_exe, tmp => new[] { "-v", voice ?? Voices[0], "-s", wpm.ToString(), "-w", tmp, text });
    }
}
