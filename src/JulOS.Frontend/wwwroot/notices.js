/* =====================================================================
 * Mitteilungen (docs/SHELL-UMBAU.md, Punkt 7 und 17): die Liste hinter der Glocke. Reine Logik ohne DOM, damit Desktop und Handy dieselbe
 * Datei nutzen; getestet in tests/frontend/notices.test.mjs.
 *
 * Zwei Quellen:
 *  - Eintraege dieser Seite (Aufgaben, Verbindungen, System): nur im Speicher der Seite, hoechstens 100, ein Neuladen leert sie. Nichts davon geht
 *    in den localStorage oder an den Server, denn die Texte koennen Inhalte nennen (Namen von Verbindungen, Meldungen eines Hosts).
 *  - Eintraege des Servers (Hosts, Sicherheit): die Meldungen aus alert_log (noticefeed.js setzt sie mit setRemote); gesehen und erledigt merkt der Server.
 * Kleine Bestaetigungen ("Gespeichert", Tipps) kommen nicht in die Liste (keepNotice): nur Fehler, Eintraege mit Aktion und die festen Quellen.
 * Eintrag: { id, group, title?, text, at (ms), action: { label, run } | null, error, read, remote?: Nummer beim Server, rule?, kind?, mute?: () => void }
 * ===================================================================== */

/** Reihenfolge der Gruppen im Panel: nach Quelle (agents: Anfragen von KI-Agenten, vom Server, aber ohne "Erledigt": sie gehen mit der Entscheidung) */
export const NOTICE_GROUPS = ['agents', 'hosts', 'tasks', 'connections', 'security', 'system'];
/** Gruppen, deren Eintraege vom Server kommen (Erledigt geht an den Server) */
export const REMOTE_GROUPS = ['hosts', 'security'];
export const NOTICE_LIMIT = 100;
export const TEXT_MAX = 500;

/** Zahl an der Glocke: leer bei keiner, sonst die Zahl, ab 10 "9+" */
export const badgeText = (n) => (!(n > 0) ? '' : n > 9 ? '9+' : String(Math.floor(n)));

/** Soll der Hinweis aufpoppen? Mit "Nicht stoeren" nur Fehler, die eine Aktion brauchen (sie stehen trotzdem in der Liste). */
export const shouldToast = (entry, dnd) => !!entry && (!dnd || (entry.error && !!entry.action));

/** Kommt ein Hinweis in die Liste? Fehler, Hinweise mit Aktion und alles aus Aufgaben, Verbindungen, Hosts, Sicherheit; kleine Bestaetigungen bleiben nur ein Toast. */
export const keepNotice = ({ group, action, error } = {}) => !!error || !!(action && typeof action.run === 'function') || ['tasks', 'connections', 'hosts', 'security'].includes(group);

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

/** @param {{ now?: () => number, limit?: number, keep?: (n: object) => boolean }} [opts] */
export function createNotices({ now = () => Date.now(), limit = NOTICE_LIMIT, keep = keepNotice } = {}) {
  let items = [];          // Eintraege dieser Seite, aelteste zuerst
  let remote = [];         // Eintraege des Servers, neueste zuerst
  let seq = 0;
  const subs = new Set();
  const emit = () => { for (const f of subs) f(); };
  const all = () => [...remote, ...items.slice().reverse()].sort((a, b) => b.at - a.at);

  return {
    /** Nimmt einen Hinweis auf; null, wenn der Text leer ist oder er nicht in die Liste gehoert (keepNotice). Der aelteste faellt heraus, wenn es mehr als limit sind. */
    add({ group, text, action = null, error = false } = {}) {
      const s = String(text == null ? '' : text).trim();
      if (!s) return null;
      const g = ['tasks', 'connections', 'security', 'system'].includes(group) ? group : 'system';      // "hosts" kommt nur vom Server; "security" auch von hier (der Proxy-Hinweis)
      const act = action && typeof action.run === 'function' ? { label: String(action.label || ''), run: action.run } : null;
      if (!keep({ group: g, action: act, error })) return null;
      const e = { id: ++seq, group: g, text: s.slice(0, TEXT_MAX), at: now(), action: act, error: !!error, read: false };
      items.push(e);
      if (items.length > limit) items = items.slice(items.length - limit);
      emit();
      return e;
    },
    /** Die Eintraege des Servers ersetzen (noticefeed.js). Was hier schon gelesen war, bleibt gelesen, auch wenn der Server es noch nicht weiss. */
    setRemote(list) {
      const before = new Map(remote.map((e) => [e.id, e]));
      remote = (list || []).map((e) => ({ ...e, read: e.read || !!(before.get(e.id) && before.get(e.id).read) }));
      emit();
    },
    /** Alle Eintraege, neueste zuerst */
    list: all,
    /** Nach Gruppen (feste Reihenfolge, nur Gruppen mit Eintraegen), in jeder die neuesten zuerst */
    grouped: () => { const l = all(); return NOTICE_GROUPS.map((group) => ({ group, entries: l.filter((e) => e.group === group) })).filter((g) => g.entries.length); },
    unread: () => all().reduce((n, e) => n + (e.read ? 0 : 1), 0),
    /** Die hoechste Nummer eines Server-Eintrags (fuer "gesehen bis"), 0 ohne */
    remoteTop: () => remote.reduce((m, e) => Math.max(m, e.remote || 0), 0),
    /** Das Panel ist offen: alles gilt als gelesen */
    markRead() {
      if (!all().some((e) => !e.read)) return;
      items = items.map((e) => (e.read ? e : { ...e, read: true })); remote = remote.map((e) => (e.read ? e : { ...e, read: true })); emit();
    },
    /** Entfernt einen Eintrag ("Erledigt"); gibt ihn zurueck (ein Server-Eintrag traegt remote, das Erledigt geht dann an den Server) */
    remove(id) {
      const e = all().find((x) => x.id === id); if (!e) return null;
      items = items.filter((x) => x.id !== id); remote = remote.filter((x) => x.id !== id); emit();
      return e;
    },
    clearGroup(group) { const n = items.length + remote.length; items = items.filter((e) => e.group !== group); remote = remote.filter((e) => e.group !== group); if (items.length + remote.length !== n) emit(); },
    clear() { if (items.length || remote.length) { items = []; remote = []; emit(); } },
    /** Aenderungen melden (Glocke, offenes Panel); gibt die Abmeldung zurueck */
    subscribe(fn) { subs.add(fn); return () => subs.delete(fn); },
  };
}
