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

/// <summary>
/// Radio voices: Windows text-to-speech, recorded and turned into an airband transmission (<see cref="RadioFx"/>), then
/// played on one channel like a real frequency – one station at a time, with a short gap between transmissions.
/// Synthesis runs on a worker thread; playback (raylib audio) on the main thread through <see cref="Update"/>.
/// </summary>
public sealed class VoiceOutput : IDisposable
{
    sealed record Tx(string Text, string? Voice, int Rate, bool Atc, int Seed, string Station, bool Blocked = false);

    readonly BlockingCollection<Tx> _queue = new(16);
    readonly ConcurrentQueue<(short[] pcm, int sr, string station, bool atc)> _ready = new();
    readonly Thread? _thread;
    public bool Enabled;
    public float Volume = 0.9f;
    /// <summary>Hear the tower's own transmissions too (off: only the pilots, like a controller who knows what he said).</summary>
    public bool HearAtc = true;
    public readonly List<string> Voices = new();
    public string? AtcVoice;
    /// <summary>Who is transmitting right now ("" = frequency quiet).</summary>
    public string OnAir = "";
    public bool OnAirAtc;
    Raylib_cs.Sound _cur;
    bool _playing;
    double _quietUntil;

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

    /// <param name="atc">the tower (clean) or a pilot (radio character from <paramref name="seed"/>)</param>
    public void Say(string text, string? voice, int rate, bool atc = true, int seed = 0, string station = "")
    {
        if (!Enabled || !Available) return;
        if (atc && !HearAtc) return;
        // drop old transmissions if the queue is backed up (time acceleration)
        while (_queue.Count > 3 && _queue.TryTake(out _)) { }
        _queue.TryAdd(new Tx(text, voice, rate, atc, seed, station));
    }

    /// <summary>Two stations at once: a squeal with garbled speech underneath.</summary>
    public void SayBlocked(int seedA, int seedB)
    {
        if (!Enabled) return;
        _queue.TryAdd(new Tx("", null, 0, false, seedA * 31 + seedB, "BLOCKED", true));
    }

    void Run()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var synth = new System.Speech.Synthesis.SpeechSynthesizer();
        foreach (var tx in _queue.GetConsumingEnumerable())
        {
            try
            {
                if (tx.Blocked) { _ready.Enqueue((RadioFx.Blocked(22050, tx.Seed), 22050, "blockiert", false)); continue; }
                using var ms = new MemoryStream();
                synth.SetOutputToWaveStream(ms);
                if (tx.Voice != null) synth.SelectVoice(tx.Voice);
                synth.Rate = tx.Rate;
                synth.Speak(tx.Text);
                synth.SetOutputToNull();
                var (pcm, sr) = RadioFx.ReadWav(ms.ToArray());
                if (pcm.Length == 0) continue;
                _ready.Enqueue((RadioFx.Process(pcm, sr, tx.Atc, tx.Seed), sr, tx.Station, tx.Atc));
                while (_ready.Count > 4 && _ready.TryDequeue(out _)) { }
            }
            catch { }
        }
    }

    /// <summary>Main thread, every frame: starts the next transmission when the frequency is free.</summary>
    public void Update()
    {
        if (!Raylib_cs.Raylib.IsAudioDeviceReady()) return;
        double now = Raylib_cs.Raylib.GetTime();
        if (_playing)
        {
            if (Raylib_cs.Raylib.IsSoundPlaying(_cur)) { Raylib_cs.Raylib.SetSoundVolume(_cur, Enabled ? Volume : 0); return; }
            Raylib_cs.Raylib.UnloadSound(_cur);
            _playing = false; OnAir = "";
            _quietUntil = now + 0.35;   // a short break before the next station keys the mike
        }
        if (!Enabled) { while (_ready.TryDequeue(out _)) { } return; }
        if (now < _quietUntil || !_ready.TryDequeue(out var r)) return;
        var wave = Raylib_cs.Raylib.LoadWaveFromMemory(".wav", RadioFx.Wav(r.pcm, r.sr));
        _cur = Raylib_cs.Raylib.LoadSoundFromWave(wave);
        Raylib_cs.Raylib.UnloadWave(wave);
        Raylib_cs.Raylib.SetSoundVolume(_cur, Volume);
        Raylib_cs.Raylib.PlaySound(_cur);
        _playing = true; OnAir = r.station; OnAirAtc = r.atc;
        if (Environment.GetEnvironmentVariable("TS_RADIO_LOG") != null) Console.WriteLine($"{now:0.0}s on air: {r.station} ({r.pcm.Length / (double)r.sr:0.0} s)");
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        if (_playing && Raylib_cs.Raylib.IsAudioDeviceReady()) { Raylib_cs.Raylib.StopSound(_cur); Raylib_cs.Raylib.UnloadSound(_cur); _playing = false; }
    }
}
