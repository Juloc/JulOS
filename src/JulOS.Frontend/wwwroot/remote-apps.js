/* =====================================================================
 * Linux-Programme im Dock (docs/DOCK.md): nur Rechnen, kein DOM. Aus der Fensterliste und der Programmliste des Agenten
 * (/v1/windows, /v1/apps) und den angehefteten Programmen werden die Eintraege des Docks: je Programm einer, mit seinen Fenstern.
 * desktop-remote-apps.js zeichnet sie (seit Punkt 18 je Fenster: windowEntries); das Handy nutzt dieselbe Datei. Alles, was vom Agenten kommt, ist fremder Text.
 * ===================================================================== */

/** Grenzen der angehefteten Programme (dieselben prueft der Server in SettingsRules.WriteDockPins) */
export const PIN_LIMITS = { connections: 20, ids: 24, idLength: 200 };
/** Groesstes Symbol vom Agenten (Bytes des PNG); ein groesseres wird nicht gezeigt */
export const ICON_MAX_BYTES = 16 * 1024;

const lower = (s) => (typeof s === 'string' ? s.toLowerCase() : '');
const bareId = (id) => lower(id).replace(/\.desktop$/, '');
const firstWord = (name) => lower(name).trim().split(/\s+/)[0] || '';

/**
 * Das Programm zu einem Fenster: zuerst die Fensterklasse der .desktop-Datei (wmclass, Agent 0.10.0), dann die Kennung ohne ".desktop",
 * dann das erste Wort des Namens, jeweils ohne Gross- und Kleinschreibung. Jede Regel prueft alle Programme, bevor die naechste dran ist.
 * @returns das Programm oder null
 */
export function matchApp(win, apps) {
  const cls = lower(win && win.class);
  if (!cls || !Array.isArray(apps)) return null;
  return apps.find((a) => a && lower(a.wmclass) === cls)
    || apps.find((a) => a && bareId(a.id) === cls)
    || apps.find((a) => a && firstWord(a.name) === cls)
    || null;
}

/**
 * Eintraege des Docks. Schluessel = Programmkennung, wenn das Programm bekannt ist, sonst "class:<Klasse>".
 * Reihenfolge: angeheftete in der Reihenfolge der Person, dann laufende in der Reihenfolge ihres ersten Erscheinens.
 * prev = die Schluessel der vorigen Abfrage (in ihrer Reihenfolge): wer schon da war, behaelt seinen Platz, auch wenn sein erstes Fenster zugeht.
 * @returns [{ key, appId?, name, icon, windows: [{ id, title, active, minimized }], pinned, running, active }]
 */
export function groupWindows(windows, apps, pins, prev = []) {
  apps = Array.isArray(apps) ? apps : [];
  const byId = new Map(apps.filter((a) => a && typeof a.id === 'string').map((a) => [a.id, a]));
  const groups = new Map();
  for (const w of Array.isArray(windows) ? windows : []) {
    if (!w || !Number.isSafeInteger(w.id)) continue;
    const app = matchApp(w, apps);
    const key = app ? app.id : 'class:' + lower(w.class || w.app || '?');
    let g = groups.get(key);
    if (!g) {
      g = { key, name: app ? app.name : (w.app || w.class || '?'), icon: (app && app.icon) || w.icon || '', windows: [], pinned: false, running: true, active: false };
      if (app) g.appId = app.id;
      groups.set(key, g);
    }
    g.windows.push({ id: w.id, title: typeof w.title === 'string' ? w.title : '', active: !!w.active, minimized: !!w.minimized });
    if (w.active) g.active = true;
    if (!g.icon && w.icon) g.icon = w.icon;
  }
  const out = [];
  for (const id of Array.isArray(pins) ? pins : []) {
    if (typeof id !== 'string' || out.some((e) => e.key === id)) continue;
    const app = byId.get(id);
    const g = groups.get(id) || { key: id, appId: id, name: app ? app.name : id.replace(/\.desktop$/, ''), icon: (app && app.icon) || '', windows: [], running: false, active: false };
    out.push({ ...g, pinned: true });
    groups.delete(id);
  }
  const rank = new Map((Array.isArray(prev) ? prev : []).map((k, i) => [k, i]));
  const rest = [...groups.values()];
  const seen = rest.filter((g) => rank.has(g.key)).sort((a, b) => rank.get(a.key) - rank.get(b.key));
  return [...out, ...seen, ...rest.filter((g) => !rank.has(g.key))];
}

