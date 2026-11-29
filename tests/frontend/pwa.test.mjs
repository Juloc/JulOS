// Installierbar und frisch (pwa.js, sw.js): wann die Zeile "Als App installieren" erscheint, und dass eine neue Version nie still uebernimmt
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';
import { installState, isIos } from '../../src/JulOS.Frontend/wwwroot/pwa.js';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'src', 'JulOS.Frontend', 'wwwroot');

test('die Zeile im Profil: Knopf nur mit Angebot des Browsers, Hinweis auf iOS, nichts wenn installiert', () => {
  assert.equal(installState({ prompt: true }), 'prompt');
  assert.equal(installState({ ios: true }), 'ios');
  assert.equal(installState({}), 'none');
  assert.equal(installState({ prompt: true, standalone: true }), 'none');
  assert.equal(installState({ ios: true, standalone: true }), 'none');
});

test('iPhone und iPad werden erkannt, auch das iPad, das sich als Mac meldet', () => {
  assert.equal(isIos('Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X)'), true);
  assert.equal(isIos('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)', 'MacIntel', 5), true);
  assert.equal(isIos('Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7)', 'MacIntel', 0), false);
  assert.equal(isIos('Mozilla/5.0 (Linux; Android 15)', 'Linux armv8l', 5), false);
});

test('der Service Worker wartet auf "Neu laden" und zeigt ohne Netz die ruhige Seite', () => {
  const sw = readFileSync(join(root, 'sw.js'), 'utf8');
  const install = /addEventListener\('install'[\s\S]*?\}\);/.exec(sw)[0];
  assert.doesNotMatch(install, /skipWaiting/, 'die neue Version darf nicht von selbst uebernehmen');
  assert.match(sw, /e\.data === 'skip-waiting'\) self\.skipWaiting\(\)/);
  assert.match(sw, /const OFFLINE = '\/offline\.html'/);
  assert.match(sw, /'\/offline\.html', '\/offline\.css', '\/offline\.js'/);
});

test('das Manifest: nur standalone (die Statusleiste bleibt), helle Startfarbe', () => {
  const m = JSON.parse(readFileSync(join(root, 'manifest.webmanifest'), 'utf8'));
  assert.equal(m.display, 'standalone');
  assert.equal(m.display_override, undefined);
  assert.equal(m.background_color, '#fdf8ff');
});
