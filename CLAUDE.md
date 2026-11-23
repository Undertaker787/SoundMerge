# CLAUDE.md – SoundMerge

Audio-Steckbrett für Windows (C# / .NET 9 / WPF, keine Fremdpakete, kein NuGet). Links Input, Mitte Merge, rechts Output –
aufgebaut nach Undertakers Papierskizze vom 23.11.2026. Stand 0.1.0 (erste Fassung).
Repo: github.com/Undertaker787/SoundMerge (privat). Commits: eine Sache je Commit, Präfix nach Bereich
(`app:`, `audio:`, `ui:`, `tools:`, `repo:`), Autor = GitHub-noreply-Adresse (nur lokal im Repo gesetzt).

## Befehle
```powershell
dotnet build -c Release                                                  # bauen
dotnet publish -c Release -o app                                         # fertige Fassung (Verknüpfung zeigt auf app\SoundMerge.exe)
.\bin\Release\net9.0-windows\SoundMerge.exe --selftest                   # Ton + Oberfläche, Exitcode = Zahl der Fehler
.\bin\Release\net9.0-windows\SoundMerge.exe --glitch 20                  # Kabel allein gegen Mischer (data\selftest\glitch.txt)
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
- `src/UI/` `Board.cs` Brett + Leitungen · `NodeView.cs` Kasten · `MainWindow.cs` Rest · `Theme.xaml` Farbrollen.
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

## Startaufbau
Skizze + Undertakers Ergänzung: Spotify, DJ Pro (`djayapp.exe`, Store), Opera (Leitung ins Virtual Input anfangs stumm) · Discord, Fortnite.
Auswahl „+ Programm“: laufende, bekannte (`Apps.Known`), Datei, oder Dateiname eintippen (Store-Programme).
AudioRelay-Paar ist kein Kabel (gemessen mit `--pairs`).

## Offen
- Minecraft mit Sprach-Mod: als Output-Programm `javaw.exe` („Minecraft Java“ in der Auswahl) oder im Mod „CABLE Output“ wählen.
  Alle Java-Programme heißen so – noch nicht unterscheidbar.
- Mit echtem Spotify/Discord/Spiel ausprobieren (bisher nur Hilfsprozesse).
- Tray-Symbol, Stumm-Taste als globaler Hotkey, Ducking (Musik leiser beim Sprechen), Rauschunterdrückung.
- Browser: Process Loopback nimmt alle Tabs zusammen; Discord alle Freunde zusammen (nicht einzeln trennbar).
