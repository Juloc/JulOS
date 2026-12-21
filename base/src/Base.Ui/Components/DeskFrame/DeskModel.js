// What the taskbar knows about windows, as pure functions (decision 819, no DOM): Desk.js builds the entries from its windows and from the sessions of a remote desk, and draws what these functions say.
//   entry = { session, id, app, title, min, front }   session '' is this desk's own window, anything else is the id of a remote session; id is the window's id inside that session.
// A key of the taskbar belongs to one app of one session. A local app and a remote app are the same thing to every function here: one key, one stroke rule, one list.
export const MAX_STROKES = 5;

export const keyOf = (e) => (e.session || '') + '|' + e.app;

/** the entries grouped by key (session and app), in the order they were first seen */
export function groupEntries(entries) {
  const groups = new Map();
  for (const e of entries) {
    const key = keyOf(e);
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(e);
  }
  return groups;
}

/** the front window: the one that has the focus and is not minimised; none when everything is minimised or there is no window */
export const frontOf = (entries) => entries.find((e) => e.front && !e.min) ?? null;

/**
 * The strokes under the key of one app. The ACTIVE app (the one that holds the front window) shows one accent stroke for every open window it has (a minimised one is still open), at most MAX_STROKES;
 * an app that is open in the background shows one short grey stroke; an app with no window shows none. Never a number: a number on a key is for notices.
 */
export function strokes(list, front) {
  if (!list.length) return { accent: 0, grey: false };
  if (front && list.includes(front)) return { accent: Math.min(list.length, MAX_STROKES), grey: false };
  return { accent: 0, grey: true };
}

/** the rows of the window list of one key: one per window, with its title; the row of the front window is the current one */
export function rows(list, front) {
  return list.map((e) => ({ session: e.session || '', id: e.id, title: e.title, current: e === front, min: !!e.min }));
}

/** the window a row (or a menu line) refers to, if it still exists in the session it was made for; null when it is gone (a stale row) */
export function resolve(entries, ref) {
  if (!ref) return null;
  return entries.find((e) => (e.session || '') === (ref.session || '') && e.id === ref.id) ?? null;
}

/**
 * What the X of a row closes: exactly the one window the row names, in the session the row was made for, or nothing when it is gone. It never names another window, and the answer says nothing about switching: closing does
 * not activate the window first.
 */
export function closeTarget(entries, ref) {
  const e = resolve(entries, ref);
  return e ? { session: e.session || '', id: e.id } : null;
}

/**
 * Drops what no longer exists: an entry of a remote session that is not live, or of a window the session no longer lists. live is a Map of session id to the Set of window ids of that session; the desk's own windows
 * (session '') are always live, the desk reads them itself. A menu or list that was made before a session changed holds refs; the same check (resolve) drops them at the time of the click.
 */
export function dropStale(entries, live) {
  return entries.filter((e) => !e.session || (live.get(e.session)?.has(e.id) ?? false));
}

/** the room the wall's icon row takes at the top of the work area (icon 54 px, name, margin): a new window starts below it; maximise and the snap layouts still use the whole area (decision 843) */
export const WALL_ROW = 112;

/**
 * Where the n-th new window without a saved place opens, as fractions of the work area: under the wall's row, each one a little lower and further right than the one before (a cascade of six), and never
 * lower than the area allows. workH is the height of the work area in px.
 */
export function startPlace(n, workH) {
  const top = Math.min(WALL_ROW / Math.max(workH, 1), 0.3);
  const k = ((n % 6) + 6) % 6;
  const h = Math.min(0.72, 1 - top - 0.06 - k * 0.03);
  return { x: 0.06 + k * 0.03, y: top + k * 0.03, w: 0.6, h: Math.max(h, 0.3) };
}
