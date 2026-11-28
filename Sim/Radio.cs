using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace TowerSim;

public enum MsgKind { Atc, Pilot, System, Warning, Good }

public sealed class RadioMsg
{
    public double Time;
    public string From = "";
    public string Text = "";
    public string Speech = "";
    public MsgKind Kind;
    public Aircraft? Ac;
    public string? Voice;
}

/// <summary>ICAO radiotelephony helpers (digits, runways, phonetic alphabet).</summary>
public static class Phrase
{
    static readonly string[] Digit = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "niner" };
    static readonly string[] Nato =
    {
        "Alfa", "Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliett", "Kilo", "Lima", "Mike",
        "November", "Oscar", "Papa", "Quebec", "Romeo", "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "X-ray", "Yankee", "Zulu"
    };

    public static string Spell(string s)
    {
        var parts = new List<string>();
        foreach (char c in s.ToUpperInvariant())
        {
            if (char.IsDigit(c)) parts.Add(Digit[c - '0']);
            else if (c >= 'A' && c <= 'Z') parts.Add(Nato[c - 'A']);
            else if (c == '.') parts.Add("decimal");
        }
        return string.Join(" ", parts);
    }

    public static string Letter(char c) => c >= 'A' && c <= 'Z' ? Nato[c - 'A'] : c.ToString();

    public static string Runway(string ident)
    {
        var sb = new StringBuilder("runway ");
        foreach (char c in ident)
        {
            if (char.IsDigit(c)) sb.Append(Digit[c - '0']).Append(' ');
            else if (c == 'L') sb.Append("left ");
            else if (c == 'R') sb.Append("right ");
            else if (c == 'C') sb.Append("center ");
        }
        return sb.ToString().Trim();
    }

    public static string Wind(Weather w)
    {
        if (w.Spd < 2) return "wind calm";
        string d = w.Variable ? "variable" : Spell(w.Dir.ToString("000")) + " degrees";
        string s = $"wind {d}, {SpellNumber(w.Spd)} knots";
        if (w.Gust > w.Spd) s += $", gusting {SpellNumber(w.Gust)}";
        return s;
    }

    public static string WindText(Weather w) =>
        w.Spd < 2 ? "wind calm" : $"wind {(w.Variable ? "VRB" : w.Dir.ToString("000"))}/{w.Spd}{(w.Gust > w.Spd ? "G" + w.Gust : "")}";

    public static string SpellNumber(int n) => Spell(n.ToString(CultureInfo.InvariantCulture));

    public static string Taxiways(string via) =>
        string.Join(", ", via.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Spell));

    public static string Cardinal(float hdg)
    {
        string[] c = { "north", "east", "south", "west" };
        return c[(int)MathF.Round(Geo.Norm360(hdg) / 90f) % 4];
    }
}

/// <summary>Optional text-to-speech (Windows SAPI) for ATC and pilot transmissions.</summary>
public sealed class VoiceOutput : IDisposable
{
    readonly BlockingCollection<(string text, string? voice, int rate)> _queue = new(16);
    readonly Thread? _thread;
    public bool Enabled;
    public readonly List<string> Voices = new();
    public string? AtcVoice;

    public VoiceOutput()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var probe = new System.Speech.Synthesis.SpeechSynthesizer();
            foreach (var v in probe.GetInstalledVoices())
                if (v.Enabled && v.VoiceInfo?.Culture?.TwoLetterISOLanguageName == "en" && v.VoiceInfo.Name != null) Voices.Add(v.VoiceInfo.Name);
            if (Voices.Count == 0)
                foreach (var v in probe.GetInstalledVoices()) if (v.Enabled && v.VoiceInfo?.Name != null) Voices.Add(v.VoiceInfo.Name);
            AtcVoice = Voices.FirstOrDefault();
            _thread = new Thread(Run) { IsBackground = true, Name = "TTS" };
            _thread.Start();
        }
        catch { Voices.Clear(); }
    }

    public bool Available => Voices.Count > 0;

    public string? PilotVoice(int seed) => Voices.Count <= 1 ? AtcVoice : Voices[1 + seed % (Voices.Count - 1)];

    public void Say(string text, string? voice, int rate)
    {
        if (!Enabled || !Available) return;
        // drop old transmissions if the queue is backed up
        while (_queue.Count > 3 && _queue.TryTake(out _)) { }
        _queue.TryAdd((text, voice, rate));
    }

    void Run()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var synth = new System.Speech.Synthesis.SpeechSynthesizer();
        synth.SetOutputToDefaultAudioDevice();
        foreach (var (text, voice, rate) in _queue.GetConsumingEnumerable())
        {
            try
            {
                if (voice != null) synth.SelectVoice(voice);
                synth.Rate = rate;
                synth.Speak(text);
            }
            catch { }
        }
    }

    public void Dispose() => _queue.CompleteAdding();
}
