// Die Seite Host-Details (hostpage.js) und der Bestaetigungsdialog der Host-Aktionen (hostactions-dialog.js) mit einem winzigen Ersatz fuer das DOM: der Ablauf Taste -> Bestaetigung -> Tippen -> Ausfuehren -> Fortschritt -> Ergebnis,
// und dass nichts ohne die Bestaetigung an den Server geht. Kein Browser noetig; echte Browser-Pruefung auf dem Handy steht aus (siehe CHANGELOG).
import test from 'node:test';
import assert from 'node:assert/strict';
import { setPref } from '../../src/JulOS.Frontend/wwwroot/i18n.js';

setPref('de', null);
const esc = (s) => String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

/** Ein Element mit dem Noetigsten: Eigenschaften, Zuhoerer, showModal/close */
function el(id) {
  const listeners = {};
  const e = {
    id, innerHTML: '', textContent: '', hidden: false, disabled: false, className: '', value: '', open: false,
    addEventListener(type, fn) { (listeners[type] ||= []).push(fn); },
    fire(type, ev = {}) { for (const fn of listeners[type] || []) fn(ev); },
    showModal() { e.open = true; }, close() { e.open = false; e.fire('close'); }, focus() {},
    querySelector() { return null; }, setAttribute(k, v) { e['@' + k] = v; }, getAttribute(k) { return e['@' + k]; }, scrollTop: 0, tabIndex: 0,
  };
  return e;
}

function setupDom() {
  const els = new Map();
  globalThis.document = {
    querySelector(sel) { if (!els.has(sel)) els.set(sel, el(sel)); return els.get(sel); },
    documentElement: { classList: { contains: () => false } },
  };
  return els;
}

const host = { id: 'h1', name: 'Server', agent: { online: true, kind: 'host', version: '0.6.0', control: 'full', allow: ['updates', 'reboot', 'services', 'docker', 'logs'], caps: ['sysinfo', 'updates', 'services', 'docker'] } };
const click = (target) => ({ target: { closest: (sel) => (sel === '[data-hact]' && target.hact ? { dataset: { hact: target.hact, htarget: target.htarget } } : null), id: '' } });

test('Aktionsdialog: erst Bestaetigung holen, ohne Tippen nichts, mit Tippen ausfuehren, Fortschritt bis zum Ergebnis', async () => {
  const els = setupDom();
  const { initHostActionDialog } = await import('../../src/JulOS.Frontend/wwwroot/hostactions-dialog.js?t=1');
  const calls = [];
  let polls = 0;
  const api = async (path, o = {}) => {
    calls.push([o.method || 'GET', path, o.body]);
    if (path.endsWith('/prepare')) return { token: 'T', expiresIn: 60, action: 'power.reboot', target: null, host: 'Server', typeToConfirm: 'srv-01', warnings: [], readOnly: false };
    if (path.endsWith('/run')) return { job: 'J1', state: 'running' };
    polls++;
    return polls < 2 ? { job: 'J1', action: 'power.reboot', state: 'running', progress: 'x' } : { job: 'J1', action: 'power.reboot', state: 'accepted', result: { accepted: true } };
  };
  const open = initHostActionDialog({ api, esc });
  let done = null;
  const closed = open(host, 'power.reboot', null, { onDone: (j) => { done = j; } });
  await new Promise((r) => setTimeout(r, 20));
  assert.deepEqual(calls.map((c) => c[1]), ['/api/hosts/h1/actions/prepare']);           // nur die Anfrage der Bestaetigung
  assert.equal(els.get('#hostActConfirm').hidden, false);
  assert.equal(els.get('#hostActConfirm').disabled, true);                               // Name noch nicht getippt
  assert.match(els.get('#hostActBody').innerHTML, /srv-01/);
  assert.equal(els.get('#hostActTitle').textContent, 'Neustart');

  await els.get('#hostActConfirm').onclick();                                            // Klick ohne getippten Namen: nichts geht raus
  assert.equal(calls.length, 1);

  const typed = els.get('#hostActTyped');
  assert.ok(typed, 'Eingabefeld fuer den Namen');
  typed.value = 'srv-01';
  typed.fire('input');
  assert.equal(els.get('#hostActConfirm').disabled, false);
  await els.get('#hostActConfirm').onclick();
  assert.deepEqual(calls[1], ['POST', '/api/hosts/h1/actions/run', { token: 'T', action: 'power.reboot', target: null, typed: 'srv-01' }]);
  for (let i = 0; i < 50 && !done; i++) await new Promise((r) => setTimeout(r, 100));
  assert.ok(done, 'Endzustand erreicht');
  assert.match(els.get('#hostActBody').innerHTML, /startet gleich neu/);
  els.get('#hostActDlg').close();
  await closed;
});

