/* =====================================================================
 * Anfragen von KI-Agenten, reine Logik ohne DOM (docs/TOOL-STATEMENTS.md, Teil 7; die Seite steht in approvals.js, getestet in tests/frontend/approvals.test.mjs).
 * Alles, was hier aus einer Antwort des Servers kommt, ist von der KI-App weitergereicht und ungeprueft (Titel, Vorschau, Werte): es wird nur als Text gezeigt, nie als Markup.
 * ===================================================================== */

import { tk } from './i18n.js';

export const MAX_ROWS = 40, MAX_VALUE = 600, MAX_TEXT = 300;
const OPEN = ['waiting', 'approved', 'used'];

/** Steuerzeichen raus, Laenge begrenzen (ein weitergereichter Text darf die Seite weder sprengen noch verstecken, was er sagt). */
export const clip = (s, n = MAX_TEXT) => String(s == null ? '' : s).replace(/[\u0000-\u001f\u007f-\u009f\u202a-\u202e\u2066-\u2069]/g, ' ').trim().slice(0, n);

/** "save_item" -> "Save item": der Name des Werkzeugs, wenn die App keinen Titel mitgibt. Gleiche Regel in sw-push.js (der Test haelt beide gleich). */
export function humanTool(name) {
  const s = clip(name, 80).replace(/[_\-.]+/g, ' ').replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/\s+/g, ' ').trim().toLowerCase();
  return s ? s[0].toUpperCase() + s.slice(1) : '';
}

/** Der Titel einer Anfrage: der Titel der App (weitergereicht), sonst der Name des Werkzeugs in Worten. */
export const askTitle = (a) => clip(a && a.title, 120) || humanTool(a && a.tool);

const show = (v) => (typeof v === 'string' ? v : v === null || v === undefined ? '–' : typeof v === 'object' ? JSON.stringify(v) : String(v));

/**
 * Die Werte, wie sie gesendet werden (JSON-Text), als Zeilen {k, v} fuer das Feld der Werte. Ein Objekt wird zu seinen Namen und Werten (tiefer Verschachteltes als kurzer JSON-Text),
 * alles andere (kein JSON, ein Text, eine Liste) als eine Zeile ohne Namen. Hoechstens MAX_ROWS Zeilen und MAX_VALUE Zeichen je Wert; `more` sagt, wie viele Zeilen fehlen.
 */
export function valueRows(text) {
  if (text == null || text === '') return { rows: [], more: 0 };
  let v;
  try { v = JSON.parse(text); } catch { return { rows: [{ k: '', v: clip(text, MAX_VALUE) }], more: 0 }; }
  if (v === null || typeof v !== 'object' || Array.isArray(v)) return { rows: [{ k: '', v: clip(show(v), MAX_VALUE) }], more: 0 };
  const all = Object.entries(v).map(([k, x]) => ({ k: clip(k, 60), v: clip(show(x), MAX_VALUE) }));
  return { rows: all.slice(0, MAX_ROWS), more: Math.max(0, all.length - MAX_ROWS) };
}

/** Offen (wartet, erlaubt, laeuft) oder erledigt? */
export const isOpen = (a) => !!a && OPEN.includes(a.state);
/** Nur eine wartende Anfrage laesst sich erlauben oder ablehnen. */
export const canDecide = (a) => !!a && a.state === 'waiting';

/**
 * Das Etikett einer Anfrage: Klasse des Kits (badge), Schluessel des Textes und Symbol (null: keins).
 * Offen: "Agent weg" vor "gefaehrlich" vor "wartet"; erlaubt und laeuft zeigen "erlaubt". Erledigt: erledigt, Fehler, abgelehnt, abgelaufen (und beendet).
 */
