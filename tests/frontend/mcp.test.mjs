import { test } from 'node:test';
import assert from 'node:assert/strict';
import { buildHosts, clientChip, mcpMarkup, LEVELS } from '../../src/JulOS.Frontend/wwwroot/mcp.js';

const esc = (s) => String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

test('nur "lesen" geht an den Server: kein Zugriff faellt weg, eine andere Stufe wird nie geschickt', () => {
  assert.deepEqual(LEVELS, ['none', 'read']);
  assert.deepEqual(buildHosts([{ host: 'a', level: 'read' }, { host: 'b', level: 'none' }, { host: 'c', level: 'command' }, { host: '', level: 'read' }]), [{ host: 'a', level: 'read' }]);
  assert.deepEqual(buildHosts(null), []);
});

test('ein gesperrter Zugang traegt den Hinweis, ein aktiver keinen', () => {
  assert.equal(clientChip({ active: true }), null);
  assert.equal(clientChip({ active: false }).tone, 'warn');
});

test('die Anzeige hat keinen eigenen Schluessel, kein Enddatum und kein Anlegen mehr; der Name wird maskiert', () => {
  const state = { enabled: true, ratePerMinute: 60, hosts: [{ id: 'h1', name: 'Server' }], clients: [{ id: 'c1', name: '<i>über die KI-App: Claude</i>', active: true, createdAt: '2026-12-01T10:00:00Z', lastUsedAt: null, hosts: [{ host: 'h1', name: 'Server', level: 'read' }] }] };
  const ui = { msg: {}, calls: [], editing: null, form: null, error: '' };
  const html = mcpMarkup(state, ui, esc);
  assert.ok(!html.includes('<i>') && html.includes('&lt;i&gt;'));
  for (const gone of ['client-new', 'client-rotate', 'mcpExpiry', 'mcpName', 'jos_mcp_']) assert.ok(!html.includes(gone), gone);
  assert.ok(html.includes('data-mcp="client-edit"') && html.includes('data-mcp="client-active"') && html.includes('data-mcp="client-delete"'));
  const edit = mcpMarkup(state, { ...ui, editing: 'c1', form: { levels: { h1: 'read' } } }, esc);
  assert.ok(/<option value="read" selected>/.test(edit) && edit.includes('data-mcp="client-save"'));
});
