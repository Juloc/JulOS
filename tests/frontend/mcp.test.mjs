import { test } from 'node:test';
import assert from 'node:assert/strict';
import { buildHosts, expiryFromDate, dateFromExpiry, connectCommand, LEVELS, proposalSheet } from '../../src/JulOS.Frontend/wwwroot/mcp.js';

test('lesen und vorschlagen gehen an den Server, "Logs frei" nur mit vorschlagen; kein Zugriff faellt weg, "befehlen" gibt es nicht', () => {
  assert.deepEqual(LEVELS, ['none', 'read', 'propose']);
  assert.deepEqual(buildHosts([{ host: 'a', level: 'read', logsFree: true }, { host: 'b', level: 'none' }, { host: 'c', level: 'propose', logsFree: true }, { host: 'e', level: 'propose' }, { host: 'd', level: 'command' }, { host: '', level: 'read' }]),
    [{ host: 'a', level: 'read', logsFree: false }, { host: 'c', level: 'propose', logsFree: true }, { host: 'e', level: 'propose', logsFree: false }]);
  assert.deepEqual(buildHosts(undefined), []);
});

test('das Blatt eines Vorschlags verlangt dieselbe Stufe wie das Aktionsblatt: Haekchen bei "check", Name bei "type", nichts bei Routine; nur ein wartender Vorschlag laesst sich entscheiden', () => {
  const detail = (over = {}, p = {}) => ({ proposal: { id: 'x', client: 'Claude Code', hostName: 'srv', action: 'docker.restart', target: 'abc', targetName: 'web', state: 'waiting', ...p }, confirmLevel: 'routine', confirmMode: 'click', ...over });
  const routine = proposalSheet(detail());
  assert.ok(routine.open && routine.ready);
  const check = detail({ confirmLevel: 'dangerous', confirmMode: 'check', confirmWarn: 'x' });
  assert.equal(proposalSheet(check).ready, false);
  assert.equal(proposalSheet(check, { checked: true }).ready, true);
  assert.deepEqual(proposalSheet(check, { checked: true }).answer, { acknowledged: true, typed: undefined });
  const type = detail({ confirmLevel: 'critical', confirmMode: 'type', typeToConfirm: 'srv-01' });
  assert.equal(proposalSheet(type, { typed: 'falsch' }).ready, false);
  assert.equal(proposalSheet(type, { typed: ' SRV-01 ' }).ready, true);
  // entschieden, abgelaufen oder jetzt nicht moeglich: nichts zu erlauben
  assert.equal(proposalSheet(detail({}, { state: 'ok' })).open, false);
  assert.equal(proposalSheet(detail({ problem: 'offline' })).open, false);
  assert.equal(proposalSheet(null).open, false);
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
