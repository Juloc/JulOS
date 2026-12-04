/* =====================================================================
 * The approval screens (docs/TOOL-STATEMENTS.md, part 7; the approved design "KI-Anfragen"): the list of requests of AI agents, the sheet of one request with Allow and Deny, and the
 * rights of each agent per app (Off / Read / Ask) with the trust switch. The page is built from base's kit (kit/) and talks to the person routes of /api/mcp, behind the session.
 * What an agent or an app sent (title, preview, values) is shown as text only, never as markup (approvals-logic.js). The pure parts are tested in tests/frontend/approvals.test.mjs.
 * The decision is the server's: this page echoes the fingerprint it showed, and a dangerous request needs a fresh second factor (a passkey, or the code of the authenticator app).
 * ===================================================================== */
import { t, tp, tk, fmtTime, fmtDay, applyDom } from './i18n.js';
import { supported, confirmWithPasskey, errorKind } from './passkeys.js';
import { askTitle, badgeOf, tileOf, ago, splitDays, parseHash, resultKeys, levelRows, LEVELS, agentsOf, valueRows, clip, cut, MAX_TEXT, canDecide, isOpen } from './approvals-logic.js';

const SVG = 'http://www.w3.org/2000/svg';
const $ = (s, r = document) => r.querySelector(s);
const page = $('#apPage'), sheet = $('#apSheet'), body = $('#apSheetBody'), result = $('#apResult'), passkeyCard = $('#apPasskey');

/** A small element builder: h('div', {class: 'x', onclick: fn}, child, 'text'). Text is always a text node. */
function h(tag, attrs, ...kids) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (v === false || v == null) continue;
    if (k.startsWith('on')) el.addEventListener(k.slice(2), v); else if (k === 'text') el.textContent = v; else el.setAttribute(k, v === true ? '' : v);
  }
  for (const c of kids.flat()) if (c != null && c !== false) el.append(c.nodeType ? c : document.createTextNode(String(c)));
  return el;
}
const icon = (name, cls = 'ic') => { const s = document.createElementNS(SVG, 'svg'); s.setAttribute('class', cls); s.setAttribute('aria-hidden', 'true'); const u = document.createElementNS(SVG, 'use'); u.setAttribute('href', `kit/icons.svg#${name}`); s.append(u); return s; };

// ---------------------------------------------------------------- the server

class ApiError extends Error { constructor(status, message, code) { super(message); this.status = status; this.code = code; } }
/** Codes the person routes answer with, in the person's language; anything else gets the plain "did not work" text (the server's own text is English). */
const ERR = { not_waiting: tk('ap.err.notWaiting'), not_open: tk('ap.err.notOpen'), fingerprint_mismatch: tk('ap.err.changed'), client_inactive: tk('ap.err.clientGone'), level_changed: tk('ap.err.levelChanged'), rate_limited: tk('ap.err.rate'), not_found: tk('ap.err.notFound') };
const errText = (e) => (e && e.code && ERR[e.code] ? t(ERR[e.code]) : e && e.status === 0 ? t('ap.err.offline') : t('ap.err.failed'));

async function raw(path, { method = 'GET', body: payload } = {}) {
  const headers = {};
  if (method !== 'GET') headers['X-JulOS'] = '1';
  if (payload !== undefined) headers['Content-Type'] = 'application/json';
  let r;
  try { r = await fetch(path, { method, headers, body: payload === undefined ? undefined : JSON.stringify(payload) }); } catch { throw new ApiError(0, '', 'offline'); }
  let data = null;
  if (r.status !== 204) { try { data = await r.json(); } catch { /* no JSON */ } }
  if (!r.ok) throw new ApiError(r.status, (data && data.error && data.error.message) || '', data && ((data.error && data.error.code) || data.code));
  return data;
}
/** Like raw, and when the server asks for a fresh second factor, ask once (stepUpDialog) and repeat. */
async function api(path, opts, why) {
  try { return await raw(path, opts); } catch (e) {
    if (e.status === 403 && e.code === 'step_up_required' && await stepUpDialog(why)) return raw(path, opts);
    throw e;
  }
}

// ---------------------------------------------------------------- state and views

const state = { list: null, rights: null, error: '', signedOut: false };
let view = parseHash(location.hash);
let opened = null;                 // the request shown in the sheet: {id, detail}
let expanded = false;              // "show all": the values and the preview in full, in a box that scrolls
let otherId = null;                // another request that was asked for while this sheet is open: offered, never swapped in silently
let sheetGen = 0;                  // changes whenever the sheet closes or shows another request; a decision that began before that stops (Esc during a passkey or code prompt cancels it)

