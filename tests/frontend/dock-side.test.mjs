import { test } from 'node:test';
import assert from 'node:assert/strict';
import { SIDES, effectiveSide, dockInset, workArea, atEdge, swipeIn } from '../../src/JulOS.Frontend/wwwroot/dock-side.js';

/* Der Rand des Docks (docs/SHELL-UMBAU.md Punkt 19) */
test('effectiveSide: unbekannt ist unten, auf dem Tablet gibt es links nicht', () => {
  assert.deepEqual(SIDES, ['bottom', 'left', 'right']);
  assert.equal(effectiveSide('left', false), 'left');
  assert.equal(effectiveSide('right', false), 'right');
  assert.equal(effectiveSide('left', true), 'bottom');
  assert.equal(effectiveSide('right', true), 'right');
  for (const bad of [undefined, null, 'top', '', 5, {}]) assert.equal(effectiveSide(bad, false), 'bottom');
});

test('workArea: der Dock nimmt nur auf seiner Seite Platz, die Taskleiste der VM kommt dazu, nie negativ', () => {
  const v = { w: 1300, h: 820 };
  assert.deepEqual(workArea(v, 34, dockInset('bottom', 62)), { x: 0, y: 34, w: 1300, h: 724 });
  assert.deepEqual(workArea(v, 34, dockInset('left', 62)), { x: 62, y: 34, w: 1238, h: 786 });
  assert.deepEqual(workArea(v, 34, dockInset('right', 62)), { x: 0, y: 34, w: 1238, h: 786 });
  assert.deepEqual(workArea(v, 34, dockInset('left', 0)), { x: 0, y: 34, w: 1300, h: 786 });                // automatisch: nichts frei
  assert.deepEqual(workArea(v, 34, dockInset('right', 62), { top: 10, right: 20, bottom: 30, left: 5 }), { x: 5, y: 44, w: 1213, h: 746 });
  assert.deepEqual(workArea({ w: 20, h: 20 }, 34, dockInset('left', 62)), { x: 62, y: 34, w: 0, h: 0 });
});

test('atEdge und swipeIn: der Rand des Docks, nicht der untere', () => {
  const v = { w: 1000, h: 600 };
  assert.equal(atEdge('bottom', { x: 500, y: 598 }, v, 6), true);
  assert.equal(atEdge('bottom', { x: 2, y: 300 }, v, 6), false);
  assert.equal(atEdge('left', { x: 2, y: 300 }, v, 6), true);
  assert.equal(atEdge('left', { x: 500, y: 598 }, v, 6), false);
  assert.equal(atEdge('right', { x: 997, y: 300 }, v, 6), true);
  assert.equal(atEdge('right', { x: 997, y: 300 }, v, 6, 20), true);          // Taskleiste rechts: der Streifen liegt daneben
  assert.equal(atEdge('right', { x: 960, y: 300 }, v, 6, 20), false);
  assert.equal(swipeIn('bottom', { x: 400, y: 590 }, { x: 400, y: 560 }, v, 24, 24), true);
  assert.equal(swipeIn('bottom', { x: 400, y: 500 }, { x: 400, y: 460 }, v, 24, 24), false);   // beginnt nicht am Rand
  assert.equal(swipeIn('right', { x: 990, y: 300 }, { x: 960, y: 300 }, v, 24, 24), true);
  assert.equal(swipeIn('right', { x: 990, y: 300 }, { x: 980, y: 300 }, v, 24, 24), false);    // zu kurz
  assert.equal(swipeIn('left', { x: 10, y: 300 }, { x: 40, y: 300 }, v, 24, 24), true);
});

test('desktop.css: die Regeln fuer den Dock am Rand gelten nur fuer links und rechts, nie fuer unten (ein Selektor [data-side] ohne Wert traefe auch den Standard)', async () => {
  const fs = await import('node:fs');
  const css = fs.readFileSync(new URL('../../src/JulOS.Frontend/wwwroot/desktop.css', import.meta.url), 'utf8');
  assert.equal(/\[data-side\]/.test(css), false);
});
