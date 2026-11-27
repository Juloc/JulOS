import { test } from 'node:test';
import assert from 'node:assert/strict';
import { dockLook, restoreApp, appPins, toggleAppPin, dockApps, DEFAULT_PINS } from '../../src/JulOS.Frontend/wwwroot/desktop-apps.js';
import { planRestore } from '../../src/JulOS.Frontend/wwwroot/desktop-workspace.js';

/* Apps des Desktops und Dock (docs/SHELL-UMBAU.md Punkt 11) */

test('Dock: Leiste nur mit einem sichtbaren Fenster in full auf dieser Arbeitsflaeche, sonst Insel', () => {
  assert.equal(dockLook([]), 'island');
  assert.equal(dockLook(undefined), 'island');
  assert.equal(dockLook([{ full: false }, { full: false, minimized: true }]), 'island');
  assert.equal(dockLook([{ full: true }]), 'bar');
  assert.equal(dockLook([{ full: false }, { full: true }]), 'bar');          // auch wenn ein schwebendes Fenster davor liegt
  assert.equal(dockLook([{ full: true, minimized: true }]), 'island');       // minimiert: Insel
  assert.equal(dockLook([{ full: true, off: true }]), 'island');             // auf einer anderen Arbeitsflaeche: Insel
  assert.equal(dockLook([{ full: true, dialog: true }]), 'island');
});

test('altes Start-Fenster: der Bereich wird seine App, Startansicht und App-Uebersicht werden nichts', () => {
  assert.equal(restoreApp('services'), 'connections');
  assert.equal(restoreApp('hosts'), 'hosts');
  assert.equal(restoreApp('system'), 'system');
  assert.equal(restoreApp('settings'), 'settings');
  assert.equal(restoreApp('home'), null);
  assert.equal(restoreApp('apps'), null);
  // die anderen Apps und die neuen Fenster bleiben, was sie sind; Unbekanntes faellt weg
  for (const id of ['connections', 'files', 'about', 'caddy', 'ddns']) assert.equal(restoreApp(id), id);
  for (const x of ['', 'toString', 'unbekannt', null, undefined, 3]) assert.equal(restoreApp(x), null);
});

test('Wiederherstellen eines alten Dokuments: das Start-Fenster wird seine App und doppelt nichts', () => {
  const doc = (app, extra = []) => ({ windows: [{ id: 'home', kind: 'app', app }, ...extra], dock: { order: ['home', ...extra.map((w) => w.id)] }, focus: 'home' });
  const appKey = (token) => restoreApp(token);
  assert.deepEqual(planRestore(doc('services'), { appKey, connections: new Set() }).apps.map((w) => [w.id, w.key]), [['home', 'connections']]);
  assert.deepEqual(planRestore(doc('home'), { appKey, connections: new Set() }), { apps: [], conns: [], order: [], focus: null });
  // altes home mit Hosts und ein neues Hosts-Fenster: nur eines kommt
  assert.equal(planRestore(doc('hosts', [{ id: 'hosts', kind: 'app', app: 'hosts' }]), { appKey, connections: new Set() }).apps.length, 1);
});

test('angeheftete Apps: ohne Einstellung der Standard, Unbekanntes und Doppeltes faellt weg', () => {
  assert.deepEqual(appPins(undefined), DEFAULT_PINS);
  assert.deepEqual(appPins(['files', 'files', 'home', 'system']), ['files', 'system']);
  assert.deepEqual(toggleAppPin(['files'], 'hosts'), ['files', 'hosts']);
  assert.deepEqual(toggleAppPin(['files', 'hosts'], 'files'), ['hosts']);
  assert.deepEqual(toggleAppPin(['files'], 'home'), ['files']);
});

test('Apps im Dock: angeheftete zuerst, dann offene; ausgeschaltete Module fehlen', () => {
  assert.deepEqual(dockApps(['connections', 'files'], ['system', 'files', 'desktop']), ['connections', 'files', 'system', 'desktop']);
  assert.deepEqual(dockApps(['caddy', 'files'], ['ddns'], (id) => id !== 'caddy' && id !== 'ddns'), ['files']);
});
