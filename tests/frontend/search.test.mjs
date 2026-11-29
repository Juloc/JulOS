import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fold, tier, score, search, flatten, moveSelection, settingsEntries, SEARCH_GROUPS, PER_GROUP } from '../../src/JulOS.Frontend/wwwroot/search.js';

const labels = (groups, g) => (groups.find((x) => x.group === g) || { hits: [] }).hits.map((h) => h.label);

test('fold: klein, ohne Akzente, ß als ss, Leerraum zusammengefasst', () => {
  assert.equal(fold('  Arbeitsfläche  Eins '), 'arbeitsflache eins');
  assert.equal(fold('Éclair'), 'eclair');
  assert.equal(fold('Straße'), 'strasse');
  assert.equal(fold(null), '');
});

test('tier: Anfang vor Wortanfang vor irgendwo', () => {
  assert.equal(tier('terminal', 'term'), 3);
  assert.equal(tier('xfce terminal', 'term'), 2);
  assert.equal(tier('xfce4-terminal', 'term'), 2);        // nach einem Bindestrich ist auch ein Wortanfang
  assert.equal(tier('determine', 'term'), 1);
  assert.equal(tier('chromium', 'term'), 0);
  assert.equal(tier('', 'x'), 0);
  assert.equal(tier('abc', ''), 0);
  // ein frueher Treffer mitten im Wort verdeckt keinen spaeteren Wortanfang
  assert.equal(tier('determine term', 'term'), 2);
});

test('score: der Name schlaegt die Stichworte bei gleicher Stufe, eine bessere Stufe in den Stichworten schlaegt den Namen', () => {
  const q = fold('dunk');
  assert.equal(score({ label: 'Dunkel' }, q), 7);
  assert.equal(score({ label: 'Farbschema', keys: ['dunkel'] }, q), 6);
  assert.equal(score({ label: 'Alles dunkel', keys: ['dunkel'] }, q), 6);
  assert.equal(score({ label: 'Nix' }, q), 0);
});

test('search: Rangfolge innerhalb der Gruppe, ohne Gross/Klein und Akzente, stabil bei Gleichstand', () => {
  const items = [
    { group: 'programs', label: 'Determine' },
    { group: 'programs', label: 'Xfce Terminal' },
    { group: 'programs', label: 'Terminal' },
    { group: 'programs', label: 'TERMINAL zwei' },
  ];
  assert.deepEqual(labels(search('term', items), 'programs'), ['Terminal', 'TERMINAL zwei', 'Xfce Terminal', 'Determine']);
  const acc = [{ group: 'settings', label: 'Arbeitsfläche merken' }];
  assert.deepEqual(labels(search('ARBEITSFLACHE', acc), 'settings'), ['Arbeitsfläche merken']);
  assert.deepEqual(labels(search('flä', acc), 'settings'), ['Arbeitsfläche merken']);
});

test('search: Gruppen in fester Reihenfolge, nur mit Treffern, hoechstens 6 je Gruppe', () => {
  const items = [
    { group: 'settings', label: 'Host-Schluessel' },
    { group: 'hosts', label: 'Hostname eins' },
    { group: 'windows', label: 'Host-Seite' },
    { group: 'unbekannt', label: 'Host' },
    ...Array.from({ length: 9 }, (_, i) => ({ group: 'connections', label: 'Host ' + i })),
  ];
  const r = search('host', items);
  assert.deepEqual(r.map((g) => g.group), ['windows', 'connections', 'hosts', 'settings']);
  assert.equal(labels(r, 'connections').length, PER_GROUP);
  assert.deepEqual(labels(r, 'connections'), ['Host 0', 'Host 1', 'Host 2', 'Host 3', 'Host 4', 'Host 5']);
  assert.deepEqual(SEARCH_GROUPS, ['windows', 'programs', 'connections', 'hosts', 'services', 'settings']);
});

test('search: leere Anfrage oder nur Leerraum findet nichts; Stichworte finden', () => {
  assert.deepEqual(search('', [{ group: 'programs', label: 'a' }]), []);
  assert.deepEqual(search('   ', [{ group: 'programs', label: 'a' }]), []);
  assert.deepEqual(labels(search('dark', [{ group: 'settings', label: 'Farbschema', keys: ['dunkel', 'dark'] }]), 'settings'), ['Farbschema']);
});

test('flatten und moveSelection: die Pfeile laufen ueber die Gruppen und bleiben an den Enden stehen', () => {
  const r = search('a', [{ group: 'windows', label: 'a1' }, { group: 'hosts', label: 'a2' }, { group: 'settings', label: 'a3' }]);
  const flat = flatten(r);
  assert.deepEqual(flat.map((h) => h.label), ['a1', 'a2', 'a3']);
  assert.equal(moveSelection(0, 1, flat.length), 1);       // von der ersten Gruppe in die naechste
  assert.equal(moveSelection(2, 1, flat.length), 2);
  assert.equal(moveSelection(0, -1, flat.length), 0);
  assert.equal(moveSelection(5, 0, 0), 0);
});

test('settingsEntries: eine Zeile je Einstellung dieser Oberflaeche, findbar auf Deutsch und Englisch und ueber Stichworte', () => {
  const groups = [{ id: 'appearance', title: 'g.app', rows: [
    { id: 'scheme', label: 'r.scheme', kw: 'dunkel hell dark light' },
    { id: 'color', label: 'r.color', only: 'phone' },
    { id: 'dock', label: 'r.dock', only: 'desktop' },
  ] }];
  const dicts = { de: { 'g.app': 'Darstellung', 'r.scheme': 'Farbschema', 'r.dock': 'Dock' }, en: { 'g.app': 'Appearance', 'r.scheme': 'Colour scheme', 'r.dock': 'Dock' } };
  const t = (k) => dicts.de[k];
  const list = settingsEntries(groups, 'desktop', dicts, t);
  assert.deepEqual(list.map((e) => e.id), ['scheme', 'dock']);
  assert.equal(list[0].label, 'Farbschema'); assert.equal(list[0].sub, 'Darstellung'); assert.equal(list[0].area, 'appearance');
  for (const q of ['farb', 'colour', 'dark', 'appearance']) assert.deepEqual(labels(search(q, list), 'settings')[0], 'Farbschema', q);
});
