# CLAUDE.md – SoundMerge

Audio-Steckbrett für Windows (C# / .NET 9 / WPF, keine Fremdpakete, kein NuGet). Links Input, Mitte Merge, rechts Output –
aufgebaut nach Undertakers Papierskizze vom 23.11.2026. Stand 0.2.0 (Übersicht: Raster-Leitungen, Farben, Tabelle).
Repo: github.com/Undertaker787/SoundMerge (privat). Commits: eine Sache je Commit, Präfix nach Bereich
(`app:`, `audio:`, `ui:`, `tools:`, `repo:`), Autor `Undertaker787 <Undertaker787@users.noreply.github.com>`, im Text „Undertaker“ – nie Klarname.

## Befehle
```powershell
dotnet build -c Release                                                  # bauen
dotnet publish -c Release -o app                                         # fertige Fassung (Verknüpfung zeigt auf app\SoundMerge.exe)
.\bin\Release\net9.0-windows\SoundMerge.exe --selftest                   # Ton + Oberfläche, Exitcode = Zahl der Fehler
.\bin\Release\net9.0-windows\SoundMerge.exe --glitch 20                  # Kabel allein gegen Mischer (data\selftest\glitch.txt)
.\bin\Release\net9.0-windows\SoundMerge.exe --sessions                   # wer spielt auf welchem Gerät (data\selftest\sessions.txt)
.\bin\Release\net9.0-windows\SoundMerge.exe --contains spotify.exe "CABLE Output"   # steckt der Programmton im Gerät? (contains.txt)
.\bin\Release\net9.0-windows\SoundMerge.exe --level "CABLE Output"       # Pegel je Sekunde (level.txt)
.\bin\Release\net9.0-windows\SoundMerge.exe --record "CABLE Output" 8    # 8 s als WAV (aufnahme.wav) – was z. B. Fortnite hört
powershell -NoProfile -ExecutionPolicy Bypass -File tools\make_shortcut.ps1
python -I tools\make_icon.py
```
Selbsttest: nur virtuelle Geräte, nichts hörbar, kein Fokus, eigene Daten in `data\selftest` (engine.txt, ui.txt, PNGs).
Umleitungen testet er nur an eigenen Hilfsprozessen (`SmTestTon.exe`, lautlos).

## Aufbau
- `src/Audio/Com.cs` WASAPI-Schnittstellen · `Devices.cs` Geräte + Kabel-Erkennung · `Streams.cs` Source (Mikro, Mitschnitt
  eines Geräts, Ton eines Programms über Process Loopback) und Sink (Mischen, Begrenzer) · `Link.cs` Leitung = Ringpuffer mit
  Taktausgleich · `Apps.cs` Prozesse/Sitzungen + `AppRouting` (Windows-Zuordnung Programm → Gerät) · `Mixer.cs` Graph → Ströme,
  eigener MTA-Thread; `RoutingGuard` merkt sich alte Zuordnungen (`data\routing.json`) und stellt sie zurück.
- `src/Model.cs` Graph, Regeln (`Graph.Why`: Rückkopplung, Echo, belegtes Kabel), Profile (`data\profiles\*.json`).
- `src/UI/` `Board.cs` Brett · `Router.cs` Leitungsführung · `NodeView.cs` Kasten · `TableView.cs` Tabelle (zweite Ansicht,
  `Settings.View`) · `MainWindow.cs` Rest · `Theme.xaml` Farbrollen (+ `Src0..7` Leitungsfarben).
- **Leitungen (Router):** waagerecht → senkrecht auf einer Rasterlinie (alle 40 px) → waagerecht. Teilen sich Leitungen eine
  Linie, liegen sie in Spuren daneben (0/±8/±16 px), sonst nächste Linie; Wahl nach wenigsten Kreuzungen, Überlappen und
  Durch-Kästen verboten, senkrecht nie in der Merge-Spalte. Am Anschluss fächern sie per S-Kurve auf (sortiert nach
  Ziel-Höhe → keine Kreuzung am Anschluss). Entwürfe: Design-Canvas „SoundMerge – Übersicht“ (Artifact, B+ = gebaut).
- Bedienung (Undertakers Wünsche 23.11.): Leitung kurz hinter einem Anschluss packen (< 70 px, Griffe bei Auswahl/Hover) →
  umstecken, ins Leere = bleibt. Stumm = grau gepunktet, „stumm“-Schild nur bei Hover/Auswahl; Auswahl = heller, breiter,
  Schein (kein gestrichelter Rahmen). Leiste unten (`NodeGrid`: ein Raster für „Gesamt“ + Verbindungen des gewählten
  Kastens, Regler bündig) ohne „Programm …“/„Verbinden …“/„Kabel …“ (Doppelklick/Ziehen/Rechtsklick);
  „Entfernen“ rot und nur durch Halten (`HoldButton`, 1,5 s).
- **Stile** (`Themes.cs`, Knopf mit Palette in der Titelleiste, `Settings.Theme`): Standard (rund, Koralle), Neon Rot
  (Rot auf Rot) und Neon Gelb/Blau – die Neon-Stile eckig (`R.Angular`): 45°-Leitungen, Rauten-Anschlüsse, Lötpunkte im
  Raster, abgeschnittene Kasten-Ecken, Bahnschrift, Großschrift. Theme.xaml greift auf Farben/Ecken per DynamicResource
  zu; `Themes.Apply` legt ein Wörterbuch dahinter. Im Code gebaute Teile holen Farben beim Bauen (`R.B`) → Stilwechsel
  baut die Oberfläche im selben Fenster neu (`MainWindow.Restyle` → `BuildUi`; Fenster-Ereignisse, Mischer-Abos und
  Timer stehen nur im Konstruktor) – früher neues Fenster = sah aus wie Schließen und Neustarten.
- Farbe = Quelle, fest in `Node.Color` (einmal vergeben, bleibt beim Umbauen). Virtual Inputs = Akzent. Im Betrieb zeigt die
  Deckkraft den Pegel. Geräte ohne Leitung sind je Spalte eingeklappt („3 Geräte ohne Leitung“; beim Ziehen klappt es auf).
- Alles intern 48 kHz Float Stereo; Windows wandelt (AUTOCONVERTPCM). Virtual Inputs sind rein rechnerisch: je (Quelle, Ziel)
  eine Leitung, Verstärkung = Summe über alle Wege.

## Grundsätze
- **Kein eigener Treiber.** Virtuelles Mikro = vorhandenes virtuelles Kabel (VB-CABLE). Eigene Kernel-Treiber bräuchten eine
  Microsoft-Signatur oder den Testmodus; der verträgt sich nicht mit Riot Vanguard (ist installiert).
- Anzahl Virtual Inputs, die als Mikro sichtbar sind = Anzahl installierter Kabel. Ohne Kabel nur Mischung.
- Programm → Gerät: eine Leitung spielt das Programm selbst (direkt, ohne Verzögerung; die erste nicht stumme), jede
  weitere ist eine Kopie. Jede Leitung hat eigene Lautstärke/Stumm (Leiste unten zeigt nur die des gewählten Kastens).
- Beim Stoppen/Beenden immer alles zurückstellen. Erster Start ist aus.

## Fallen (alle schon passiert)
1. `ActivateAudioInterfaceAsync`: das Operations-Objekt hält den Mitschnitt offen → `FinalReleaseComObject(op)`.
2. Füllstand der Leitung muss > Schreibblock + Leseblock sein (2×10 ms), sonst reißt sie beim Phasenwechsel der Takte ab.
3. `Thread.Sleep` taugt nicht als Tongenerator (15-ms-Schübe) → `timeBeginPeriod(1)` im Testton.
4. Frequenz-Messung: der Taktausgleich verschiebt Töne um ~0,2 Hz → Goertzel über ±1,5 Hz suchen.
5. `GetFlattenedPathGeometry` auf ungefüllten StreamGeometry-Figuren ist leer (Punkt 0,0) → `PathGeometry.CreateFromGeometry`.
6. Input- und Output-Zeilen nie auf gleicher Höhe: zwei Leitungen sähen aus wie eine (Layout sucht den Versatz).
7. VB-CABLE liefert unter Spiellast (Fortnite) gelegentlich ~10 ms Stille – auch ohne Mischer (`--glitch`). Der Test zählt
   das getrennt als HINWEIS.
8. Große Bash-Heredocs scheitern hier („unexpected EOF“) → Dateien mit dem Schreibwerkzeug anlegen.
9. Zwei Leitungen auf derselben Rasterlinie direkt hintereinander (eine endet nach oben, die nächste beginnt nach unten)
   sehen aus wie eine durchgehende → Router verlangt 20 px Abstand auf derselben Linie.
10. Überlappungs-Test: `StrokeContains` trifft auch Kreuzungen → erst ab mehreren Treffern hintereinander zählt es.
11. Discord hat mehrere Tonwege: Gespräch (Renderer-Prozess) aufs in Discord gewählte Gerät, Klingeln/Hinweise
    (Audio-Dienst-Prozess) auf Windows-Standard. Die Umleitung je Programm erfasst nur „Standard“ → Hinweis am Kasten.
12. Läuft SoundMerge selbst (aus `app\`), sind Kabel-Tests übersprungen und `app\` ist gesperrt (Veröffentlichen erst nach Beenden).
13. „Minenfeld“ beim Ziehen: Ecken-Rundung mit Teilstück der Länge 0 (Maus auf Höhe des Anschlusses) → `Normalize()` gibt
    NaN, die gestrichelte Linie zerfällt in verstreute Punkte. Ziehen-Linie ist jetzt eine Bézier-Kurve ohne Striche.
14. Eigene Unterklasse von `Button` (HoldButton) bekommt den impliziten Button-Stil nicht → `SetResourceReference(StyleProperty, typeof(Button))`.
15. `Slider.IsMoveToPointEnabled` springt nur, und ein nachgeschobenes MouseLeftButtonDown an den Thumb hilft nicht →
    `MainWindow.DragAnywhere` macht Klicken + Ziehen selbst (Track.ValueFromPoint, Maus einfangen).
16. **Direktleitung ignorierte Stumm:** welche Leitung „direkt“ ist, hing an der Reihenfolge (Headset-Leitung neu gezogen →
    Soundbar wurde direkt, Stumm wirkungslos, dazu Kopie mit Verzögerung = doppelter Ton). Jetzt: erste nicht stumme
    (`Graph.NativeOf`), Lautstärke/Stumm über die Windows-Programmlautstärke (`VolumeGuard`, `data\volume.json`).
17. Process Loopback nimmt NACH der Programm-Lautstärke auf (gemessen, exakt linear bis −80 dB) → der Mischer gleicht
    den Mitschnitt mit 1/Lautstärke aus; „stumm“ heißt deshalb −80 dB, solange es noch andere Wege gibt.
19. Fenster gleich maximiert erzeugt (Start oder Stilwechsel) → `StateChanged` kommt nicht, der Rand für den Überstand
    fehlte, alles war zu groß/abgeschnitten. `FitMaximized` rechnet den Überstand aus Fenster- und Arbeitsbereich und
    läuft auch bei `Loaded`.
18. PowerShell 5.1: `Get-Content -Raw` ohne `-Encoding utf8` liest UTF-8 ohne BOM als ANSI → nach dem Zurückschreiben
    doppelt kodierte Umlaute („GerÃ¤te“). Für Ersetzungen Python oder das Edit-Werkzeug nehmen.
20. Schmales Fenster (960 px): zwischen Input-Spalte und Virtual Input passt nur eine Rasterlinie → mit nur 3 Spuren und
    14 px Abstand zur Auffächerung fand der Router keinen freien Platz und legte eine Leitung genau unter eine andere.
    Jetzt 5 Spuren, 6 px Abstand, Ecke wird dort enger. Der Selbsttest prüft „kein gemeinsames Stück“ bei 960/1220/1920 px
    und misst dabei in Pixeln (ab 8 px am Stück) – in Proben gezählt galt eine schräge Kreuzung kurzer Leitungen als Stück.

## Startaufbau
Skizze + Undertakers Ergänzung: Spotify, DJ Pro (`djayapp.exe`, Store), Opera (Leitung ins Virtual Input anfangs stumm) · Discord, Fortnite.
Auswahl „+ Programm“: laufende, bekannte (`Apps.Known`), Datei, oder Dateiname eintippen (Store-Programme).
AudioRelay-Paar ist kein Kabel (gemessen mit `--pairs`).

## Offen
- Minecraft mit Sprach-Mod: als Output-Programm `javaw.exe` („Minecraft Java“ in der Auswahl) oder im Mod „CABLE Output“ wählen.
  Alle Java-Programme heißen so – noch nicht unterscheidbar.
- Mit echtem Spotify/Discord/Spiel ausprobieren (bisher nur Hilfsprozesse). 23.11.: Fortnite nimmt „CABLE Output“, Spotify
  steckt nachweislich im Kabel (`--contains` 0,62) – bei Undertakers Mitspielern kam trotzdem nur die Stimme an. Vermutung:
  Fortnites Sprachchat (Sprachaktivierung/Rauschfilter/Push-to-Talk) filtert Musik heraus – noch nicht bestätigt.
  `--contains` öffnet das Gerät jetzt zusätzlich „wie ein Sprachchat“ (Kategorie Kommunikation): 0,93 wie normal →
  Windows selbst filtert nichts. Zweite Vermutung: Echo-Unterdrückung, weil Spotify zugleich auf „Lautsprecher“
  (Standardgerät, dort spielt auch Fortnite) läuft. Test für Undertaker: Spotify→Lautsprecher stumm, nur →Virtual Input.
- Tray-Symbol, Stumm-Taste als globaler Hotkey, Ducking (Musik leiser beim Sprechen), Rauschunterdrückung.
- Discord: Klingeln und Gespräch getrennt als zwei Quellen (über die Prozesse, siehe Falle 11) – nur falls gewünscht.
- Browser: Process Loopback nimmt alle Tabs zusammen; Discord alle Freunde zusammen (nicht einzeln trennbar).
