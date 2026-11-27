/* =====================================================================
 * Die Apps des Desktops und der Dock (docs/SHELL-UMBAU.md Punkt 11): reine Regeln ohne DOM, getestet in tests/frontend/desktop-apps.test.mjs.
 *  - Jeder Bereich des frueheren Start-Fensters ist eine eigene App mit eigenem Fenster: Verbindungen, Hosts, Dateien, System, Einstellungen.
 *  - Welche Apps im Dock stehen: die angehefteten (Standard: Verbindungen, Hosts, Dateien, Einstellungen), dahinter die offenen, die nicht angeheftet sind.
 *  - Der Dock ist immer die schwebende Insel (Punkt 12). Steht ein Fenster in full vorn, geht sie weg und kommt am unteren Rand wieder, in jedem Modus (dockAway).
 *  - Jedes Fenster ausser einem Dialog kann full sein (canFull); Desktop-Sitzungen (RDP) oeffnen full, Apps, VNC und Terminal so, wie sie zuletzt waren (opensFull, rememberedState).
 *  - Ein gemerkter Arbeitsplatz kann noch das alte Start-Fenster (home) enthalten: es kommt als die App seines Bereichs zurueck, die Startansicht als nichts.
 * ===================================================================== */

/** Apps, die man anheften kann, in der Reihenfolge des Launchers */
export const PINNABLE = ['connections', 'hosts', 'files', 'system', 'settings', 'claude', 'codex', 'widgets', 'caddy', 'ddns'];     // keine allgemeine "Desktop"-, "VNC"- oder "Terminal"-App (Punkt 12): eine Sitzung steht unter ihrer Verbindung
export const DEFAULT_PINS = ['connections', 'hosts', 'files', 'settings'];
/** Schluessel in der Einstellung dock.pins (dort stehen sonst die Linux-Programme je Verbindung): die angehefteten Apps von JulOS */
export const PINS_KEY = 'julos';

/** Die angehefteten Apps aus der Einstellung: ohne Eintrag der Standard; Unbekanntes und Doppeltes faellt weg */
export function appPins(stored) {
  if (!Array.isArray(stored)) return [...DEFAULT_PINS];
  return stored.filter((id, i) => PINNABLE.includes(id) && stored.indexOf(id) === i);
}

/** Heftet an oder loest (neue Liste) */
export const toggleAppPin = (pins, id) => (pins.includes(id) ? pins.filter((x) => x !== id) : PINNABLE.includes(id) ? [...pins, id] : pins);

/**
 * Die Apps im Dock: erst die angehefteten, dann die offenen, die nicht angeheftet sind (in der Reihenfolge von running).
 * shown(id): gibt es die App hier (ein Modul, das der Server ausgeschaltet hat, fehlt)?
 */
export function dockApps(pins, running, shown = () => true) {
  const out = pins.filter((id) => shown(id));
  for (const id of running) if (!out.includes(id) && shown(id)) out.push(id);
  return out;
}

/**
 * Ist der Dock weg? Steht ein Fenster in full vorn (fullFront), verhaelt er sich in jedem Modus wie "automatisch": weg, bis der Rand ihn holt (shown).
 * Sonst: auto = weg, solange er nicht geholt ist; toggle = eingeklappt; always = nie.
 */
export function dockAway({ mode, shown = false, collapsed = false, fullFront = false }) {
  if (fullFront || mode === 'auto') return !shown;
  return mode === 'toggle' ? !!collapsed : false;
}

/**
 * Welche Fenster full sein koennen (Punkt 12): alle ausser Dialogen. kind: 'app' (Apps von JulOS, Dateien, Module), 'desktop' (RDP), 'vnc', 'terminal',
 * 'placeholder' ("Wieder verbinden"), 'task' (Fortschritt einer Host-Aufgabe), 'dialog'.
 */
export const canFull = (kind) => !!kind && kind !== 'dialog';

/** Was sich ein Fenster beim Schliessen und bei jedem Wechsel merkt: 'full' oder 'float'; nichts fuer Dialoge, Platzhalter und Desktop-Sitzungen (die oeffnen immer full) */
export const rememberedState = (kind, full) => (kind === 'app' || kind === 'vnc' || kind === 'terminal' ? (full ? 'full' : 'float') : null);

/** Oeffnet ein Fenster full? Desktop-Sitzungen immer, Apps, VNC und Terminal, wenn sie zuletzt full waren (saved: der gemerkte Zustand oder nichts) */
export const opensFull = (kind, saved) => kind === 'desktop' || (rememberedState(kind, true) !== null && saved === 'full');

/* Die Fenster der Apps im Arbeitsplatz-Dokument: die Kennung des Fensters ist die App. Das alte Start-Fenster stand als App seines Bereichs darin
 * (services = Verbindungen, hosts, system, settings; home = die Startansicht, apps = die App-Uebersicht, die jetzt der Launcher ist). */
const RESTORE = { services: 'connections', connections: 'connections', hosts: 'hosts', system: 'system', settings: 'settings', files: 'files', about: 'about', caddy: 'caddy', ddns: 'ddns' };
/** Das Fenster, das eine App des Dokuments wieder oeffnet, oder null (Startansicht, App-Uebersicht, Unbekanntes) */
export const restoreApp = (token) => (typeof token === 'string' && Object.hasOwn(RESTORE, token) ? RESTORE[token] : null);
