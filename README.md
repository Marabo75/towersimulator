# TowerSim – Tower-Simulator mit echten Flughäfen

Desktop-Anwendung für Windows, macOS und Linux (C# / .NET 10, Grafik über raylib). Du wählst auf einer Weltkarte
einen beliebigen Flughafen und übernimmst dort Tower und Ground: Landefreigaben, Abrollwege,
Rollanweisungen, Pistenkreuzungen, Line-up, Startfreigaben und Übergabe an Departure.

## Starten

```
dotnet run -c Release
```

oder aus den [GitHub-Releases](https://github.com/Marabo75/towersimulator/releases):

- **`TowerSim-Setup.exe`** (empfohlen): installiert für den aktuellen Benutzer nach
  `%LOCALAPPDATA%\Programs\TowerSim`, ohne Administratorrechte und ohne separate .NET-Runtime, mit Startmenü-Eintrag,
  optionalem Desktop-Symbol und Deinstallation unter „Apps & Features“.
- **`TowerSim-win-x64.zip`**: portabel zum Entpacken, benötigt die .NET 10 Runtime.
- **`TowerSim-mac-arm64.tar.gz`** (Apple Silicon, M1 und neuer) bzw. **`TowerSim-mac-x64.tar.gz`** (Intel-Macs):
  Doppelklick entpackt `TowerSim.app`, die du in „Programme“ ziehen kannst. Die App ist nicht bei Apple notarisiert:
  Beim ersten Start meldet macOS, dass der Entwickler nicht überprüft werden kann. Dann unter
  *Systemeinstellungen › Datenschutz & Sicherheit* ganz unten „Dennoch öffnen“ wählen, oder einmal im Terminal
  `xattr -dr com.apple.quarantine /Applications/TowerSim.app` ausführen. Funkstimmen kommen von macOS selbst (`say`).
- **`TowerSim-linux-x64.tar.gz`**: entpacken (`tar xzf TowerSim-linux-x64.tar.gz`) und `TowerSim/TowerSim` starten.
  Braucht OpenGL 3.3 und die ICU-Bibliothek (bei Desktop-Distributionen vorhanden); für die Funkstimmen das Paket
  `espeak-ng` installieren (z. B. `sudo apt install espeak-ng`).

Mac- und Linux-Pakete enthalten die .NET-Runtime, es muss nichts weiter installiert werden.

Release-Dateien bauen: `powershell -ExecutionPolicy Bypass -File installer\build-release.ps1` (braucht Inno Setup 6)
schreibt alle Pakete nach `dist\`. Ob das Spiel auf Linux und macOS läuft, prüft der GitHub-Workflow
„Linux & macOS“ (Selbsttest, Funkstimmen, Screenshot; auf macOS ohne Screenshot, weil die virtuellen Mac-Runner kein OpenGL haben) bei jedem Release-Tag.

**Updates:** Beim Start fragt das Spiel bei GitHub nach dem neuesten Release (nur die öffentliche API, keine
persönlichen Daten). Ist eine neuere Version da, erscheint unten rechts auf der Weltkarte ein Hinweis:
„Herunterladen und installieren“ lädt das passende Paket (Setup bei installierten, ZIP bei portablen Kopien,
tar.gz auf macOS und Linux), „Jetzt neu starten und installieren“ ersetzt die Programmdateien und startet neu.
Spielstände und Flughafendaten bleiben erhalten (Windows `%LOCALAPPDATA%\TowerSim`, macOS
`~/Library/Application Support/TowerSim`, Linux `~/.local/share/TowerSim`). In einem
Entwickler-Build (`bin\…`) wird nur auf die neue Version hingewiesen.

**Speichern und Laden:** Im Tower speichert F5 (oder „Sichern“ bzw. das Menü unter Esc) die laufende Schicht
mit allen Flugzeugen, Freigaben, Rollrouten, Pistenbetrieb, Wetter und Punkten. Gespeicherte Schichten stehen
auf der Weltkarte unter dem Suchfeld: Klick setzt die Schicht fort, × löscht sie (zweimal klicken). Zusätzlich
sichert das Spiel alle 5 Minuten Simulationszeit und beim Beenden der Schicht automatisch (ein Autosave pro
Flughafen, in der Liste mit „AUTO“ markiert). Ein
Spielstand passt nur zu dem Flughafenlayout, auf dem er entstand – wird das Layout neu aus OpenStreetMap
geladen, lässt sich ein älterer Spielstand dieses Flughafens nicht mehr öffnen.

Voraussetzung: .NET 10 Runtime, Internetverbindung beim ersten Laden eines Flughafens.

## Echte Daten

| Was | Quelle |
|---|---|
| Flughäfen und Pisten weltweit (~5 700 Flughäfen) | OurAirports (Public Domain) |
| Layout: Pisten, Rollwege mit Bezeichnungen, Vorfelder, Parkpositionen, Haltepunkte, Terminals | OpenStreetMap über die Overpass-API (© OpenStreetMap-Mitwirkende, ODbL) |
| Weltkarte (Küsten, Grenzen) | Natural Earth (Public Domain) |
| Aktuelles Wetter (Wind, QNH, METAR) | NOAA Aviation Weather Center |
| Live-Verkehr (Option „Echt (live)“): Positionen, Rufzeichen, Typen | adsb.lol Open Data (ODbL 1.0); nur Typen aus der Typenliste werden übernommen |
| Flugzeugtypen | über 100 reale Typen mit echten Abmessungen, Wirbelschleppenkategorie, Anflug- und Rotationsgeschwindigkeit |
| Airlines | ~95 echte Airlines mit ICAO-Kennung, Rufzeichen und typischer Flotte, je nach Region gewichtet |

Alle Downloads werden in `%LOCALAPPDATA%\TowerSim` zwischengespeichert. Ein Flughafenlayout wird nur
einmal geladen. Ist OpenStreetMap nicht erreichbar oder fehlen dort Daten, wird ein vereinfachtes
Layout aus den Pistendaten erzeugt.

## Bedienung

**Einführung:** Neu hier? Auf der Weltkarte startet „Einführung“ den gewählten Flughafen mit wenig Verkehr und ohne
Notfälle oder Wetterwechsel. Eine Karte über dem Funk erklärt, was das Flugzeug gerade will und wie du antwortest
(„EWG1848 ist im Endanflug … Enter für Landefreigabe“), „… zeigen“ springt zum Flugzeug. Eine Checkliste hakt die
Grundaufgaben ab, sobald du sie einmal erledigt hast: Landefreigabe, Rollen zum Stand, Pushback, Rollen zur Piste,
Piste kreuzen, Startfreigabe, Übergabe an Departure.

**Weltkarte:** Mausrad zoomt, Ziehen verschiebt, Klick wählt einen Flughafen. Einfach lostippen, um
nach ICAO-/IATA-Code oder Stadt zu suchen. Rechts stellst du Verkehrsaufkommen und Echtwetter ein,
dann „Tower übernehmen“ oder Enter.

**Tower:**

| Eingabe | Wirkung |
|---|---|
| Klick auf Flugzeug oder Flugstreifen | auswählen |
| Tab | nächstes Flugzeug mit offener Anfrage |
| Enter | empfohlene Anweisung (blau hervorgehoben) |
| Buchstaben-Kürzel | Anweisung direkt (L Landefreigabe, T Startfreigabe, U Line-up, P Pushback, B Pushback abbrechen, V zurück auf Position ziehen, X Rollen, C Piste kreuzen, H Halten, R Weiterrollen, D Departure, G Durchstarten, W 180°-Wende, E Ausweichen für ein entgegenkommendes Flugzeug, S Standby, J bedingtes Line-up, A Line-up/Startfreigabe widerrufen) |
| K | **Rollroute selbst planen** (siehe unten) |
| Strg+Klick auf Rollweg | Wegpunkt für die Rollroute setzen (Vorschau in Magenta), Rücktaste entfernt |
| Mausrad / Ziehen | Zoom / Verschieben |
| Leertaste, 1–4 | Pause, Zeitraffer 1×/2×/4×/8× |
| F / Pos1 | Auswahl zentrieren / Übersicht |
| F2 | Funk hörbar an/aus (Sprachausgabe mit Funkklang) |
| F5 | Schicht speichern |
| F12 | Screenshot |
| Esc | Auswahl aufheben / Menü |

Rechts unten legst du pro Pistenrichtung fest, ob dort gelandet (ARR) und/oder gestartet (DEP) wird.
„nach Wind“ wählt automatisch eine Konfiguration: Innerhalb der Windgrenzen (Rückenwind bis 5 kt,
Seitenwind bis 20 kt, Böen eingerechnet) die Richtung mit den meisten Pisten. Eine Piste ohne passende
Abrollwege in Landerichtung wird nur für Starts genutzt, und Abflüge meiden gemischt genutzte Pisten,
solange eine reine Startpiste offen ist. Unter jeder aktiven Piste steht ihr Status (FREI, BELEGT oder
FREIGABE mit Rufzeichen – Klick wählt das Flugzeug aus), dazu der Countdown zur nächsten Landung bzw.
die Zeit seit dem letzten Start. Bei nur einer Pistenrichtung (z. B. LOWW) wird auf einer Piste gelandet
und von einer zweiten, nicht kreuzenden gestartet. Zusätzlich kann eine quer liegende Piste als **abhängige
Startbahn** dazukommen (EDDF 18 West bei Betriebsrichtung 07), wenn der Verkehr sie ohne Kreuzung einer aktiven Piste
erreicht und sie niemandem im Weg liegt: Ihr Abflugweg kreuzt einen Endanflug, gestartet werden darf nur in einer
Lücke dieses Anflugs (Pistenstatus „Lücke – Start frei“ bzw. „Anflug …“), sonst gibt es Strafpunkte.

**Bildschirm:** Links die Kontrollstreifen (Ankunft/Abflug, mit Wartezeit offener Anfragen), rechts das
ausgewählte Flugzeug mit seinen Anweisungen, unten der Funkverkehr (Klick auf eine Zeile wählt das
Flugzeug). Oben auf der Karte erscheinen Alarmkarten für fehlende Landefreigaben, Landungen auf eine
belegte Piste, gegenseitige Blockaden und lange stehende Flugzeuge; ein Klick springt zum Flugzeug.
Die Windrose zeigt Wind und aktive Pisten. Oben links zeigt die **Anflugsequenz** je Landebahn alle Anflüge auf
einer 6-Minuten-Zeitleiste (grün: Landefreigabe erteilt, orange: Freigabe fällig, rot markiert: weniger als 70 s
Abstand); darunter die **Abflugfolge** je Startbahn mit der Zeit, ab der der Start möglich ist (Tooltip nennt den Grund:
Staffelung, Wirbelschleppe, Landung, kreuzender Anflug …). Klick wählt aus. An Pistenhaltepunkten leuchten **Stopbars** rot vor wartenden Flugzeugen und grün,
sobald die Freigabe erteilt ist.

**Rollroute selbst planen (K):** Statt nur die Startbahn vorzugeben, legst du den Weg fest – nach dem Pushback, für
rollende Abflüge (solange keine Line-up-/Startfreigabe besteht) und für Ankünfte zum Stand. Klicks auf Rollwege setzen
nummerierte Wegpunkte (der Router verbindet sie, ein Klick pro gewünschtem Rollweg genügt), ein Klick auf eine aktive
Startbahn wählt Piste und Einstieg. Die erlaubten Einstiege sind grün markiert, daneben steht die Startstrecke, die ab
dort bleibt. Neben den üblichen am Pistenanfang zählt jede Rollweg-Einmündung weiter vorn, ab der die Piste für den Typ
noch reicht (Rollstrecke bis zum Abheben plus Reserve: etwa 1 400 m für eine ATR, 2 200 m für einen A320, 3 600 m für
eine 777). So zieht ein kleiner Jet an der Schlange am Pistenanfang vorbei. Die Planungsleiste zeigt die Route mit
Rollwegen, Länge und zu kreuzenden Pisten; Rechtsklick oder Rücktaste nimmt den letzten Punkt zurück, Enter gibt genau
diese Route frei, Esc bricht ab. Während des Pushbacks geplant ("after pushback, taxi …"), rollt das Flugzeug am Ende
des Schubs direkt los, ohne sich erst rollbereit zu melden; die geplante Route ist gestrichelt zu sehen.

**Bedingtes Line-up (J):** Statt am Haltepunkt zu warten, bis die Landung durch ist, gibst du die Freigabe vorab:
„behind landing Airbus A320 on short final, runway 25R, line up and wait behind“. Angeboten wird sie für einen Abflug auf
dem Weg zum oder am Haltepunkt, hinter dem nächsten Anflug (bis 6 NM) bzw. dem ausrollenden Flugzeug auf seiner
Startbahn oder hinter einem Abflug, der dort aufgerollt ist oder startet. Der Pilot rollt von selbst auf, sobald dieses
Flugzeug an seinem Einstieg vorbei ist oder die Piste verlassen hat; danach fehlt nur noch die Startfreigabe. Der
Streifen zeigt „Line-up hinter …“, A widerruft. Startet der Anflug durch oder bricht der Abflug ab, verfällt die
Bedingung, und der Pilot meldet sich wieder abflugbereit. Ist beim Aufrollen ein weiterer Anflug näher als 1 NM, gibt es
die üblichen Strafpunkte. Bei LVP gibt es keine bedingten Freigaben, weil der Pilot den Verkehr sehen muss.

**Notfälle** (auf der Weltkarte abschaltbar): Etwa alle 30–60 Minuten meldet ein Anflug einen Notfall. Bei **PAN PAN**
(medizinisch) will er Vorrang bei der Landung. Bei **MAYDAY** (Triebwerksausfall) bleibt er nach der Landung auf der
Piste stehen, bis die Feuerwehr fertig ist – die Piste ist dann einige Minuten gesperrt (Pistenstatus „GESPERRT“,
Alarmkarte mit Restzeit), nachfolgende Anflüge müssen umgeplant werden oder durchstarten. Sicher abgewickelte Notfälle
bringen 30 Bonuspunkte, ein Durchstarten des Notfalls kostet 30.

**Vogelschlag und Pistenkontrolle** (mit der Option „Notfälle“, etwa alle 45–90 Minuten): Ein Abflug meldet kurz nach
dem Abheben einen Vogelschlag (PAN PAN) und kehrt zur Landung zurück, oder ein gelandetes Flugzeug meldet Fremdkörper
auf der Bahn. Die Piste muss dann kontrolliert werden:
- Abflüge zu dieser Piste werden auf eine andere Startbahn umgeleitet („due to runway inspection, taxi to …“), neue
  Anflüge kommen auf andere Pisten.
- Das Kontrollfahrzeug **RUNWAY 1** fährt auf, sobald die Piste frei ist und kein Anflug mehr darauf unterwegs ist,
  fährt sie mit Rundumleuchte ab und meldet sie wieder frei. Solange ist die Piste gesperrt (rot markiert, Pistenstatus
  mit Restzeit, Alarmkarte); Start-, Line-up- und Kreuzungsfreigaben darauf kosten Punkte.
- Auch bei einem MAYDAY schickt die Anflugkontrolle keine neuen Anflüge mehr auf die Piste, auf der er stehen bleiben wird.

**Winddrehung und Pistenwechsel** (Option „Wetterwechsel“ auf der Weltkarte): Der Wind dreht während der Schicht langsam, und
ab und zu zieht eine Front durch, die ihn innerhalb von etwa 10 Minuten um 70–150° dreht (Funkmeldung, Kopfzeile
„Wind · Front“). Bei jeder deutlichen Änderung gibt es eine neue ATIS-Information. Gerät eine aktive Piste außerhalb der
Windgrenzen, erscheint die Alarmkarte **„Pistenwechsel empfohlen“**. Ein Klick darauf (oder auf „Pistenwechsel“ in der
Pistentabelle) stellt die Betriebsrichtung um:
- Abflüge am Stand, im Pushback und rollbereit bekommen die neue Startbahn. Rollende Abflüge erhalten eine neue Route
  („runway change, taxi to holding point …“), bei Bedarf mit 180°-Wende statt eines Backtracks über eine Piste.
- Anflüge im Endteil landen noch in der alten Richtung, die Pistentabelle zeigt sie als „auslaufend“.
- Neue Anflüge kommen erst, wenn kein Gegenverkehr mehr unterwegs ist. Ein Start gegen die Landerichtung eines
  Anflugs kostet 50 Punkte, die Startprognose nennt dann „Gegenanflug …“.

**Sicht, Wolken und LVP:** Mit dem Wetterwechsel ändern sich auch Sicht und Wolken. Fronten bringen Regen und tiefe
Wolken (IMC), bei schwachem Wind bildet sich manchmal Nebel, der nach 25–50 Minuten wieder aufreißt. Unter 1500 m
Sicht oder 500 ft Wolkenuntergrenze gelten **Low Visibility Procedures** (Badge „LVP“ oben und im Pistenbetrieb, Karte
im Dunst):
- Anflüge kommen mit mindestens 6 NM Abstand.
- Gerollt wird höchstens mit 10 kt.
- Kreuzungen müssen vor einem Anflug auf 3 NM erledigt sein, Line-up ist bis 2 NM und die Startfreigabe bis 3 NM
  erlaubt, sonst gibt es Strafpunkte.

**Verkehr: Simuliert oder Echt (live)** (Weltkarte): Mit „Echt (live)“ kommen die Anflüge aus dem aktuellen
ADS-B-Bild rund um den Flughafen (offene Daten von [adsb.lol](https://adsb.lol), ODbL 1.0, ohne Anmeldung). Jeder Flug,
der sich im Umkreis von 60 NM im Sinkflug auf den Platz zubewegt, meldet sich mit echtem Rufzeichen und Flugzeugtyp
etwa dann auf dem 10-NM-Endanflug, wenn er dort wirklich ankäme; ab da übernimmst du. Flugzeuge, die beim Start am
Boden stehen, belegen die Parkposition, die ihrer echten Position am nächsten liegt, und werden zu Abflügen.
- Abgerufen wird alle 2 Minuten, gesendet wird nur die Position des Flughafens.
- Herkunft, Ziel und das Funkrufzeichen unbekannter Airlines kommen aus der freien Routendatenbank [adsbdb.com](https://www.adsbdb.com); ist ein Flug dort nicht bekannt, bleibt „—“.
- Nachts, bei Nachtflugverbot, ohne Internet oder wenn der Dienst sein Tageslimit erreicht, füllt simulierter
  Verkehr auf. Das Badge „LIVE“ unter dem Stationsnamen zeigt den Status (Tooltip: Anzahl Flugzeuge, Live-Anflüge).
- Ein geladener Spielstand läuft mit simuliertem Verkehr weiter.

**Kreuzungsprognose:** Meldet ein Flugzeug „request crossing“, zeigt sein Kontrollstreifen „Kreuzen jetzt möglich“
oder „Kreuzen in m:ss (Landung …/Start …)“. Die Prognose rechnet mit den Strafpunktregeln: kein Start auf den
Kreuzungspunkt zu, die nächste Landung noch jenseits von 1,5 NM (LVP 3 NM) und weit genug draußen, dass das Flugzeug
die Bahn vorher verlassen hat.

**Flugzeuge** werden aus ihren echten Proportionen als hochaufgelöste Sprites vorgerendert (weißer Rumpf mit Rundung, graue Flügel mit Klappen, Gondeln mit Einlauf und Schubdüse, Cockpitscheiben) und geglättet gedreht dargestellt; die Statusfarbe ist ein farbiger Rand (in der Übersicht ein Farbton). Rumpf, gepfeilte Flügel, Leitwerk und die Triebwerke
dort, wo der Typ sie hat (unter den Flügeln, am Heck, Propeller an Flügel oder Nase, Mitteltriebwerk der MD-11,
Vierstrahler). Aus der Nähe kommen Cockpitscheiben, Positionslichter (rot links, grün rechts), Beacon bei laufenden
Triebwerken und Strobes auf der Piste dazu.

**Tag und Nacht:** Die Karte folgt dem echten Sonnenstand am Flughafen (Kopfzeile „Licht“: Tag, Dämmerung, Nacht; Klick
schaltet Automatik → fest Tag → fest Nacht). Nachts wird es dunkel und die Befeuerung leuchtet: Pistenrand- und
Mittellinienfeuer (gelbe Warnzone, rot-weiße Endfolge), grüne Schwellen und rote Pistenenden, Anflugbefeuerung mit
Lauflicht vor den Landebahnen, grüne Rollweg-Mittellinien, Lichtschein der Vorfeldmasten und beleuchtete Terminals.
Flugzeuge zeigen Positionslichter, Beacon und Strobes; im Anflug, beim Start und beim Rollen leuchten die Scheinwerfer
voraus. Schilder und Pistenkennungen bleiben gut lesbar.

**Vorfeld:** Beim Zurückschieben hängt ein Schlepper mit Schleppstange am Bugrad und fährt danach zur Seite weg. An
geparkten Flugzeugen fahren nach dem Andocken die Abfertigungsfahrzeuge vor – Bodenstromaggregat, Tankwagen unter dem
Flügel, Gepäckband, Gepäckschlepper mit Wagen und bei größeren Maschinen der Cateringwagen – und verschwinden wieder,
bevor der Abflug Pushback anfragt. Nachts mit orangen Rundumleuchten (nur in der Nahansicht).

**Tagesgang** (Option auf der Weltkarte, standardmäßig aus): Der simulierte Verkehr folgt der Ortszeit am Flughafen –
nachts ruhig, Spitzen am Morgen, mittags und am frühen Abend. Flughäfen mit Nachtflugverbot haben dann keinen Verkehr
(Frankfurt 23–5 Uhr, Zürich und Stuttgart 23:30–6 Uhr, Paris-Orly, Genf) oder nur vereinzelte Flüge (Heathrow,
Düsseldorf, Hamburg, München, Amsterdam). Die Kopfzeile zeigt die Ortszeit, während der Nachtruhe orange. Echtverkehr
folgt ohnehin der Realität.

**Funk:** Tower und Piloten sind zu hören (Sprachausgabe des Systems: Windows-Stimmen, macOS `say`, Linux `espeak-ng`; standardmäßig an, F2 schaltet ab). Jede Meldung klingt
wie über Flugfunk: schmales Frequenzband, leichte Übersteuerung, Rauschen, das Klicken der Sendetaste und das
Rauschen beim Loslassen. Jeder Pilot hat seine eigene Stimmlage und Funkqualität, der Tower klingt klarer. Wie auf
einer echten Frequenz spricht immer nur einer; im Funkfenster steht, wer gerade sendet (RX Pilot / TX Tower). Rechts
darüber stellst du die Lautstärke ein und ob du die eigenen Tower-Ansagen mithörst („TWR mithören“, aus: nur Piloten).
Piloten warten, bis die Frequenz frei ist; gelegentlich rufen zwei gleichzeitig (Pfeifen, „blocked, say again“, beide
rufen erneut), und ein Pilot mit schwachem Funk fragt „say again“ – der Tower wiederholt dann die Anweisung. Das betrifft
nur den Funk, nicht den Verkehr.

**Schichtbericht (Esc):** Note (1 sehr gut … 6 ungenügend, aus dem Anteil der Abzüge an den Bonuspunkten; eine Kollision
bedeutet höchstens eine 5) mit Begründung, Punkte, Landungen, Abflüge, Durchstarter, Bonus und Abzüge, dazu die Abzüge nach Ursache
und die Wartezeit bis zur Antwort je Anfragetyp (Anzahl, Durchschnitt, Maximum). Von dort aus wird gespeichert oder
die Schicht beendet. Der Bericht wird mit dem Spielstand gesichert. Beim Beenden kommt die Schicht in die Bestwerte des
Flughafens (ab 10 Minuten); die Weltkarte zeigt den Bestwert beim Flughafen.

**Einstellungen** wie Verkehrsaufkommen, Echtwetter, Sprachausgabe, Kartenausschnitt, zuletzt gewählter Flughafen
und Fenstergröße merkt sich das Spiel in `%LOCALAPPDATA%\TowerSim\settings.json`.

## Simulierte Abläufe und Regeln

- Ankünfte melden sich etwa 10 NM vor der Schwelle auf dem ILS. Ohne Landefreigabe starten sie bei 0,35 NM durch, ebenso bei belegter Piste.
- Nach der Landung wählt der Pilot einen Abrollweg passend zu Bremsweg und Lage der Parkposition. Du kannst einen bestimmten Abrollweg vorgeben.
- Rollrouten folgen dem echten Rollwegnetz, ohne Wenden auf der Rollbahn. Gegenverkehr wird umgangen oder rechtzeitig vor dem gemeinsamen Abschnitt abgewartet, Haltepunkte vor Pisten werden automatisch erkannt, und für jede Pistenkreuzung braucht es eine Freigabe.
- Eine Pistenkreuzung gilt auch dann als Konflikt (Prognose im Streifen, Strafpunkte), wenn an der Kreuzungsstelle ein Flugzeug aufgerollt ist oder dorthin aufrollen soll – geprüft wird der tatsächliche Weg über die Piste, nicht nur der Haltepunkt.
- Pisten anderer Flugplätze in den Kartendaten (Nachbarfelder, Hubschrauberplätze) und kurze Stummelpisten werden ausgefiltert. Flughäfen mit vier Pistenrichtungen bei passendem Wind (z. B. Paris CDG) nutzen außen Landungen, innen Starts.
- Der Anflug lässt Lücken: Warten auf einer gemischt genutzten Piste Abflüge, folgt die nächste Landung frühestens 3½ Minuten nach der vorigen, stehen dort zwei oder mehr in der Schlange, frühestens 4½ Minuten; wartet jemand vor einer Landebahn aufs Kreuzen, frühestens 2½ Minuten danach. So bleiben Starts und Kreuzungen auch bei dichtem Anflugstrom möglich.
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
`--wind 250/12` legt den Wind fest (sonst 090/4). `--weather` schaltet die Winddrehung ein, `--wxshift 30 250/14` lässt nach 30 Minuten eine Front auf 250/14 drehen (der Testlotse wechselt dann die Pisten), `--fog 20` lässt nach 20 Minuten Nebel (400 m) für 30 Minuten aufziehen, `--birdstrike 10` / `--debris 10` lösen nach 10 Minuten einen Vogelschlag / eine Fremdkörpermeldung aus, `--daily --starthour 20` testet den Tagesgang ab 20 Uhr Ortszeit, mit `--cond` gibt der Testlotse bedingte Line-ups hinter landendem Verkehr, `--plantest` plant Rollrouten mit zufälligen Wegpunkten und Einstiegen, `--savetest 30` speichert nach 30 Minuten, lädt neu und vergleicht (mit `TS_SAVEKEEP=datei.json` bleibt der Spielstand liegen, zum Öffnen mit `--load`). Am Ende stehen die Wartezeiten je Anfrageart (`WAIT`), jede Wartezeit über 4 Minuten als `LONGWAIT`, die Abflug-Wartezeit je Piste (`DEPRWY`) und jedes stehende Flugzeug mit seiner Standzeit (`stopped … for=`). `TS_TRACE=CS1,CS2` verfolgt einzelne Flugzeuge mit Status, Befehlen und den Gründen gegen eine Startfreigabe (`DEP-WHY`).

## Projektstruktur

```
Core/     Geometrie und lokale Projektion
Data/     Downloads und Cache, OurAirports, OSM/Overpass, METAR, Weltkarte, Flugzeug- und Airline-Datenbank
Sim/      Layout-Aufbau (Graph, Pisten, Stände), Routing, Flugzeuge, Simulation, Funk und Phraseologie
UI/       Weltkarte, Tower-Ansicht, GUI-Helfer
```
