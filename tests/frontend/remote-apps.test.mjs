import { test } from 'node:test';
import assert from 'node:assert/strict';
import { groupWindows, matchApp, clickAction, validPins, togglePin, movePin, iconSrc, barLayout, windowEntries, panelFromWorkarea, FOLD_AT, PIN_LIMITS, ICON_MAX_BYTES } from '../../src/JulOS.Frontend/wwwroot/remote-apps.js';

const APPS = [
  { id: 'chromium.desktop', name: 'Chromium Web Browser', icon: 'QUJD', wmclass: 'Chromium' },
  { id: 'xfce4-terminal.desktop', name: 'Xfce Terminal', icon: '', wmclass: '' },
  { id: 'org.gnome.gedit.desktop', name: 'Gedit', icon: '' },
];
const win = (id, cls, extra = {}) => ({ id, class: cls, title: cls + ' ' + id, app: cls, ...extra });
const keys = (entries) => entries.map((e) => e.key);

test('matchApp: wmclass, dann Kennung ohne .desktop, dann erstes Wort des Namens, ohne Gross und Klein', () => {
  assert.equal(matchApp(win(1, 'chromium'), APPS).id, 'chromium.desktop');                    // wmclass
  assert.equal(matchApp(win(2, 'Xfce4-terminal'), APPS).id, 'xfce4-terminal.desktop');         // Kennung
  assert.equal(matchApp(win(3, 'gedit'), APPS).id, 'org.gnome.gedit.desktop');                 // erstes Wort des Namens
  assert.equal(matchApp(win(4, 'firefox'), APPS), null);
  assert.equal(matchApp(win(5, ''), APPS), null);
  // ohne wmclass (alter Agent) ueber die Kennung; wmclass schlaegt die anderen Regeln, auch wenn ein spaeteres Programm danach passt
  const old = APPS.map(({ wmclass, ...a }) => a);
  assert.equal(matchApp(win(6, 'chromium'), old).id, 'chromium.desktop');
  assert.equal(matchApp(win(7, 'foo'), [{ id: 'foo.desktop', name: 'Foo' }, { id: 'bar.desktop', name: 'Bar', wmclass: 'FOO' }]).id, 'bar.desktop');
});

test('groupWindows: Fenster je Programm, unbekannte nach Klasse, aktiv und Symbol', () => {
  const e = groupWindows([win(1, 'Xfce4-terminal'), win(2, 'Chromium', { active: true }), win(3, 'Xfce4-terminal', { minimized: true }), win(4, 'Mystery', { icon: 'WFla' })], APPS, []);
  assert.deepEqual(keys(e), ['xfce4-terminal.desktop', 'chromium.desktop', 'class:mystery']);
  assert.deepEqual(e[0].windows.map((w) => [w.id, w.minimized]), [[1, false], [3, true]]);
  assert.equal(e[1].active, true); assert.equal(e[0].active, false);
  assert.equal(e[1].icon, 'QUJD'); assert.equal(e[2].icon, 'WFla'); assert.equal(e[2].name, 'Mystery'); assert.equal(e[2].appId, undefined);
  assert.ok(e.every((x) => x.running && !x.pinned));
});

test('groupWindows: angeheftete zuerst in der Reihenfolge der Person, auch wenn sie nicht laufen', () => {
  const e = groupWindows([win(1, 'Xfce4-terminal'), win(2, 'Chromium')], APPS, ['org.gnome.gedit.desktop', 'chromium.desktop', 'gone.desktop']);
  assert.deepEqual(keys(e), ['org.gnome.gedit.desktop', 'chromium.desktop', 'gone.desktop', 'xfce4-terminal.desktop']);
  assert.deepEqual(e.map((x) => [x.pinned, x.running]), [[true, false], [true, true], [true, false], [false, true]]);
  assert.equal(e[2].name, 'gone');           // nicht (mehr) installiert: der Name aus der Kennung
});

test('groupWindows: stabil zwischen Abfragen, ein geschlossenes Fenster mischt den Rest nicht', () => {
  const first = groupWindows([win(1, 'Xfce4-terminal'), win(2, 'Chromium'), win(3, 'Xfce4-terminal')], APPS, []);
  assert.deepEqual(keys(first), ['xfce4-terminal.desktop', 'chromium.desktop']);
  const after = groupWindows([win(2, 'Chromium'), win(3, 'Xfce4-terminal'), win(9, 'Mystery')], APPS, [], keys(first));
  assert.deepEqual(keys(after), ['xfce4-terminal.desktop', 'chromium.desktop', 'class:mystery']);
});