test('Aktionsdialog: ein Fehler beim Holen der Bestaetigung zeigt den uebersetzten Grund und laesst nichts laufen', async () => {
  const els = setupDom();
  const { initHostActionDialog } = await import('../../src/JulOS.Frontend/wwwroot/hostactions-dialog.js?t=2');
  const calls = [];
  const api = async (path, o = {}) => { calls.push(path); const e = new Error('Aktionen sind für diesen Host nicht eingeschaltet.'); e.code = 'control_off'; throw e; };
  const open = initHostActionDialog({ api, esc });
  const closed = open(host, 'service.restart', 'nginx.service');
  await new Promise((r) => setTimeout(r, 20));
  assert.deepEqual(calls, ['/api/hosts/h1/actions/prepare']);
  assert.match(els.get('#hostActMsg').textContent, /nicht eingeschaltet/);
  assert.equal(els.get('#hostActConfirm').hidden, true);
  els.get('#hostActDlg').close();
  await closed;
});

test('Aktionsdialog: ein falsch getippter Name beim Ausfuehren (Server) laesst die Taste frei', async () => {
  const els = setupDom();
  const { initHostActionDialog } = await import('../../src/JulOS.Frontend/wwwroot/hostactions-dialog.js?t=3');
  const api = async (path) => {
    if (path.endsWith('/prepare')) return { token: 'T', expiresIn: 60, action: 'service.restart', target: 'a.service', host: 'S', warnings: ['julos_group'] };
    const e = new Error('x'); e.code = 'typed_mismatch'; throw e;
  };
  const open = initHostActionDialog({ api, esc });
  const closed = open(host, 'service.restart', 'a.service');
  await new Promise((r) => setTimeout(r, 20));
  assert.match(els.get('#hostActBody').innerHTML, /JulOS selbst/);                       // Warnung statt Sperre
  assert.equal(els.get('#hostActConfirm').disabled, false);                              // nichts zu tippen
  await els.get('#hostActConfirm').onclick();
  assert.match(els.get('#hostActMsg').textContent, /Name stimmt nicht/);
  assert.equal(els.get('#hostActConfirm').disabled, false);
  els.get('#hostActDlg').close();
  await closed;
});

