# Statusleiste und Bildrate

Jede Stream-Sitzung (RDP über die eigene Engine) kann eine kleine **Statusleiste** zeigen und die **Bildrate** begrenzen. Beides gilt je Sitzung,
nichts davon belastet den Normalfall.

## Statusleiste

Sie zeigt sechs Werte, einmal je Sekunde aktualisiert:

| Wert | Quelle |
|---|---|
| Bilder/s | gezeichnete Bilder in der letzten Sekunde (Zähler im Dekodierer-Ausgang) |
| Reaktion | Zeit von Klick, Taste oder Mausrad bis zum nächsten Bild, Median der letzten neun Eingaben; „–“, wenn seit 20 s keine Eingabe ein Bild ausgelöst hat |
| Daten | empfangene Bytes je Sekunde (alle Nachrichten der Sitzung, auch Nachbesserung und Ton) |
| Auflösung | Größe des Desktops am Ziel |
| Kodierer | was der Server meldet (Nachricht 30), zum Beispiel „OpenH264 2.4.1 (H.264)“ oder ein GPU-Kodierer |
| Bildrate | die gewählte Stufe (siehe unten) |

- **Desktop:** Menü „Ansicht“ → „Statusleiste“. Sie liegt als Fußzeile am unteren Rand des Sitzungsfensters, über dem Bild (die Fläche des Desktops
  wird dadurch nicht kleiner, es gibt keine neue Auflösung).
- **Handy:** Sitzungsmenü → „Leistung anzeigen“; ein kleines Overlay oben links im Bild.
- Die Wahl gilt für alle Sitzungen und wird im Browser gemerkt (`pd.perf`). Im Pop-out-Fenster gibt es denselben Schalter.

**Kosten:** zwei Zähler und ein Zeitstempel je Bild bzw. Nachricht im Client (`perf.js`, `stream.js`), nichts auf dem Server. Gerechnet wird nur,
solange die Leiste sichtbar ist und die Sitzung im Vordergrund liegt (`statusbar.js`, ein Zeitgeber von einer Sekunde, sonst keiner).

**Genauigkeit der Reaktionszeit:** Sie misst, wann nach der Eingabe das erste Bild mit höherer Folgenummer gezeichnet wird. Ein Bild, das der Server schon
vor der Eingabe kodiert hatte und das erst danach ankommt, zählt mit; das gibt in seltenen Fällen etwas zu kurze Werte. Eine Eingabe, auf die kein
Bild folgt (Klick auf eine ruhende Fläche), gibt keinen Wert: nach 1,5 s verfällt sie. Ein Ping ohne Bildänderung wird bewusst nicht gesendet (keine
zusätzliche Last, keine neue Nachricht für etwas, das der Benutzer ohnehin an seiner Eingabe spürt).

## Bildrate wählen

Je Sitzung fünf Stufen; **Automatisch** ist der Standard und verhält sich wie bisher (kein festes Intervall, die Leitungsmessung `LinkPacer` und der
Kodierer bestimmen Bitrate und Tempo):

| Stufe | kleinster Abstand zwischen Bildern | Bitrate-Obergrenze |
|---|---|---|
| Automatisch | keiner | konfigurierte Höchstrate (`MaxKilobitsPerSecond` des Ziels) |
| 60 Bilder/s | 16 ms | wie Automatisch |
| 30 Bilder/s | 33 ms | wie Automatisch |
| Sparsam | 66 ms (15 Bilder/s) | 35 % der Höchstrate, mindestens 600 kbit/s |
| Schnellste Reaktion | keiner, und kein Warten auf den Kodierer | wie Automatisch, aber nur 0,15 s Puffer und höchstens 2 Bilder unterwegs |

- **Wo:** Desktop: Menü „Ansicht“ → „Bildrate“; Handy: Sitzungsmenü → „Bildrate“ (tippen schaltet weiter). Die Wahl wird je Verbindung gemerkt
  (`pd.q.<Verbindung>`) und nach jedem Verbinden und Wiederaufnehmen erneut gesendet.
- **Protokoll:** Browser → Server, Nachricht **31** `stufe(1)` (0 automatisch, 1 = 60, 2 = 30, 3 sparsam, 4 schnellste Reaktion), siehe `ScreenProtocol.cs`. Unbekannte Stufen und zu
  kurze Nachrichten werden ignoriert. Der Server behält die Stufe bis zur nächsten Nachricht (auch wenn der Browser mit Sitzungserhalt wechselt).
