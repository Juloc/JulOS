// Jede Datei der Oberflaeche muss sich als Modul laden lassen: ein Syntaxfehler (zum Beispiel ein doppelter Import nach einem Merge)
// laesst sonst desktop.js still scheitern, und JulOS zeigt ohne Meldung die Handy-Oberflaeche (so geschehen vor 0.34.0).
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync } from 'node:fs';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import { dirname, join } from 'node:path';

const root = join(dirname(fileURLToPath(import.meta.url)), '..', '..', 'src', 'JulOS.Frontend', 'wwwroot');

test('alle Module der Oberflaeche sind syntaktisch gueltig', () => {
  const bad = readdirSync(root).filter((f) => f.endsWith('.js'))
    .filter((f) => spawnSync(process.execPath, ['--check', join(root, f)], { encoding: 'utf8' }).status !== 0);
  assert.deepEqual(bad, []);
});
