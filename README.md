<img src="assets/screenshot.png" alt="SoundMerge" width="720">

# SoundMerge

Audio-Steckbrett für Windows: Mikro, Programme (Spotify, Browser, djay Pro …) und Geräte links, in der Mitte zu
**Virtual Inputs** zusammenmischen, rechts an Discord, Spiele oder Kopfhörer weitergeben – per Ziehen verbinden.

- Ton einzelner Programme abgreifen (Process Loopback), Mikro und Gerätemitschnitt dazumischen
- Programme direkt auf ein anderes Gerät umleiten; beim Stoppen wird alles zurückgestellt
- Virtual Input = vorhandenes virtuelles Kabel (z. B. VB-CABLE), erscheint in Discord/Spielen als Mikrofon
- Übersichtlich: Farbe je Quelle, Leitungen auf einem unsichtbaren Raster (nie übereinander), Geräte ohne Leitung eingeklappt
- Zweite Ansicht als Tabelle: jede mögliche Verbindung ein Feld, rechts „was am Ende ankommt“
- Stumm, Pegel und Lautstärke je Leitung, Profile, Rückgängig/Wiederholen
- Regeln gegen Rückkopplung und Echo

C# / .NET 9 / WPF, ohne Fremdpakete.

```powershell
dotnet publish -c Release -o app
.\app\SoundMerge.exe
```

Selbsttest (nur virtuelle Geräte, nichts hörbar): `SoundMerge.exe --selftest` – Exitcode = Zahl der Fehler.
Details zu Aufbau und Fallen: [CLAUDE.md](CLAUDE.md).
