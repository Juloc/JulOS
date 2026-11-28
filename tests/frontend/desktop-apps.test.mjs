import { test } from 'node:test';
import assert from 'node:assert/strict';
import { dockAway, canFull, rememberedState, opensFull, restoreApp, appPins, toggleAppPin, dockApps, dropIndex, insertPin, catalog, DEFAULT_PINS, PINNABLE } from '../../src/JulOS.Frontend/wwwroot/desktop-apps.js';
import { planRestore } from '../../src/JulOS.Frontend/wwwroot/desktop-workspace.js';

/* Apps des Desktops und Dock (docs/SHELL-UMBAU.md Punkt 11) */

test('Dock: der Modus allein sagt, ob die Insel weg ist; immer heisst immer, auch vor einem Fenster in full', () => {
  assert.equal(dockAway({ mode: 'always' }), false);
  assert.equal(dockAway({ mode: 'always', fullFront: true }), false);
  assert.equal(dockAway({ mode: 'auto' }), true);
  assert.equal(dockAway({ mode: 'auto', fullFront: true }), true);
  assert.equal(dockAway({ mode: 'auto', shown: true }), false);
  assert.equal(dockAway({ mode: 'toggle', collapsed: true }), true);
  assert.equal(dockAway({ mode: 'toggle', collapsed: false, fullFront: true }), false);
});

test('Dock: Ablegen an der Stelle, Umstellen, Verbindungen und Apps der Familie lassen sich anheften', () => {
  assert.equal(dropIndex([10, 50, 90], 5), 0);
  assert.equal(dropIndex([10, 50, 90], 60), 2);
  assert.equal(dropIndex([10, 50, 90], 200), 3);
  const pins = ['connections', 'hosts', 'files', 'settings'];        // eine gespeicherte Liste (ohne Apps)
  assert.deepEqual(insertPin(pins, 'system', 1), ['connections', 'system', 'hosts', 'files', 'settings']);
  assert.deepEqual(insertPin(pins, 'settings', 0), ['settings', 'connections', 'hosts', 'files']);       // umgestellt
  assert.deepEqual(insertPin(pins, 'files', 99), ['connections', 'hosts', 'settings', 'files']);
  assert.deepEqual(insertPin(pins, 'c:0f1e2d3c-aaaa-bbbb-cccc-0123456789ab', 2), ['connections', 'hosts', 'c:0f1e2d3c-aaaa-bbbb-cccc-0123456789ab', 'files', 'settings']);
  assert.equal(insertPin(pins, 'home', 0), pins);                                                       // Unbekanntes bleibt draussen
  assert.deepEqual(appPins(['f:abc', 'c:x y', 'c:', 'files']), ['f:abc', 'files']);
});

test('Apps: Bibliothek und Store', () => {
  const r = catalog({ apps: ['connections', 'files'], modules: { services: true, caddy: true, ddns: false }, off: ['caddy'], family: [{ id: 'f1', name: 'Notes' }, { id: 'f2', name: 'Money' }], added: ['f2'] });
  assert.deepEqual(r.library, [{ kind: 'app', id: 'connections' }, { kind: 'app', id: 'files' }, { kind: 'module', id: 'services' }, { kind: 'family', id: 'f2' }]);
  assert.deepEqual(r.store, [{ kind: 'module', id: 'caddy', available: true }, { kind: 'module', id: 'ddns', available: false }, { kind: 'family', id: 'f1' }]);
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

test('altes Start-Fenster: der Bereich wird seine App (die App-Uebersicht die App "Apps"), die Startansicht nichts', () => {
  assert.equal(restoreApp('services'), 'connections');
  assert.equal(restoreApp('hosts'), 'hosts');
  assert.equal(restoreApp('system'), 'system');
  assert.equal(restoreApp('settings'), 'settings');
  assert.equal(restoreApp('home'), null);
  assert.equal(restoreApp('apps'), 'apps');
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

test('Apps der Familie im Fenster von JulOS: nur dieselbe Site ueber https, nur mit Zustimmung', async () => {
  const { sameSite, familyOpen } = await import('../../src/JulOS.Frontend/wwwroot/desktop-apps.js');
  assert.equal(sameSite('https://notes.example.com', 'https://hub.example.com'), true);
  assert.equal(sameSite('https://notes.example.com:8443', 'https://example.com'), true);
  assert.equal(sameSite('https://notes.example.com', 'https://hub.other.com'), false);
  assert.equal(sameSite('http://notes.example.com', 'https://hub.example.com'), false);          // nur https
  assert.equal(sameSite('https://notes.example.com', 'http://hub.example.com'), false);
  assert.equal(sameSite('https://10.0.0.5', 'https://10.0.0.6'), false);
  assert.equal(sameSite('https://localhost', 'https://localhost'), false);                      // ein einzelner Name hat keine registrierbare Domain
  assert.equal(sameSite('kaputt', 'https://hub.example.com'), false);
  const app = { url: 'https://notes.example.com', embed: true }, hub = 'https://hub.example.com';
  assert.equal(familyOpen(app, undefined, hub), 'hub');
  assert.equal(familyOpen(app, 'window', hub), 'window');
  assert.equal(familyOpen({ ...app, embed: false }, 'hub', hub), 'window');                      // ohne Zustimmung nur das eigene Fenster
  assert.equal(familyOpen(app, 'hub', 'https://hub.other.com'), 'window');                       // andere Site: auch mit Zustimmung nicht
});