function navigate() {
  for (const a of document.querySelectorAll('[data-view]')) { if (a.dataset.view === view.view) a.setAttribute('aria-current', 'page'); else a.removeAttribute('aria-current'); }
}

async function load() {
  try {
    if (view.view === 'rights') state.rights = await raw('/api/mcp'); else state.list = await raw('/api/mcp/approvals');
    state.error = ''; state.signedOut = false;
  } catch (e) {
    if (e.status === 401) state.signedOut = true; else state.error = errText(e);
  }
  if (!sheet.open) render();
}

const heading = (title, sub) => h('div', { class: 'ap-head' }, h('h1', { text: title }), sub ? h('p', { text: sub }) : null);

function render() {
  navigate();
  const out = [];
  if (state.signedOut) {
    out.push(heading(t('ap.title')), h('div', { class: 'card pad ap-signin' }, h('p', { class: 'ap-hint', text: t('ap.signin') }), h('a', { class: 'btn go', href: '/', text: t('ap.signinGo') })));
  } else if (view.view === 'rights') out.push(...renderRights());
  else out.push(...renderList());
  if (state.error) out.push(h('p', { class: 'ap-msg', role: 'alert', text: state.error }));
  page.replaceChildren(...out);
  document.title = 'JulOS · ' + (view.view === 'rights' ? t('ap.nav.rights') : t('ap.nav.list'));
}

function timeText(a, now = new Date()) {
  const at = a.decidedAt || a.createdAt, d = new Date(at);
  return d.toDateString() === now.toDateString() ? fmtTime(d) : `${fmtDay(d, { day: '2-digit', month: '2-digit' })} ${fmtTime(d)}`;
}
const agoText = (at) => { const { unit, n } = ago(at); return unit === 's' ? tp('ap.ago.s', n) : unit === 'm' ? tp('ap.ago.m', n) : unit === 'h' ? tp('ap.ago.h', n) : tp('ap.ago.d', n); };

function row(a, sub) {
  const b = badgeOf(a);
  const open = () => openSheet(a.id);
  return h('div', { class: 'row', tabindex: '0', role: 'button', onclick: open, onkeydown: (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(); } } },
    h('div', { class: 'dot' + (tileOf(a) === 'folder' ? ' f' : '') }, icon(tileOf(a), 'ic sm')),
    h('div', { class: 'g' }, h('div', { class: 'rn', text: askTitle(a) }), h('div', { class: 'rm', text: sub }), h('div', { class: 'rm mono', text: clip(a.tool, 64) })),
    h('span', { class: 'badge ' + b.cls }, b.icon ? icon(b.icon, 'ic sm') : null, t(b.key)));
}
const card = (title, rows) => h('section', { class: 'card' }, h('h2', { class: 'ct', text: title }), ...rows);

function renderList() {
  const l = state.list;
  if (!l) return [heading(t('ap.title')), h('p', { class: 'ap-hint', text: t('common.loading') })];
  const waiting = l.open.filter(canDecide).length, { today, earlier } = splitDays(l.recent);
  const out = [heading(t('ap.title'), waiting ? tp('ap.waiting', waiting) : t('ap.waitingNone'))];
  if (l.open.length) out.push(card(t('ap.open'), l.open.map((a) => row(a, `${clip(a.client, 60)} · ${clip(a.app, 60)}`))));
  if (today.length) out.push(card(t('ap.today'), today.map((a) => row(a, `${clip(a.client, 60)} · ${timeText(a)}`))));
  if (earlier.length) out.push(card(t('ap.earlier'), earlier.map((a) => row(a, `${clip(a.client, 60)} · ${timeText(a)}`))));
  if (!l.open.length && !l.recent.length) out.push(h('p', { class: 'ap-empty', text: t('ap.none') }));
  return out;
}

// ---------------------------------------------------------------- the sheet of one request

