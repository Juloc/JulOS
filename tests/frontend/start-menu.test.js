import { test } from 'node:test';
import assert from 'node:assert/strict';
import { groupOf, sections, search, resolve, addRecent, cleanRecent, hasCategories, letterOf, moveSel, RECENT_MAX } from '../../src/JulOS.Frontend/wwwroot/start-menu.js';

const app = (id, name, categories) => ({ id, name, categories });
const apps = [app('ff', 'Firefox', ['Network', 'WebBrowser']), app('wr', 'Writer', ['Office', 'WordProcessor']), app('xt', 'XTerm', ['System', 'TerminalEmulator']),
  app('gm', 'Gimp', ['Graphics']), app('zz', 'Zebra', []), app('ca', 'Calculator', ['Utility', 'Calculator'])];

test('a program belongs to the first matching group, none gives other', () => {
  assert.equal(groupOf(app('a', 'A', ['Network'])), 'internet');
  assert.equal(groupOf(app('a', 'A', ['Utility', 'Development'])), 'dev');   // Reihenfolge der Gruppen, nicht der Eintraege
  assert.equal(groupOf(app('a', 'A', [])), 'other');
  assert.equal(groupOf({ id: 'a', name: 'A' }), 'other');
});
test('with categories the sections follow the group order and other comes last', () => {
  const s = sections(apps);
  assert.deepEqual(s.map((x) => x.key), ['office', 'internet', 'graphics', 'system', 'tools', 'other']);
  assert.deepEqual(s.at(-1).apps.map((a) => a.name), ['Zebra']);
});
test('without any category (an older agent) it is A to Z with letters, # last', () => {
  const plain = [app('1', 'beta'), app('2', 'Alpha'), app('3', 'agent'), { id: '4', name: '3D View' }];
  assert.equal(hasCategories(plain), false);
  const s = sections(plain);
  assert.deepEqual(s.map((x) => x.letter), ['A', 'B', '#']);
  assert.deepEqual(s[0].apps.map((a) => a.name), ['agent', 'Alpha']);
});
test('entries without an id or a name are skipped', () => {
  assert.deepEqual(sections([{ id: 'x' }, { name: 'y' }, null, app('ok', 'Ok', [])]).flatMap((s) => s.apps.map((a) => a.id)), ['ok']);
});
test('search ranks the start of the name before words, inside, id and category', () => {
  const list = [app('a', 'My Fire', []), app('b', 'Firefox', []), app('c', 'Prefire', []), app('d', 'Other', ['Fire']), app('e', 'Nope', [])];
  assert.deepEqual(search(list, 'fire').map((a) => a.id), ['b', 'a', 'c', 'd']);
  assert.deepEqual(search(list, '  '), []);
  assert.deepEqual(search(list, 'FIREFOX').map((a) => a.id), ['b']);
});
test('resolve keeps the order of the ids and drops unknown ones', () => {
  assert.deepEqual(resolve(apps, ['gm', 'nope', 'ff']).map((a) => a.id), ['gm', 'ff']);
});
test('recent: newest first, no doubles, at most eight', () => {
  let l = [];
  for (let i = 0; i < 12; i++) l = addRecent(l, 'a' + i);
  assert.equal(l.length, RECENT_MAX);
  assert.deepEqual(addRecent(['x', 'y', 'z'], 'y'), ['y', 'x', 'z']);
  assert.deepEqual(addRecent(null, ''), []);
  assert.deepEqual(cleanRecent(['a', 3, null, 'b']), ['a', 'b']);
});
test('letters and arrow keys', () => {
  assert.equal(letterOf('ärger'), 'Ä');
  assert.equal(letterOf('7zip'), '#');
  assert.equal(moveSel(-1, 'ArrowDown', 3), 0);
  assert.equal(moveSel(2, 'ArrowDown', 3), 2);
  assert.equal(moveSel(0, 'ArrowUp', 3), -1);
  assert.equal(moveSel(0, 'ArrowDown', 0), -1);
});
