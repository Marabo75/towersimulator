using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>
/// The introduction: a card at the bottom of the map explains what the traffic wants right now and how to answer it,
/// and a check list ticks off the basic tasks once they were done (detected from the tower's own transmissions):
/// landing clearance, taxi to the stand, pushback, taxi to the runway, runway crossing, take-off clearance, handover.
/// </summary>
public sealed partial class TowerScreen
{
    sealed record Lesson(string Title, string Said, Req Req, string How, bool Optional = false);

    static readonly Lesson[] Lessons =
    {
        new("Landefreigabe", "cleared to land", Req.Landing,
            "{cs} ist im Endanflug und bittet um Landefreigabe. Gib sie mit Enter („Landefreigabe“) – spätestens kurz vor der Schwelle, sonst startet es durch. Ist die Piste belegt, lieber „Durchstarten“ (G)."),
        new("Rollen zum Stand", "taxi to stand", Req.TaxiIn,
            "{cs} hat die Piste verlassen und möchte zum Stand. Enter gibt die Rollfreigabe – die Route wird berechnet und auf der Karte gezeigt."),
        new("Pushback", "pushback and start-up approved", Req.Pushback,
            "{cs} steht am Stand und möchte zurückgeschoben werden. Enter genehmigt den Pushback. Achte darauf, dass dahinter niemand rollt (sonst erst „Standby“, S)."),
        new("Rollen zur Piste", "taxi to holding point", Req.Taxi,
            "{cs} ist rollbereit. Enter gibt die Rollfreigabe zum Rollhalt der Startbahn. Mit K legst du die Route auch selbst über Rollwege."),
        new("Piste kreuzen", "cross runway", Req.Crossing,
            "{cs} wartet vor einer Piste. Steht im Streifen „Kreuzen jetzt möglich“, gib die Kreuzung mit Enter frei. Nie kreuzen lassen, wenn ein Anflug nah ist oder jemand startet.", true),
        new("Startfreigabe", "cleared for take-off", Req.Departure,
            "{cs} ist am Rollhalt und startbereit. Zeigt der Streifen „Start jetzt möglich“, Enter für die Startfreigabe. Sonst „Aufrollen und warten“ (Line-up) oder warten, bis die Prognose frei meldet."),
        new("Übergabe an Departure", "contact departure", Req.None,
            "{cs} ist in der Luft. Übergib es mit „Kontakt Departure“ an die Abflugkontrolle – vergisst du das, gibt es Abzug."),
    };

    bool _tutorial, _tutWelcome, _tutFinished;
    readonly HashSet<int> _tutDone = new();
    RadioMsg? _tutLastMsg;
    Rectangle _tutCard;

    public void StartTutorial() { _tutorial = true; _tutWelcome = true; _tutFinished = false; _tutDone.Clear(); _tutLastMsg = _sim.Log.LastOrDefault(); }
    public void DebugTutorialGo() => _tutWelcome = false;

    /// <summary>Ticks off what the tower has said since the last frame.</summary>
    void UpdateTutorial()
    {
        if (!_tutorial) return;
        int from = _tutLastMsg == null ? 0 : _sim.Log.LastIndexOf(_tutLastMsg) + 1;
        for (int i = from; i < _sim.Log.Count; i++)
        {
            var m = _sim.Log[i];
            if (m.Kind != MsgKind.Atc) continue;
            for (int l = 0; l < Lessons.Length; l++)
                if (m.Text.Contains(Lessons[l].Said, StringComparison.OrdinalIgnoreCase)) _tutDone.Add(l);
        }
        _tutLastMsg = _sim.Log.LastOrDefault();
        if (!_tutFinished && Enumerable.Range(0, Lessons.Length).All(l => Lessons[l].Optional || _tutDone.Contains(l))) _tutFinished = true;
    }

    /// <summary>The aircraft the next open lesson is about (most urgent first), or null.</summary>
    (int lesson, Aircraft ac)? TutorialFocus()
    {
        int[] urgency = { 0, 6, 5, 4, 2, 1, 3 };   // landing, handover, take-off, crossing, pushback … first
        foreach (int l in urgency)
        {
            if (_tutDone.Contains(l)) continue;
            var lesson = Lessons[l];
            var a = lesson.Req == Req.None
                ? _sim.Traffic.FirstOrDefault(x => x.Phase == Phase.Airborne && !x.Handed)
                : _sim.Traffic.Where(x => x.Request == lesson.Req && !x.Standby).OrderBy(x => x.RequestTime).FirstOrDefault();
            if (a != null) return (l, a);
        }
        return null;
    }

