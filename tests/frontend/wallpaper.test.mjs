import { test } from 'node:test';
import assert from 'node:assert/strict';
import { fitSize, nextQuality, upload, remove, QUALITIES, MAX_BYTES } from '../../src/JulOS.Frontend/wwwroot/wallpaper.js';
import { wallpaperCss, appearanceVars } from '../../src/JulOS.Frontend/wwwroot/appearance.js';

/* Eigenes Hintergrundbild (docs/SHELL-UMBAU.md Punkt 19) */
test('fitSize: laengere Seite hoechstens max, Seitenverhaeltnis bleibt, nie vergroessern, Unsinn gibt 0', () => {
  assert.deepEqual(fitSize(5120, 2880), { w: 2560, h: 1440 });
  assert.deepEqual(fitSize(1000, 4000, 2000), { w: 500, h: 2000 });
  assert.deepEqual(fitSize(800, 600), { w: 800, h: 600 });
  assert.deepEqual(fitSize(1, 5000), { w: 1, h: 2560 });
  for (const [w, h] of [[0, 5], [5, 0], [-1, 5], [NaN, 5]]) assert.deepEqual(fitSize(w, h), { w: 0, h: 0 });
});

test('nextQuality: erst wenn das Ergebnis zu gross ist, Stufe fuer Stufe, am Ende null', () => {
  assert.equal(nextQuality(QUALITIES[0], MAX_BYTES), null);
  assert.equal(nextQuality(QUALITIES[0], MAX_BYTES + 1), QUALITIES[1]);
  assert.equal(nextQuality(QUALITIES[1], MAX_BYTES + 1), QUALITIES[2]);
  assert.equal(nextQuality(QUALITIES[QUALITIES.length - 1], MAX_BYTES + 1), null);
  assert.equal(nextQuality(0.3, MAX_BYTES + 1), null);
});

test('upload und remove: richtiger Aufruf mit Kopf, Fehlertext des Servers, Fassung zurueck', async () => {
  const calls = [];
  const ok = async (url, o) => { calls.push([url, o.method, o.headers['X-JulOS'], o.headers['Content-Type']]); return { ok: true, status: 200, json: async () => ({ version: 7 }) }; };
  assert.equal(await upload({ type: 'image/webp' }, ok), 7);
  assert.deepEqual(calls[0], ['/api/wallpaper', 'PUT', '1', 'image/webp']);
  const bad = async () => ({ ok: false, status: 400, json: async () => ({ error: 'Kein Bild.' }) });
  await assert.rejects(upload({ type: 'image/png' }, bad), /Kein Bild/);
  const gone = async (url, o) => { calls.push([url, o.method]); return { ok: false, status: 204 }; };
  await remove(gone); assert.deepEqual(calls[1], ['/api/wallpaper', 'DELETE']);
  await assert.rejects(remove(async () => ({ ok: false, status: 500 })), /500/);
});

test('wallpaperCss own: Bild mit Fassung ueber dem Verlauf als Rueckfall, ohne Fassung nur der Verlauf; Abdunkelung als Variable fuer jeden Hintergrund', () => {
  assert.match(wallpaperCss('own', true, 3), /^url\("\/api\/wallpaper\?v=3"\) center \/ cover no-repeat, linear-gradient/);
  assert.match(wallpaperCss('own', false, 0), /^linear-gradient/);
  assert.equal(wallpaperCss('scene', true, 3), '');
  assert.equal(appearanceVars({ bg: 'own', bgv: 4, dim: 25 }, true).vars['--dk-bg-dim'], '0.25');
  assert.equal(appearanceVars({}, false).vars['--dk-bg-dim'], '0');
  assert.match(appearanceVars({ bg: 'own', bgv: 4 }, true).vars['--dk-bg-image'], /v=4/);
});