- **Wirkung im Server** (`ScreenStream.SetQuality`, `StreamQualityPolicy`): die Kodierschleife wartet nach einem Bild mindestens den Abstand der Stufe
  (zusätzlich zum Rat des Kodierers, der größere gilt); bei „Sparsam“ geht die Bitrate-Obergrenze entsprechend herunter. Die Stufe ist eine
  **Obergrenze**: die Leitungsmessung darf die Bitrate weiter darunter senken, nie darüber. Schlüsselbilder (erstes Bild, Größenwechsel, Anforderung des
  Browsers) und die Wiederholungen, die ein ruhendes Bild scharf machen, halten den Abstand nicht ein: ein neuer Bildinhalt wartet nie auf die Stufe.
- **Grenzen:** „60“ und „30“ begrenzen nur nach oben; was das Ziel liefert (xrdp meldet in der Praxis rund 25 Aktualisierungen je Sekunde), bleibt die
  obere Schranke. Werden die Bilder des Servers durchgereicht (RDPGFX, `JULOS_RDP_GFX`, siehe [RDPGFX.md](RDPGFX.md)), gibt es nichts zu begrenzen, die Stufe
  hat dann keine Wirkung.
- **Tests:** `tests/JulOS.Display.Tests/Stream/StreamQualityTests.cs` (Protokoll, Zahlen der Stufen, Begrenzung der Bitrate im Stream, Puffer des
  RateControllers), `tests/frontend/perf.test.mjs` (Zähler, Reaktionszeit, Stufen).

## Schnellste Reaktion

Die Idee stammt aus einem fremden Projekt („fast“, 2026-11); gebaut ist sie hier eigenständig. Drei Dinge ändern sich gegenüber „Automatisch“, alles andere bleibt
(Bitrate, Leitungsmessung, Nachbesserung):

- **Kleiner Puffer:** der `RateController` hält 0,15 s Bitrate vor statt 0,5 s (`StreamQualityPolicy.BucketSeconds`, `RateController.SetBucketSeconds`;
  die Überziehung für ruhende Bilder schrumpft im selben Verhältnis). Auf einer knappen Leitung steht damit weniger Bild vor einer Eingabe in der Schlange;
  dafür wird ein großer Bildwechsel früher grob.
- **Höchstens 2 Bilder unterwegs** statt 3 (`StreamQualityPolicy.MaxInFlight`); die Leitungsmessung darf weiter auf 1 gehen.
- **Kein Warten auf den Kodierer:** bei viel Bewegung bittet der Kodierer sonst um weniger Bilder (`SuggestedInterval`); diese Stufe folgt der Bitte nicht.

Die Stufe gilt sofort (der Eimer des laufenden Kodierers wird umgestellt, ein neuer Kodierer bekommt ihn beim Anlegen). Nur der eigene Software-Kodierer
hat einen Eimer; der GPU-Kodierer (VAAPI) regelt seine Bitrate selbst, dort wirken nur die 2 Bilder und das Nicht-Warten.

**Gemessen** am 25.11.2026 auf der Test-Instanz (xrdp-Test-Desktop, 816 x 562, Browser-Fenster der Claude-App im Hintergrund, Rechner stark ausgelastet: Last 14 bis 47
auf 6 Kernen). Klick bis Farbwechsel des Messquadrats auf dem Canvas (`deploy/dev/bench`, `probe_gtk.py`), je Runde 15 Klicks, die Stufen abwechselnd:

| Leitung, Last | Automatisch, Median (p90) | Schnellste Reaktion, Median (p90) |
|---|---|---|
| lokal, bewegtes Testbild | 61 (129), 47 (61), 45 (59) ms | 46 (95), 49 (81), 46 (57) ms |
| 3 Mbit/s und 30 ms je Richtung (`slowproxy.py`), Rauschen als Video | 538 (784), 664 (901), 629 (1020) ms | 287 (356), 305 (440), 269 (336) ms |

