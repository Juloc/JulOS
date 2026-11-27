import { test } from 'node:test';
import assert from 'node:assert/strict';
import { MAX_SPACES, MAX_NAME, cleanName, normalize, nextName, addSpace, renameSpace, removeSpace, selectSpace, spaceOf, onCurrent, visibleWindows, spaceName, isSpaceName } from '../../src/JulOS.Frontend/wwwroot/workspaces.js';

const fmt = (n) => `Arbeitsfläche ${n}`;
const one = () => normalize(null, null, fmt(1));

test('ohne Flaechen (altes Dokument) gibt es genau eine mit dem Standardnamen', () => {
  assert.deepEqual(one(), { spaces: [{ id: 'ws1', name: 'Arbeitsfläche 1' }], current: 'ws1' });
  assert.deepEqual(normalize([], 'x', fmt(1)).current, 'ws1');
});

test('normalize: ungueltige, doppelte und ueberzaehlige Eintraege fallen weg, current zeigt immer auf eine vorhandene', () => {
  const many = Array.from({ length: 9 }, (_, i) => ({ id: 'a' + i, name: 'N' + i }));
  const m = normalize([{ id: 'bad id', name: 'x' }, { id: 'a0', name: '  A  ' }, { id: 'a0', name: 'doppelt' }, { id: 'e', name: '\u0007' }, ...many], 'a8', fmt(1));
  assert.equal(m.spaces.length, MAX_SPACES);
  assert.deepEqual(m.spaces[0], { id: 'a0', name: 'A' });
  assert.ok(!m.spaces.some((s) => s.id === 'e'), 'nur Steuerzeichen: kein Name');
  assert.equal(m.current, 'a0', 'a8 fiel ueber die Grenze, also die erste');
});

test('Namen: Steuerzeichen raus, getrimmt, hoechstens 24 Zeichen (auch bei Emoji)', () => {
  assert.equal(cleanName(' Büro\n\tArbeit '), 'BüroArbeit');
  assert.equal(cleanName('x'.repeat(30)).length, MAX_NAME);
  assert.equal([...cleanName('😀'.repeat(30))].length, MAX_NAME);
  assert.equal(cleanName('   '), '');
  assert.ok(isSpaceName('A') && isSpaceName('x'.repeat(24)) && !isSpaceName('') && !isSpaceName('x'.repeat(25)) && !isSpaceName('a\u0085b'));
});

test('hinzufuegen bis 6, dann nicht mehr; der naechste freie Name', () => {
  let m = one();
  for (let i = 2; i <= MAX_SPACES; i++) {
    const r = addSpace(m, nextName(m, fmt));
    assert.ok(r); m = r.model;
    assert.equal(r.id, 'ws' + i); assert.equal(spaceName(m, r.id), 'Arbeitsfläche ' + i);
  }
  assert.equal(addSpace(m, 'Sieben'), null);
  assert.equal(m.current, 'ws1', 'hinzufuegen wechselt nicht');
  assert.equal(addSpace(one(), '  '), null, 'leerer Name');
  const gap = removeSpace(m, 'ws3').model;
  assert.equal(nextName(gap, fmt), 'Arbeitsfläche 3', 'eine Luecke wird zuerst gefuellt');
  assert.equal(addSpace(gap, 'Neu').id, 'ws3');
});

test('umbenennen: nur vorhandene, nur gueltige Namen', () => {
  const m = one();
  assert.equal(spaceName(renameSpace(m, 'ws1', ' Mail '), 'ws1'), 'Mail');
  assert.equal(renameSpace(m, 'ws9', 'x'), null);
  assert.equal(renameSpace(m, 'ws1', '\n'), null);
});

test('loeschen: die letzte bleibt, die Fenster wandern auf die erste verbleibende, die aktuelle folgt', () => {
  assert.equal(removeSpace(one(), 'ws1'), null);
  let m = addSpace(one(), 'B').model; m = addSpace(m, 'C').model; m = selectSpace(m, 'ws1');
  const r = removeSpace(m, 'ws1');
  assert.equal(r.target, 'ws2'); assert.equal(r.model.current, 'ws2');
  const r2 = removeSpace(selectSpace(m, 'ws3'), 'ws2');
  assert.equal(r2.target, 'ws1'); assert.equal(r2.model.current, 'ws3', 'eine andere geloeschte aendert die aktuelle nicht');
  assert.equal(removeSpace(m, 'nope'), null);
});

test('sichtbar sind nur die Fenster der aktuellen Flaeche; ohne oder mit unbekannter Angabe gehoert ein Fenster zur ersten', () => {
  let m = addSpace(one(), 'B').model;
  const wins = [{ id: 'a', space: 'ws1' }, { id: 'b', space: 'ws2' }, { id: 'c' }, { id: 'd', space: 'weg' }];
  assert.deepEqual(visibleWindows(m, wins).map((w) => w.id), ['a', 'c', 'd']);
  m = selectSpace(m, 'ws2');
  assert.deepEqual(visibleWindows(m, wins).map((w) => w.id), ['b']);
  assert.equal(spaceOf(m, 'weg'), 'ws1'); assert.ok(onCurrent(m, 'ws2'));
  assert.equal(selectSpace(m, 'nope'), m, 'unbekannt: bleibt');
});
