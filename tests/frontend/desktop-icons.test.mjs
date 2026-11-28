import { test } from 'node:test';
import assert from 'node:assert/strict';
import { gridSize, cellAt, freeCell, nextCell, layout, placeIcon, addIcon, cleanIcons, compactIcons, CELL, PAD } from '../../src/JulOS.Frontend/wwwroot/desktop-icons.js';

/* Symbole auf dem Desktop (docs/SHELL-UMBAU.md Punkt 13): Raster, Einrasten, freie Zelle bei Zusammenstoss */
const grid = { cols: 4, rows: 3 };
const at = (...cells) => new Set(cells.map(([x, y]) => x + ',' + y));

test('Raster aus der Flaeche, mindestens eine Zelle', () => {
  assert.deepEqual(gridSize({ w: 2 * PAD + 4 * CELL.w + 10, h: 2 * PAD + 3 * CELL.h }), { cols: 4, rows: 3 });
  assert.deepEqual(gridSize({ w: 10, h: 10 }), { cols: 1, rows: 1 });
});

test('Einrasten: die naechste Zelle, am Rand festgehalten', () => {
  assert.deepEqual(cellAt(PAD + CELL.w * 1.4, PAD + CELL.h * 0.6, grid), { x: 1, y: 1 });
  assert.deepEqual(cellAt(-500, -500, grid), { x: 0, y: 0 });
  assert.deepEqual(cellAt(9999, 9999, grid), { x: 3, y: 2 });
});

test('Zusammenstoss: die naechste freie Zelle; voll: keine', () => {
  assert.deepEqual(freeCell({ x: 1, y: 1 }, at(), grid), { x: 1, y: 1 });
  const near = freeCell({ x: 1, y: 1 }, at([1, 1]), grid);
  assert.equal(Math.abs(near.x - 1) + Math.abs(near.y - 1), 1);                 // ein direkter Nachbar
  assert.deepEqual(freeCell({ x: 1, y: 1 }, at([1, 1]), grid), { x: 0, y: 1 });  // gleich weit: lieber links
  const all = new Set(); for (let x = 0; x < 4; x++) for (let y = 0; y < 3; y++) all.add(x + ',' + y);
  assert.equal(freeCell({ x: 0, y: 0 }, all, grid), null);
});

test('neues Symbol: spaltenweise von oben links', () => {
  assert.deepEqual(nextCell(at(), grid), { x: 0, y: 0 });
  assert.deepEqual(nextCell(at([0, 0], [0, 1]), grid), { x: 0, y: 2 });
  assert.deepEqual(nextCell(at([0, 0], [0, 1], [0, 2]), grid), { x: 1, y: 0 });
  const a = addIcon(addIcon([], { k: 'c', id: 'one' }, grid), { k: 'a', id: 'files' }, grid);
  assert.deepEqual(a.map((it) => [it.id, it.x, it.y]), [['one', 0, 0], ['files', 0, 1]]);
  assert.equal(addIcon(a, { k: 'c', id: 'one' }, grid), a);                    // schon da: bleibt
});

test('Ablegen: auf eine belegte Zelle rutscht das Symbol daneben, das andere bleibt liegen', () => {
  const items = [{ k: 'c', id: 'one', x: 0, y: 0 }, { k: 'a', id: 'files', x: 0, y: 1 }];
  const moved = placeIcon(items, { k: 'a', id: 'files' }, { x: 2, y: 2 }, grid);
  assert.deepEqual(moved.find((it) => it.id === 'files'), { k: 'a', id: 'files', x: 2, y: 2 });
  const onto = placeIcon(items, { k: 'a', id: 'files' }, { x: 0, y: 0 }, grid);
  assert.deepEqual(onto.find((it) => it.id === 'one'), items[0]);
  assert.notDeepEqual(onto.find((it) => it.id === 'files'), { k: 'a', id: 'files', x: 0, y: 0 });
});

test('Anzeige: doppelte und zu weit draussen liegende Zellen werden zur naechsten freien, gespeichert bleibt die eigene', () => {
  const shown = layout([{ k: 'c', id: 'a1', x: 0, y: 0 }, { k: 'c', id: 'a2', x: 0, y: 0 }, { k: 'c', id: 'a3', x: 50, y: 0 }], grid);
  assert.deepEqual(shown.map((it) => [it.cell.x, it.cell.y]), [[0, 0], [0, 1], [3, 0]]);
  assert.equal(shown[2].x, 50);
});

test('Einstellung saeubern: Unbekanntes, Doppeltes und Werte ausserhalb fallen weg; auto ist Standard an', () => {
  const v = cleanIcons({ items: [{ k: 'c', id: 'x1', x: 1, y: 2 }, { k: 'c', id: 'x1', x: 3, y: 3 }, { k: 'z', id: 'y', x: 0, y: 0 }, { k: 'a', id: 'bad id', x: 0, y: 0 }, { k: 'a', id: 'files', x: -1, y: 0 }, { k: 'a', id: 'hosts', x: 1.5, y: 0 }] });
  assert.deepEqual(v, { auto: true, items: [{ k: 'c', id: 'x1', x: 1, y: 2 }] });
  assert.equal(cleanIcons({ auto: false }).auto, false);
  assert.deepEqual(cleanIcons(null), { auto: true, items: [] });
  assert.deepEqual(compactIcons({ auto: true, items: [] }), { items: [] });
  assert.deepEqual(compactIcons({ auto: false, items: [] }), { auto: false, items: [] });
});
