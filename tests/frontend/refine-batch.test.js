import { test } from 'node:test';
import assert from 'node:assert/strict';
import { RefineBatch } from '../../src/JulOS.Frontend/wwwroot/refine-batch.js';

// Zeit von Hand: Zeitgeber laufen erst, wenn der Test die Uhr vorstellt
function clock() {
  let t = 0, timers = [];
  return {
    now: () => t,
    setTimer: (fn, ms) => { const h = { fn, at: t + ms }; timers.push(h); return h; },
    clearTimer: h => { timers = timers.filter(x => x !== h); },
    advance(ms) { t += ms; for (const h of timers.filter(x => x.at <= t)) { timers = timers.filter(x => x !== h); h.fn(); } },
  };
}
const tile = (x, y) => ({ x, y, w: 32, h: 32 });

test('tiles of one sweep are applied together, not one by one', () => {
  const c = clock(), out = [];
  const b = new RefineBatch(i => out.push(i.length), { ...c });
  for (let y = 0; y < 10; y++) { b.add(tile(0, y * 32)); c.advance(40); }
  assert.deepEqual(out, []);
  c.advance(200);
  assert.deepEqual(out, [10]);
});

test('a never-ending sweep still shows up after maxMs', () => {
  const c = clock(), out = [];
  const b = new RefineBatch(i => out.push(i.length), { ...c, maxMs: 700 });
  for (let i = 0; i < 40; i++) { b.add(tile(0, 0)); c.advance(50); }
  assert.ok(out.length >= 2 && out[0] > 0);
});

test('tiles inside a cleared rectangle are dropped, others stay', () => {
  const c = clock(), out = [];
  const b = new RefineBatch(i => out.push(i.map(t => t.y)), { ...c });
  b.add(tile(0, 0)); b.add(tile(0, 64));
  b.drop([[0, 0, 100, 40]]);
  c.advance(300);
  assert.deepEqual(out, [[64]]);
});

test('a run that is only partly cleared stays and gets a hole, a fully cleared one goes and frees its bitmap', () => {
  const c = clock(), out = [];
  const b = new RefineBatch((i) => out.push(i), { ...c });
  const closed = [];
  const bmp = (n) => ({ close: () => closed.push(n) });
  b.add({ x: 0, y: 0, w: 320, h: 32, bitmap: bmp('run') });          // zehn Kacheln in einer Zeile
  b.add({ x: 0, y: 64, w: 32, h: 32, bitmap: bmp('one') });
  b.drop([[64, 0, 32, 32], [0, 64, 32, 32]]);                         // eine Kachel des Laufs, die ganze andere
  assert.deepEqual(closed, ['one']);
  c.advance(300);
  assert.equal(out.length, 1);
  assert.equal(out[0].length, 1);
  assert.deepEqual(out[0][0].holes, [[64, 0, 32, 32]]);
});
test('clear frees the waiting bitmaps', () => {
  const c = clock(); const closed = [];
  const b = new RefineBatch(() => {}, { ...c });
  b.add({ x: 0, y: 0, w: 32, h: 32, bitmap: { close: () => closed.push(1) } });
  b.clear();
  assert.deepEqual(closed, [1]);
});
test('clear forgets everything and cancels the timer', () => {
  const c = clock(), out = [];
  const b = new RefineBatch(i => out.push(i), { ...c });
  b.add(tile(0, 0)); b.clear(); c.advance(1000);
  assert.deepEqual(out, []);
});