/** Ab so vielen Fenstern faltet die Insel die Fenster eines Programms wieder zu einem Eintrag (docs/SHELL-UMBAU.md Punkt 18, Entscheidung: ueber 10) */
export const FOLD_AT = 10;

/**
 * Die Eintraege der Insel je Fenster (Punkt 18) aus den Gruppen von groupWindows: jedes Fenster ein Eintrag (Schluessel "w:<Fenster>"), die Fenster eines
 * Programms nebeneinander in der Reihenfolge der Gruppen. Angeheftete Programme ohne Fenster bleiben ein Startknopf. Sind es mehr als foldAt Fenster,
 * bleiben Programme mit mehreren Fenstern ein Eintrag mit Titelliste (wie bisher), damit die Insel nicht breiter als der Schirm wird.
 * Fenster-Eintrag: { key, kind: 'window', appId?, appName, name (Titel), icon, windows: [w], pinned (nur der erste eines angehefteten), pinnedApp, running, active }
 */
export function windowEntries(groups, foldAt = FOLD_AT) {
  const list = Array.isArray(groups) ? groups : [];
  const total = list.reduce((n, g) => n + g.windows.length, 0);
  const out = [];
  for (const g of list) {
    if (!g.windows.length) { out.push({ ...g, kind: 'launcher', pinnedApp: !!g.pinned }); continue; }
    if (total > foldAt && g.windows.length > 1) { out.push({ ...g, kind: 'folded', pinnedApp: !!g.pinned }); continue; }
    g.windows.forEach((w, i) => out.push({ key: 'w:' + w.id, kind: 'window', appId: g.appId, appName: g.name, name: w.title || g.name, icon: g.icon,
      windows: [w], pinned: !!g.pinned && i === 0, pinnedApp: !!g.pinned, running: true, active: !!w.active }));
  }
  return out;
}

/**
 * Die Leiste der VM aus dem Arbeitsbereich, den der Agent meldet (Agent 0.12.0, /v1/windows workarea): { side, p } fuer die Seite mit dem
 * breitesten Rand ausserhalb des Arbeitsbereichs, oder null (keine Leiste, nichts zu lesen, unplausibel). Die Leiste wird damit aus dem Bild
 * geschnitten (desktop-taskbar-geom.js), ohne am Rechner etwas zu aendern. Nur eine Seite: eine zweite Leiste bleibt im Bild.
 * wa: { x, y, w, h, mw, mh } in Pixeln der VM, x und y relativ zum Bildschirm.
 */
export function panelFromWorkarea(wa) {
  if (!wa || typeof wa !== 'object') return null;
  const n = (v) => (Number.isFinite(v) ? Math.round(v) : NaN);
  const x = n(wa.x), y = n(wa.y), w = n(wa.w), h = n(wa.h), mw = n(wa.mw), mh = n(wa.mh);
  if ([x, y, w, h, mw, mh].some(Number.isNaN) || w <= 0 || h <= 0 || mw <= 0 || mh <= 0 || x < 0 || y < 0 || x + w > mw || y + h > mh) return null;
  const sides = [['top', y, mh], ['bottom', mh - y - h, mh], ['left', x, mw], ['right', mw - x - w, mw]];
  const [side, p, len] = sides.reduce((a, b) => (b[1] > a[1] ? b : a));
  if (p < 8 || p > Math.min(400, len / 2)) return null;            // zu duenn fuer eine Leiste, oder mehr als die halbe Flaeche
  return { side, p };
}

/**
 * Was ein Klick auf einen Eintrag tut: 'launch' (laeuft nicht), 'activate' (ein Fenster, nicht vorn), 'minimize' (ein Fenster, vorn), 'list' (mehrere Fenster).
 */