Auf der langsamen Leitung halbiert die Stufe die Reaktionszeit bei gleicher Bildrate (5 bis 6 Bilder/s) und gleicher Datenrate (2,6 Mbit/s); in einer von
drei Runden kamen 2 von 15 Klicks nicht innerhalb von 3 s an (bei „Automatisch“ keiner). Lokal ist kein Unterschied messbar. Die Reaktionszeit der
Statusleiste (Taste bis zum nächsten Bild) zeigt auf dem ruhenden Desktop beim Tippen 38 und 41 ms („Automatisch“) gegen 33 und 34 ms (je 30 Tasten); bei
dauernder Bewegung misst sie nur den Abstand zum nächsten Bild und taugt nicht zum Vergleich.

**Software-Dekodierung (Versuch, Schalter, standardmäßig aus):** `localStorage` `pd.softdec` = `"on"` lässt den Browser bei „Schnellste Reaktion“ H.264 mit
`hardwareAcceleration: 'prefer-software'` dekodieren (nur, wenn `isConfigSupported` es bejaht; H.265 bleibt bei der Hardware). Der Gedanke: manche
Hardware-Dekodierer halten Bilder zurück. Beim Wechsel der Stufe holt der Browser ein Schlüsselbild und öffnet den Dekodierer neu. **Ergebnis: ob es hilft,
ist offen.** Im Browser der Messung gibt es keinen Hardware-Dekodierer für H.264 (`isConfigSupported` mit `prefer-hardware`: nein), er dekodiert also ohnehin
in Software; entsprechend kein Unterschied (langsame Leitung wie oben, je zwei Runden: mit Schalter 276 und 255 ms, ohne 284 und 239 ms). Eine erste Reihe verlor in der Runde direkt nach dem Ausschalten alle 15 Klicks, die Wiederholung mit
längerer Wartezeit keinen; der Wechsel selbst (Schlüsselbild, Dekodierer neu, Bilder laufen weiter) war einzeln geprüft in Ordnung, die Ursache ist offen. Messen lässt es
sich nur auf einem Gerät mit Hardware-Dekodierer (Handy, PC mit GPU); bis dahin bleibt der Schalter aus.

**Leistung vor Aussehen** (je Verbindung, siehe [ARCHITECTURE.md](ARCHITECTURE.md)) ist davon getrennt: es ändert, was das Ziel zeichnet, nicht den Strom.
Der xrdp der Test-Instanz (Debian-Paket) übergeht die Wünsche des Clients, solange in `/etc/xrdp/xrdp.ini` `perf.allow_client_experiencesettings=true`
nicht gesetzt ist; dort ändert die Option also nichts, gemessen wurde sie deshalb nicht. Windows wertet sie aus (nicht geprüft).


## In der Leiste des Desktops (Punkt 29)

Rechts in der Leiste, vor dem Kontrollzentrum, steht für die vorderste Sitzung ein kleines Feld (`bar-status.js`, `desktop.js`): ein Punkt, Bilder/s, Reaktion, Datenrate
(dieselben Zähler wie die Statusleiste, kein eigener Zeitgeber dafür) und, wenn der Host der Sitzung einen Agenten mit `sysinfo` hat, drei dünne Balken für Last,
Speicher und Platte. Ein Klick öffnet das Kontrollzentrum, der Hinweistext nennt alle Werte. Ohne Sitzung vorn ist das Feld weg, ohne Agent fehlen die Balken.

- **Punkt:** rot ohne Verbindung oder beim Neuverbinden, gelb bei einer Reaktion über 300 ms oder einer Neuverbindung in den letzten 5 Minuten, sonst grün. Eine ruhende Fläche (0 Bilder/s) und fehlende Reaktion sind kein Grund zur Sorge.
- **Balken:** ab 75 % gelb, ab 90 % rot. *Last* ist das Lastmittel der letzten Minute je Kern (der Agent liefert keine echte Prozessorauslastung), *Speicher* der belegte Anteil, *Platte* `/` oder die vollste. Ein veralteter Stand (der Agent antwortet nicht) ist blass.
- **Abfrage:** `GET /api/hosts/{id}/status?live=1` alle 3 s, nur solange die Leiste zu sehen ist (nicht eingefahren), der Browser-Tab sichtbar ist und die Sitzung vorn liegt. Der Server liest dann alle 3 s vom Agenten, sonst alle 60 s ([HOST-AGENT.md](HOST-AGENT.md)). Nach einem Fehler (zum Beispiel 429) 30 s Pause.
- **Seitliches Dock:** nur Punkt und Balken, senkrecht.
