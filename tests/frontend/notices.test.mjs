import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createNotices, badgeText, shouldToast, connectionNotice, NOTICE_GROUPS, NOTICE_LIMIT, TEXT_MAX } from '../../src/JulOS.Frontend/wwwroot/notices.js';

const clock = () => { let t = 1000; return () => (t += 10); };

test('add: Gruppe, Zeit, Aktion; unbekannte Gruppe wird System, leerer Text wird nicht aufgenommen', () => {
  const n = createNotices({ now: clock() });
  const run = () => {};
  const a = n.add({ group: 'tasks', text: '  Updates fertig ', action: { label: 'Anzeigen', run } });
  assert.equal(a.group, 'tasks'); assert.equal(a.text, 'Updates fertig'); assert.equal(a.at, 1010);
  assert.deepEqual(a.action, { label: 'Anzeigen', run }); assert.equal(a.read, false); assert.equal(a.error, false);
  assert.equal(n.add({ group: 'boese', text: 'x' }).group, 'system');
  assert.equal(n.add({ group: 'system', text: '   ' }), null);
  assert.equal(n.add({ text: null }), null);
  assert.equal(n.add({ group: 'system', text: 'ohne Lauf', action: { label: 'x' } }).action, null);      // eine Aktion ohne Funktion ist keine
  assert.equal(n.add({ text: 'y'.repeat(TEXT_MAX + 50) }).text.length, TEXT_MAX);
  assert.deepEqual(NOTICE_GROUPS, ['tasks', 'connections', 'system']);
});

test('list und grouped: neueste zuerst, Gruppen in fester Reihenfolge und nur mit Eintraegen', () => {
  const n = createNotices({ now: clock() });
  n.add({ group: 'system', text: 's1' });
  n.add({ group: 'tasks', text: 't1' });
  n.add({ group: 'system', text: 's2' });
  assert.deepEqual(n.list().map((e) => e.text), ['s2', 't1', 's1']);
  assert.deepEqual(n.grouped().map((g) => [g.group, g.entries.map((e) => e.text)]), [['tasks', ['t1']], ['system', ['s2', 's1']]]);
});

test('hoechstens 100 Eintraege: der aelteste faellt heraus', () => {
  const n = createNotices({ now: clock() });
  for (let i = 0; i < NOTICE_LIMIT + 5; i++) n.add({ text: 'n' + i });
  const l = n.list();
  assert.equal(l.length, NOTICE_LIMIT);
  assert.equal(l[0].text, 'n104'); assert.equal(l.at(-1).text, 'n5');
  assert.equal(n.unread(), NOTICE_LIMIT);
});

test('ungelesen, markRead, entfernen, Gruppe und alles leeren; Abonnenten hoeren jede Aenderung', () => {
  const n = createNotices({ now: clock() });
  let calls = 0; const off = n.subscribe(() => calls++);
  const a = n.add({ group: 'tasks', text: 'a' }); n.add({ group: 'connections', text: 'b' }); n.add({ group: 'connections', text: 'c' });
  assert.equal(n.unread(), 3); assert.equal(calls, 3);
  n.markRead(); assert.equal(n.unread(), 0); assert.equal(calls, 4);
  n.markRead(); assert.equal(calls, 4);                       // nichts geaendert: keine Meldung
  n.add({ group: 'system', text: 'd' }); assert.equal(n.unread(), 1);
  n.remove(a.id); assert.deepEqual(n.list().map((e) => e.text), ['d', 'c', 'b']);
  n.remove(9999); assert.equal(calls, 6);
  n.clearGroup('connections'); assert.deepEqual(n.list().map((e) => e.text), ['d']);
  n.clear(); assert.deepEqual(n.list(), []); assert.equal(n.unread(), 0);
  off(); n.add({ text: 'e' }); assert.equal(calls, 8);
});

test('badgeText: nichts bei 0, die Zahl bis 9, dann 9+', () => {
  assert.equal(badgeText(0), ''); assert.equal(badgeText(-1), ''); assert.equal(badgeText(undefined), '');
  assert.equal(badgeText(1), '1'); assert.equal(badgeText(9), '9'); assert.equal(badgeText(10), '9+'); assert.equal(badgeText(100), '9+');
});

test('shouldToast: ohne Nicht stoeren immer; mit nur Fehler mit Aktion', () => {
  const plain = { error: false, action: null }, errNoAct = { error: true, action: null }, errAct = { error: true, action: { label: 'x', run() {} } }, okAct = { error: false, action: { label: 'x', run() {} } };
  for (const e of [plain, errNoAct, errAct, okAct]) assert.equal(shouldToast(e, false), true);
  assert.equal(shouldToast(plain, true), false); assert.equal(shouldToast(errNoAct, true), false); assert.equal(shouldToast(okAct, true), false);
  assert.equal(shouldToast(errAct, true), true);
  assert.equal(shouldToast(null, false), false);
});

test('connectionNotice: Abriss, Neuverbinden, Fehler, Uebernahme und wieder verbunden danach; nichts doppelt', () => {
  assert.deepEqual(connectionNotice('PC', { state: 'reconnecting', text: 'Verbinde neu' }, 'connected'), { group: 'connections', text: 'PC: Verbinde neu', error: false });
  assert.equal(connectionNotice('PC', { state: 'taken', text: 'Woanders offen' }, 'connected').error, true);
  assert.equal(connectionNotice('PC', { state: 'error', text: 'Fehler' }, '').error, true);
  assert.equal(connectionNotice('PC', { state: 'connected', text: 'Verbunden' }, 'reconnecting').text, 'PC: Verbunden');
  assert.equal(connectionNotice('PC', { state: 'connected', text: 'Verbunden' }, 'connecting'), null);       // der erste Aufbau ist kein Ereignis
  assert.equal(connectionNotice('PC', { state: 'reconnecting', text: 'x' }, 'reconnecting'), null);
  assert.equal(connectionNotice('PC', { state: 'disconnected', text: '' }, 'connected'), null);
});