function closeSheet() { if (sheet.open) sheet.close(); }
sheet.addEventListener('close', () => {
  sheetGen++; opened = null; otherId = null; expanded = false; result.hidden = true; passkeyCard.hidden = true; body.replaceChildren();
  if (/^#[0-9a-f-]{36}$/i.test(location.hash)) history.replaceState(null, '', location.pathname + location.search);
  view = parseHash(location.hash); load();
});
$('#apResClose').addEventListener('click', closeSheet);

async function openSheet(id) {
  const mine = ++sheetGen; expanded = false; otherId = null;
  body.replaceChildren(h('p', { class: 'ap-hint', text: t('common.loading') }));
  result.hidden = true; passkeyCard.hidden = true;
  if (!sheet.open) sheet.showModal();
  let detail;
  try { detail = await raw(`/api/mcp/approvals/${encodeURIComponent(id)}`); } catch (e) {
    if (mine !== sheetGen) return;
    if (e.status === 401) { state.signedOut = true; closeSheet(); return; }
    body.replaceChildren(h('p', { class: 'ap-msg', role: 'alert', text: errText(e) }), h('div', { class: 'acts' }, h('button', { type: 'button', class: 'btn', onclick: closeSheet, text: t('ap.close') })));
    return;
  }
  if (mine !== sheetGen) return;          // closed or replaced while loading
  opened = { id, detail };
  renderSheet(detail);
}

/** The note that another request wants to be shown: the sheet the person is deciding on stays as it is until they choose. */
function renderOther() {
  const slot = $('#apOtherSlot'); if (!slot) return;
  if (!otherId || (opened && opened.id === otherId)) { slot.replaceChildren(); return; }
  slot.replaceChildren(h('div', { class: 'quiet ap-other', role: 'status' }, icon('info', 'ic sm'), h('span', { text: t('ap.other') }),
    h('button', { type: 'button', class: 'btn sm', onclick: () => { const id = otherId; otherId = null; openSheet(id); }, text: t('ap.otherShow') })));
}

/** The values and the preview: collapsed they are cut at a limit, and every cut is shown with its size and "show all" (nothing may be hidden without a mark); expanded they stand in full in a box that scrolls. */
function fillValues(box, detail) {
  const a = detail.approval, dangerous = a.danger === 'dangerous', { rows, hiddenRows, expandable: rowsLong } = valueRows(detail.values, expanded);
  const pv = detail.preview ? cut(detail.preview, expanded ? Infinity : MAX_TEXT) : null;
  const longPreview = !!detail.preview && Array.from(cut(detail.preview, Infinity).full).length > MAX_TEXT;
  const mark = (n) => (n ? h('span', { class: 'cutmark', text: ' ' + tp('ap.moreChars', n) }) : null);
  const els = [];
  if (rows.length) els.push(h('div', { class: 'block vals' + (dangerous ? ' d' : '') + (expanded ? ' scroll' : '') },
    rows.map((r) => h('div', { class: 'kv' }, h('div', { class: 'k', text: r.k }), h('div', { class: 'v' }, r.v, mark(r.more)))),
    hiddenRows ? h('div', { class: 'kv' }, h('div', { class: 'k', text: tp('ap.moreValues', hiddenRows) })) : null));
  if (pv) els.push(h('p', { class: 'say' }, pv.text, mark(pv.more)));
  if (rowsLong || longPreview) els.push(h('button', { type: 'button', class: 'linkbtn', 'aria-expanded': String(expanded), onclick: () => { expanded = !expanded; fillValues(box, detail); }, text: expanded ? t('ap.showLess') : t('ap.showAll') }));
  box.replaceChildren(...els);
}

/** The quiet lines under the values: an agent may have read outside text; a request whose agent left still runs on Allow. */
function quietLines(a, detail) {
  const lines = [];
  if (a.gone && canDecide(a)) lines.push(['plug', t('ap.quiet.gone')]);
  if (detail.clientKind !== 'assistant') lines.push(['globe', t('ap.quiet.outside')]);
  return lines.map(([ic, text]) => h('p', { class: 'quiet' }, icon(ic, 'ic sm'), text));
}

function renderSheet(detail) {
  const a = detail.approval, b = badgeOf(a);
  const tile = h('div', { class: 'apptile' + (tileOf(a) === 'folder' ? ' f' : '') }, icon(tileOf(a)));
  const who = h('div', { class: 'who' }, tile,
    h('div', { class: 't' }, h('b', { text: clip(a.client, 60) }), ' ', (a.gone ? t('ap.wanted') : t('ap.wants')), ' ', h('b', { text: clip(a.app, 60) }), h('br'), agoText(a.createdAt)));
  // the title comes from the app and is not checked: the raw name of the tool always stands beside it
  const valuesBox = h('div', { class: 'ap-values' });
  fillValues(valuesBox, detail);
  const els = [h('div', { id: 'apOtherSlot' }), who, h('div', { class: 'ask', id: 'apAsk', text: askTitle(a) }),
    h('div', { class: 'tool' }, h('span', { class: 'mono', text: clip(a.tool, 80) }), h('span', { class: 'badge ' + b.cls }, b.icon ? icon(b.icon, 'ic sm') : null, t(b.key))), valuesBox];
  if (canDecide(a)) els.push(...quietLines(a, detail), decisionBlock(a, detail));
  else els.push(h('p', { class: 'quiet' }, icon('info', 'ic sm'), (isOpen(a) ? t('ap.quiet.allowed') : t('ap.quiet.closed'))),
    h('div', { class: 'acts' }, h('button', { type: 'button', class: 'btn', onclick: closeSheet, text: t('ap.close') })));
  body.replaceChildren(...els);
  renderOther();
}

/** Ablehnen and Erlauben (or "Mit Passkey" for a dangerous request, with the code of the authenticator app as the other way). */
function decisionBlock(a, detail) {
  const dangerous = detail.needsSecondFactor === true || a.danger === 'dangerous', pk = supported();
  const msg = h('p', { class: 'ap-sheet-msg', role: 'alert', id: 'apSheetMsg' });
  // only a dangerous request needs the second factor; the field of the code shows at once where the browser has no passkeys, else behind "use the code instead"
  const code = dangerous ? h('label', { class: 'fld code', hidden: pk }, h('span', { text: t('ap.code') }),
    h('input', { id: 'apCode', type: 'text', inputmode: 'numeric', autocomplete: 'one-time-code', maxlength: '12', 'aria-label': t('ap.code') })) : null;
  const deny = h('button', { type: 'button', class: 'btn', onclick: () => decide(false, a, detail), text: t('ap.deny') });
  const allow = dangerous
    ? h('button', { type: 'button', class: 'btn dgo', onclick: () => decide(true, a, detail) }, icon('key', 'ic sm'), (pk ? t('ap.withPasskey') : t('ap.allow')))
    : h('button', { type: 'button', class: 'btn go', onclick: () => decide(true, a, detail) }, icon('check', 'ic sm'), t('ap.allow'));
  const other = dangerous && pk ? h('button', { type: 'button', class: 'linkbtn', onclick: () => { code.hidden = !code.hidden; if (!code.hidden) $('#apCode').focus(); }, text: t('ap.useCode') }) : null;
  return h('div', {}, code, h('div', { class: 'acts' }, deny, allow), other, msg);
}

const setMsg = (s) => { const m = $('#apSheetMsg'); if (m) m.textContent = s || ''; };
const busy = (on) => { for (const b of body.querySelectorAll('.acts .btn')) b.disabled = on; };

/** The second factor for a dangerous Allow: the code if one is typed in, else a passkey. false: not given (the message says why). */
async function secondFactor() {
  const codeEl = $('#apCode'), typed = codeEl && !codeEl.closest('.code').hidden ? codeEl.value.replace(/\s+/g, '') : '';
  if (!codeEl) { setMsg(t('ap.err.failed')); return false; }
  if (typed) { try { await raw('/api/auth/step-up', { method: 'POST', body: { code: typed } }); return true; } catch (e) { setMsg(e.status === 0 ? errText(e) : t('ap.err.code')); codeEl.select(); return false; } }
  if (!supported()) { codeEl.closest('.code').hidden = false; codeEl.focus(); setMsg(t('ap.err.needCode')); return false; }
  passkeyCard.hidden = false;
  try { await confirmWithPasskey(raw); return true; } catch (e) {
    setMsg(e && e.status ? t('ap.err.passkey') : errorKind(e) === 'cancelled' ? t('pk.cancelled') : t('pk.failed'));
    if (e && e.status) { codeEl.closest('.code').hidden = false; }      // the server knows no passkey of this person: the code is the other way
    return false;
  } finally { passkeyCard.hidden = true; }
}

async function decide(yes, a, detail) {
  const mine = sheetGen, gone = () => mine !== sheetGen;       // Esc, or another request chosen: nothing more is sent
  busy(true); setMsg('');
  try {
    if (!yes) await raw(`/api/mcp/approvals/${a.id}/deny`, { method: 'POST', body: {} });
    else {
      if ((detail.needsSecondFactor === true || a.danger === 'dangerous') && !await secondFactor()) { if (!gone()) busy(false); return; }
      if (gone()) return;
      try { await raw(`/api/mcp/approvals/${a.id}/approve`, { method: 'POST', body: { fingerprint: a.fingerprint } }); }
      catch (e) {
        // the server marks it dangerous even if the app said routine, or the factor ran out: ask for it and repeat once
        if (e.status === 403 && e.code === 'step_up_required' && await stepUpDialog() && !gone()) await raw(`/api/mcp/approvals/${a.id}/approve`, { method: 'POST', body: { fingerprint: a.fingerprint } });
        else throw e;
      }
    }
    if (gone()) return;
    showResult(resultKeys(yes, a));
  } catch (e) {
    if (gone()) return;
    setMsg(errText(e)); busy(false);
    if (e.code === 'not_waiting' || e.code === 'not_open' || e.code === 'fingerprint_mismatch' || e.code === 'client_inactive' || e.code === 'level_changed') { try { renderSheet(await raw(`/api/mcp/approvals/${a.id}`)); setMsg(errText(e)); } catch { /* stays as it is */ } }
  }
}

function showResult({ title, text, ok }) {
  $('#apRing').classList.toggle('no', !ok);
  $('#apRingPath').setAttribute('d', ok ? 'M5 12.5l4.5 4.5L19 7.5' : 'M6 6l12 12M18 6L6 18');
  $('#apResTitle').textContent = t(title); $('#apResText').textContent = t(text);
  result.hidden = false; $('#apResClose').focus();
}

// ---------------------------------------------------------------- the second factor for the rights (a sheet of its own)

const step = h('dialog', { class: 'sheet blocking size-s ap-sheet', 'aria-labelledby': 'apStepAsk' });
document.body.append(step);
let stepSettle = null;
step.addEventListener('close', () => { const s = stepSettle; stepSettle = null; if (s) s(false); });

/** Asks for a fresh second factor (a passkey, or the code); resolves true when given, false when cancelled. why: {title, warn?} keys of the text. */
function stepUpDialog(why) {
  if (stepSettle) return Promise.resolve(false);
  const done = (ok) => { const s = stepSettle; stepSettle = null; if (step.open) step.close(); if (s) s(ok); };
  const msg = h('p', { class: 'ap-sheet-msg', role: 'alert' });
  const pk = supported();
  const input = h('input', { type: 'text', inputmode: 'numeric', autocomplete: 'one-time-code', maxlength: '12', 'aria-label': t('ap.code') });
  const submit = async (e) => {
    e.preventDefault(); msg.textContent = '';
    const code = input.value.replace(/\s+/g, ''); if (!code) return;
    try { await raw('/api/auth/step-up', { method: 'POST', body: { code } }); done(true); } catch (err) { msg.textContent = err.status === 0 ? errText(err) : t('ap.err.code'); input.select(); }
  };
  const viaPasskey = async () => {
    msg.textContent = '';
    try { await confirmWithPasskey(raw); done(true); } catch (e) { msg.textContent = e && e.status ? t('ap.err.passkey') : errorKind(e) === 'cancelled' ? t('pk.cancelled') : t('pk.failed'); }
  };
  const form = h('form', { onsubmit: submit }, h('label', { class: 'fld' }, h('span', { text: t('ap.code') }), input), h('div', { class: 'acts' },
    h('button', { type: 'button', class: 'btn', onclick: () => done(false), text: t('ap.cancel') }), h('button', { type: 'submit', class: 'btn go', text: t('ap.confirm') })));
  step.replaceChildren(h('div', { class: 'ap-sheet-body' },
    h('div', { class: 'ask', id: 'apStepAsk', text: t((why && why.title) || tk('ap.step.title')) }),
    why && why.warn ? h('p', { class: 'say', text: t(why.warn) }) : h('p', { class: 'say', text: t('ap.step.text') }),
    pk ? h('div', { class: 'acts' }, h('button', { type: 'button', class: 'btn dgo', onclick: viaPasskey }, icon('key', 'ic sm'), t('ap.withPasskey'))) : null,
    form, msg));
  return new Promise((resolve) => { stepSettle = resolve; step.showModal(); (pk ? step.querySelector('.dgo') : input).focus(); });
}

// ---------------------------------------------------------------- the rights of the agents

function renderRights() {
  const s = state.rights;
  if (!s) return [heading(t('ap.rights.title')), h('p', { class: 'ap-hint', text: t('common.loading') })];
  const agents = agentsOf(s), options = s.appOptions || [];
  const out = [heading(t('ap.rights.title'), t('ap.rights.sub'))];
  if (!agents.length) { out.push(h('p', { class: 'ap-empty', text: t('ap.rights.none') })); return out; }
  const wrap = h('div', { class: 'ap-agents' });
  for (const c of agents) wrap.append(agentBlock(c, options));
  out.push(wrap);
  return out;
}

function agentBlock(c, options) {
  const rows = levelRows(c, options);
  const when = c.lastUsedAt ? agoText(c.lastUsedAt) : t('ap.rights.never');
  const head = h('div', { class: 'ap-agent' }, h('div', { class: 'apptile' }, icon('spark')), h('div', {}, h('h1', { text: clip(c.name, 60) }), h('p', { text: when })));
  const apps = h('section', { class: 'card' }, h('h2', { class: 'ct', text: t('ap.rights.apps') }),
    rows.length ? rows.map((r) => levelRow(c, r)) : h('p', { class: 'ap-hint', text: t('ap.rights.noApps') }));
  const trust = h('section', { class: 'card' },
    h('div', { class: 'lv' }, h('div', { class: 'rn', text: t('ap.rights.trust') }), h('button', { type: 'button', class: 'sw', role: 'switch', 'aria-checked': String(!!c.trusted), 'aria-label': t('ap.rights.trust'), 'data-trust': c.id })),
    h('p', { class: 'ap-hint', text: t('ap.rights.trustHint') }));
  return h('div', { class: 'stack', 'data-client': c.id }, head, apps, trust);
}

function levelRow(c, r) {
  const idx = Math.max(0, LEVELS.findIndex(([l]) => l === r.level));
  const mini = h('div', { class: 'mini', role: 'group', 'aria-label': r.name },
    h('span', { class: 'thumb', 'aria-hidden': 'true', style: `transform: translateX(${idx * 100}%)` }),
    LEVELS.map(([l, key]) => h('button', { type: 'button', 'aria-pressed': String(l === r.level), 'data-level': l, 'data-client': c.id, 'data-link': r.link, text: t(key) })));
  return h('div', { class: 'lv' }, h('div', { class: 'rn', text: clip(r.name, 60) }), mini);
}

// The kit's own script moves the thumb and the switch at once (kit.js); this sends the change and puts the page back to the server's state when it does not go through.
document.addEventListener('click', async (e) => {
  const el = e.target instanceof Element ? e.target : null;
  const lvBtn = el && el.closest('#apPage .mini > button[data-level]'), sw = el && el.closest('#apPage button.sw[data-trust]');
  if (lvBtn) {
    try { await api(`/api/mcp/clients/${lvBtn.dataset.client}/apps/${lvBtn.dataset.link}`, { method: 'PUT', body: { level: lvBtn.dataset.level } }, { title: tk('ap.step.rights') }); }
    catch (err) { state.error = err.status === 403 && err.code === 'step_up_required' ? '' : errText(err); }
    await reloadRights();
  } else if (sw) {
    const on = sw.getAttribute('aria-checked') === 'true', id = sw.dataset.trust;
    try {
      if (on) await api(`/api/mcp/clients/${id}/trusted`, { method: 'PUT' }, { title: tk('ap.step.trust'), warn: tk('ap.step.trustWarn') });
      else await raw(`/api/mcp/clients/${id}/trusted`, { method: 'DELETE' });
      state.error = '';
    } catch (err) { state.error = err.status === 403 && err.code === 'step_up_required' ? '' : errText(err); }
    await reloadRights();
  }
});
async function reloadRights() { try { state.rights = await raw('/api/mcp'); } catch (e) { if (e.status === 401) state.signedOut = true; else state.error = errText(e); } render(); }

// ---------------------------------------------------------------- start

// While a sheet is open (or a second-factor prompt), a new address or a message from the worker never swaps it: the person is offered the other request in the sheet.
window.addEventListener('hashchange', () => {
  const next = parseHash(location.hash);
  if (sheet.open || step.open) { if (next.open && !(opened && opened.id === next.open)) { otherId = next.open; renderOther(); } return; }
  if (next.open) { view = { view: 'list' }; openSheet(next.open); } else { view = next; load(); }
});
document.addEventListener('visibilitychange', () => { if (!document.hidden && !sheet.open && !step.open) load(); });
setInterval(() => { if (!document.hidden && !sheet.open && !step.open) load(); }, 15000);
if ('serviceWorker' in navigator) navigator.serviceWorker.addEventListener('message', (e) => {
  const m = e.data || {};
  if (m.julos === 'notices' && !sheet.open && !step.open) load();
  if (m.julos === 'open' && typeof m.hash === 'string') location.hash = m.hash;
});
applyDom(document);
navigate();
render();
load().then(() => { if (view.open) openSheet(view.open); });
