using System.Numerics;
using Raylib_cs;

namespace TowerSim;

/// <summary>
/// Route planner: the controller lays out the taxi route by hand. Clicks on taxiways add waypoints (the router joins them),
/// a click on an active departure runway picks that runway and the entry, Enter issues exactly this route.
/// </summary>
public sealed partial class TowerScreen
{
    bool _plan;
    Aircraft? _planAc;
    RunwayEnd? _planEnd;
    int? _planEntry;
    GroundRoute? _planRoute;
    string _planKey = "";
    Rectangle _planBar;

    static bool CanPlan(Aircraft a) => !a.Collided && (a.IsArrival ? a.Phase is Phase.Vacated or Phase.TaxiIn
                                                                  : a.Phase is Phase.ReadyTaxi or Phase.TaxiOut || (a.Phase == Phase.Pushback && !a.Returning && a.AtNode >= 0))
                                       && !(a.Phase == Phase.TaxiOut && (a.TakeoffClr || a.LineUpClr));

    void StartPlan()
    {
        if (_sel == null || !CanPlan(_sel)) return;
        _plan = true; _planAc = _sel;
        _planEnd = _sel.IsArrival ? null : _sel.TaxiPlanned ? _sel.PlanEnd : _sel.Rwy;
        _planEntry = _sel.TaxiPlanned && _sel.PlanEntry >= 0 ? _sel.PlanEntry : null; _planKey = "";
        if (!_sel.TaxiPlanned) _sel.Via.Clear();   // a plan made during the pushback is edited, not restarted
    }

    void EndPlan()
    {
        _plan = false;
        if (_planAc != null && !_planAc.TaxiPlanned) _planAc.Via.Clear();
        _planAc = null; _planRoute = null;
        _planBar = default;
    }

    void CommitPlan()
    {
        if (_planAc == null) return;
        bool push = _planAc.Phase == Phase.Pushback;
        bool ok = push ? _planEnd != null && _sim.PrePlanTaxi(_planAc, _planEnd, _planEntry) : _sim.ManualTaxi(_planAc, _planEnd, _planEntry);
        if (ok)
        {
            if (push) Toast($"{_planAc.Callsign}: Route vorgeplant – rollt nach dem Pushback direkt los", false);
            _plan = false; _planAc = null; _planRoute = null; _planBar = default; _previewAt = 0;
        }
        else Toast("Diese Route ist nicht möglich – Wegpunkte ändern", true);
    }

    void PlanUndo()
    {
        if (_planAc == null) return;
        if (_planAc.Via.Count > 0) _planAc.Via.RemoveAt(_planAc.Via.Count - 1);
        else _planEntry = null;
    }

    /// <summary>Keys while planning; true when the key was used here.</summary>
    bool HandlePlanKeys()
    {
        if (_plan && (_planAc == null || _sel != _planAc || !CanPlan(_planAc))) EndPlan();
        if (!_plan)
        {
            if (Raylib.IsKeyPressed(KeyboardKey.K) && _sel != null && CanPlan(_sel)) { StartPlan(); return true; }
            return false;
        }
        if (Raylib.IsKeyPressed(KeyboardKey.Escape)) { EndPlan(); return true; }
        if (Raylib.IsKeyPressed(KeyboardKey.Enter) || Raylib.IsKeyPressed(KeyboardKey.KpEnter)) { CommitPlan(); return true; }
        if (Raylib.IsKeyPressed(KeyboardKey.Backspace)) { PlanUndo(); return true; }
        // time controls stay available; the command letters are off while planning
        if (Raylib.IsKeyPressed(KeyboardKey.Space)) _paused = !_paused;
        if (Raylib.IsKeyPressed(KeyboardKey.One)) _speed = 1;
        if (Raylib.IsKeyPressed(KeyboardKey.Two)) _speed = 2;
        if (Raylib.IsKeyPressed(KeyboardKey.Three)) _speed = 4;
        if (Raylib.IsKeyPressed(KeyboardKey.Four)) _speed = 8;
        return true;
    }