test('clickAction: starten, nach vorn, minimieren, Liste', () => {
  assert.equal(clickAction({ windows: [] }), 'launch');
  assert.equal(clickAction({ windows: [{ id: 1, active: false }] }), 'activate');
  assert.equal(clickAction({ windows: [{ id: 1, active: true }] }), 'minimize');
  assert.equal(clickAction({ windows: [{ id: 1, active: true, minimized: true }] }), 'activate');
  assert.equal(clickAction({ windows: [{ id: 1 }, { id: 2, active: true }] }), 'list');
});

test('validPins: an den Grenzen gut, darueber, zu lang, Steuerzeichen und falsche Form abgelehnt', () => {
  const ids = (n, len = 10) => Array.from({ length: n }, (_, i) => String(i).padStart(len, 'a'));
  const conns = (n) => Object.fromEntries(Array.from({ length: n }, (_, i) => ['c' + i, ['x.desktop']]));
  assert.equal(validPins({}), true);
  assert.equal(validPins({ 'a1b2-c3': ids(PIN_LIMITS.ids, PIN_LIMITS.idLength) }), true);
  assert.equal(validPins(conns(PIN_LIMITS.connections)), true);
  assert.equal(validPins(conns(PIN_LIMITS.connections + 1)), false);
  assert.equal(validPins({ c: ids(PIN_LIMITS.ids + 1) }), false);
  assert.equal(validPins({ c: ['a'.repeat(PIN_LIMITS.idLength + 1)] }), false);
  assert.equal(validPins({ c: ['bad\nid'] }), false);
  assert.equal(validPins({ c: ['bad\u0085id'] }), false);
  assert.equal(validPins({ c: [''] }), false);
  assert.equal(validPins({ c: ['x', 'x'] }), false);
  assert.equal(validPins({ c: [1] }), false);
  assert.equal(validPins({ 'bad key!': ['x'] }), false);
  assert.equal(validPins([]), false); assert.equal(validPins(null), false); assert.equal(validPins({ c: 'x' }), false);
});

test('togglePin und movePin', () => {
  assert.deepEqual(togglePin([], 'a'), ['a']);
  assert.deepEqual(togglePin(['a', 'b'], 'a'), ['b']);
  const full = Array.from({ length: PIN_LIMITS.ids }, (_, i) => 'p' + i);
  assert.equal(togglePin(full, 'new'), full);
  assert.deepEqual(movePin(['a', 'b', 'c'], 'a', 2), ['b', 'c', 'a']);
  assert.deepEqual(movePin(['a', 'b', 'c'], 'c', 0), ['c', 'a', 'b']);
  assert.deepEqual(movePin(['a', 'b', 'c'], 'b', -1), ['b', 'a', 'c']);
  assert.deepEqual(movePin(['a', 'b'], 'x', 0), ['a', 'b']);
});

test('iconSrc: nur sauberes Base64 bis 16 KB', () => {
  assert.equal(iconSrc('QUJD'), 'data:image/png;base64,QUJD');
  assert.equal(iconSrc('QUI='), 'data:image/png;base64,QUI=');
  assert.equal(iconSrc(''), null); assert.equal(iconSrc(null), null);
  assert.equal(iconSrc('QUJ'), null);                                  // Laenge kein Vielfaches von 4
  assert.equal(iconSrc('QU"><script>'), null);
  assert.equal(iconSrc('QUJD\n'), null);
  const full = Math.floor(ICON_MAX_BYTES / 3);
  assert.ok(iconSrc('A'.repeat(full * 4) + 'AA=='));                   // 16383 + 1 = 16384 Bytes genau
  assert.equal(iconSrc('A'.repeat(full * 4) + 'AAA='), null);           // 16385 Bytes
});

