# Handy-Durchgang für JulOS 1.0

Eine Runde auf dem **echten Handy**, einmal mit **Android (Chrome)** und einmal mit dem **iPhone (Safari)**. Sie ersetzt den Handy-Teil von [CHECKLIST-0.34.md](CHECKLIST-0.34.md), die Schritte von [PHONE-TEST.md](PHONE-TEST.md) und die Liste „Done when … on the phone“ aus Meilenstein 1 in [SCOPE.md](SCOPE.md). Was nur am PC geht (VM-Leiste, Dock links und rechts, Hintergrundbild, Tastenkürzel im Browser-Tab), steht weiter in der Checkliste 0.34 und gehört nicht in diesen Durchgang.

Wie du vorgehst: die Zeilen von oben nach unten, ein Haken je Zeile. Klappt etwas nicht: Zeile, Gerät (Android oder iPhone) und ein Satz, was du gesehen hast; bei Bildproblemen ein Screenshot. Passwort und Authenticator-Code tippst du selbst. Dauer: etwa eine Stunde.

## Vorher (am PC, einmal)

- [ ] **Echte Adresse mit HTTPS:** JulOS läuft in der neuesten Version (0.34.1 oder neuer) hinter dem Proxy; das Handy öffnet die normale Adresse. Ohne HTTPS gehen Installation, Zwischenablage und Bildstrom nicht. (Die Test-Instanz über USB und `adb reverse` steht in [PHONE-TEST.md](PHONE-TEST.md), nur für Android.)
- [ ] **Zum Prüfen bereit:** ein Linux-Rechner mit Desktop (RDP) und ein Rechner mit Terminal (SSH) als gespeicherte Verbindungen; ein Host mit Agent, ein Host mit einem veralteten Agent; Push-Meldungen auf dem Handy erlaubt.

## 1. Installieren und anmelden

- [ ] **Als App installieren:** Android Chrome: Menü, „App installieren“ (oder „Zum Startbildschirm“); iPhone Safari: Teilen, „Zum Home-Bildschirm“. Es kommt ein Symbol mit dem JulOS-Logo, und die App öffnet ohne Adressleiste.
- [ ] **Anmelden:** Benutzername, Passwort und Authenticator-Code (oder Passkey: Knopf auf der Anmeldeseite, Fingerabdruck oder Gesicht). Danach steht die Startseite da.
- [ ] **Angemeldet bleiben:** App schließen (aus der App-Liste wegwischen) und neu öffnen: kein neues Anmelden.
- [ ] **Startseite:** die gespeicherten Verbindungen stehen da; **Desktop (RDP)** und **Terminal (SSH)** öffnen mit einem Tipp.

## 2. Desktop-Sitzung (RDP)

- [ ] **Bild in wenigen Sekunden:** nach dem Tipp erscheint ein Bild, kein schwarzer Schirm.
- [ ] **Ruhe:** das Handy 30 Sekunden ruhig halten: das Bild flackert nicht und ändert seine Größe nicht dauernd (mit `?debug` hinter der Adresse zeigt das Messfeld unter „10 s:“ höchstens 3, kein roter Balken).
- [ ] **Tastenzeile:** Esc, Strg, Tab, Zoom, Vollbild, Menü, Ausklappen und Tastatur sind da; Ausklappen zeigt die weiteren Zeilen; Strg einmal tippen und dann `c` gibt Strg+C im Programm.
- [ ] **Tastatur öffnen und schließen** (dreimal): im Standard „Bild verschieben“ bleibt die Auflösung gleich, die zuletzt angetippte Stelle bleibt sichtbar; im Menü bei „Bei Tastatur“ auf „Auflösung folgt“ umschalten: die Größe ändert sich einmal, ohne neuen Login und ohne Schwarzbild. Danach wieder auf „Bild verschieben“.
- [ ] **Tippen mit der normalen Tastatur** (Gboard am Android, Apple-Tastatur am iPhone): Wörter, Umlaute, Rückschritt, Vorschläge und Autokorrektur setzen das richtige Wort im Programm der VM.
- [ ] **Berührung (Tablet-Modus, am Handy der Standard):** ein Finger wischen scrollt (auch waagerecht); Tippen ist Klick, doppeltes Tippen ist Doppelklick; Halten mit Ziehen markiert oder zieht; langes Halten bis der Ring voll ist und Loslassen gibt Rechtsklick; zwei Finger auseinander zoomen das Bild.
- [ ] **Drehen:** quer, 5 Sekunden warten, wieder hoch: das Bild passt sich an, nichts bleibt abgeschnitten.
- [ ] **Programmleiste oben:** Modus („Desktop“ und „Apps“), offene Fenster und Starter; zwei Programme starten und zwischen ihnen wechseln. Claude Desktop erscheint schmal, seine Seitenleiste ist ein Menü.
- [ ] **Sperren:** Handy sperren, 30 Sekunden warten, entsperren: die Sitzung zeigt, dass die Verbindung getrennt wurde, und ein Tipp auf „Neu verbinden“ bringt das Bild zurück.