    void DrawTutorial()
    {
        _tutCard = default;
        if (!_tutorial) return;
        float w = MathF.Min(560, _map.Width - 40);
        float x = _map.X + (_map.Width - w) / 2;
        string title, body;
        Aircraft? focus = null;
        if (_tutWelcome)
        {
            title = "Willkommen im Tower";
            body = "Links stehen die Kontrollstreifen – Anfragen blinken gelb. In der Mitte die Karte, rechts das ausgewählte Flugzeug mit seinen Anweisungen, unten der Funk. " +
                   "Du gibst Freigaben, die Piloten fliegen und rollen selbst. Diese Karte erklärt dir jeden Schritt, sobald ein Flugzeug etwas will.";
        }
        else if (_tutFinished)
        {
            title = "Einführung geschafft!";
            body = "Du kennst jetzt alle Grundaufgaben. Tipps: Zeitraffer mit 1–4, Esc öffnet den Schichtbericht mit Note, F5 speichert. " +
                   "Mehr Verkehr, Echtverkehr, Wetterwechsel und Notfälle stellst du auf der Weltkarte ein. Viel Spaß im Tower!";
        }
        else if (TutorialFocus() is var (l, a))
        {
            focus = a;
            title = $"{Lessons[l].Title} – {a.Callsign}";
            body = Lessons[l].How.Replace("{cs}", a.Callsign);
            if (_sel != a) body = $"Wähle {a.Callsign}: Klick auf den Streifen oder die Karte, oder Tab. " + body;
        }
        else
        {
            title = "Warten auf den nächsten Verkehr";
            body = "Gerade will niemand etwas. Sobald ein Flugzeug ruft, erscheint es hier. Mit 2–4 lässt du die Zeit schneller laufen.";
        }

        // wrap the text
        var lines = Wrap(body, w - 36, 13);
        float h = 56 + lines.Count * 18 + 40;
        var r = new Rectangle(x, _map.Y + _map.Height - h - 14, w, h);
        _tutCard = r;
        Ui.Shadow(r, 10, 4);
        Ui.Card(r, new Color(16, 20, 28, 245), Ui.Alpha(Ui.Yellow, 0.7f), 10);
        Ui.Round(new Rectangle(r.X, r.Y, r.Width, 3), 2, Ui.Yellow);
        int doneCount = Enumerable.Range(0, Lessons.Length).Count(_tutDone.Contains);
        Ui.Caption($"Einführung · {doneCount}/{Lessons.Length}", r.X + 18, r.Y + 12, Ui.Yellow);
        Ui.Text(Ui.Fit(title, w - 36, 16, FontKind.Semi), r.X + 18, r.Y + 28, 16, Ui.Text1, FontKind.Semi);
        float ty = r.Y + 52;
        foreach (var line in lines) { Ui.Text(line, r.X + 18, ty, 13, Ui.Text2); ty += 18; }

        // check list: one dot per lesson
        float cx = r.X + 18, cy = r.Y + r.Height - 26;
        for (int i = 0; i < Lessons.Length; i++)
        {
            bool done = _tutDone.Contains(i);
            var col = done ? Ui.Good : Lessons[i].Optional ? Ui.Text3 : Ui.Text2;
            Raylib.DrawCircleV(new Vector2(cx + 5, cy + 7), 5, done ? col : Ui.Alpha(col, 0.25f));
            var dot = new Rectangle(cx - 2, cy - 2, 14, 18);
            if (Ui.MouseIn(dot)) Ui.Tip(Lessons[i].Title + (done ? " – erledigt" : Lessons[i].Optional ? " – kommt nicht an jedem Flughafen vor" : ""));
            cx += 18;
        }
        // buttons
        var b1 = new Rectangle(r.X + r.Width - 18 - 120, r.Y + r.Height - 34, 120, 26);
        var b2 = new Rectangle(b1.X - 8 - 110, b1.Y, 110, 26);
        if (_tutWelcome)
        {
            if (Ui.Button(b1, "Los geht's", primary: true, size: 13)) _tutWelcome = false;
        }
        else if (_tutFinished)
        {
            if (Ui.Button(b1, "Weiter spielen", primary: true, size: 13)) _tutorial = false;
        }
        else
        {
            if (focus != null && _sel != focus && Ui.Button(b1, $"{focus.Callsign} zeigen", size: 12)) { _sel = focus; _cam = focus.Pos; _previewAt = 0; }
            if (Ui.Button(b2, "Beenden", size: 12, tip: "Einführung schließen")) _tutorial = false;
        }
        if (Ui.MouseIn(r)) Ui.MouseBlocked = true;
    }

    static List<string> Wrap(string text, float width, int size)
    {
        var lines = new List<string>();
        var cur = "";
        foreach (var word in text.Split(' '))
        {
            string next = cur.Length == 0 ? word : cur + " " + word;
            if (Ui.Measure(next, size).X > width && cur.Length > 0) { lines.Add(cur); cur = word; }
            else cur = next;
        }
        if (cur.Length > 0) lines.Add(cur);
        return lines;
    }
}
