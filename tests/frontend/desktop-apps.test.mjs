import { test } from 'node:test';
import assert from 'node:assert/strict';
import { dockAway, canFull, rememberedState, opensFull, restoreApp, appPins, toggleAppPin, dockApps, DEFAULT_PINS, PINNABLE } from '../../src/JulOS.Frontend/wwwroot/desktop-apps.js';
import { planRestore } from '../../src/JulOS.Frontend/wwwroot/desktop-workspace.js';

/* Apps des Desktops und Dock (docs/SHELL-UMBAU.md Punkt 11) */

test('Dock: immer die Insel; mit einem Fenster in full vorn ist sie in jedem Modus weg, bis der Rand sie holt', () => {
  for (const mode of ['auto', 'always', 'toggle']) {
    assert.equal(dockAway({ mode, fullFront: true }), true, mode);
    assert.equal(dockAway({ mode, fullFront: true, shown: true }), false, mode);
    assert.equal(dockAway({ mode, fullFront: true, shown: true, collapsed: true }), false, mode);
  }
  assert.equal(dockAway({ mode: 'auto' }), true);
  assert.equal(dockAway({ mode: 'auto', shown: true }), false);
  assert.equal(dockAway({ mode: 'always' }), false);
  assert.equal(dockAway({ mode: 'toggle', collapsed: true }), true);
  assert.equal(dockAway({ mode: 'toggle', collapsed: false }), false);
});

test('full: jedes Fenster ausser einem Dialog', () => {
  for (const kind of ['app', 'desktop', 'vnc', 'terminal', 'placeholder', 'task']) assert.equal(canFull(kind), true, kind);
  for (const kind of ['dialog', '', undefined, null]) assert.equal(canFull(kind), false, String(kind));
});

test('letzter Zustand: Apps, VNC und Terminal merken full oder schwebend, Desktop-Sitzungen oeffnen immer full', () => {
  assert.equal(rememberedState('app', true), 'full');
  assert.equal(rememberedState('app', false), 'float');
  assert.equal(rememberedState('vnc', true), 'full');
  assert.equal(rememberedState('terminal', false), 'float');
  for (const kind of ['desktop', 'placeholder', 'dialog', 'task']) assert.equal(rememberedState(kind, true), null, kind);
  // oeffnen: ohne Gedaechtnis schwebend, mit "full" wieder full; RDP immer full
  assert.equal(opensFull('app', undefined), false);
  assert.equal(opensFull('app', 'full'), true);
  assert.equal(opensFull('app', 'float'), false);
  assert.equal(opensFull('terminal', 'full'), true);
  assert.equal(opensFull('vnc', 'float'), false);
  assert.equal(opensFull('desktop', undefined), true);
  assert.equal(opensFull('desktop', 'float'), true);
  assert.equal(opensFull('placeholder', 'full'), false);
});

test('keine allgemeine Desktop-, VNC- oder Terminal-App zum Anheften', () => {
  for (const id of ['desktop', 'vnc', 'terminal']) assert.equal(PINNABLE.includes(id), false, id);
  assert.deepEqual(appPins(['desktop', 'files', 'terminal']), ['files']);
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
  assert.deepEqual(dockApps(['connections', 'files'], ['system', 'files', 'claude']), ['connections', 'files', 'system', 'claude']);
  assert.deepEqual(dockApps(['caddy', 'files'], ['ddns'], (id) => id !== 'caddy' && id !== 'ddns'), ['files']);
});