## 3. Zwischenablage

- [ ] **Text vom Handy in die VM:** Text kopieren, in der Sitzung „Aus Zwischenablage einfügen“: er steht im Programm der VM. (Der Browser fragt beim ersten Mal nach Zugriff; erlauben.)
- [ ] **Text aus der VM aufs Handy:** in der VM etwas kopieren, dann das Symbol Zwischenablage tippen: „Text aus der VM kopiert“; in einer anderen App einfügen.
- [ ] **Bild in die VM:** ein Foto oder ein Bild aus der Zwischenablage senden (Android: Bild kopieren, dann „Aus Zwischenablage einfügen“; direkt aus der Gboard-Leiste geht in Chrome nicht): „In die Zwischenablage der VM gelegt (dort Strg+V)“; in der VM mit Strg+V einfügen: das Bild kommt an.
- [ ] **Das Neueste gewinnt:** ein zweites, anderes Bild kopieren und senden: in der VM landet das zweite, nicht das erste. Dasselbe, wenn du das zweite Bild in einer anderen App kopierst (am besten mit einer Windows-VM).

## 4. Terminal (SSH)

- [ ] **Erste Zeile:** Tipp auf die Terminal-Verbindung: die Shell zeigt sich in unter 5 Sekunden (beim allerersten Mal blendet kurz „Neuer Host-Schlüssel gemerkt …“ ein).
- [ ] **Tastatur und Größe:** ins Terminal tippen: die Tastatur geht auf, das Terminal wird genau einmal kleiner und bleibt ruhig (`stty size` davor und danach); Tastatur dreimal auf und zu: kein Zappeln.
- [ ] **Tastenzeile über der Tastatur:** Esc, Tab, Strg, Alt und Pfeile liegen über der Tastatur; Strg einmal tippen und dann `c` unterbricht `sleep 100`; in `vi` gehen Esc und `:q!`.
- [ ] **Diktieren:** das Mikrofon der Tastatur direkt ins Terminal sprechen: der gesprochene Text steht auf der Zeile; Umlaute stimmen (`echo äöü` gibt genau das zurück).
- [ ] **Scrollen und Markieren:** `seq 1 300` und mit einem Finger wischen scrollt den Verlauf; in `less` scrollt Wischen den Inhalt; langes Drücken markiert ein Wort, das Menü „Kopieren · Einfügen · Alles“ geht, Kopieren und Einfügen aus und in eine andere App klappen.
- [ ] **Schrift:** zwei Finger auseinander oder zusammen ändern die Schriftgröße.
- [ ] **Claude oder Codex im Terminal:** die Kachel „Claude“ oder „Codex“ öffnet das Programm; ein zweiter Tab ist eine eigene Sitzung (nicht dieselbe zweimal).
- [ ] **Mit KI-Agent teilen:** im Menü der Terminal-Sitzung „Mit KI-Agent teilen …“, Zugang und Zeit wählen, mit dem zweiten Faktor bestätigen: der rote Streifen über dem Terminal zeigt den Namen und „Teilen beenden“; ein Tipp darauf beendet es.
- [ ] **Sperren:** Handy sperren, nach 30 Sekunden entsperren: „Die Verbindung wurde getrennt“ und „Neu verbinden“ (die Shell endet mit der Verbindung; ein stilles Neuverbinden gibt es absichtlich nicht).

