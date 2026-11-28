import { test } from 'node:test';
import assert from 'node:assert/strict';
import { leaf, leaves, split, remove, rects, neighbor, resize, autoDir, newTabs, canAddTab, canSplit, stepTab, MAX_PANES, MAX_TABS } from '../../src/JulOS.Frontend/wwwroot/term-layout.js';

/* Tabs und Bereiche eines Terminalfensters (docs/SHELL-UMBAU.md Punkt 20) */
test('Teilen und Wegnehmen: der Nachbar rueckt nach, das letzte Blatt gibt null', () => {
  let t = leaf('a');
  t = split(t, 'a', 'right', 'b');
  t = split(t, 'b', 'down', 'c');
  assert.deepEqual(leaves(t), ['a', 'b', 'c']);
  assert.deepEqual(remove(t, 'b'), { dir: 'right', ratio: 0.5, a: leaf('a'), b: leaf('c') });
  assert.deepEqual(remove(remove(t, 'b'), 'a'), leaf('c'));
  assert.equal(remove(leaf('x'), 'x'), null);
  assert.deepEqual(remove(t, 'nope'), t);
});

test('Rechtecke und Nachbarn: links, rechts, oben, unten', () => {
  let t = split(leaf('a'), 'a', 'right', 'b');          // a links, b rechts
  t = split(t, 'b', 'down', 'c');                       // b oben rechts, c unten rechts
  const r = rects(t);
  assert.deepEqual(r.a, { x: 0, y: 0, w: 0.5, h: 1 });
  assert.deepEqual(r.c, { x: 0.5, y: 0.5, w: 0.5, h: 0.5 });
  assert.equal(neighbor(t, 'a', 'right') !== null, true);
  assert.equal(neighbor(t, 'a', 'left'), null);
  assert.equal(neighbor(t, 'b', 'down'), 'c');
  assert.equal(neighbor(t, 'c', 'up'), 'b');
  assert.equal(neighbor(t, 'c', 'left'), 'a');
  assert.equal(neighbor(t, 'c', 'right'), null);
  assert.equal(neighbor(t, 'zzz', 'up'), null);
});

test('Groesse aendern: die Kante des naechsten Teilers in dieser Achse wandert, mit Grenzen', () => {
  let t = split(leaf('a'), 'a', 'right', 'b');
  const wider = resize(t, 'a', 'right');
  assert.ok(Math.abs(wider.ratio - 0.55) < 1e-9);
  assert.ok(Math.abs(resize(t, 'b', 'left').ratio - 0.45) < 1e-9);
  assert.equal(resize(t, 'a', 'down'), t);               // kein Teiler in dieser Achse
  for (let i = 0; i < 30; i++) t = resize(t, 'a', 'right');
  assert.equal(t.ratio, 0.85);
});

test('Tabs: Grenzen und Wechsel im Kreis', () => {
  let tabs = newTabs('a');
  assert.equal(canAddTab(tabs) && canSplit(tabs), true);
  tabs = { tabs: Array.from({ length: MAX_TABS }, (_, i) => ({ tree: leaf('t' + i), focus: 't' + i })), current: 0 };
  assert.equal(canAddTab(tabs), false);
  assert.equal(stepTab(tabs, -1), MAX_TABS - 1);
  assert.equal(stepTab(tabs, 1), 1);
  let big = leaf('p0');
  for (let i = 1; i < MAX_PANES; i++) big = split(big, 'p' + (i - 1), 'right', 'p' + i);
  const full = { tabs: [{ tree: big, focus: 'p0' }], current: 0 };
  assert.equal(canSplit(full), false);
  assert.equal(canAddTab(full), false);
  assert.equal(autoDir(1000, 400), 'right');
  assert.equal(autoDir(400, 1000), 'down');
});
