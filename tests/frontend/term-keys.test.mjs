import { test } from 'node:test';
import assert from 'node:assert/strict';
import { termKey, wheelZoom, findInLines, parseOsc52, pasteNeedsConfirm } from '../../src/JulOS.Frontend/wwwroot/term-keys.js';

/* Die Tasten des Terminals wie im Windows Terminal (docs/SHELL-UMBAU.md Punkt 20) */
const key = (k, m = '', sel = false) => termKey({ key: k, ctrlKey: m.includes('c'), shiftKey: m.includes('s'), altKey: m.includes('a'), metaKey: m.includes('m') }, { hasSelection: sel });

test('Strg+C kopiert mit Auswahl, sonst bleibt es ^C', () => {
  assert.deepEqual(key('c', 'c', true), { a: 'copy', thenClear: true });
  assert.equal(key('c', 'c', false), null);
  assert.deepEqual(key('C', 'cs', false), { a: 'copy' });          // Strg+Umschalt+C kopiert immer
  assert.deepEqual(key('Insert', 'c'), { a: 'copy' });
  assert.deepEqual(key('c', 'm', true), { a: 'copy' });
  assert.equal(key('c', 'm', false), null);
});

test('Strg+V fuegt immer ein, auch mit Umschalt; Umschalt+Einfg ebenso', () => {
  assert.deepEqual(key('v', 'c'), { a: 'paste' });
  assert.deepEqual(key('V', 'cs'), { a: 'paste' });
  assert.deepEqual(key('Insert', 's'), { a: 'paste' });
  assert.equal(key('v', 'ca'), null);
});

test('Suchen und Schriftgroesse', () => {
  assert.deepEqual(key('F', 'cs'), { a: 'search' });
  assert.equal(key('f', 'c'), null);                                  // Strg+F bleibt der Shell (Cursor vor)
  assert.deepEqual(key('=', 'c'), { a: 'zoom', delta: 1 });
  assert.deepEqual(key('+', 'cs'), { a: 'zoom', delta: 1 });
  assert.deepEqual(key('-', 'c'), { a: 'zoom', delta: -1 });
  assert.deepEqual(key('0', 'c'), { a: 'zoom', delta: 0 });
  assert.equal(wheelZoom({ ctrlKey: true, deltaY: -100 }), 1);
  assert.equal(wheelZoom({ ctrlKey: true, deltaY: 100 }), -1);
  assert.equal(wheelZoom({ ctrlKey: false, deltaY: 100 }), null);
});

test('Tabs und Bereiche: nur Umschalt-Varianten und Alt; Strg+T, Strg+W, Strg+N bleiben der Shell', () => {
  assert.deepEqual(key('T', 'cs'), { a: 'newTab' });
  assert.deepEqual(key('W', 'cs'), { a: 'closePane' });
  assert.deepEqual(key('Tab', 'c'), { a: 'nextTab' });
  assert.deepEqual(key('Tab', 'cs'), { a: 'prevTab' });
  assert.deepEqual(key('3', 'cs'), { a: 'tab', index: 2 });
  for (const k of ['t', 'w', 'n']) assert.equal(key(k, 'c'), null);
  assert.deepEqual(key('D', 'as'), { a: 'split', dir: 'auto' });
  assert.deepEqual(key('+', 'as'), { a: 'split', dir: 'right' });
  assert.deepEqual(key('_', 'as'), { a: 'split', dir: 'down' });
  assert.deepEqual(key('ArrowLeft', 'a'), { a: 'focus', dir: 'left' });
  assert.deepEqual(key('ArrowDown', 'as'), { a: 'resize', dir: 'down' });
  assert.equal(key('ArrowLeft', ''), null);                           // Pfeile ohne Alt gehen an die Shell
  assert.equal(key('a', ''), null);
});

test('Suche im Verlauf: vorwaerts, rueckwaerts, ohne Gross und Klein, mit Umlauf', () => {
  const lines = ['alpha beta', 'Gamma BETA', 'delta', 'beta'];
  assert.deepEqual(findInLines(lines, 'beta', { row: 0, col: 0 }), { row: 0, col: 6, length: 4 });
  assert.deepEqual(findInLines(lines, 'beta', { row: 0, col: 7 }), { row: 1, col: 6, length: 4 });
  assert.deepEqual(findInLines(lines, 'beta', { row: 3, col: 1 }), { row: 0, col: 6, length: 4 });      // Umlauf
  assert.deepEqual(findInLines(lines, 'beta', { row: 3, col: 0 }, true), { row: 1, col: 6, length: 4 }); // rueckwaerts ab Zeilenanfang: die Zeile davor
  assert.deepEqual(findInLines(lines, 'beta', { row: 2, col: 0 }, true), { row: 1, col: 6, length: 4 });
  assert.equal(findInLines(lines, 'nichts', { row: 0, col: 0 }), null);
  assert.equal(findInLines(lines, '', { row: 0, col: 0 }), null);
  assert.equal(findInLines([], 'a', { row: 0, col: 0 }), null);
});

test('OSC 52: nur Schreiben, nie Lesen, mit Grenze', () => {
  const b64 = (s) => Buffer.from(s, 'utf8').toString('base64');
  assert.deepEqual(parseOsc52('c;' + b64('hallo äöü')), { text: 'hallo äöü' });
  assert.deepEqual(parseOsc52(';' + b64('x')), { text: 'x' });
  assert.equal(parseOsc52('c;?'), null);                               // Abfrage: nie beantworten
  assert.equal(parseOsc52('c;'), null);
  assert.equal(parseOsc52('c;!!!nicht-base64'), null);
  assert.equal(parseOsc52('kein-semikolon'), null);
  assert.equal(parseOsc52('c;' + b64('x'.repeat(100 * 1024 + 1))), null);
  assert.deepEqual(parseOsc52('c;' + b64('x'.repeat(100 * 1024))).text.length, 100 * 1024);
  assert.equal(parseOsc52('c;/w=='), null);                           // kein gueltiges UTF-8
});

test('Mehrzeiliges Einfuegen fragt nach, eine Zeile nicht', () => {
  assert.equal(pasteNeedsConfirm('ls -la'), false);
  assert.equal(pasteNeedsConfirm('ls -la\n'), false);
  assert.equal(pasteNeedsConfirm('a\nb'), true);
  assert.equal(pasteNeedsConfirm('a\r\nb\r\n'), true);
  assert.equal(pasteNeedsConfirm(''), false);
});
