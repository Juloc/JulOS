/* =====================================================================
 * Anfragen von KI-Agenten, reine Logik ohne DOM (docs/TOOL-STATEMENTS.md, Teil 7; die Seite steht in approvals.js, getestet in tests/frontend/approvals.test.mjs).
 * Alles, was hier aus einer Antwort des Servers kommt, ist von der KI-App weitergereicht und ungeprueft (Titel, Vorschau, Werte): es wird nur als Text gezeigt, nie als Markup.
 * ===================================================================== */

import { tk } from './i18n.js';

export const MAX_ROWS = 40, MAX_VALUE = 600, MAX_TEXT = 300;
const OPEN = ['waiting', 'approved', 'used'];

/** Zero-width and bidi marks: they show nothing, so they could hide or reorder what a text says (soft hyphen, U+200B-200F, the bidi embeddings and isolates, word joiner, BOM, Arabic letter mark). Same list in sw-push.js. */
const INVISIBLE = /[\u00ad\u061c\u200b-\u200f\u202a-\u202e\u2060\u2066-\u2069\ufeff]/g;

/** A text as the person sees it: invisible marks removed, control characters and the line and paragraph separators made spaces, every run of white space one space (padding cannot push text out of view). Never cuts. */
export const tidy = (s) => String(s == null ? '' : s).replace(INVISIBLE, '').replace(/[\u0000-\u001f\u007f-\u009f]|\u202[89]/g, ' ').replace(/\s+/g, ' ').trim();

/** Cuts a tidy text after n characters (code points) and says how many are left out: {text, more, full}. more is 0 when nothing is cut. A cut must always be shown ("... +N"), never hidden. */
export function cut(s, n) {
  const full = tidy(s), cp = Array.from(full);
  return cp.length > n ? { text: cp.slice(0, n).join(''), more: cp.length - n, full } : { text: full, more: 0, full };
}

/** A name or title cut for a line of its own: the cut shows as an ellipsis. (Values and previews use cut() and a visible count with "show all".) */
export const clip = (s, n = MAX_TEXT) => { const c = cut(s, n); return c.more ? c.text + '…' : c.text; };

/** "save_item" -> "Save item": der Name des Werkzeugs, wenn die App keinen Titel mitgibt. Gleiche Regel in sw-push.js (der Test haelt beide gleich). */
export function humanTool(name) {
  const s = clip(name, 80).replace(/[_\-.]+/g, ' ').replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/\s+/g, ' ').trim().toLowerCase();
  return s ? s[0].toUpperCase() + s.slice(1) : '';
}

/** Der Titel einer Anfrage: der Titel der App (weitergereicht, ungeprueft: die Seite zeigt daneben immer den rohen Namen des Werkzeugs), sonst der Name des Werkzeugs in Worten. */
export const askTitle = (a) => clip(a && a.title, 120) || humanTool(a && a.tool);

const show = (v) => (typeof v === 'string' ? v : v === null || v === undefined ? '–' : typeof v === 'object' ? JSON.stringify(v) : String(v));

/**
 * Die Werte, wie sie gesendet werden (JSON-Text), als Zeilen {k, v, more} fuer das Feld der Werte. Ein Objekt wird zu seinen Namen und Werten (tiefer Verschachteltes als kurzer JSON-Text),
 * alles andere (kein JSON, ein Text, eine Liste) als eine Zeile ohne Namen. Zugeklappt (expanded false): hoechstens MAX_ROWS Zeilen und MAX_VALUE Zeichen je Wert; was fehlt, ist gezaehlt
 * (more je Wert in Zeichen, hiddenRows in Zeilen) und `expandable` sagt der Seite, dass sie "Alles zeigen" anbieten muss. Aufgeklappt: alles, nichts gekuerzt.
 * Nichts davon aendert, was erlaubt wird (der Fingerabdruck gehoert zu den vollen Werten): die Seite darf nur nie etwas Verstecktes ohne Zeichen lassen.
 */
export function valueRows(text, expanded = false) {
  if (text == null || text === '') return { rows: [], hiddenRows: 0, expandable: false };
  let all;
  try {
    const v = JSON.parse(text);
    all = v !== null && typeof v === 'object' && !Array.isArray(v) ? Object.entries(v).map(([k, x]) => ({ k, v: show(x) })) : [{ k: '', v: show(v) }];
  } catch { all = [{ k: '', v: text }]; }
  const hiddenRows = Math.max(0, all.length - MAX_ROWS);
  const expandable = hiddenRows > 0 || all.some((r) => Array.from(tidy(r.v)).length > MAX_VALUE) || all.some((r) => Array.from(tidy(r.k)).length > 60);
  const rows = (expanded ? all : all.slice(0, MAX_ROWS)).map((r) => {
    const c = cut(r.v, expanded ? Infinity : MAX_VALUE);
    return { k: expanded ? tidy(r.k) : clip(r.k, 60), v: c.text, more: c.more };
  });
  return { rows, hiddenRows: expanded ? 0 : hiddenRows, expandable };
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