test('Host-Details (Seite): Tasten oeffnen nur den Bestaetigungsdialog; Stufe und Pause gehen an den Server und laden neu', async () => {
  const els = setupDom();
  const { initHostPage } = await import('../../src/JulOS.Frontend/wwwroot/hostpage.js?t=4');
  const calls = [];
  const state = { hosts: [host], actionsPaused: false };
  const api = async (path, o = {}) => {
    calls.push([o.method || 'GET', path, o.body]);
    if (path.endsWith('/status')) return { state: 'ok', info: { hostname: 'srv-01', memory: {}, disks: [] } };
    if (path.endsWith('/updates')) return { state: 'ok', updates: { manager: 'apt', count: 1, security: 0, securityKnown: true, packages: [{ name: 'libc6', from: '1', to: '2' }], keptBack: [], held: [], removals: 0, truncated: false } };
    if (path.endsWith('/services')) return { state: 'ok', services: { state: 'running', count: 0, failed: [] } };
    if (path.endsWith('/docker')) return { state: 'ok', docker: { available: true, running: 0, total: 0, restarting: 0, containers: [], truncated: false } };
    if (path.includes('/units')) return { state: 'ok', units: { count: 1, truncated: false, units: [{ unit: 'nginx.service', active: 'active', sub: 'running' }] } };
    if (path.includes('/audit')) return { entries: [{ id: 1, at: '2026-11-19T10:00:00Z', user: 'jul', action: 'updates.refresh', event: 'ok' }] };
    return {};
  };
  const opened = [];
  let lastOpts = null, reloads = 0;
  let back = 0;
  const page = initHostPage({ state, api, esc, store: { load() {} }, openAction: (...a) => { opened.push(a.slice(0, 3)); lastOpts = a[3]; }, reloadHosts: async () => { reloads++; } });
  const ls = [];
  const rootEl = { innerHTML: '', querySelector: (sel) => globalThis.document.querySelector(sel), querySelectorAll: () => [], addEventListener: (n, f) => ls.push([n, f]), removeEventListener: (n, f) => { const i = ls.findIndex((x) => x[0] === n && x[1] === f); if (i >= 0) ls.splice(i, 1); }, fire: (n, ev) => { for (const [m, f] of [...ls]) if (m === n) f(ev); } };
  const open = (h, panel) => page.mount(rootEl, h, panel, { onBack: () => { back++; } });
  open(host);
  await new Promise((r) => setTimeout(r, 30));
  const body = els.get('#hostInfoBody');
  assert.match(rootEl.innerHTML, /id="hostBack"/);                                        // Zurueck-Pfeil statt Dialog
  rootEl.fire('click', { target: { closest: (sel) => (sel === '#hostBack' ? {} : null), id: '' } });
  assert.equal(back, 1);
  assert.match(els.get('#hostInfoBody [data-panel="updates"]').innerHTML, /data-hact="updates.install" data-htarget="libc6"/);    // der Abschnitt wurde mit Tasten gezeichnet
  assert.match(rootEl.innerHTML, /data-tab="updates"/);                 // die Navigation kennt die Abschnitte
  const goTo = (tab) => { rootEl.fire('click', { target: { closest: (sel) => (sel === '[data-tab]' ? { dataset: { tab } } : null) } }); };
  goTo('actions');
  assert.match(els.get('#hostInfoBody [data-panel="manage"]').innerHTML, /id="hostActLevel"/);
  goTo('history');
  await new Promise((r) => setTimeout(r, 30));
  assert.match(els.get('#hostInfoBody [data-panel="manage"]').innerHTML, /data-hact-open="history"/);
  assert.match(els.get('#hostInfoBody [data-panel="manage"]').innerHTML, /Aktualisieren|Neu lesen/);
  const reads = calls.length;
  rootEl.fire('click', click({ hact: 'updates.install', htarget: 'libc6' }));
  assert.deepEqual(opened, [[host, 'updates.install', 'libc6']]);
  assert.equal(calls.length, reads);                                                     // die Taste selbst schickt nichts an den Server
  assert.ok(calls.every((c) => c[0] === 'GET'));

  // Logs: die Auswahl kommt aus der Liste des Agenten, die Zeilenzahl wird auf 10 bis 200 begrenzt, danach geht es ueber die Bestaetigung
  goTo('logs');
  await new Promise((r) => setTimeout(r, 30));
  assert.match(els.get('#hostInfoBody [data-panel="manage"]').innerHTML, /<option value="nginx.service">/);
  const logsPart = (els.get('#hostInfoBody [data-panel="manage"]').innerHTML.match(/data-sub="logs">([\s\S]*?)(<div class="hu-sub"|$)/) || [])[1] || '';
  assert.ok(logsPart.includes('nginx.service') && !/type="text"/.test(logsPart));       // keine freie Namenseingabe (der Bereich Verwaltung hat darunter noch das Feld des Logins)
  const dq = (sel) => globalThis.document.querySelector(sel);
  dq('#hostLogUnit').value = 'nginx.service'; dq('#hostLogLines').value = '5000';
  rootEl.fire('click', { target: { closest: (sel) => (sel === '[data-hlogs]' ? { dataset: { hlogs: '1' } } : null), id: '' } });
  assert.deepEqual(opened[1], [host, 'logs.unit', 'nginx.service']);
  assert.equal(lastOpts.lines, 200);                                                     // 5000 wird auf 200 begrenzt
  assert.ok(calls.slice(reads).every((c) => c[0] === 'GET'));                        // gelesen wurden nur Listen (Einheiten, Verlauf, Login des Bereichs Verwaltung), die Taste selbst schickt nichts
  dq('#hostLogUnit').value = '';
  rootEl.fire('click', { target: { closest: (sel) => (sel === '[data-hlogs]' ? { dataset: { hlogs: '1' } } : null), id: '' } });
  assert.equal(opened.length, 2);                                                        // ohne Auswahl wird nichts geoeffnet

  rootEl.fire('change', { target: { id: 'hostActLevel', value: 'updates' } });
  await new Promise((r) => setTimeout(r, 30));
  assert.ok(calls.some((c) => c[0] === 'PUT' && c[1] === '/api/hosts/h1/agent/control' && c[2].level === 'updates'));
  rootEl.fire('change', { target: { id: 'hostActPause', checked: true } });
  await new Promise((r) => setTimeout(r, 30));
  assert.ok(calls.some((c) => c[0] === 'PUT' && c[1] === '/api/host-actions/pause' && c[2].paused === true));
  assert.equal(reloads, 2);

  // Ein Agent ohne Faehigkeiten: jeder Abschnitt erklaert es und bietet die Einrichtung an, es wird nichts gelesen
  const calls0 = calls.length;
  const bare = { ...host, agent: { ...host.agent, kind: 'desktop', caps: [], allow: [] } };
  state.hosts = [bare];
  open(bare, 'updates');
  await new Promise((r) => setTimeout(r, 30));
  assert.match(els.get('#hostInfoBody [data-panel="updates"]').innerHTML, /liefert noch keine Systemwerte/);
  assert.equal(calls.length, calls0);
  rootEl.fire('click', { target: { closest: (sel) => (sel === '[data-hgoto]' ? { dataset: { hgoto: 'agent' } } : null), id: '' } });
  assert.match(els.get('#hostInfoBody [data-panel="manage"]').innerHTML, /data-hag-copy/);      // "Agent aktualisieren / einrichten" fuehrt zum Abschnitt Agent mit der Einrichtung

  // Ohne Erlaubnis keine Tasten
  const readOnly = { ...host, agent: { ...host.agent, control: 'read' } };
  state.hosts = [readOnly];
  open(readOnly);
  await new Promise((r) => setTimeout(r, 30));
  assert.ok(!els.get('#hostInfoBody [data-panel="updates"]').innerHTML.includes('data-hact="'));
});

