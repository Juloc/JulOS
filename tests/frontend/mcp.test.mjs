import { test } from 'node:test';
import assert from 'node:assert/strict';
import { buildHosts, expiryFromDate, dateFromExpiry, connectCommand, LEVELS } from '../../src/JulOS.Frontend/wwwroot/mcp.js';

test('nur "lesen" geht an den Server: kein Zugriff faellt weg, eine andere Stufe wird nie geschickt', () => {
  assert.deepEqual(LEVELS, ['none', 'read']);
  assert.deepEqual(buildHosts([{ host: 'a', level: 'read' }, { host: 'b', level: 'none' }, { host: 'c', level: 'propose' }, { host: 'd', level: 'command' }, { host: '', level: 'read' }]), [{ host: 'a', level: 'read' }]);
  assert.deepEqual(buildHosts(undefined), []);
});

test('das Enddatum ist das Ende des gewaehlten Tages; leer heisst ohne, Unsinn wird abgelehnt', () => {
  assert.equal(expiryFromDate(''), null);
  assert.equal(expiryFromDate('2026-02-30'), undefined);
  assert.equal(expiryFromDate('morgen'), undefined);
  const iso = expiryFromDate('2026-12-31');
  assert.equal(dateFromExpiry(iso), '2026-12-31');
  assert.equal(dateFromExpiry(null), '');
});

test('der Befehl zum Eintragen enthaelt keinen Schluessel: den traegt der Besitzer selbst ein', () => {
  const cmd = connectCommand('https://julos.example');
  assert.ok(cmd.includes('https://julos.example/api/mcp/v1'));
  assert.ok(cmd.includes('$JULOS_MCP_KEY') && !/jos_mcp_/.test(cmd));
});
