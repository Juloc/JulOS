import { test } from 'node:test';
import assert from 'node:assert/strict';
import { keyBytes } from '../../src/JulOS.Frontend/wwwroot/terminal-input.js';
import { quickKeys } from '../../src/JulOS.Frontend/wwwroot/terminal-programs.js';

test('keyBytes: die Schnelltasten ergeben die Bytes, die Claude Code und Codex erwarten', () => {
  const by = Object.fromEntries(quickKeys('claude').map((k) => [k.id, k]));
  assert.equal(keyBytes(by.esc), '\x1b');
  assert.equal(keyBytes(by.tab), '\t');
  assert.equal(keyBytes(by.shiftTab), '\x1b[Z');
  assert.equal(keyBytes(by.ctrlC), '\x03');
  assert.equal(keyBytes(by.ctrlD), '\x04');
  assert.equal(keyBytes(by.ctrlO), '\x0f');
  assert.equal(keyBytes(by.enter), '\r');
  assert.equal(keyBytes(by.up), '\x1b[A');
  assert.equal(keyBytes(by.up, true), '\x1bOA');                                  // Anwendungsmodus
  assert.equal(keyBytes(by.down), '\x1b[B');
  assert.equal(keyBytes(by.right), '\x1b[C');
  assert.equal(keyBytes(by.left), '\x1b[D');
  assert.equal(keyBytes(by.pgUp), '\x1b[5~');
  assert.equal(keyBytes(by.pgDn), '\x1b[6~');
  assert.equal(keyBytes(by.slash), '/');
  assert.equal(keyBytes(by.at), '@');
});

test('findLastUrl: die letzte https-Adresse, auch ueber umbrochene Zeilen, ohne Satzzeichen am Ende', async () => {
  const { findLastUrl } = await import('../../src/JulOS.Frontend/wwwroot/terminal-input.js');
  const L = (text, wrapped = false) => ({ text, wrapped });
  assert.equal(findLastUrl([]), null);
  assert.equal(findLastUrl([L('kein Link hier'), L('http://unsicher.example/x')]), null);
  assert.equal(findLastUrl([L('Browse to https://example.invalid/a'), L('später: https://example.invalid/b.')]), 'https://example.invalid/b');
  assert.equal(findLastUrl([L('Open: https://example.invalid/oauth?client=1&redirect=abc'), L('def&state=xyz   ', true), L('Paste code here')]), 'https://example.invalid/oauth?client=1&redirect=abcdef&state=xyz');
});
