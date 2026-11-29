# TowerSim – Tower-Simulator mit echten Flughäfen

Native Windows-Desktop-Anwendung (C# / .NET 10, Grafik über raylib). Du wählst auf einer Weltkarte
einen beliebigen Flughafen und übernimmst dort Tower und Ground: Landefreigaben, Abrollwege,
Rollanweisungen, Pistenkreuzungen, Line-up, Startfreigaben und Übergabe an Departure.

## Starten

```
dotnet run -c Release
```

oder den fertigen Build `publish\TowerSim.exe` starten.

Voraussetzung: .NET 10 Runtime, Internetverbindung beim ersten Laden eines Flughafens.

## Echte Daten

| Was | Quelle |
|---|---|
| Flughäfen und Pisten weltweit (~5 700 Flughäfen) | OurAirports (Public Domain) |
| Layout: Pisten, Rollwege mit Bezeichnungen, Vorfelder, Parkpositionen, Haltepunkte, Terminals | OpenStreetMap über die Overpass-API (© OpenStreetMap-Mitwirkende, ODbL) |
| Weltkarte (Küsten, Grenzen) | Natural Earth (Public Domain) |
| Aktuelles Wetter (Wind, QNH, METAR) | NOAA Aviation Weather Center |
| Flugzeugtypen | 43 reale Typen mit echten Abmessungen, Wirbelschleppenkategorie, Anflug- und Rotationsgeschwindigkeit |
| Airlines | ~95 echte Airlines mit ICAO-Kennung, Rufzeichen und typischer Flotte, je nach Region gewichtet |

Alle Downloads werden in `%LOCALAPPDATA%\TowerSim` zwischengespeichert. Ein Flughafenlayout wird nur
einmal geladen. Ist OpenStreetMap nicht erreichbar oder fehlen dort Daten, wird ein vereinfachtes
Layout aus den Pistendaten erzeugt.

## Bedienung

**Weltkarte:** Mausrad zoomt, Ziehen verschiebt, Klick wählt einen Flughafen. Einfach lostippen, um
nach ICAO-/IATA-Code oder Stadt zu suchen. Rechts stellst du Verkehrsaufkommen und Echtwetter ein,
dann „Tower übernehmen“ oder Enter.

**Tower:**

| Eingabe | Wirkung |
|---|---|
| Klick auf Flugzeug oder Flugstreifen | auswählen |
| Tab | nächstes Flugzeug mit offener Anfrage |
| Enter | empfohlene Anweisung (blau hervorgehoben) |
| Buchstaben-Kürzel | Anweisung direkt (L Landefreigabe, T Startfreigabe, U Line-up, P Pushback, B Pushback abbrechen, V zurück auf Position ziehen, X Rollen, C Piste kreuzen, H Halten, R Weiterrollen, D Departure, G Durchstarten, W 180°-Wende, E Ausweichen für ein entgegenkommendes Flugzeug, S Standby, A Line-up/Startfreigabe widerrufen) |
| Strg+Klick auf Rollweg | Wegpunkt für die Rollroute setzen (Vorschau in Magenta), Rücktaste entfernt |
| Mausrad / Ziehen | Zoom / Verschieben |
| Leertaste, 1–4 | Pause, Zeitraffer 1×/2×/4×/8× |
| F / Pos1 | Auswahl zentrieren / Übersicht |
| F2 | Sprachausgabe (Windows-TTS) an/aus |
| F12 | Screenshot |
| Esc | Auswahl aufheben / Menü |

Rechts unten legst du pro Pistenrichtung fest, ob dort gelandet (ARR) und/oder gestartet (DEP) wird.
„nach Wind“ wählt automatisch eine Konfiguration: Innerhalb der Windgrenzen (Rückenwind bis 5 kt,
Seitenwind bis 20 kt, Böen eingerechnet) die Richtung mit den meisten Pisten. Eine Piste ohne passende
Abrollwege in Landerichtung wird nur für Starts genutzt, und Abflüge meiden gemischt genutzte Pisten,
solange eine reine Startpiste offen ist. Unter jeder aktiven Piste steht ihr Status (FREI, BELEGT oder
FREIGABE mit Rufzeichen – Klick wählt das Flugzeug aus), dazu der Countdown zur nächsten Landung bzw.
die Zeit seit dem letzten Start. Bei nur einer Pistenrichtung (z. B. LOWW) wird auf einer Piste gelandet
und von einer zweiten, nicht kreuzenden gestartet.

**Bildschirm:** Links die Kontrollstreifen (Ankunft/Abflug, mit Wartezeit offener Anfragen), rechts das
ausgewählte Flugzeug mit seinen Anweisungen, unten der Funkverkehr (Klick auf eine Zeile wählt das
Flugzeug). Oben auf der Karte erscheinen Alarmkarten für fehlende Landefreigaben, Landungen auf eine
belegte Piste, gegenseitige Blockaden und lange stehende Flugzeuge; ein Klick springt zum Flugzeug.
Die Windrose zeigt Wind und aktive Pisten.

## Simulierte Abläufe und Regeln

- Ankünfte melden sich etwa 10 NM vor der Schwelle auf dem ILS. Ohne Landefreigabe starten sie bei 0,35 NM durch, ebenso bei belegter Piste.
- Nach der Landung wählt der Pilot einen Abrollweg passend zu Bremsweg und Lage der Parkposition. Du kannst einen bestimmten Abrollweg vorgeben.
- Rollrouten folgen dem echten Rollwegnetz, ohne Wenden auf der Rollbahn. Gegenverkehr wird umgangen, Haltepunkte vor Pisten werden automatisch erkannt, und für jede Pistenkreuzung braucht es eine Freigabe.
- Abflüge: Pushback (die Bodencrew wartet auf querenden Verkehr; ein noch nicht begonnener Pushback lässt sich abbrechen, ein steckengebliebener zurück auf die Position ziehen), Rollen zum Rollhalt, „ready for departure“, Line-up/Start und anschließend die Übergabe an Departure.
- Strafpunkte gibt es für Durchstarten, Startfreigabe bei belegter Piste oder Anflug unter 2 NM, Pistenkreuzung trotz Verkehr, unterschrittene Wirbelschleppenstaffelung (ICAO-Zeiten), Kollisionen, vergessene Übergaben und lange unbeantwortete Anfragen.
- Turnarounds: Gelandete Flugzeuge werden nach einiger Zeit am selben Stand zu Abflügen.

## Selbsttest (ohne Grafik)

```
dotnet run -- --selftest EDDF none 120
```

Lädt den Flughafen, lässt einen einfachen automatischen Lotsen 120 Simulationsminuten lang arbeiten
und gibt eine Statistik aus (Landungen, Abflüge, Zwischenfälle, Blockaden). `--diag` prüft das
Rollwegnetz, `--exits` listet die Abrollwege. Ein vierter Wert setzt den Zufalls-Seed,
`--wind 250/12` legt den Wind fest (sonst 090/4).

## Projektstruktur

```
Core/     Geometrie und lokale Projektion
Data/     Downloads und Cache, OurAirports, OSM/Overpass, METAR, Weltkarte, Flugzeug- und Airline-Datenbank
Sim/      Layout-Aufbau (Graph, Pisten, Stände), Routing, Flugzeuge, Simulation, Funk und Phraseologie
UI/       Weltkarte, Tower-Ansicht, GUI-Helfer
```