    void PlanClick(Vector2 m)
    {
        var a = _planAc;
        if (a == null) return;
        var w = S2W(m);
        if (!a.IsArrival)
        {
            // a click on an active departure runway chooses it and the nearest allowed entry (intersections included where the runway left is long enough for the type)
            foreach (var e in _sim.DepEnds)
            {
                if (!e.Rwy.OnPavement(w)) continue;
                var entries = _sim.EntryOptions(e, a.Type);
                if (entries.Count == 0) continue;
                _planEnd = e;
                _planEntry = entries.OrderBy(n => Vector2.Distance(L.Nodes[n].P, w)).First();
                return;
            }
        }
        int best = L.NearestNode(w, n => n.OnRunway == null && n.StandOf == null && n.Edges.Any(ei => L.Edges[ei].Kind is EdgeKind.Taxiway or EdgeKind.Taxilane));
        if (best < 0 || Vector2.Distance(W2S(L.Nodes[best].P), m) > 40) return;
        if (a.Via.Count == 0 || a.Via[^1] != best) a.Via.Add(best);
    }

    GroundRoute? PlanRoute()
    {
        var a = _planAc!;
        string key = $"{a.Id}|{a.Phase}|{string.Join(",", a.Via)}|{_planEnd?.Ident}|{_planEntry}|{(int)(_sim.T / 2)}";
        if (key != _planKey)
        {
            _planKey = key;
            _planRoute = a.IsArrival ? _sim.PlanToStand(a)
                       : _planEnd == null ? null
                       : a.Phase == Phase.Pushback ? _sim.PlanToRunway(a, _planEnd, (a.AtNode, a.BehindNode), _planEntry)   // from where the push ends
                       : _sim.PlanToRunway(a, _planEnd, null, _planEntry);
        }
        return _planRoute;
    }

    void DrawPlan()
    {
        var a = _planAc;
        if (a == null) return;
        var route = PlanRoute();
        // allowed entries of the chosen runway as small rings to click, with the runway left ahead of each
        if (!a.IsArrival && _planEnd != null)
            foreach (int n in _sim.EntryOptions(_planEnd, a.Type))
            {
                var p = W2S(L.Nodes[n].P);
                bool chosen = _planEntry == n;
                Raylib.DrawRing(p, chosen ? 7 : 5, chosen ? 10 : 7, 0, 360, 24, Ui.Alpha(Ui.Good, chosen ? 1f : 0.55f));
                if (_scale > 0.3f || chosen) Ui.Text($"{_sim.ToraFrom(_planEnd, n):0} m", p.X + 11, p.Y - 7, 11, chosen ? Ui.Good : Ui.Text2, FontKind.Mono);
            }
        if (route != null)
        {
            var pts = route.Pts;
            for (int i = 1; i < pts.Count; i++)
            {
                var p0 = W2S(pts[i - 1]); var p1 = W2S(pts[i]);
                Raylib.DrawLineEx(p0, p1, 8, Ui.Alpha(Ui.Magenta, 0.2f));
                Raylib.DrawLineEx(p0, p1, 3, Ui.Magenta);
            }
            foreach (var h in route.Holds)
            {
                var hp = route.PointAt(h.S); var d = route.DirAt(h.S);
                var nn = new Vector2(-d.Y, d.X) * 16;
                Raylib.DrawLineEx(W2S(hp + nn), W2S(hp - nn), 4, h.LineUp ? Ui.Good : Ui.Warn);
            }
            if (pts.Count > 0) Raylib.DrawCircleV(W2S(pts[^1]), 5, Ui.Magenta);
        }
        // numbered waypoints
        for (int i = 0; i < a.Via.Count; i++)
        {
            var p = W2S(L.Nodes[a.Via[i]].P);
            Raylib.DrawCircleV(p, 9, Ui.Magenta);
            Raylib.DrawCircleLinesV(p, 9, Color.White);
            Ui.TextCentered($"{i + 1}", new Rectangle(p.X - 9, p.Y - 9, 18, 18), 11, Color.White, FontKind.MonoBold);
        }
    }

