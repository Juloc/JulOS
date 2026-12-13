# Checkliste für 0.34.0: das kann nur der Besitzer prüfen

Alles hier ist gebaut und mit Skripten oder in einem Headless-Browser geprüft, aber **nicht** mit echtem Gerät, echter VM oder echtem Browser. Ein Haken je Zeile, was nicht klappt, kurz notieren. Punkte beziehen sich auf [SHELL-UMBAU.md](SHELL-UMBAU.md).

## Hosts und Handy (Punkte 15 bis 17)
- [ ] **Temperatur:** ein echter Proxmox-Host (oder Rechner mit Sensoren) zeigt Temperaturen in der Liste und auf der Hostseite (Agent 0.11.0 nötig).
- [ ] **Hosts-Liste:** Updates, „braucht Aufmerksamkeit“ und die Haupttaste stimmen mit der Wirklichkeit überein (ein Host ohne Agent, einer mit Updates, einer getrennt).
- [ ] **Handy-Pille** schwebt, die Seiten sind ruhig, nichts ist abgeschnitten (Android und iPhone).
- [ ] **PWA:** installieren und öffnen (Android Chrome, iPhone Safari: „Zum Home-Bildschirm“); nach einer neuen Version erscheint „Neu laden“.
- [ ] **Glocke und Push** auf dem echten Handy: Meldung kommt an, *Erledigt* in der Android-Meldung wirkt, Stummschalten mit Rückgängig.

## VM-Fenster und volle Leiste (Punkt 18)
- [ ] Eine echte Linux-VM mit **GNOME, KDE oder MATE (X11)**: die Leiste der VM verschwindet aus dem Bild, die Fenster stehen einzeln in der Insel, Mittelklick schließt.
- [ ] Panel der VM **links oder rechts**, und ein **HiDPI**-Bildschirm.
- [ ] **Volle Leiste:** bei *automatisch* kommt sie am unteren Rand zurück; bei *immer* endet das Fenster darüber; auf dem **Tablet** mit Wischen. In der Hosts-App mit mehreren auffälligen Hosts steht „+n weitere“ richtig.

## Dock-Seite und Hintergrundbild (Punkt 19)
- [ ] **Dock links und rechts** in allen drei Modi (*automatisch*, *immer*, *einklappbar*): Rand holt ihn zurück, Griff sitzt richtig, Menüs und Fenster öffnen daneben, Kacheln lassen sich ziehen.
- [ ] **Tablet:** nur unten und rechts wählbar; Wischen von rechts holt den Dock; die Rückwärtsgeste des Browsers links stört nichts.
- [ ] **Eigenes Hintergrundbild:** Datei wählen (auch ein großes Foto vom Handy), es erscheint; auf einem **zweiten Gerät** erscheint es ohne Neuanmelden; *Entfernen* geht; der Schieberegler dunkelt ab; Leiste und Dock bleiben lesbar (hell und dunkel, helles Foto).

## Terminal (Punkt 20)
- [ ] **Kopieren in tmux (Claude, Codex):** Umschalt + Ziehen markiert, Strg+Umschalt+C kopiert; was tmux selbst markiert, landet in der Zwischenablage (OSC 52).
- [ ] **Mehrzeiliges Einfügen** fragt nach und läuft danach auf dem Ziel; Rechtsklick kopiert oder fügt ein; Strg+Umschalt+F sucht; Strg+Mausrad ändert die Schrift.
- [ ] **Tastenkürzel im Browser-Tab und als installierte App:** Strg+Umschalt+T (neuer Tab), Strg+Tab, Strg+Umschalt+W, Alt+Umschalt+D, Alt+Pfeile. Im Tab nimmt sich der Browser einige (Strg+Tab, Strg+Umschalt+T/W); in der installierten App sollen sie bei JulOS ankommen. Notieren, was wo geht.
- [ ] **Safari und Firefox:** Kopieren, Einfügen, Tabs.
- [ ] **Handy und Tablet:** die Tastenzeile (Esc, Tab, Strg, Alt, Pfeile) liegt über der Tastatur; **Diktieren** direkt ins Terminal klappt; Strg einmal tippen und dann `c` gibt ^C.
- [ ] **Tabs mit tmux:** ein zweiter Tab einer Claude-Verbindung ist eine **eigene** tmux-Sitzung (nicht dieselbe zweimal).
- [ ] **Mit KI-Agent teilen** mit einem echten Claude Code: je Bereich, Marke und Rahmen am richtigen Bereich, *Teilen beenden* beendet nur diesen.

## Symbole und Zwischenablage (Punkte 21 und 22)
- [ ] Die Verbindungs-Bilder sehen in der **Handyansicht**, im **hellen Thema** und auf dem **Tablet** gut aus; die Symbolauswahl zeigt sie.
- [ ] **Bild an die VM senden**, danach ein neues Bild auf dem Host kopieren und senden: die Zwischenablage des Hosts bleibt beim neuen Bild (mit einer **echten VM**, die zurückmeldet, am besten Windows).
- [ ] Dasselbe, wenn man das zweite Bild **in einer anderen Anwendung** kopiert; auf Safari und dem Handy.
