/* =====================================================================
 * Benannte Arbeitsflaechen (docs/SHELL-UMBAU.md, Punkt 2): nur Rechnen, kein DOM, getestet in tests/frontend/workspaces.test.mjs.
 * Ein Modell ist { spaces: [{ id, name }], current }. Jedes Fenster nennt seine Flaeche mit ihrer id; sichtbar sind nur die Fenster der aktuellen.
 * desktop.js haelt das Modell, zeichnet Chip und Menues und versteckt die Fenster der anderen Flaechen; im Arbeitsplatz-Dokument steht es pro Geraet auf dem Server.
 * Die Grenzen sind dieselben wie in WorkspaceRules auf dem Server (6 Flaechen, Namen 1 bis 24 Zeichen ohne Steuerzeichen, Kennungen wie Fensterkennungen).
 * ===================================================================== */

export const MAX_SPACES = 6;
export const MAX_NAME = 24;
const ID = /^[A-Za-z0-9_:.-]{1,64}$/;
// Steuerzeichen (C0, DEL, C1): ein Name ist eine Zeile Text
const CONTROL = /[\u0000-\u001f\u007f-\u009f]/;

/** Ein Name, wie er gespeichert wird: Steuerzeichen raus, Leerraum an den Enden weg, hoechstens 24 Zeichen. '' = kein gueltiger Name. */
export function cleanName(s) {
  const x = String(s ?? '').replace(new RegExp(CONTROL.source, 'g'), '').trim();
  return [...x].slice(0, MAX_NAME).join('').trim();
}
const validName = (s) => typeof s === 'string' && s.length >= 1 && [...s].length <= MAX_NAME && !CONTROL.test(s);

/** Eine freie Kennung (ws1, ws2 ...) */
function freeId(spaces) {
  const used = new Set(spaces.map((s) => s.id));
  for (let i = 1; ; i++) if (!used.has('ws' + i)) return 'ws' + i;
}

/**
 * Das Modell aus einem gespeicherten Dokument (oder nichts): ungueltige und doppelte Eintraege fallen weg, hoechstens 6, ohne Flaechen gibt es eine mit defaultName.
 * Ein altes Dokument ohne spaces heisst eine Flaeche. current ist immer eine vorhandene Flaeche.
 */
export function normalize(spaces, current, defaultName) {
  const seen = new Set(), out = [];
  for (const s of Array.isArray(spaces) ? spaces : []) {
    if (!s || !ID.test(s.id || '') || seen.has(s.id) || out.length >= MAX_SPACES) continue;
    const name = cleanName(s.name);
    if (!name) continue;
    seen.add(s.id); out.push({ id: s.id, name });
  }
  if (!out.length) out.push({ id: 'ws1', name: cleanName(defaultName) || 'ws1' });
  return { spaces: out, current: seen.has(current) ? current : out[0].id };
}

/** Der naechste freie Name nach dem Muster fmt(n) ("Arbeitsfläche 2"): die kleinste Zahl ab 1, deren Name noch nicht vergeben ist */
export function nextName(model, fmt) {
  const names = new Set(model.spaces.map((s) => s.name));
  for (let n = 1; ; n++) { const x = cleanName(fmt(n)); if (!names.has(x)) return x; }
}

/** Neue Flaeche am Ende. Gibt { model, id } zurueck oder null, wenn schon 6 da sind oder der Name ungueltig ist. Die aktuelle bleibt, wer wechseln will, ruft select. */
export function addSpace(model, name) {
  const n = cleanName(name);
  if (!n || model.spaces.length >= MAX_SPACES) return null;
  const id = freeId(model.spaces);
  return { model: { ...model, spaces: [...model.spaces, { id, name: n }] }, id };
}

/** Umbenennen; null, wenn es die Flaeche nicht gibt oder vom Namen nichts uebrig bleibt */
export function renameSpace(model, id, name) {
  const n = cleanName(name);
  if (!n || !model.spaces.some((s) => s.id === id)) return null;
  return { ...model, spaces: model.spaces.map((s) => (s.id === id ? { ...s, name: n } : s)) };
}

/**
 * Loeschen. Die letzte Flaeche bleibt (null). Die Fenster der geloeschten wandern auf die erste verbleibende (target); war sie die aktuelle, wird target die aktuelle.
 * @returns {{ model, target: string } | null}
 */
export function removeSpace(model, id) {
  if (model.spaces.length <= 1 || !model.spaces.some((s) => s.id === id)) return null;
  const spaces = model.spaces.filter((s) => s.id !== id), target = spaces[0].id;
  return { model: { spaces, current: model.current === id ? target : model.current }, target };
}

/** Auf eine andere Flaeche wechseln; unbekannt = bleibt */
export const selectSpace = (model, id) => (model.spaces.some((s) => s.id === id) ? { ...model, current: id } : model);

/** Die Flaeche eines Fensters: seine, wenn es sie gibt, sonst die erste (ein Fenster ohne Angabe aus einem alten Dokument oder von einer geloeschten Flaeche) */
export const spaceOf = (model, space) => (model.spaces.some((s) => s.id === space) ? space : model.spaces[0].id);

/** Liegt ein Fenster auf der aktuellen Flaeche? */
export const onCurrent = (model, space) => spaceOf(model, space) === model.current;

/** Die Fenster (Liste mit .space) auf der aktuellen Flaeche, in ihrer Reihenfolge */
export const visibleWindows = (model, list) => list.filter((w) => onCurrent(model, w.space));

export const spaceName = (model, id) => (model.spaces.find((s) => s.id === id) || model.spaces[0]).name;
export { validName as isSpaceName };
