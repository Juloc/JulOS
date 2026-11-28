// Die Meldungen des Servers in der Glocke (noticefeed.js): Eintrag aus einer Zeile, was sich stumm schalten laesst, Zeit, und dass die Push-Nachricht dieselben Worte nutzt
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import vm from 'node:vm';
import { toEntry, muteKey, canMute, noticeTime, RULE_TEXT, OK_TEXT } from '../../src/JulOS.Frontend/wwwroot/noticefeed.js';
import DE from '../../src/JulOS.Frontend/wwwroot/i18n/de.js';
import EN from '../../src/JulOS.Frontend/wwwroot/i18n/en.js';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'src', 'JulOS.Frontend', 'wwwroot');
const HOST = '0f8fad5b-d9cb-469f-a165-70867728950e';

test('ein Eintrag aus einer Zeile: Titel ist der Name, Text die Art (wie in der Push-Nachricht), Oeffnen nur mit Host', () => {
  let opened = null;
  const e = toEntry({ id: 41, at: '2026-11-28T10:00:00Z', hostId: HOST, host: 'nas', rule: 'disk', kind: 'alert', detail: '/srv 93 %', seen: false, group: 'hosts' }, { open: (row) => { opened = row.id; }, openLabel: 'Öffnen' });
  assert.equal(e.id, 'r41'); assert.equal(e.remote, 41); assert.equal(e.group, 'hosts'); assert.equal(e.title, 'nas');
  assert.equal(e.text, 'Platte fast voll · /srv 93 %'); assert.equal(e.read, false); assert.equal(e.at, Date.parse('2026-11-28T10:00:00Z'));
  e.action.run(); assert.equal(opened, 41); assert.equal(e.action.label, 'Öffnen');
  const p = toEntry({ id: 42, at: '2026-11-28T10:00:00Z', hostId: null, host: 'Pixel', rule: 'passkey_added', kind: 'alert', seen: true, group: 'security' }, { open: () => {} });
  assert.equal(p.group, 'security'); assert.equal(p.text, 'Neuer Passkey eingerichtet'); assert.equal(p.action, null); assert.equal(p.read, true);
  assert.equal(toEntry({ id: 1, at: 'x', host: 'h', rule: 'security', kind: 'alert', detail: '9' }).text, 'Neue Sicherheitsupdates');      // die Zahl steht schon im Text der Regel
});

test('stumm schalten: Regeln der Hosts (bei "wieder in Ordnung" die Rueckmeldung) und Verbindungen, nie Sicherheit', () => {
  assert.equal(muteKey({ rule: 'disk', kind: 'alert' }), 'disk');
  assert.equal(muteKey({ rule: 'offline', kind: 'ok' }), 'recoverOffline');
  assert.equal(muteKey({ rule: 'passkey_added', kind: 'alert' }), null);
  assert.equal(canMute({ group: 'hosts', remote: 3, rule: 'reboot', kind: 'alert' }), true);
  assert.equal(canMute({ group: 'security', remote: 4, rule: 'passkey_removed', kind: 'alert' }), false);
  assert.equal(canMute({ group: 'connections', id: 2 }), true);
  assert.equal(canMute({ group: 'tasks', id: 3 }), false);
  assert.equal(canMute({ group: 'security', id: 5, text: 'Proxy' }), false);
});

test('Zeit: heute nur die Uhrzeit, sonst mit Tag', () => {
  const now = new Date(2026, 10, 28, 15, 0);
  assert.equal(noticeTime(new Date(2026, 10, 28, 9, 5).getTime(), now), '09:05');
  assert.equal(noticeTime(new Date(2026, 10, 26, 9, 5).getTime(), now), '26.11. 09:05');
});

test('die Push-Nachricht nutzt dieselben Worte wie die Glocke (sw-push.js gegen das Woerterbuch)', () => {
  const ctx = vm.createContext({});
  vm.runInContext(readFileSync(join(root, 'sw-push.js'), 'utf8'), ctx);
  const TX = vm.runInContext('PUSH_TEXT', ctx);
  for (const [lang, dict] of [['de', DE], ['en', EN]]) {
    for (const [rule, key] of Object.entries(RULE_TEXT)) if (rule !== 'test') assert.equal(TX[lang].rule[rule], dict[key], `${lang} ${rule}`);
    for (const [rule, key] of Object.entries(OK_TEXT)) assert.equal(TX[lang].ok[rule], dict[key], `${lang} ok ${rule}`);
    assert.equal(TX[lang].open, dict['notices.open']); assert.equal(TX[lang].done, dict['notices.clear']);
  }
  const m = vm.runInContext(`describePush({ v: 1, n: 1, items: [{ h: 'nas', r: 'disk', k: 'alert', id: '${HOST}', l: 41 }] }, 'de')`, ctx);
  assert.equal(m.title, 'nas'); assert.equal(m.body, 'Platte fast voll'); assert.deepEqual([...m.ids], [41]); assert.equal(m.url, `/#host=${HOST}`);
  assert.deepEqual([...vm.runInContext(`describePush({ v: 1, n: 1, items: [{ h: 'JulOS', r: 'test', k: 'alert' }] }, 'de')`, ctx).ids], []);
});

test('der Worker laedt die Push-Handler und spricht mit dem Server nur ueber die eigenen Wege', () => {
  const sw = readFileSync(join(root, 'sw-push.js'), 'utf8');
  assert.match(sw, /'X-JulOS': '1'/);
  assert.match(sw, /credentials: 'same-origin'/);
  assert.match(sw, /\/api\/notices\/\$\{id\}\/done/);
});