    /// <summary>Planning bar at the bottom of the map: target, route summary, hints and the buttons.</summary>
    void DrawPlanBar()
    {
        if (!_plan || _planAc == null) { _planBar = default; return; }
        var a = _planAc;
        var route = PlanRoute();
        float w = MathF.Min(640, _map.Width - 40), h = 112;
        var r = new Rectangle(_map.X + (_map.Width - w) / 2, _map.Y + _map.Height - h - 44, w, h);
        _planBar = r;
        Ui.Shadow(r, 10, 4);
        Ui.Card(r, new Color(14, 17, 23, 245), Ui.Alpha(Ui.Magenta, 0.8f), 10);
        float x = r.X + 16, y = r.Y + 10;
        Ui.Caption("Routenplanung", x, y, Ui.Magenta);
        string target = a.IsArrival ? $"Stand {a.Stand?.Ref ?? "?"}" : _planEnd != null ? $"Piste {_planEnd.Ident}" : "Piste wählen";
        Ui.Text($"{a.Callsign}  →  {target}", x + 120, y - 3, 15, Ui.Text1, FontKind.Semi);
        // departure runways to switch to
        if (!a.IsArrival)
        {
            float bx = r.X + r.Width - 16;
            foreach (var e in _sim.DepEnds.Reverse())
            {
                float bw = Ui.Measure(e.Ident, 12, FontKind.Semi).X + 18;
                bx -= bw;
                if (Ui.Segment(new Rectangle(bx, y - 4, bw, 22), e.Ident, _planEnd == e, Ui.Good, 12, $"Zur Piste {e.Ident} rollen (Klick auf die Piste wählt auch den Einstieg)"))
                { _planEnd = e; _planEntry = null; }
                bx -= 4;
            }
        }
        y += 24;
        if (route == null)
            Ui.Text(a.IsArrival || _planEnd != null ? "Keine Route über diese Wegpunkte – Punkt entfernen (Rechtsklick / Rücktaste)" : "Auf eine aktive Startbahn klicken oder oben eine Piste wählen",
                x, y, 13, Ui.Bad, FontKind.Semi);
        else
        {
            string via = route.Via.Length > 0 ? "via " + route.Via : "direkt";
            Ui.Text(Ui.Fit(via, w - 150, 14, FontKind.MonoBold), x, y, 14, Ui.Text1, FontKind.MonoBold);
            Ui.TextRight($"{route.Length / 1000:0.0} km", r.X + r.Width - 16, y, 13, Ui.Text2, FontKind.Mono);
            var cross = route.Holds.Where(hh => !hh.LineUp).Select(hh => hh.Rwy.Name).Distinct().ToList();
            string info = $"{a.Via.Count} Wegpunkt(e)" + (cross.Count > 0 ? $" · kreuzt {string.Join(", ", cross)}" : " · keine Pistenkreuzung")
                          + (!a.IsArrival && _planEntry is int pe && _planEnd != null ? $" · Einstieg: {_sim.ToraFrom(_planEnd, pe):0} m Startstrecke (braucht {Simulation.RequiredTora(a.Type):0} m)" : "");
            Ui.Text(info, x, y + 20, 12, cross.Count > 0 ? Ui.Warn : Ui.Text2);
        }
        Ui.Text("Klick: Rollweg-Wegpunkt · Klick auf Startbahn: Piste + Einstieg · Rechtsklick/Rücktaste: zurück", x, r.Y + h - 24, 11, Ui.Text3);
        float bw2 = 118;
        if (Ui.Button(new Rectangle(r.X + r.Width - 16 - 2 * bw2 - 8, r.Y + h - 34 - 22, bw2, 30), "Abbrechen", size: 13, key: "Esc")) EndPlan();
        else if (Ui.Button(new Rectangle(r.X + r.Width - 16 - bw2, r.Y + h - 34 - 22, bw2, 30), "Freigeben", primary: true, enabled: route != null, size: 13, key: "Enter")) CommitPlan();
    }
}
