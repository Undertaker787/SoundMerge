# CLAUDE.md – SoundMerge

Audio-Steckbrett für Windows (C# / .NET 9 / WPF, keine Fremdpakete, kein NuGet). Links Input, Mitte Merge, rechts Output –
aufgebaut nach Undertakers Papierskizze vom 23.11.2026. Stand 0.2.0 (Übersicht: Raster-Leitungen, Farben, Tabelle).
Repo: github.com/Undertaker787/SoundMerge (privat). Commits: eine Sache je Commit, Präfix nach Bereich
(`app:`, `audio:`, `ui:`, `tools:`, `repo:`), Autor = GitHub-noreply-Adresse (nur lokal im Repo gesetzt).

## Befehle
```powershell
dotnet build -c Release                                                  # bauen
dotnet publish -c Release -o app                                         # fertige Fassung (Verknüpfung zeigt auf app\SoundMerge.exe)
.\bin\Release\net9.0-windows\SoundMerge.exe --selftest                   # Ton + Oberfläche, Exitcode = Zahl der Fehler
.\bin\Release\net9.0-windows\SoundMerge.exe --glitch 20                  # Kabel allein gegen Mischer (data\selftest\glitch.txt)
.\bin\Release\net9.0-windows\SoundMerge.exe --sessions                   # wer spielt auf welchem Gerät (data\selftest\sessions.txt)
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
  Linie, liegen sie in Spuren daneben (0/−8/+8 px), sonst nächste Linie; Wahl nach wenigsten Kreuzungen, Überlappen und
  Durch-Kästen verboten, senkrecht nie in der Merge-Spalte. Am Anschluss fächern sie per S-Kurve auf (sortiert nach
  Ziel-Höhe → keine Kreuzung am Anschluss). Entwürfe: Design-Canvas „SoundMerge – Übersicht“ (Artifact, B+ = gebaut).
- Bedienung (Undertakers Wünsche 23.11.): Leitung kurz hinter einem Anschluss packen (< 70 px, Griffe bei Auswahl/Hover) →
  umstecken, ins Leere = bleibt. Stumm = grau gepunktet, „stumm“-Schild nur bei Hover/Auswahl; Auswahl = heller, breiter,
  Schein (kein gestrichelter Rahmen). Leiste unten ohne „Programm …“/„Verbinden …“ (Doppelklick/Ziehen/Rechtsklick);
  „Entfernen“ rot und nur durch Halten (`HoldButton`, 1,5 s).
- Farbe = Quelle, fest in `Node.Color` (einmal vergeben, bleibt beim Umbauen). Virtual Inputs = Akzent. Im Betrieb zeigt die
  Deckkraft den Pegel. Geräte ohne Leitung sind je Spalte eingeklappt („3 Geräte ohne Leitung“; beim Ziehen klappt es auf).
- Alles intern 48 kHz Float Stereo; Windows wandelt (AUTOCONVERTPCM). Virtual Inputs sind rein rechnerisch: je (Quelle, Ziel)
  eine Leitung, Verstärkung = Summe über alle Wege.

## Grundsätze
- **Kein eigener Treiber.** Virtuelles Mikro = vorhandenes virtuelles Kabel (VB-CABLE). Eigene Kernel-Treiber bräuchten eine
  Microsoft-Signatur oder den Testmodus; der verträgt sich nicht mit Riot Vanguard (ist installiert).
- Anzahl Virtual Inputs, die als Mikro sichtbar sind = Anzahl installierter Kabel. Ohne Kabel nur Mischung.
- Programm → Gerät: erste Leitung spielt das Programm selbst (direkt, ohne Verzögerung), jede weitere ist eine Kopie.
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
15. `Slider.IsMoveToPointEnabled` springt nur – zum Weiterziehen danach dem Thumb ein MouseLeftButtonDown schicken.

## Startaufbau
Skizze + Undertakers Ergänzung: Spotify, DJ Pro (`djayapp.exe`, Store), Opera (Leitung ins Virtual Input anfangs stumm) · Discord, Fortnite.
Auswahl „+ Programm“: laufende, bekannte (`Apps.Known`), Datei, oder Dateiname eintippen (Store-Programme).
AudioRelay-Paar ist kein Kabel (gemessen mit `--pairs`).

## Offen
- Minecraft mit Sprach-Mod: als Output-Programm `javaw.exe` („Minecraft Java“ in der Auswahl) oder im Mod „CABLE Output“ wählen.
  Alle Java-Programme heißen so – noch nicht unterscheidbar.
- Mit echtem Spotify/Discord/Spiel ausprobieren (bisher nur Hilfsprozesse).
- Tray-Symbol, Stumm-Taste als globaler Hotkey, Ducking (Musik leiser beim Sprechen), Rauschunterdrückung.
- **Cyberpunk-Stil** (Undertakers Wunsch, wenn das Technische fertig ist): eckige 45°-Leitungen wie Leiterbahnen auf einer
  Platine, Neon-Farben. Router hat dafür schon die Form (Ecken nur in `Router.Geometry` tauschen).
- Discord: Klingeln und Gespräch getrennt als zwei Quellen (über die Prozesse, siehe Falle 11) – nur falls gewünscht.
- Browser: Process Loopback nimmt alle Tabs zusammen; Discord alle Freunde zusammen (nicht einzeln trennbar).