## 5. Dateien

- [ ] **Öffnen und blättern:** Dateien öffnen, einen Host wählen, in einen Ordner gehen und zurück.
- [ ] **Hochladen und herunterladen:** ein Foto vom Handy in einen Ordner hochladen; eine Datei herunterladen oder öffnen.
- [ ] **Menü durch langes Drücken:** langes Drücken auf eine Datei öffnet das Menü (Kopieren, Umbenennen, Löschen); Umbenennen einer Wegwerf-Datei geht.

## 6. Hosts

- [ ] **Liste:** unter „Hosts“ stimmen Updates, „braucht Aufmerksamkeit“ und die Haupttaste mit der Wirklichkeit (ein Host ohne Agent, einer mit Updates, einer getrennt); nichts ist abgeschnitten.
- [ ] **Host-Seite:** Tipp auf einen Host: Systemwerte (bei einem Proxmox-Host auch Temperaturen), Dienste, Docker und Verlauf als Reiter.
- [ ] **Agent aktualisieren:** bei dem Host mit dem veralteten Agent steht „Agent zu alt: Agent aktualisieren“; „Agent aktualisieren / einrichten“ führt durch die Schritte, danach zeigt die Meldung „Agent aktualisiert“ und der Host ist grün.

## 7. Meldungen (Push)

- [ ] **Push erlauben:** die Push-Meldungen einschalten (Profil oder Einstellungen, Meldungen); der Browser fragt nach der Erlaubnis; die Testmeldung kommt an (iPhone: nur aus der installierten App).
- [ ] **Meldung kommt an:** eine echte Meldung auslösen (zum Beispiel einen Host trennen); sie erscheint als Meldung des Handys und in der Glocke („Mitteilungen“).
- [ ] **Erledigt:** in der Android-Meldung auf „Erledigt“ tippen: sie verschwindet und ist auch in der Glocke weg. Die Glocke bietet dasselbe mit „Alle erledigt“.
- [ ] **Stummschalten mit Rückgängig:** „Diese Art stummschalten“ tippen; die Rückgängig-Zeile bringt sie zurück.

## 8. Die Pille, Aussehen und die App selbst

- [ ] **Schwebende Pille:** unten schwebt die weiße Pille mit den Orten (Home, Verbindungen, Dateien, Hosts, Profil); seitlich wischen, der aktuelle Ort liegt in der Mitte; jeder Ort öffnet seine Seite; nichts liegt darunter oder ist abgeschnitten.
- [ ] **Hell und dunkel:** die Darstellung (Profil oder Einstellungen) auf hell und auf dunkel stellen: Symbole der Verbindungen, Pille und Seiten bleiben lesbar.
- [ ] **Offline-Seite:** Flugmodus an und die App öffnen (oder neu laden): „Keine Verbindung zu JulOS“ mit „Erneut versuchen“, kein kaputtes Bild; Flugmodus aus, „Erneut versuchen“: die App geht weiter.
- [ ] **Neu laden nach einer neuen Version:** nach der nächsten Version (oder einem Update der Test-Instanz) zeigt die App oben „Neue Version“ mit „Neu laden“; ein Tipp lädt neu, ohne dass du dich neu anmelden musst.

## Zum Schluss (nur wenn Zeit bleibt)

- [ ] **Ton und Mikrofon** (Stream-Engine): „Ton vom Rechner“ ohne Knacken und Verzögerung; Mikrofon einschalten: rote Anzeige „Mikrofon an“. Schritte: Abschnitt „Ton und Mikrofon“ in [PHONE-TEST.md](PHONE-TEST.md).
- [ ] **Host-Schlüssel geändert:** die Warnung zeigt „Bisher“ und „Jetzt“, „Abbrechen“ verbindet nicht (Schritte in [DEVELOPMENT.md](DEVELOPMENT.md)).

## Was zurückgehen soll

Pro Auffälligkeit: Nummer der Zeile, Android oder iPhone, ein Satz. Wenn alle Zeilen auf beiden Geräten einen Haken haben, ist Punkt 1 bis 5 von Meilenstein 1 am Handy belegt; Punkt 6 („Publish“, das README auf einer sauberen Maschine) ist kein Handy-Punkt.
