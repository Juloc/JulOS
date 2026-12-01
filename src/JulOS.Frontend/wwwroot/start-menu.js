// Das Startmenue fuer die Programme der VM (docs/SHELL-UMBAU.md Punkt 30): reines Rechnen, kein DOM (Tests: tests/frontend/start-menu.test.js).
// Die Programme kommen vom Agenten (GET /v1/apps: id, name, icon, wmclass, ab Agent 0.13.0 categories). Alles daraus ist fremder Text.

/** Gruppen nach den Hauptkategorien der freedesktop-Menue-Spezifikation; die erste passende Gruppe in dieser Reihenfolge gilt. */
export const GROUPS = [
  ['office', ['Office']],
  ['internet', ['Network', 'WebBrowser', 'Email', 'InstantMessaging', 'FileTransfer']],
  ['graphics', ['Graphics']],
  ['media', ['AudioVideo', 'Audio', 'Video', 'Player', 'Recorder']],
  ['dev', ['Development']],
  ['games', ['Game']],
  ['system', ['System', 'Settings', 'PackageManager', 'Monitor', 'Security']],
  ['tools', ['Utility', 'Accessories', 'TextEditor', 'Archiving', 'Calculator']],
  ['science', ['Science', 'Education']],
];
export const OTHER = 'other';
export const RECENT_MAX = 8;

const lower = (s) => (typeof s === 'string' ? s.toLowerCase() : '');
const cats = (a) => (Array.isArray(a && a.categories) ? a.categories.filter((c) => typeof c === 'string') : []);

/** Gibt es Kategorien? Dann wird danach gruppiert, sonst (aelterer Agent) von A bis Z */
export const hasCategories = (apps) => (apps || []).some((a) => cats(a).length > 0);

/** Die Gruppe eines Programms (Schluessel aus GROUPS oder 'other') */
export function groupOf(app) {
  const c = new Set(cats(app));
  for (const [key, names] of GROUPS) if (names.some((n) => c.has(n))) return key;
  return OTHER;
}

const byName = (a, b) => lower(a.name).localeCompare(lower(b.name));
const valid = (a) => a && typeof a.id === 'string' && typeof a.name === 'string' && a.name;

/** Anfangsbuchstabe fuer die Gruppierung von A bis Z: Buchstaben gross, alles andere unter "#" */
export function letterOf(name) {
  const c = (name || '').trim().charAt(0).toUpperCase();
  return /\p{L}/u.test(c) ? c : '#';
}

/**
 * Alle Programme in Abschnitten: [{ key, title?: Schluessel der Gruppe, letter?, apps }]. Mit Kategorien in der Reihenfolge von GROUPS (leere fehlen, 'other' zuletzt),
 * ohne Kategorien nach Anfangsbuchstaben. Innerhalb eines Abschnitts nach Namen.
 */
export function sections(apps) {
  const list = (apps || []).filter(valid);
  if (hasCategories(list)) {
    const by = new Map();
    for (const a of list) { const k = groupOf(a); if (!by.has(k)) by.set(k, []); by.get(k).push(a); }
    return [...GROUPS.map((g) => g[0]), OTHER].filter((k) => by.has(k)).map((k) => ({ key: k, group: k, apps: by.get(k).sort(byName) }));
  }
  const by = new Map();
  for (const a of [...list].sort(byName)) { const l = letterOf(a.name); if (!by.has(l)) by.set(l, []); by.get(l).push(a); }
  return [...by.keys()].sort((x, y) => (x === '#' ? 1 : y === '#' ? -1 : x.localeCompare(y))).map((l) => ({ key: l, letter: l, apps: by.get(l) }));
}

/** Suche: Anfang des Namens vor Anfang eines Wortes vor irgendwo im Namen vor Kennung und Kategorien; leere Suche gibt nichts. Hoechstens max Treffer. */
export function search(apps, query, max = 40) {
  const q = lower(query).trim();
  if (!q) return [];
  const scored = [];
  for (const a of (apps || []).filter(valid)) {
    const n = lower(a.name);
    let s = -1;
    if (n.startsWith(q)) s = 0;
    else if (n.split(/[\s\-_.]+/).some((w) => w.startsWith(q))) s = 1;
    else if (n.includes(q)) s = 2;
    else if (lower(a.id).includes(q) || cats(a).some((c) => lower(c).includes(q))) s = 3;
    if (s >= 0) scored.push([s, a]);
  }
  return scored.sort((x, y) => x[0] - y[0] || byName(x[1], y[1])).slice(0, max).map((x) => x[1]);
}

/** Die Programme zu einer Liste von Kennungen (angeheftet, zuletzt benutzt), in deren Reihenfolge; unbekannte Kennungen fallen weg */
export function resolve(apps, ids) {
  const byId = new Map((apps || []).filter(valid).map((a) => [a.id, a]));
  return (ids || []).map((id) => byId.get(id)).filter(Boolean);
}

/** Zuletzt ueber JulOS gestartet: die Kennung kommt nach vorn, doppelte fallen weg, hoechstens RECENT_MAX */
export function addRecent(list, id) {
  if (typeof id !== 'string' || !id) return Array.isArray(list) ? list : [];
  return [id, ...(Array.isArray(list) ? list : []).filter((x) => x !== id)].slice(0, RECENT_MAX);
}
export const cleanRecent = (v) => (Array.isArray(v) ? v.filter((x) => typeof x === 'string' && x.length <= 200).slice(0, RECENT_MAX) : []);

/** Mit den Pfeiltasten in einer Liste von n Eintraegen: neue Auswahl (-1 = Suchfeld) */
export function moveSel(sel, key, n) {
  if (!n) return -1;
  if (key === 'ArrowDown') return Math.min(n - 1, sel + 1);
  if (key === 'ArrowUp') return Math.max(-1, sel - 1);
  return sel;
}
