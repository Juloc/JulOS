// Jede Datei in der Cache-Liste des Service Workers muss es geben: cache.addAll scheitert sonst als Ganzes,
// und die App startet danach nicht mehr offline (so geschehen, als ein Dialog durch eine Seite ersetzt wurde).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync, existsSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'src', 'JulOS.Frontend', 'wwwroot');
const sw = readFileSync(join(root, 'sw.js'), 'utf8');

test('alle Dateien der Cache-Liste existieren', () => {
  const list = /const SHELL = \[(.*?)\];/s.exec(sw);
  assert.ok(list, 'SHELL nicht gefunden');
  const paths = [...list[1].matchAll(/'([^']+)'/g)].map((m) => m[1]).filter((p) => p !== '/');
  assert.ok(paths.length > 30);
  const missing = paths.filter((p) => !existsSync(join(root, p)));
  assert.deepEqual(missing, []);
  assert.equal(new Set(paths).size, paths.length, 'doppelte Eintraege');
});

test('Version steht im Format pd-v<Zahl>', () => {
  assert.match(sw, /const VERSION = 'pd-v\d+';/);
});

// Ohne diese Zeile kommt ein Push zwar an, aber niemand zeigt ihn richtig an und ein Tipp oeffnet nichts (seit 0.18.0 so, gefunden 2026-11-28)
test('der Service Worker laedt die Push-Handler', () => {
  assert.match(sw, /importScripts\('\/sw-push\.js'\)/);
  assert.ok(existsSync(join(root, 'sw-push.js')));
});

// The page of the requests: all of its files and the kit it links are in the list, or none (a half-cached page would show without its look)
test('die Seite der Anfragen und ihr Kit stehen ganz in der Cache-Liste', () => {
  const list = /const SHELL = \[(.*?)\];/s.exec(sw)[1];
  const paths = new Set([...list.matchAll(/'([^']+)'/g)].map((m) => m[1]));
  const page = readFileSync(join(root, 'approvals.html'), 'utf8');
  const linked = [...page.matchAll(/(?:href|src)="([^"#]+)"/g)].map((m) => '/' + m[1]).filter((p) => /\.(css|js|svg)$/.test(p));
  assert.ok(linked.includes('/kit/kit.css') && linked.includes('/approvals.js'));
  for (const f of ['/approvals.html', '/approvals.js', '/approvals-logic.js', '/approvals.css', '/kit/fonts/InterTightVariable.woff2', ...linked]) assert.ok(paths.has(f), f);
});
