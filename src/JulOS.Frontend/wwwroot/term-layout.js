/* =====================================================================
 * Tabs und Bereiche eines Terminalfensters (docs/SHELL-UMBAU.md Punkt 20), reine Baumlogik ohne DOM (Tests: tests/frontend/term-layout.test.mjs).
 * Ein Tab ist ein Baum: ein Blatt { id } oder ein Teiler { dir: 'right' | 'down', ratio, a, b } ('right': a links, b rechts; 'down': a oben, b unten).
 * Jedes Blatt ist ein eigenes Terminal mit eigener SSH-Sitzung.
 * ===================================================================== */
export const MAX_TABS = 6, MAX_PANES = 8;

export const leaf = (id) => ({ id });
export const isLeaf = (n) => n && n.id !== undefined;
export const leaves = (n) => (isLeaf(n) ? [n.id] : [...leaves(n.a), ...leaves(n.b)]);
export const countLeaves = (n) => leaves(n).length;

/** Teilt das Blatt id: es bleibt a, das neue Blatt newId wird b. dir: 'right' | 'down' */
export function split(tree, id, dir, newId, ratio = 0.5) {
  if (isLeaf(tree)) return tree.id === id ? { dir, ratio, a: tree, b: leaf(newId) } : tree;
  return { ...tree, a: split(tree.a, id, dir, newId, ratio), b: split(tree.b, id, dir, newId, ratio) };
}

/** Nimmt das Blatt id weg; der Nachbar rueckt nach. Gibt null, wenn es das letzte war. */
export function remove(tree, id) {
  if (isLeaf(tree)) return tree.id === id ? null : tree;
  const a = remove(tree.a, id), b = remove(tree.b, id);
  if (!a) return b;
  if (!b) return a;
  return { ...tree, a, b };
}

/** 'auto' wie im Windows Terminal: das Gelaende bestimmt es, hier die laengere Seite (breite Bereiche nebeneinander, hohe untereinander) */
export const autoDir = (w, h) => (w >= h ? 'right' : 'down');

/** Rechtecke der Blaetter im Einheitsquadrat: id -> { x, y, w, h } */
export function rects(tree, r = { x: 0, y: 0, w: 1, h: 1 }, out = {}) {
  if (isLeaf(tree)) { out[tree.id] = r; return out; }
  if (tree.dir === 'right') { const w1 = r.w * tree.ratio; rects(tree.a, { ...r, w: w1 }, out); rects(tree.b, { x: r.x + w1, y: r.y, w: r.w - w1, h: r.h }, out); }
  else { const h1 = r.h * tree.ratio; rects(tree.a, { ...r, h: h1 }, out); rects(tree.b, { x: r.x, y: r.y + h1, w: r.w, h: r.h - h1 }, out); }
  return out;
}

/** Das Blatt neben id in Richtung dir ('left' | 'right' | 'up' | 'down'): das mit der groessten Ueberlappung, sonst das naechste; null, wenn dort keins liegt */
export function neighbor(tree, id, dir) {
  const rs = rects(tree), me = rs[id];
  if (!me) return null;
  const eps = 1e-6;
  let best = null, bestScore = -1;
  for (const [other, r] of Object.entries(rs)) {
    if (other === id) continue;
    let gap, overlap;
    if (dir === 'left') { gap = me.x - (r.x + r.w); overlap = Math.min(me.y + me.h, r.y + r.h) - Math.max(me.y, r.y); }
    else if (dir === 'right') { gap = r.x - (me.x + me.w); overlap = Math.min(me.y + me.h, r.y + r.h) - Math.max(me.y, r.y); }
    else if (dir === 'up') { gap = me.y - (r.y + r.h); overlap = Math.min(me.x + me.w, r.x + r.w) - Math.max(me.x, r.x); }
    else { gap = r.y - (me.y + me.h); overlap = Math.min(me.x + me.w, r.x + r.w) - Math.max(me.x, r.x); }
    if (gap < -eps || overlap <= eps) continue;
    const score = overlap - gap * 0.001;
    if (score > bestScore) { best = other; bestScore = score; }
  }
  return best;
}

/** Groesse aendern: der naechste Teiler ueber dem Blatt in dieser Achse verschiebt seine Kante um step (Anteil). dir: 'left' | 'right' | 'up' | 'down' */
export function resize(tree, id, dir, step = 0.05) {
  const horizontal = dir === 'left' || dir === 'right', want = horizontal ? 'right' : 'down';
  const path = [];
  (function find(n) { if (isLeaf(n)) return n.id === id; path.push(n); if (find(n.a) || find(n.b)) return true; path.pop(); return false; })(tree);
  let hit = null;
  for (let i = path.length - 1; i >= 0; i--) {
    if (path[i].dir !== want) continue;
    hit = path[i]; break;
  }
  if (!hit) return tree;
  // nach rechts oder unten: die Kante wandert dorthin, also waechst a
  const grow = dir === 'right' || dir === 'down' ? step : -step;
  const ratio = Math.min(0.85, Math.max(0.15, hit.ratio + grow));
  const walk = (n) => (isLeaf(n) ? n : n === hit ? { ...n, ratio } : { ...n, a: walk(n.a), b: walk(n.b) });
  return walk(tree);
}

/** Die Tabs eines Fensters: { tabs: [{ tree, focus }], current } */
export const newTabs = (id) => ({ tabs: [{ tree: leaf(id), focus: id }], current: 0 });
export const canAddTab = (tabs) => tabs.tabs.length < MAX_TABS && tabs.tabs.reduce((n, t) => n + countLeaves(t.tree), 0) < MAX_PANES;
export const canSplit = (tabs) => tabs.tabs.reduce((n, t) => n + countLeaves(t.tree), 0) < MAX_PANES;
export const stepTab = (tabs, delta) => (tabs.current + delta + tabs.tabs.length) % tabs.tabs.length;
