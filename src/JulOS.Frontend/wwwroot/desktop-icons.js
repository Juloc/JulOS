/* =====================================================================
 * Symbole auf dem Desktop (docs/SHELL-UMBAU.md Punkt 13): Verbindungen, Apps von JulOS und Apps der Familie liegen auf dem Hintergrund in einem unsichtbaren Raster.
 * Reine Regeln ohne DOM (getestet in tests/frontend/desktop-icons.test.mjs): das Raster aus der Flaeche, Einrasten, die naechste freie Zelle bei Zusammenstoss,
 * die erste freie Zelle fuer ein neues Symbol (spaltenweise von oben links) und das Saeubern der Einstellung "desktop.icons" (Server, je Benutzer).
 * Ein Eintrag: { k: 'a' (App) | 'c' (Verbindung) | 'f' (App der Familie), id, x (Spalte), y (Zeile) }. Gespeichert werden Zellen, keine Pixel: das Raster passt zu jeder Anzeige.
 * ===================================================================== */

export const CELL = { w: 96, h: 100 };          // eine Zelle des Rasters: Kachel, Name in zwei Zeilen, Luft
export const PAD = 12;                           // Abstand zum Rand der Flaeche
export const MAX_ICONS = 200, MAX_CELL = 99;     // wie auf dem Server (SettingsRules.cs)
const KINDS = ['a', 'c', 'f'];
const ID = /^[0-9A-Za-z_-]{1,64}$/;

export const iconKey = (it) => it.k + ':' + it.id;
const cellKey = (x, y) => x + ',' + y;
const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));

/** Wie viele Spalten und Zeilen auf die Flaeche passen (w, h: die freie Flaeche unter der Systemleiste und ueber dem Dock); mindestens eine */
export function gridSize({ w, h }) {
  return { cols: Math.max(1, Math.floor((w - 2 * PAD) / CELL.w)), rows: Math.max(1, Math.floor((h - 2 * PAD) / CELL.h)) };
}

/** Die Zelle unter einem Punkt (x, y: obere linke Ecke des Symbols relativ zur Flaeche), ins Raster gezogen */
export function cellAt(x, y, grid) {
  return { x: clamp(Math.round((x - PAD) / CELL.w), 0, grid.cols - 1), y: clamp(Math.round((y - PAD) / CELL.h), 0, grid.rows - 1) };
}
/** Die Pixel der oberen linken Ecke einer Zelle */
export const cellPos = (c) => ({ left: PAD + c.x * CELL.w, top: PAD + c.y * CELL.h });

/** Die freie Zelle, die want am naechsten liegt (want selbst, wenn sie frei ist); taken: Set aus "x,y". null, wenn das Raster voll ist. */
export function freeCell(want, taken, grid) {
  let best = null, bestD = Infinity;
  for (let x = 0; x < grid.cols; x++) {
    for (let y = 0; y < grid.rows; y++) {
      if (taken.has(cellKey(x, y))) continue;
      const d = (x - want.x) ** 2 + (y - want.y) ** 2 + x * 1e-6;          // gleich weit: lieber weiter links, dann weiter oben
      if (d < bestD) { bestD = d; best = { x, y }; }
    }
  }
  return best;
}

/** Die erste freie Zelle fuer ein neues Symbol: spaltenweise von oben links, wie auf einem Desktop gewohnt */
export function nextCell(taken, grid) {
  for (let x = 0; x < grid.cols; x++) for (let y = 0; y < grid.rows; y++) if (!taken.has(cellKey(x, y))) return { x, y };
  return null;
}

/** Wo jedes Symbol gezeigt wird: in seiner Zelle, wenn sie im Raster liegt und noch frei ist; sonst in der naechsten freien (nur zur Anzeige, gespeichert bleibt seine Zelle) */
export function layout(items, grid) {
  const taken = new Set(), out = [];
  for (const it of items) {
    const want = { x: clamp(it.x, 0, grid.cols - 1), y: clamp(it.y, 0, grid.rows - 1) };
    const c = taken.has(cellKey(want.x, want.y)) ? freeCell(want, taken, grid) : want;
    if (!c) break;                       // das Raster ist voll: der Rest bleibt unsichtbar, bis Platz ist
    taken.add(cellKey(c.x, c.y)); out.push({ ...it, cell: c });
  }
  return out;
}

/** Legt ein Symbol in die Zelle want (oder die naechste freie); ein anderes Symbol dort bleibt liegen. Neue Liste. */
export function placeIcon(items, entry, want, grid) {
  const rest = items.filter((it) => iconKey(it) !== iconKey(entry));
  const taken = new Set(layout(rest, grid).map((it) => cellKey(it.cell.x, it.cell.y)));
  const c = freeCell(want, taken, grid);
  return c ? [...rest, { k: entry.k, id: entry.id, x: c.x, y: c.y }] : items;
}

/** Fuegt ein Symbol hinzu, falls es noch nicht da ist: in die erste freie Zelle */
export function addIcon(items, entry, grid) {
  if (items.some((it) => iconKey(it) === iconKey(entry)) || items.length >= MAX_ICONS) return items;
  const c = nextCell(new Set(layout(items, grid).map((it) => cellKey(it.cell.x, it.cell.y))), grid);
  return c ? [...items, { k: entry.k, id: entry.id, x: c.x, y: c.y }] : items;
}

/** Die Einstellung aus irgendeinem Wert: { auto (neue Verbindungen auf den Desktop, Standard an), items }. Unbekanntes und Doppeltes faellt weg. */
export function cleanIcons(raw) {
  const r = raw && typeof raw === 'object' ? raw : {};
  const seen = new Set(), items = [];
  for (const it of Array.isArray(r.items) ? r.items : []) {
    if (items.length >= MAX_ICONS || !it || !KINDS.includes(it.k) || !ID.test(it.id || '')) continue;
    if (!Number.isInteger(it.x) || !Number.isInteger(it.y) || it.x < 0 || it.y < 0 || it.x > MAX_CELL || it.y > MAX_CELL || seen.has(iconKey(it))) continue;
    seen.add(iconKey(it)); items.push({ k: it.k, id: it.id, x: it.x, y: it.y });
  }
  return { auto: r.auto !== false, items };
}

/** So wird es gespeichert: auto nur, wenn es aus ist */
export const compactIcons = (v) => ({ ...(v.auto ? {} : { auto: false }), items: v.items });
