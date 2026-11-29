import { test } from 'node:test';
import assert from 'node:assert/strict';
import { rank, sortRows, summary, mainAction, maxTemp, hasTemps, sparkPoints, asData, barHosts } from '../../src/JulOS.Frontend/wwwroot/hostlist.js';

/* Die Hosts-Uebersicht (docs/SHELL-UMBAU.md Punkt 15): Dringlichkeit, Reihenfolge, Zusammenfassung, Haupttaste, Temperatur, Kurve */
const host = (id, extra = {}) => ({ id, name: id, agent: { online: true }, ...extra });
const info = (x = {}) => ({ load: [0.2], cpuCount: 4, memory: { totalBytes: 100, availableBytes: 60 }, disks: [{ mount: '/', percent: 40 }], ...x });
const row = (x = {}) => ({ state: 'ok', info: info(), updates: { count: 0, security: 0, broken: [] }, failedServices: 0, dockerRestarting: 0, failedUnits: [], trend: [], ...x });

test('Dringlichkeit: getrennt, Sicherheit, Dienste und Platten, Last und Neustart, Updates, gut, ohne Agent', () => {
  assert.equal(rank(row(), host('a', { agent: { online: false } })), 0);
  assert.equal(rank(row({ state: 'error' }), host('a')), 0);
  assert.equal(rank(row({ updates: { count: 3, security: 1, broken: [] } }), host('a')), 1);
  assert.equal(rank(row({ updates: { count: 0, security: 0, broken: ['libc6'] } }), host('a')), 1);
  assert.equal(rank(row({ failedServices: 1 }), host('a')), 2);
  assert.equal(rank(row({ info: info({ disks: [{ mount: '/', percent: 93 }] }) }), host('a')), 2);
  assert.equal(rank(row({ info: info({ health: { md: [{ state: 'degraded' }] } }) }), host('a')), 2);
  assert.equal(rank(row({ info: info({ memory: { totalBytes: 100, availableBytes: 5 } }) }), host('a')), 3);
  assert.equal(rank(row({ info: info({ rebootRequired: true }) }), host('a')), 3);
  assert.equal(rank(row({ updates: { count: 4, security: 0, broken: [] } }), host('a')), 4);
  assert.equal(rank(row(), host('a')), 5);
  assert.equal(rank(null, { id: 'x', name: 'x', agent: null }), 6);
});

test('Reihenfolge und Zusammenfassung', () => {
  const hosts = [host('raspi'), host('nas'), host('backup', { agent: { online: false } }), host('media'), { id: 'plain', name: 'plain', agent: null }];
  const rows = new Map([['raspi', row()], ['nas', row({ failedServices: 1, updates: { count: 4, security: 0, broken: [] } })], ['media', row({ updates: { count: 6, security: 2, broken: [] } })]]);
  const list = sortRows(hosts, rows);
  assert.deepEqual(list.map((x) => x.host.id), ['backup', 'media', 'nas', 'raspi', 'plain']);
  assert.deepEqual(summary(list), { hosts: 5, attention: 3, updates: 10, security: 2, offline: 1 });
});

test('Haupttaste: das Dringendste mit Aktion, sonst nichts', () => {
  assert.equal(mainAction(row(), { id: 'x', agent: null }), null);
  assert.equal(mainAction(row(), host('a', { agent: { online: false } })).kind, 'agent');
  assert.deepEqual(mainAction(row({ updates: { count: 23, security: 9, broken: [] }, failedUnits: ['nginx.service'] }), host('a')), { kind: 'updates', action: 'updates.install', target: 'all', right: 'updates', count: 23, panel: 'updates' });
  assert.deepEqual(mainAction(row({ failedUnits: ['nginx.service'], updates: { count: 4, security: 0, broken: [] } }), host('a')), { kind: 'service', action: 'service.restart', target: 'nginx.service', right: 'services', panel: 'services' });
  assert.equal(mainAction(row({ info: info({ rebootRequired: true }) }), host('a')).kind, 'reboot');
  assert.equal(mainAction(row({ updates: { count: 4, security: 0, broken: [] } }), host('a')).count, 4);
  assert.equal(mainAction(row(), host('a')), null);
});

test('Temperatur: nur mit echtem Sensor, sonst faellt die Spalte weg', () => {
  assert.equal(maxTemp(info({ temps: [{ label: 'a', c: 50 }, { label: 'b', c: 61 }] })), 61);
  assert.equal(maxTemp(info()), null);
  assert.equal(hasTemps([row(), row({ info: info({ temps: [{ label: 'a', c: 50 }] }) })]), true);
  assert.equal(hasTemps([row(), row({ info: null })]), false);
});

test('Kurve: Punkte im Rahmen, zu wenig Punkte keine Kurve', () => {
  assert.equal(sparkPoints([{ cpu: 10 }], 'cpu', 100, 20), '');
  assert.equal(sparkPoints([{ cpu: 0 }, { cpu: 100 }, { cpu: 250 }], 'cpu', 100, 20), '0.0,19.0 50.0,1.0 100.0,1.0');
  assert.equal(sparkPoints([{ cpu: 10 }, { ram: 5 }, { cpu: 20 }], 'cpu', 10, 10).split(' ').length, 2);
});

test('Daten einer Zeile in der Form der Hinweise der Seite', () => {
  const d = asData(row({ failedServices: 2, dockerRestarting: 1 }));
  assert.equal(d.services.services.count, 2);
  assert.equal(d.docker.docker.restarting, 1);
  assert.equal(asData(row({ updates: null })).updates, null);
});

test('Volle Leiste: nur Hosts mit Aufmerksamkeit, das Dringendste zuerst, gekuerzt; alles gut = leer', () => {
  const hosts = [host('a'), host('b', { agent: { online: false } }), host('c'), host('d'), host('e'), host('f'), host('g'), { id: 'plain', name: 'plain', agent: null }];
  const rows = new Map(hosts.map((h) => [h.id, row()]));
  rows.set('c', row({ failedServices: 1 })); rows.set('d', row({ updates: { count: 2, security: 1, broken: [] } })); rows.set('e', row({ failedServices: 2 })); rows.set('f', row({ failedServices: 1 }));
  const r = barHosts(hosts, rows, 4);
  assert.deepEqual(r.items.map((x) => [x.id, x.tone]), [['b', 'bad'], ['d', 'bad'], ['c', 'warn'], ['e', 'warn']]);
  assert.equal(r.more, 1);
  assert.deepEqual(barHosts([host('a')], new Map([['a', row()]])), { items: [], more: 0 });
  assert.deepEqual(barHosts([], new Map()), { items: [], more: 0 });
});
