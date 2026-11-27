/* =====================================================================
 * Mitteilungen (docs/SHELL-UMBAU.md, Punkt 7): die Liste hinter der Glocke. Reine Logik ohne DOM, damit Desktop und spaeter das Handy dieselbe
 * Datei nutzen; getestet in tests/frontend/notices.test.mjs.
 *
 * Nur im Speicher der Seite, hoechstens 100 Eintraege: ein Neuladen leert sie (dieselbe Regel wie die Zwischenablage). Nichts davon geht in den
 * localStorage oder an den Server, denn die Texte koennen Inhalte nennen (Namen von Verbindungen, Meldungen eines Hosts).
 * Eintrag: { id, group: 'tasks' | 'connections' | 'system', text, at (ms), action: { label, run } | null, error, read }
 * ===================================================================== */

/** Reihenfolge der Gruppen im Panel */
export const NOTICE_GROUPS = ['tasks', 'connections', 'system'];
export const NOTICE_LIMIT = 100;
export const TEXT_MAX = 500;

/** Zahl an der Glocke: leer bei keiner, sonst die Zahl, ab 10 "9+" */
export const badgeText = (n) => (!(n > 0) ? '' : n > 9 ? '9+' : String(Math.floor(n)));

/** Soll der Hinweis aufpoppen? Mit "Nicht stoeren" nur Fehler, die eine Aktion brauchen (sie stehen trotzdem in der Liste). */
export const shouldToast = (entry, dnd) => !!entry && (!dnd || (entry.error && !!entry.action));

/** Zustaende einer Sitzung, die als Verbindungsereignis in die Liste gehoeren; "verbunden" nur, wenn davor einer davon war */
export const CONN_EVENTS = ['reconnecting', 'disconnected', 'error', 'taken'];
/**
 * Ein Verbindungsereignis fuer die Liste (Gruppe Verbindungen) oder null: Abriss, Neuverbinden, Fehler, Uebernahme, und wieder verbunden danach.
 * Derselbe Zustand zweimal hintereinander zaehlt einmal. Desktop und Handy nutzen dieselbe Regel.
 */
export function connectionNotice(title, { state, text } = {}, prev = '') {
  if (!state || state === prev || !text) return null;
  if (!CONN_EVENTS.includes(state) && !(state === 'connected' && CONN_EVENTS.includes(prev))) return null;
  return { group: 'connections', text: `${title}: ${text}`, error: state === 'error' || state === 'taken' };
}

/** @param {{ now?: () => number, limit?: number }} [opts] */
export function createNotices({ now = () => Date.now(), limit = NOTICE_LIMIT } = {}) {
  let items = [];          // aelteste zuerst
  let seq = 0;
  const subs = new Set();
  const emit = () => { for (const f of subs) f(); };

  return {
    /** Nimmt einen Hinweis auf; ein leerer Text wird nicht aufgenommen (null). Der aelteste faellt heraus, wenn es mehr als limit sind. */
    add({ group, text, action = null, error = false } = {}) {
      const s = String(text == null ? '' : text).trim();
      if (!s) return null;
      const e = {
        id: ++seq, group: NOTICE_GROUPS.includes(group) ? group : 'system', text: s.slice(0, TEXT_MAX), at: now(),
        action: action && typeof action.run === 'function' ? { label: String(action.label || ''), run: action.run } : null,
        error: !!error, read: false,
      };
      items.push(e);
      if (items.length > limit) items = items.slice(items.length - limit);
      emit();
      return e;
    },
    /** Alle Eintraege, neueste zuerst */
    list: () => items.slice().reverse(),
    /** Nach Gruppen (feste Reihenfolge, nur Gruppen mit Eintraegen), in jeder die neuesten zuerst */
    grouped: () => NOTICE_GROUPS.map((group) => ({ group, entries: items.filter((e) => e.group === group).reverse() })).filter((g) => g.entries.length),
    unread: () => items.reduce((n, e) => n + (e.read ? 0 : 1), 0),
    /** Das Panel ist offen: alles gilt als gelesen */
    markRead() { if (items.some((e) => !e.read)) { items = items.map((e) => (e.read ? e : { ...e, read: true })); emit(); } },
    remove(id) { const n = items.length; items = items.filter((e) => e.id !== id); if (items.length !== n) emit(); },
    clearGroup(group) { const n = items.length; items = items.filter((e) => e.group !== group); if (items.length !== n) emit(); },
    clear() { if (items.length) { items = []; emit(); } },
    /** Aenderungen melden (Glocke, offenes Panel); gibt die Abmeldung zurueck */
    subscribe(fn) { subs.add(fn); return () => subs.delete(fn); },
  };
}
