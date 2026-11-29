import { test } from 'node:test';
import assert from 'node:assert/strict';
import { eligibleClients, shareState, durationLabel, badgeText, reasonText, DURATIONS, DEFAULT_MINUTES } from '../../src/JulOS.Frontend/wwwroot/terminal-share.js';
import { setPref } from '../../src/JulOS.Frontend/wwwroot/i18n.js';

const HOST = 'h-1';
const client = (o) => ({ id: 'c', name: 'Claude Code', active: true, expired: false, hosts: [{ host: HOST, name: 'srv', level: 'read' }], ...o });

test('zur Wahl stehen nur aktive, nicht abgelaufene Zugaenge, die genau diesen Host lesen duerfen', () => {
  const state = { clients: [client({ id: 'a' }), client({ id: 'b', active: false }), client({ id: 'c', expired: true }), client({ id: 'd', hosts: [{ host: 'anderer', level: 'read' }] }),
    client({ id: 'e', hosts: [{ host: HOST, level: 'propose' }] }), client({ id: 'f', hosts: [] })] };
  assert.deepEqual(eligibleClients(state, HOST).map((c) => c.id), ['a']);
  assert.deepEqual(eligibleClients(state, null), []);              // ohne Host (Quick Connect) gibt es nichts zu teilen
  assert.deepEqual(eligibleClients(null, HOST), []);
});

test('die Marke kommt nur aus einer gueltigen Nachricht "an" des Servers', () => {
  assert.deepEqual(shareState({ on: 1, id: 'term_ab', client: 'Claude Code', until: '2026-11-28T15:30:00Z' }), { id: 'term_ab', client: 'Claude Code', until: '2026-11-28T15:30:00Z' });
  assert.equal(shareState({ on: 0, id: 'term_ab', reason: 'timeout' }), null);
  assert.equal(shareState({ on: 1 }), null);
  assert.equal(shareState(null), null);
});

test('Zeiten: eine Stunde vorgewaehlt, hoechstens acht Stunden; Texte und Marke in beiden Sprachen', () => {
  assert.equal(DEFAULT_MINUTES, 60);
  assert.ok(DURATIONS.includes(60) && Math.max(...DURATIONS) === 480);
  setPref('de', null);
  try {
    assert.equal(durationLabel(30), '30 Minuten');
    assert.equal(durationLabel(60), '1 Stunde');
    assert.equal(durationLabel(480), '8 Stunden');
    assert.equal(badgeText({ client: 'Claude Code', until: 'x' }, () => '15:30'), 'Claude Code liest mit und tippt · bis 15:30');
    assert.equal(badgeText(null), '');
    assert.equal(reasonText('timeout'), 'die Zeit ist um');
    assert.equal(reasonText('etwas-neues'), '');
    setPref('en', null);
    assert.equal(badgeText({ client: 'Claude Code', until: null }), 'Claude Code is reading and typing');
  } finally { setPref('de', null); }
});
