import { test } from 'node:test';
import assert from 'node:assert/strict';
import { scaleTo, fitOf, sourceKind, terminalLines, PreviewStore, REFRESH_MS } from '../../src/JulOS.Frontend/wwwroot/tab-previews.js';

test('the picture is at most 480 wide, never enlarged, none for an empty canvas', () => {
  assert.deepEqual(scaleTo(1120, 687), { w: 480, h: 294 });
  assert.deepEqual(scaleTo(300, 200), { w: 300, h: 200 });
  assert.deepEqual(scaleTo(4000, 1), { w: 480, h: 1 });
  assert.equal(scaleTo(0, 100), null);
  assert.equal(scaleTo(100, 0), null);
});
test('a tall picture fills the width from the top, a wide one is shown whole', () => {
  assert.equal(fitOf(390, 800), 'top');
  assert.equal(fitOf(1120, 687), 'whole');
  assert.equal(fitOf(500, 500), 'whole');
});
test('the source is the terminal, the canvas of the own engine, or the symbol only', () => {
  const term = { buffer: {} };
  assert.equal(sourceKind({ view: { term }, client: null }), 'terminal');
  assert.equal(sourceKind({ client: { display: { flatten() {} } } }), 'canvas');
  assert.equal(sourceKind({ client: { display: {} } }), 'symbol');
  assert.equal(sourceKind({}), 'symbol');
  assert.equal(sourceKind(null), 'symbol');
});
test('terminal lines are the visible ones without empty lines at the end', () => {
  const rows = ['ubuntu@host:~$ ls', 'a  b', '', 'ubuntu@host:~$ ', '', ''];
  const term = { rows: 6, buffer: { active: { viewportY: 10, getLine: (y) => (y - 10 < rows.length ? { translateToString: () => rows[y - 10] } : null) } } };
  assert.deepEqual(terminalLines(term), ['ubuntu@host:~$ ls', 'a  b', '', 'ubuntu@host:~$ ']);
  assert.deepEqual(terminalLines({ rows: 3, buffer: { active: { viewportY: 0, getLine: () => null } } }), []);
});
test('the store keeps the last picture, drops closed sessions, and refreshes at most every few seconds', () => {
  const s = new PreviewStore();
  s.set('a', { url: 'x' }); s.set('b', { url: 'y' });
  s.prune(['a']);
  assert.deepEqual([s.get('a'), s.get('b')], [{ url: 'x' }, null]);
  assert.equal(s.due(0), true);
  s.stamp(1000);
  assert.equal(s.due(1000 + REFRESH_MS - 1), false);
  assert.equal(s.due(1000 + REFRESH_MS), true);
});