test('Dock-Leiste: die Programme der Sitzung mit dem Fokus stehen vorn, JulOS klein; ohne Fokus oder ohne Programme steht JulOS gross', () => {
  assert.deepEqual(barLayout(3, true), { lead: 'remote', julos: 'compact', remote: 'full' });
  assert.deepEqual(barLayout(3, false), { lead: 'julos', julos: 'full', remote: 'compact' });
  assert.deepEqual(barLayout(0, true), { lead: 'julos', julos: 'full', remote: 'none' });
  assert.deepEqual(barLayout(undefined, false), { lead: 'julos', julos: 'full', remote: 'none' });
});

// ---- Punkt 18: je Fenster ein Eintrag, die Leiste der VM aus dem Arbeitsbereich ----

const grp = (key, n, { pinned = false, active = -1, appId = key } = {}) => ({ key, appId, name: key.toUpperCase(), icon: 'I', pinned, running: n > 0, active: active >= 0,
  windows: Array.from({ length: n }, (_, i) => ({ id: key.length * 100 + i, title: `${key} ${i}`, active: i === active, minimized: false })) });

test('windowEntries: jedes Fenster ein Eintrag, die eines Programms nebeneinander, ein angeheftetes ohne Fenster bleibt Startknopf', () => {
  const list = windowEntries([grp('term', 2, { pinned: true, active: 1 }), grp('fx', 0, { pinned: true }), grp('chromium', 1)]);
  assert.deepEqual(list.map((e) => [e.kind, e.name]), [['window', 'term 0'], ['window', 'term 1'], ['launcher', 'FX'], ['window', 'chromium 0']]);
  assert.deepEqual(list.map((e) => e.key), ['w:400', 'w:401', 'fx', 'w:800']);
  assert.equal(list[1].active, true); assert.equal(list[0].active, false);
  assert.deepEqual(list.map((e) => e.pinned), [true, false, true, false]);        // angeheftet ist das Programm: nur sein erster Eintrag zaehlt fuer die Reihenfolge
  assert.deepEqual(list.map((e) => e.pinnedApp), [true, true, true, false]);
  assert.equal(list[0].appName, 'TERM'); assert.equal(list[0].appId, 'term');
  assert.equal(windowEntries([{ ...grp('x', 1), windows: [{ id: 1, title: '', active: false, minimized: false }] }])[0].name, 'X');     // ohne Titel: der Name des Programms
});

test('windowEntries: ueber 10 Fenster falten Programme mit mehreren Fenstern wieder zu einem Eintrag', () => {
  assert.equal(FOLD_AT, 10);
  const few = windowEntries([grp('a', 5), grp('bb', 5)]);
  assert.equal(few.length, 10);
  const many = windowEntries([grp('a', 6), grp('bb', 4), grp('ccc', 1)]);
  assert.deepEqual(many.map((e) => [e.kind, e.key]), [['folded', 'a'], ['folded', 'bb'], ['window', 'w:300']]);
  assert.deepEqual(windowEntries(null), []);
});

test('panelFromWorkarea: die Seite mit dem breitesten Rand, plausible Tiefe, sonst keine Leiste', () => {
  const wa = (x, y, w, h, mw = 1280, mh = 800) => ({ x, y, w, h, mw, mh });
  assert.deepEqual(panelFromWorkarea(wa(0, 0, 1280, 768)), { side: 'bottom', p: 32 });
  assert.deepEqual(panelFromWorkarea(wa(0, 28, 1280, 772)), { side: 'top', p: 28 });
  assert.deepEqual(panelFromWorkarea(wa(48, 0, 1232, 800)), { side: 'left', p: 48 });
  assert.deepEqual(panelFromWorkarea(wa(0, 0, 1220, 800)), { side: 'right', p: 60 });
  assert.deepEqual(panelFromWorkarea(wa(0, 26, 1280, 734)), { side: 'bottom', p: 40 });      // zwei Leisten: nur die breitere wird geschnitten
  assert.equal(panelFromWorkarea(wa(0, 0, 1280, 800)), null);                               // keine Leiste
  assert.equal(panelFromWorkarea(wa(0, 0, 1280, 796)), null);                               // zu duenn
  assert.equal(panelFromWorkarea(wa(0, 500, 1280, 300)), null);                             // mehr als die halbe Flaeche
  assert.equal(panelFromWorkarea(wa(0, 0, 1400, 800)), null);                               // groesser als der Schirm
  assert.equal(panelFromWorkarea(null), null);
  assert.equal(panelFromWorkarea({ x: 'a' }), null);
});
