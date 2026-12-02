import { test } from 'node:test';
import assert from 'node:assert/strict';
import { aiMarkup, pickScopes, SCOPES } from '../../src/JulOS.Frontend/wwwroot/ai.js';

const esc = (s) => String(s).replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const app = (over = {}) => ({ id: 'x', name: '<b>Notizen</b>', keyHint: 'abcd', active: true, scopes: ['signin', 'notify'], createdAt: '2026-11-23T10:00:00Z', lastUsedAt: null, origin: 'https://notizen.example', inAiApp: true, ...over });
const baseUi = () => ({ msg: {}, editing: null, form: null, link: { linked: true, base: 'https://ki.example', inner: null, private: false, linkedAt: '2026-12-01T10:00:00Z', pending: 0 }, error: '' });

test('die Anzeige maskiert Namen und zeigt nie einen Schluessel, nur die letzten vier Zeichen', () => {
  const html = aiMarkup({ apps: [app()] }, baseUi(), esc);
  assert.ok(!html.includes('<b>Notizen</b>') && html.includes('&lt;b&gt;Notizen&lt;/b&gt;'));
  assert.ok(html.includes('…abcd') && !html.includes('jos_ai_'));
  assert.ok(html.includes('https://notizen.example'));
});

test('es gibt keine Anbieter, Budgets und keinen Verbrauch mehr: die KI lebt in der KI-App, hier steht ein Hinweis darauf', () => {
  const html = aiMarkup({ apps: [] }, baseUi(), esc);
  for (const gone of ['provider-toggle', 'codex', 'aiDaily', 'ai-usage', 'person-limits', 'app-new', 'app-rotate']) assert.ok(!html.includes(gone), gone);
  assert.ok(html.includes('href="https://ki.example"') && html.includes('data-ai="link-cut"'));        // der Link zur KI-App und das Trennen
});

test('JulOS und die KI-App: verbunden zeigt Trennen, nicht verbunden zeigt Verbinden und den Hinweis', () => {
  const none = aiMarkup({ apps: [] }, { ...baseUi(), link: { linked: false, base: null, inner: null, private: false, linkedAt: null, pending: 2 } }, esc);
  assert.ok(none.includes('data-ai="link-start"') && !none.includes('data-ai="link-cut"') && none.includes('sec-warn'));
  assert.ok(none.includes('aiLinkUrl') && none.includes('aiLinkInner') && none.includes('aiLinkPrivate'));
  assert.ok(!aiMarkup({ apps: [] }, { ...baseUi(), link: null }, esc).includes('aiLinkUrl'));
});

test('Rechte: feste Reihenfolge, Unbekanntes faellt weg, ai gibt es nicht mehr; nur bindings zeigt den Hinweis "kommt spaeter"', () => {
  assert.deepEqual(SCOPES, ['signin', 'notify', 'bindings', 'tools']);
  assert.deepEqual(pickScopes(['bindings', 'ai', 'x', 'signin']), ['signin', 'bindings']);
  assert.deepEqual(pickScopes([]), []);
  const ui = { ...baseUi(), editing: 'x', form: { scopes: ['notify'] } };
  const html = aiMarkup({ apps: [app()] }, ui, esc);
  assert.equal((html.match(/data-scope="/g) || []).length, 4);
  assert.ok(/data-scope="notify" checked/.test(html) && !/data-scope="signin" checked/.test(html) && !/data-scope="ai"/.test(html));
  assert.equal((html.match(/kommt später/g) || []).length, 1);
});

test('gesperrt, ohne Rechte und ohne Eintrag in der KI-App werden sichtbar', () => {
  const html = aiMarkup({ apps: [app({ active: false, scopes: [], inAiApp: false })] }, baseUi(), esc);
  assert.ok(html.includes('ai-warn') && html.includes('data-on="1"'));       // gesperrt: Entsperren
  assert.ok(!html.includes('ai-chip">KI in der KI-App'));
});
