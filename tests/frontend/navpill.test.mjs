// Die Pille des Handy-Menues: welche Raender ausblenden, wohin der aktuelle Ort rollt, wann die Tastatur offen ist (navpill.js)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fades, centre, isTyping, badgeCount } from '../../src/JulOS.Frontend/wwwroot/navpill.js';

test('Raender blenden nur dort aus, wo noch etwas verborgen ist', () => {
  assert.deepEqual(fades(0, 340, 339), { left: false, right: false });     // passt bis auf ein Pixel: kein Rand
  assert.deepEqual(fades(0, 400, 300), { left: false, right: true });
  assert.deepEqual(fades(50, 400, 300), { left: true, right: true });
  assert.deepEqual(fades(100, 400, 300), { left: true, right: false });
});

test('der aktuelle Ort rollt in die Mitte, aber nie ueber das Ende hinaus', () => {
  // Leiste 300 breit ab x=10, Inhalt 500; Ort bei x=250 (sichtbar), 68 breit
  assert.equal(centre(0, 500, 300, 250, 68, 10), 124);
  assert.equal(centre(0, 500, 300, 20, 68, 10), 0);          // der erste Ort bleibt links
  assert.equal(centre(0, 500, 300, 900, 68, 10), 200);       // der letzte nicht weiter als bis zum Ende
});

test('getippt wird nur in Textfeldern', () => {
  const el = (tagName, type, more = {}) => ({ tagName, getAttribute: () => type, readOnly: false, disabled: false, isContentEditable: false, ...more });
  assert.equal(isTyping(el('INPUT', 'search')), true);
  assert.equal(isTyping(el('INPUT', null)), true);
  assert.equal(isTyping(el('INPUT', 'checkbox')), false);
  assert.equal(isTyping(el('INPUT', 'text', { readOnly: true })), false);
  assert.equal(isTyping(el('TEXTAREA', null)), true);
  assert.equal(isTyping(el('BUTTON', null)), false);
  assert.equal(isTyping(el('DIV', null, { isContentEditable: true })), true);
  assert.equal(isTyping(null), false);
});

test('Zahl am Ort', () => {
  assert.equal(badgeCount(0), '');
  assert.equal(badgeCount(3), '3');
  assert.equal(badgeCount(120), '99+');
});
