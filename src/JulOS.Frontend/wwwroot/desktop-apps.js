/* =====================================================================
 * Die Apps des Desktops und der Dock (docs/SHELL-UMBAU.md Punkt 11): reine Regeln ohne DOM, getestet in tests/frontend/desktop-apps.test.mjs.
 *  - Jeder Bereich des frueheren Start-Fensters ist eine eigene App mit eigenem Fenster: Verbindungen, Hosts, Dateien, System, Einstellungen.
 *  - Welche Apps im Dock stehen: die angehefteten (Standard: Verbindungen, Hosts, Dateien, Einstellungen), dahinter die offenen, die nicht angeheftet sind.
 *  - Welches Aussehen der Dock hat: die Leiste ueber die ganze Breite, solange ein Fenster in full auf dieser Arbeitsflaeche sichtbar ist, sonst die schwebende Insel.
 *  - Ein gemerkter Arbeitsplatz kann noch das alte Start-Fenster (home) enthalten: es kommt als die App seines Bereichs zurueck, die Startansicht als nichts.
 * ===================================================================== */

/** Apps, die man anheften kann, in der Reihenfolge des Launchers */
export const PINNABLE = ['connections', 'hosts', 'files', 'system', 'settings', 'desktop', 'vnc', 'terminal', 'claude', 'codex', 'widgets', 'caddy', 'ddns'];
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
 * Das Aussehen des Docks: 'bar' (die Leiste von Punkt 10), solange ein Fenster in full auf der aktuellen Arbeitsflaeche steht und nicht minimiert ist, sonst 'island'.
 * windows: [{ full, minimized, off (andere Arbeitsflaeche), dialog }]
 */
export function dockLook(windows) {
  return (windows || []).some((w) => w && w.full && !w.minimized && !w.off && !w.dialog) ? 'bar' : 'island';
}

/* Die Fenster der Apps im Arbeitsplatz-Dokument: die Kennung des Fensters ist die App. Das alte Start-Fenster stand als App seines Bereichs darin
 * (services = Verbindungen, hosts, system, settings; home = die Startansicht, apps = die App-Uebersicht, die jetzt der Launcher ist). */
const RESTORE = { services: 'connections', connections: 'connections', hosts: 'hosts', system: 'system', settings: 'settings', files: 'files', about: 'about', caddy: 'caddy', ddns: 'ddns' };
/** Das Fenster, das eine App des Dokuments wieder oeffnet, oder null (Startansicht, App-Uebersicht, Unbekanntes) */
export const restoreApp = (token) => (typeof token === 'string' && Object.hasOwn(RESTORE, token) ? RESTORE[token] : null);
