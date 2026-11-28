/* =====================================================================
 * Der Rand des Docks (docs/SHELL-UMBAU.md Punkt 19), reine Rechnung ohne DOM (Tests: tests/frontend/dock-side.test.mjs).
 * Der Dock steht unten (Standard), links oder rechts. Auf dem Tablet gibt es nur unten und rechts: links liegt dort die Rueckwisch-Geste des Browsers.
 * ===================================================================== */
export const SIDES = ['bottom', 'left', 'right'];

/** Der Rand, der wirklich gilt: Unbekanntes ist unten; auf dem Tablet wird links zu unten */
export function effectiveSide(side, touch) {
  if (!SIDES.includes(side)) return 'bottom';
  return touch && side === 'left' ? 'bottom' : side;
}

/** Was der Dock am Rand freihaelt (reserve in px, 0 wenn er nicht dauerhaft da ist): { l, r, b } */
export const dockInset = (side, reserve) => ({ l: side === 'left' ? reserve : 0, r: side === 'right' ? reserve : 0, b: side === 'bottom' ? reserve : 0 });

/**
 * Die Arbeitsflaeche der Fenster: view { w, h } ohne die Menueleiste (barH), den Dock (dock aus dockInset) und die Taskleiste der VM (tb { top, right, bottom, left }).
 * Gibt { x, y, w, h }; nie negativ.
 */
export function workArea(view, barH, dock, tb = { top: 0, right: 0, bottom: 0, left: 0 }) {
  const x = dock.l + tb.left, y = barH + tb.top;
  return { x, y, w: Math.max(0, view.w - x - dock.r - tb.right), h: Math.max(0, view.h - y - dock.b - tb.bottom) };
}

/** Liegt der Zeiger am Rand des Docks (der den versteckten Dock holt)? p { x, y }, view { w, h }, px Breite des Streifens, offset: was die Taskleiste dort schon belegt */
export function atEdge(side, p, view, px, offset = 0) {
  if (side === 'left') return p.x <= px + offset;
  if (side === 'right') return p.x >= view.w - px - offset;
  return p.y >= view.h - px - offset;
}

/** Wischen zum Dock: beginnt es am Rand (start) und geht es weit genug (cur) nach innen? px: Breite des Startstreifens, dist: Wischweg */
export function swipeIn(side, start, cur, view, px, dist) {
  if (side === 'left') return start.x <= px && cur.x - start.x >= dist;
  if (side === 'right') return start.x >= view.w - px && start.x - cur.x >= dist;
  return start.y >= view.h - px && start.y - cur.y >= dist;
}