export function clickAction(entry) {
  const ws = (entry && entry.windows) || [];
  if (!ws.length) return 'launch';
  if (ws.length > 1) return 'list';
  return ws[0].active && !ws[0].minimized ? 'minimize' : 'activate';
}

const CONN_ID = /^[0-9A-Za-z_-]{1,64}$/;
// eslint-disable-next-line no-control-regex
const CONTROL = /[\u0000-\u001f\u007f-\u009f]/;

/**
 * Ist das der Wert der Einstellung dock.pins? { <Verbindungskennung>: [Programmkennung, ...] }, hoechstens 20 Verbindungen und je 24 Kennungen,
 * jede hoechstens 200 Zeichen, nicht leer, ohne Steuerzeichen und ohne Doppel. Dieselben Regeln prueft der Server.
 */
export function validPins(value) {
  if (!value || typeof value !== 'object' || Array.isArray(value)) return false;
  const conns = Object.keys(value);
  if (conns.length > PIN_LIMITS.connections) return false;
  for (const c of conns) {
    const ids = value[c];
    if (!CONN_ID.test(c) || !Array.isArray(ids) || ids.length > PIN_LIMITS.ids) return false;
    if (new Set(ids).size !== ids.length) return false;
    if (!ids.every((id) => typeof id === 'string' && id.length > 0 && id.length <= PIN_LIMITS.idLength && !CONTROL.test(id))) return false;
  }
  return true;
}

/** Heftet an oder loest (neue Liste, die alte bleibt). Mehr als 24 je Verbindung gibt es nicht: dann bleibt die Liste, wie sie ist. */
export function togglePin(list, appId) {
  list = Array.isArray(list) ? list : [];
  if (list.includes(appId)) return list.filter((x) => x !== appId);
  return list.length >= PIN_LIMITS.ids ? list : [...list, appId];
}

/** Verschiebt ein angeheftetes Programm an die Stelle `to` (Ziehen oder "Nach links/rechts"); ausserhalb der Liste: an den Rand. */
export function movePin(list, appId, to) {
  const from = list.indexOf(appId);
  if (from < 0) return list;
  const next = list.filter((x) => x !== appId);
  next.splice(Math.max(0, Math.min(next.length, to)), 0, appId);
  return next;
}

/**
 * Symbol vom Agenten als Bildadresse, nur wenn es sauberes Base64 ist und das Bild hoechstens 16 KB hat; sonst null (dann das allgemeine Symbol).
 * Der Wert kommt von der Ziel-Maschine: nie in HTML-Text einsetzen, nur als src eines Bildes.
 */
export function iconSrc(b64) {
  if (typeof b64 !== 'string' || !b64 || b64.length % 4 !== 0 || !/^[A-Za-z0-9+/]+={0,2}$/.test(b64)) return null;
  const bytes = (b64.length / 4) * 3 - (b64.endsWith('==') ? 2 : b64.endsWith('=') ? 1 : 0);
  return bytes > ICON_MAX_BYTES ? null : 'data:image/png;base64,' + b64;
}

/**
 * Die Mitte der Dock-Leiste (docs/SHELL-UMBAU.md Punkt 10): welche Gruppe steht vorn und gross? Die Programme der Sitzung mit dem Fokus kommen zuerst
 * (gross, in der Mitte), die Apps von JulOS sind dann eine kleine Gruppe links davon. Hat keine Fern-Sitzung den Fokus (zum Beispiel Home vorn) oder
 * gibt es keine Programme, stehen die Apps von JulOS gross wie bisher; die Programme der zuletzt gewaehlten Sitzung bleiben dann klein daneben.
 * remote: Zahl der Eintraege (groupWindows), focused: die Sitzung dieser Programme hat den Fokus.
 * Ergebnis: { lead: 'remote' | 'julos', julos: 'full' | 'compact', remote: 'full' | 'compact' | 'none' }
 */
export function barLayout(remote, focused) {
  if (!(remote > 0)) return { lead: 'julos', julos: 'full', remote: 'none' };
  return focused ? { lead: 'remote', julos: 'compact', remote: 'full' } : { lead: 'julos', julos: 'full', remote: 'compact' };
}