test('Aktionsdialog mit Hintergrund-Aufgaben: nach "Ausfuehren" schliesst er sich, die Aktion wird zur Aufgabe, nichts wird im Dialog abgefragt; full geht nur mit dem Haken mit', async () => {
  const els = setupDom();
  const { initHostActionDialog } = await import('../../src/JulOS.Frontend/wwwroot/hostactions-dialog.js?t=tasks1');
  const calls = [], added = [], started = [];
  const api = async (path, o = {}) => {
    calls.push([o.method || 'GET', path, o.body]);
    if (path.endsWith('/prepare')) return { token: 'T', expiresIn: 60, action: 'updates.install', target: 'all', targetName: 'all', host: 'Server', typeToConfirm: 'srv-01', warnings: ['kept_back'], readOnly: false,
      options: { proxmox: false, fullChoice: true, full: false, keptBack: ['linux-image-amd64'], removals: 0 } };
    if (path.endsWith('/run')) return { job: 'J1', state: 'running' };
    throw new Error('der Dialog darf den Auftrag nicht selbst abfragen: ' + path);
  };
  const tasks = { add: (h, s, c, o) => { added.push([h.id, s.job, c.action, typeof o.onDone]); return { job: s.job }; } };
  const open = initHostActionDialog({ api, esc, tasks, onStarted: (t) => started.push(t.job) });
  const closed = open(host, 'updates.install', 'all', { onDone: () => {} });
  await new Promise((r) => setTimeout(r, 20));
  assert.match(els.get('#hostActBody').innerHTML, /full-upgrade/);
  els.get('#hostActTyped').value = 'srv-01'; els.get('#hostActTyped').fire('input');
  const full = els.get('#hostActFull');
  assert.ok(full || els.get('#hostActBody').innerHTML.includes('hostActFull'));
  await els.get('#hostActConfirm').onclick();
  assert.deepEqual(calls[1], ['POST', '/api/hosts/h1/actions/run', { token: 'T', action: 'updates.install', target: 'all', typed: 'srv-01' }]);   // ohne Haken kein full
  assert.deepEqual(added, [['h1', 'J1', 'updates.install', 'function']]);
  assert.deepEqual(started, ['J1']);
  assert.equal(els.get('#hostActDlg').open, false);                                      // das Blatt ist zu: nichts bleibt gesperrt
  await closed;
  assert.equal(calls.length, 2);                                                         // nur prepare und run
});

test('Aktionsdialog: Logs (nur lesen) zeigen ihr Ergebnis weiter im Dialog, auch wenn es Hintergrund-Aufgaben gibt', async () => {
  const els = setupDom();
  const { initHostActionDialog } = await import('../../src/JulOS.Frontend/wwwroot/hostactions-dialog.js?t=tasks2');
  const added = [];
  const api = async (path) => {
    if (path.endsWith('/prepare')) return { token: 'T', expiresIn: 60, action: 'logs.unit', target: 'nginx.service', host: 'Server', warnings: [], readOnly: true };
    if (path.endsWith('/run')) return { job: 'L1' };
    return { job: 'L1', action: 'logs.unit', state: 'ok', result: { ok: true, lines: ['zeile eins'] } };
  };
  const open = initHostActionDialog({ api, esc, tasks: { add: () => added.push(1) } });
  const closed = open(host, 'logs.unit', 'nginx.service');
  await new Promise((r) => setTimeout(r, 20));
  await els.get('#hostActConfirm').onclick();
  for (let i = 0; i < 30 && !/zeile eins/.test(els.get('#hostActBody').innerHTML); i++) await new Promise((r) => setTimeout(r, 100));
  assert.match(els.get('#hostActBody').innerHTML, /zeile eins/);
  assert.deepEqual(added, []);
  els.get('#hostActDlg').close();
  await closed;
});
