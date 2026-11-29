/* =====================================================================
 * Die Apps des Desktops und der Dock (docs/SHELL-UMBAU.md Punkt 11): reine Regeln ohne DOM, getestet in tests/frontend/desktop-apps.test.mjs.
 *  - Jeder Bereich des frueheren Start-Fensters ist eine eigene App mit eigenem Fenster: Verbindungen, Hosts, Dateien, System, Einstellungen.
 *  - Welche Apps im Dock stehen: die angehefteten (Standard: Verbindungen, Hosts, Dateien, Einstellungen), dahinter die offenen, die nicht angeheftet sind.
 *  - Der Dock ist immer die schwebende Insel (Punkt 12). Ob sie weg ist, sagt allein der Modus (dockAway, Punkt 13): "immer" zeigt sie immer, auch vor einem Fenster in full.
 *  - Jedes Fenster ausser einem Dialog kann full sein (canFull); Desktop-Sitzungen (RDP) oeffnen full, Apps, VNC und Terminal so, wie sie zuletzt waren (opensFull, rememberedState).
 *  - Ein gemerkter Arbeitsplatz kann noch das alte Start-Fenster (home) enthalten: es kommt als die App seines Bereichs zurueck, die Startansicht als nichts.
 * ===================================================================== */

/** Apps, die man anheften kann, in der Reihenfolge des Launchers. Dazu kommen Verbindungen ("c:<Kennung>") und Apps der Familie ("f:<Kennung>"), Punkt 13. */
export const PINNABLE = ['connections', 'hosts', 'files', 'apps', 'system', 'settings', 'claude', 'codex', 'widgets', 'caddy', 'ddns'];     // keine allgemeine "Desktop"-, "VNC"- oder "Terminal"-App (Punkt 12): eine Sitzung steht unter ihrer Verbindung
export const DEFAULT_PINS = ['connections', 'hosts', 'files', 'apps', 'settings'];
/** Schluessel in der Einstellung dock.pins (dort stehen sonst die Linux-Programme je Verbindung): die angehefteten Apps von JulOS */
export const PINS_KEY = 'julos';

/** Die angehefteten Apps aus der Einstellung: ohne Eintrag der Standard; Unbekanntes und Doppeltes faellt weg */
const PIN_REF = /^[cf]:[0-9A-Za-z_-]{1,64}$/;
export const pinnable = (id) => PINNABLE.includes(id) || (typeof id === 'string' && PIN_REF.test(id));
export function appPins(stored) {
  if (!Array.isArray(stored)) return [...DEFAULT_PINS];
  return stored.filter((id, i) => pinnable(id) && stored.indexOf(id) === i);
}

/** Wohin ein Symbol faellt: die Zahl der Mitten (x der angehefteten Symbole, von links) links vom Zeiger */
export const dropIndex = (mids, x) => mids.filter((m) => m < x).length;
/** Ein Symbol an die Stelle index legen: neu angeheftet oder umgestellt (neue Liste; Unbekanntes bleibt draussen) */
export function insertPin(pins, id, index) {
  if (!pinnable(id)) return pins;
  const next = pins.filter((x) => x !== id);
  next.splice(Math.max(0, Math.min(next.length, index)), 0, id);
  return next;
}

/** Heftet an oder loest (neue Liste) */
export const toggleAppPin = (pins, id) => (pins.includes(id) ? pins.filter((x) => x !== id) : pinnable(id) ? [...pins, id] : pins);

/** Was in der App "Apps" steht (Punkt 13). Bibliothek: die Apps von JulOS, die eingeschalteten Module, die hinzugefuegten Apps der Familie. Store: die Module, die aus sind
 *  (available: der Server bietet sie an, dann laesst sich der Schalter umlegen; sonst nur ein Hinweis), und die Apps der Familie, die noch fehlen.
 *  apps: Kennungen der Apps von JulOS; modules: { id: der Server hat es an }; off: die Module, die die Person ausgeschaltet hat; family: [{ id, name }]; added: Kennungen. */
