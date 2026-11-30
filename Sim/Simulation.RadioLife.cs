namespace TowerSim;

/// <summary>
/// A frequency that behaves like one: pilots wait until it is free before they call, now and then two press the button
/// at the same time ("blocked" – a squeal, the tower asks again), and a pilot with a weak radio asks "say again" so the
/// tower repeats the instruction. Only radio messages and their timing change, never the traffic; it has its own random
/// numbers and is off in self-tests.
/// </summary>
public sealed partial class Simulation
{
    /// <summary>Say-again, blocked calls and listen-before-transmit (the game switches it on).</summary>
    public bool RadioQuirks;
    Random _radioRng = new();
    double _freqBusyUntil;
    RadioMsg? _lastCall;
    double _lastBlocked = -1e9;
    readonly HashSet<RadioMsg> _repeated = new();   // calls made again after a block are not blocked again
    double _lastCallAt = -1e9;

    /// <summary>Rough air time of a transmission (the speech runs at a brisk rate).</summary>
    static double AirTime(string text) => 1.0 + text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length * 0.32;

    void TowerTransmits(string text) { if (RadioQuirks) _freqBusyUntil = Math.Max(_freqBusyUntil, T) + AirTime(text); }

    /// <summary>
    /// A pilot message is due. With radio quirks it waits for a free frequency, and an initial call that starts within a
    /// moment of another one blocks both. Returns false when the message was postponed (it stays pending).
    /// </summary>
    bool PilotMayTransmit(RadioMsg m)
    {
        if (!RadioQuirks) return true;
        if (m.Kind == MsgKind.Atc)
        {
            // the tower also waits for a free frequency before it repeats or asks again
            if (T < _freqBusyUntil - 0.05) { m.Time = _freqBusyUntil + 0.5; return false; }
            return true;
        }
        if (m.Kind != MsgKind.Pilot) return true;
        bool call = m.Text.StartsWith(Station, StringComparison.Ordinal);   // an initial call, not a read-back
        if (call && _lastCall != null && T - _lastCallAt < 0.6 && T > 120 && T - _lastBlocked > 480 && !_repeated.Contains(m) && !_repeated.Contains(_lastCall) && _radioRng.NextDouble() < 0.2)
        {
            // both pressed the button: nobody understood anything
            var other = _lastCall;
            _lastCall = null; _lastBlocked = T;
            Log.Add(new RadioMsg { Time = T, From = "", Text = $"Gleichzeitige Sendungen blockiert ({other.From} und {m.From}) – beide rufen gleich noch einmal.", Kind = MsgKind.System });
            Voice.SayBlocked(other.Ac?.VoiceSeed ?? 1, m.Ac?.VoiceSeed ?? 2);
            var ask = new RadioMsg { Time = T + 1.6, From = "TWR", Text = "Station blocked, say again", Speech = "Blocked, say again", Kind = MsgKind.Atc, Voice = Voice.AtcVoice };
            _pending.Add(ask);
            var again = Copy(other, T + 4.5 + _radioRng.NextDouble() * 2);
            _repeated.Add(again); _repeated.Add(m);
            _pending.Add(again);
            m.Time = T + 7 + _radioRng.NextDouble() * 3;
            _freqBusyUntil = T + 1.6 + AirTime(ask.Text);
            return false;
        }
        if (T < _freqBusyUntil - 0.05)
        {
            m.Time = _freqBusyUntil + 0.5 + _radioRng.NextDouble() * 2.5;   // listen before transmit
            return false;
        }
        _repeated.Remove(m);
        _freqBusyUntil = T + AirTime(m.Text);
        if (call) { _lastCall = m; _lastCallAt = T; }
        return true;
    }

    static RadioMsg Copy(RadioMsg m, double at) => new() { Time = at, From = m.From, Text = m.Text, Speech = m.Speech, Kind = m.Kind, Ac = m.Ac, Voice = m.Voice };

    /// <summary>
    /// Read-back, or now and then (weak radio, about one instruction in 25) "say again" first: the tower repeats the
    /// instruction and the read-back follows.
    /// </summary>
    public void Readback(Aircraft ac, string text, string speech)
    {
        double delay = 1.2 + Rng.NextDouble();   // drawn as always, so the traffic stays the same
        var last = Log.Count > 0 ? Log[^1] : null;
        bool weak = ac.VoiceSeed % 3 == 0;
        var readback = new RadioMsg { Time = T + delay, From = ac.Callsign, Text = $"{text}, {ac.Callsign}", Speech = $"{speech}, {ac.Spoken}", Kind = MsgKind.Pilot, Ac = ac, Voice = Voice.PilotVoice(ac.VoiceSeed) };
        if (RadioQuirks && weak && last is { Kind: MsgKind.Atc } && last.Ac == ac && _radioRng.NextDouble() < 0.06)
        {
            var ask = new RadioMsg { Time = T + delay, From = ac.Callsign, Text = $"Say again, {ac.Callsign}", Speech = $"Say again, {ac.Spoken}", Kind = MsgKind.Pilot, Ac = ac, Voice = Voice.PilotVoice(ac.VoiceSeed) };
            string body = last.Text.StartsWith(ac.Callsign + ", ") ? last.Text[(ac.Callsign.Length + 2)..] : last.Text;
            string sBody = last.Speech.StartsWith(ac.Spoken + ", ") ? last.Speech[(ac.Spoken.Length + 2)..] : last.Speech;
            var repeat = new RadioMsg { From = "TWR", Text = $"{ac.Callsign}, I say again, {body}", Speech = $"{ac.Spoken}, I say again, {sBody}", Kind = MsgKind.Atc, Ac = ac, Voice = Voice.AtcVoice };
            _pending.Add(ask);
            _followUps[ask] = repeat;       // the tower repeats once the question is out,
            _followUps[repeat] = readback;  // and the read-back follows the repeat
            return;
        }
        _pending.Add(readback);
    }

    /// <summary>Messages that are sent only after another one went out (say again → repeat → read-back).</summary>
    readonly Dictionary<RadioMsg, RadioMsg> _followUps = new();

    void Transmitted(RadioMsg m)
    {
        if (!_followUps.Remove(m, out var next)) return;
        next.Time = T + AirTime(m.Text) + 0.8;
        _pending.Add(next);
    }
}