export function badgeOf(a) {
  switch (a && a.state) {
    case 'waiting': return a.gone ? { cls: 'gone', key: tk('ap.b.gone'), icon: 'plug' } : a.danger === 'dangerous' ? { cls: 'danger', key: tk('ap.b.danger'), icon: 'alert' } : { cls: 'wait', key: tk('ap.b.wait'), icon: null };
    case 'approved': case 'used': return { cls: 'wait', key: tk('ap.b.allowed'), icon: null };
    case 'done': return { cls: 'ok', key: tk('ap.b.done'), icon: null };
    case 'failed': return { cls: 'fail', key: tk('ap.b.failed'), icon: null };
    case 'denied': return { cls: 'no', key: tk('ap.b.denied'), icon: null };
    case 'expired': return { cls: 'no', key: tk('ap.b.expired'), icon: null };
    default: return { cls: 'no', key: tk('ap.b.cancelled'), icon: null };
  }
}

/** Das Symbol der Kachel: ein Ordner fuer gefaehrliche, sonst die Liste. (Die App kennt JulOS nicht genug, um ihr eigenes Symbol zu schicken.) */
export const tileOf = (a) => (a && a.danger === 'dangerous' ? 'folder' : 'list');

/** Wie lange her: {unit, n} mit den Einheiten s, m, h, d (gerundet nach unten, mindestens 1 s). */
export function ago(at, now = Date.now()) {
  const s = Math.max(1, Math.floor((now - Date.parse(at)) / 1000));
  if (!Number.isFinite(s)) return { unit: 's', n: 1 };
  if (s < 60) return { unit: 's', n: s };
  if (s < 3600) return { unit: 'm', n: Math.floor(s / 60) };
  if (s < 86400) return { unit: 'h', n: Math.floor(s / 3600) };
  return { unit: 'd', n: Math.floor(s / 86400) };
}

/** Die erledigten in "heute" und "frueher" (der Tag der Entscheidung oder, ohne sie, der Anfrage; lokale Zeit). */
export function splitDays(recent, now = new Date()) {
  const same = (a) => new Date(a.decidedAt || a.createdAt).toDateString() === now.toDateString();
  return { today: (recent || []).filter(same), earlier: (recent || []).filter((a) => !same(a)) };
}

/** Aus dem Adresszusatz (#id der Anfrage, #rights, sonst die Liste) die Ansicht. */
export function parseHash(hash) {
  const h = String(hash || '').replace(/^#/, '');
  if (h === 'rights') return { view: 'rights' };
  if (/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(h)) return { view: 'list', open: h.toLowerCase() };
  return { view: 'list' };
}

/** Der Text der Karte nach der Entscheidung: Schluessel fuer Titel und Zeile. */
export function resultKeys(yes, a) {
  if (!yes) return { title: tk('ap.res.deniedTitle'), text: tk('ap.res.deniedText'), ok: false };
  return { title: tk('ap.res.allowedTitle'), text: a && a.gone ? tk('ap.res.allowedGone') : tk('ap.res.allowedText'), ok: true };
}

/** Die Stufen je App fuer einen Zugang: jede App, fuer die die Person Stufen setzen darf, mit ihrer Stufe (fehlt sie: none). */
export function levelRows(client, options) {
  const have = new Map(((client && client.apps) || []).map((x) => [x.link, x.level]));
  return (options || []).map((o) => ({ link: o.id, name: o.name, level: ['none', 'read', 'propose'].includes(have.get(o.id)) ? have.get(o.id) : 'none' }));
}

/** Die Knoepfe der Stufen in der Reihenfolge der Seite: Aus, Lesen, Fragen. */
export const LEVELS = [['none', tk('ap.lv.none')], ['read', tk('ap.lv.read')], ['propose', tk('ap.lv.propose')]];

/** Die KI-Zugaenge, die Stufen haben koennen: ueber die KI-App, aktiv oder gesperrt, alle zeigen (ein gesperrter wird als gesperrt gezeigt). */
export const agentsOf = (state) => (state && Array.isArray(state.clients) ? state.clients : []);

/** Eine Zeile der Glocke aus einer offenen Anfrage (noticefeed.js): Titel "<Client> fragt", Text "<Titel> in <App>"; texts: {asks, inApp, review}. */
export function bellEntry(a, texts, open) {
  return {
    id: 'a' + a.id, group: 'agents', title: clip(a.client, 60), text: texts.line(askTitle(a), clip(a.app, 60)), at: Date.parse(a.createdAt) || 0, read: false, error: false,
    action: open ? { label: texts.review, run: () => open(a.id) } : null,
  };
}