export function catalog({ apps = [], modules = {}, off = [], family = [], added = [] }) {
  const library = apps.map((id) => ({ kind: 'app', id }));
  const store = [];
  for (const [id, on] of Object.entries(modules)) {
    if (on && !off.includes(id)) library.push({ kind: 'module', id });
    else store.push({ kind: 'module', id, available: !!on });
  }
  for (const f of family) (added.includes(f.id) ? library : store).push({ kind: 'family', id: f.id });
  return { library, store };
}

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
 * Ist der Dock weg? auto = weg, solange der Rand ihn nicht geholt hat (shown), auch vor einem Fenster in full; toggle = eingeklappt; always = nie (Punkt 13:
 * "immer" heisst immer, ein Fenster in full endet dann ueber der Insel).
 */
export function dockAway({ mode, shown = false, collapsed = false }) {
  if (mode === 'auto') return !shown;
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

/**
 * Duerfen JulOS und eine App der Familie im selben Rahmen zusammenarbeiten (Punkt 14)? Beide https und dieselbe registrierbare Domain, zum Beispiel hub.example.com und
 * notes.example.com: die Basis behaelt ihr Sitzungs-Cookie SameSite=Strict, ueber Sites hinweg kaeme es im Rahmen nicht an. Die registrierbare Domain ist hier vereinfacht
 * die letzten zwei Teile des Namens (keine Liste der oeffentlichen Endungen: bei example.co.uk waeren alle Apps unter co.uk "dieselbe", der Browser wuerde das Cookie dann
 * trotzdem nicht schicken und die App fiele auf ihr eigenes Fenster zurueck). Adressen als Zahl (IP) zaehlen nur, wenn sie gleich sind.
 */
export function sameSite(appOrigin, hubOrigin) {
  let a, h;
  try { a = new URL(appOrigin); h = new URL(hubOrigin); } catch { return false; }
  if (a.protocol !== 'https:' || h.protocol !== 'https:') return false;
  const ip = (n) => /^[\d.]+$/.test(n) || n.includes(':') || n.startsWith('[');
  if (ip(a.hostname) || ip(h.hostname)) return a.hostname === h.hostname;
  const site = (n) => n.toLowerCase().replace(/\.$/, '').split('.').slice(-2).join('.');
  return a.hostname.split('.').length >= 2 && site(a.hostname) === site(h.hostname);
}
/**
 * Wie eine App der Familie aufgeht: 'hub' (im Fenster von JulOS) nur, wenn sie zugestimmt hat (embed aus ihrem about) und dieselbe Site ist; dann gilt die Wahl der Person,
 * ohne Wahl das Fenster von JulOS. Sonst immer 'window' (eigenes Browserfenster). choice: 'hub' | 'window' | undefined.
 */
export const familyOpen = (app, choice, hubOrigin) => (app && app.embed && sameSite(app.url, hubOrigin) ? (choice === 'window' ? 'window' : 'hub') : 'window');

/* Die Fenster der Apps im Arbeitsplatz-Dokument: die Kennung des Fensters ist die App. Das alte Start-Fenster stand als App seines Bereichs darin
 * (services = Verbindungen, hosts, system, settings; home = die Startansicht; apps = die App-Uebersicht, seit Punkt 13 die App "Apps"). */
const RESTORE = { services: 'connections', connections: 'connections', hosts: 'hosts', apps: 'apps', system: 'system', settings: 'settings', files: 'files', about: 'about', caddy: 'caddy', ddns: 'ddns' };
/** Das Fenster, das eine App des Dokuments wieder oeffnet, oder null (Startansicht, Unbekanntes) */
export const restoreApp = (token) => (typeof token === 'string' && Object.hasOwn(RESTORE, token) ? RESTORE[token] : null);
