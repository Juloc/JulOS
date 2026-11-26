/* =====================================================================
 * Einstellungen, Zugang fuer KI-Agenten (docs/MCP.md, Stufe 1: nur Lesen): der Schalter (aus ist der Anfang), die Zugaenge (Name, Schluessel, welche Hosts, Enddatum) und die letzten Aufrufe.
 * Der Dialog #mcpDlg wird beim ersten Oeffnen angelegt (ai.css liefert die Bausteine), gilt fuer Handy (Sheet) und Desktop (Fenster) gleich. Der obere Teil ist reines JavaScript
 * (tests/frontend/mcp.test.mjs). Alles Geschriebene prueft und speichert der Server und verlangt dafuer die Freigabe mit dem zweiten Faktor (api kommt aus shell.js mit Wiederholung).
 * Der Schluessel eines Zugangs wird nur im Moment des Anlegens (oder des Erneuerns) gezeigt; der Befehl zum Eintragen enthaelt ihn nicht: den Schluessel traegt der Besitzer selbst ein.
 * Stufen: "kein Zugriff", "lesen" und (Stufe 2, docs/MCP-PHASE2.md) "vorschlagen": der Agent darf eine Aktion vorschlagen, der Besitzer erlaubt oder lehnt ab (Abschnitt "Offene Vorschlaege" und
 * das Blatt #mcpPropDlg, das auch der Tipp auf die Push-Nachricht oeffnet). "Befehlen" (Stufe 3) gibt es noch nicht.
 * ===================================================================== */
import { t, tk, fmtDate } from './i18n.js';
import { showDialog, askWindow } from './desktop-window.js';
import { confirmHtml, actionLabel, errText } from './hostactions.js';
import { confirmView, confirmReady, confirmAnswer } from './confirm.js';

// ---------------------------------------------------------------- reine Hilfen

/** Die Stufen, die der Server kennt und die hier waehlbar sind. */
export const LEVELS = ['none', 'read', 'propose'];
const LEVEL_LABEL = { none: tk('mcp.level.none'), read: tk('mcp.level.read'), propose: tk('mcp.level.propose') };
const levelText = (l) => (LEVEL_LABEL[l] ? t(LEVEL_LABEL[l]) : l);       // eine spaetere Stufe, die ein neuerer Server schon kennt, wird unveraendert gezeigt

/** Aus den Zeilen des Formulars ([{ host, level, logsFree }]) die Liste fuer den Server: "kein Zugriff" faellt weg, unbekannte Stufen werden nicht geschickt, "Logs ohne Nachfrage" nur mit "vorschlagen". */
export function buildHosts(rows) {
  return (rows || []).filter((r) => r && r.host && (r.level === 'read' || r.level === 'propose')).map((r) => ({ host: r.host, level: r.level, logsFree: r.level === 'propose' && r.logsFree === true }));
}

/** "2026-12-31" -> Ende dieses Tages (Ortszeit) als ISO-Text; leer -> null (ohne Enddatum); Unsinn -> undefined. */
export function expiryFromDate(text) {
  const s = String(text ?? '').trim();
  if (s === '') return null;
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(s);
  if (!m) return undefined;
  const d = new Date(+m[1], +m[2] - 1, +m[3], 23, 59, 59);
  return Number.isNaN(d.getTime()) || d.getMonth() !== +m[2] - 1 ? undefined : d.toISOString();
}

/** Umkehrung fuer das Datumsfeld: ISO-Text -> "YYYY-MM-DD" (Ortszeit), sonst leer. */
export function dateFromExpiry(iso) {
  if (!iso) return '';
  const d = new Date(iso);
  if (Number.isNaN(d.getTime())) return '';
  const p = (n) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${p(d.getMonth() + 1)}-${p(d.getDate())}`;
}

/** Der Befehl, mit dem der Besitzer den Zugang auf der Entwicklungsmaschine einrichtet. Er enthaelt den Schluessel nie: dieser steht in der Umgebungsvariable, die der Besitzer selbst setzt. */
export const connectCommand = (origin) => `claude mcp add --transport http julos ${origin}/api/mcp/v1 --header "Authorization: Bearer $JULOS_MCP_KEY"`;

/** Der Zustand eines Zugangs als Schluessel des Textes und Ton fuer die Anzeige, null wenn alles gut ist. */
export const clientChip = (c) => (!c.active ? { key: tk('mcp.blocked'), tone: 'warn' } : c.expired ? { key: tk('mcp.expired'), tone: 'error' } : null);

/** Aus dem Detail eines Vorschlags (GET /api/mcp/proposals/{id}) die Bestaetigung im Format des Aktionsblatts (hostactions.js), damit Warnungen, Haekchen und Namenseingabe dieselben sind. */
export function proposalConf(d) {
  const p = d.proposal;
  return { action: p.action, target: p.target, targetName: p.targetName, host: p.hostName, typeToConfirm: d.typeToConfirm || undefined, warnings: d.warnings || [], readOnly: false,
    confirmLevel: d.confirmLevel, confirmMode: d.confirmMode, confirmWarn: d.confirmWarn || undefined, confirmCritical: d.confirmCritical || undefined, options: d.options || undefined, expiresIn: 0 };
}

/** Was das Blatt braucht: ob es etwas zu entscheiden gibt (wartet, Aktion jetzt moeglich), die Stufe der Bestaetigung (Haekchen, Name) und was "Erlauben" mitschickt. */
export function proposalSheet(d, input = {}) {
  const p = d && d.proposal;
  if (!p) return { open: false };
  const open = p.state === 'waiting' && !d.problem;
  if (!open) return { open: false, problem: d.problem || null, state: p.state };
  const view = confirmView(proposalConf(d), p.hostName);
  return { open: true, problem: null, view, ready: confirmReady(view, input), answer: confirmAnswer(view, input) };
}

/** Anzeige eines Zustands: Schluessel des Textes und Ton. */
export const STATE = { waiting: [tk('mcp.st.waiting'), 'warn'], approved: [tk('mcp.st.running'), 'warn'], running: [tk('mcp.st.running'), 'warn'], ok: [tk('mcp.st.ok'), 'ok'], failed: [tk('mcp.st.failed'), 'error'], denied: [tk('mcp.st.denied'), ''], expired: [tk('mcp.st.expired'), ''], cancelled: [tk('mcp.st.cancelled'), ''] };
const stateText = (s) => (STATE[s] ? t(STATE[s][0]) : s);

// ---------------------------------------------------------------- Markup

function proposalRow(p, esc, open) {
  const target = p.targetName || p.target;
  return `<div class="mcp-prop"><div><b>${esc(actionLabel(p.action))}</b> · ${esc(p.hostName)}${target ? ' · ' + esc(target) : ''}</div>
    <div class="hint">${esc(p.client)} · ${esc(fmtDate(p.createdAt))} · ${esc(stateText(p.state))}${p.resultCode && p.resultCode !== 'ok' ? ' (' + esc(p.resultCode) + ')' : ''}</div>
    ${open ? `<div class="dlg-btns"><button type="button" class="primary" data-mcp="proposal-open" data-id="${esc(p.id)}">${esc(t('mcp.prop.open'))}</button></div>` : ''}</div>`;
}

/** Der Abschnitt "Offene Vorschlaege" mit den letzten entschiedenen. */
export function proposalsMarkup(list, esc) {
  const open = (list && list.open) || [], decided = (list && list.decided) || [];
  return `<section class="sec-sec"><h3>${esc(t('mcp.prop.title'))}</h3><p class="hint">${esc(t('mcp.prop.help'))}</p>
    ${open.length ? open.map((p) => proposalRow(p, esc, true)).join('') : `<p class="hint">${esc(t('mcp.prop.none'))}</p>`}
    ${decided.length ? `<h4>${esc(t('mcp.prop.decided'))}</h4>${decided.slice(0, 20).map((p) => proposalRow(p, esc, false)).join('')}` : ''}</section>`;
}

function msgLine(k, ui, esc) { const m = ui.msg[k]; return m ? `<p class="msg${m.ok ? ' ok' : ''}" role="${m.ok ? 'status' : 'alert'}">${esc(m.text)}</p>` : ''; }

function keyBlock(ui, esc) {
  return `<div class="sec-key"><p class="hint">${esc(t('mcp.key.shownOnce'))}</p><code class="mono ai-appkey">${esc(ui.shown.key)}</code>
    <p class="hint">${esc(t('mcp.key.connect'))}</p><code class="mono ai-appkey">${esc(connectCommand(location.origin))}</code>
    <div class="dlg-btns"><button type="button" class="ghost" data-mcp="copy-key">${esc(t('sec.copy'))}</button><button type="button" class="primary" data-mcp="key-done">${esc(t('mcp.key.done'))}</button></div></div>`;
}

function clientForm(c, state, ui, esc) {
  const f = ui.form;
  const rows = state.hosts.length
    ? state.hosts.map((h) => `<label class="mcp-host"><span>${esc(h.name)}</span><select data-host="${esc(h.id)}">${LEVELS.map((l) => `<option value="${l}"${(f.levels[h.id] || 'none') === l ? ' selected' : ''}>${esc(levelText(l))}</option>`).join('')}</select></label>
      <label class="mcp-free"><input type="checkbox" data-logsfree="${esc(h.id)}"${f.logsFree[h.id] ? ' checked' : ''}> <span>${esc(t('mcp.logsFree'))}</span></label>`).join('')
    : `<p class="hint">${esc(t('mcp.noHosts'))}</p>`;
  return `<div class="ai-form" data-form="${c ? c.id : 'new'}"><label>${esc(t('mcp.name'))}<input id="mcpName" type="text" maxlength="60" autocomplete="off" placeholder="Claude Code" value="${esc(f.name)}"></label>
    <fieldset class="ai-allowed"><legend>${esc(t('mcp.hosts'))}</legend>${rows}</fieldset><p class="hint">${esc(t('mcp.hostsHelp'))}</p><p class="hint">${esc(t('mcp.levelsHelp'))}</p><p class="hint">${esc(t('mcp.logsFreeHelp'))}</p>
    <label>${esc(t('mcp.expires'))}<input id="mcpExpiry" type="date" value="${esc(f.expiry)}"></label><p class="hint">${esc(t('mcp.expiresHelp'))}</p>
    <div class="dlg-btns"><button type="button" class="primary" data-mcp="client-save">${esc(c ? t('common.save') : t('mcp.create'))}</button><button type="button" class="ghost" data-mcp="form-cancel">${esc(t('common.cancel'))}</button></div>${msgLine('form', ui, esc)}</div>`;
}

function clientCard(c, state, ui, esc) {
  if (ui.editing === c.id) return `<div class="ai-app">${clientForm(c, state, ui, esc)}</div>`;
  const chip = clientChip(c);
  const hosts = c.hosts.length ? c.hosts.map((h) => `${esc(h.name)} (${esc(levelText(h.level))}${h.logsFree ? ', ' + esc(t('mcp.logsFreeShort')) : ''})`).join(', ') : esc(t('mcp.noHostsLine'));
  return `<div class="ai-app${c.active ? '' : ' off'}" data-client="${c.id}"><div class="ai-app-head"><b>${esc(c.name)}</b>${chip ? `<span class="ai-chip ai-${chip.tone}">${esc(t(chip.key))}</span>` : ''}<span class="hint mono">…${esc(c.keyHint)}</span></div>
    <p class="hint">${esc(t('mcp.hostsLine'))} ${hosts}</p>
    <p class="hint">${esc(c.expiresAt ? t('mcp.expiresOn', { at: fmtDate(c.expiresAt, { dateStyle: 'medium' }) }) : t('mcp.never'))}${c.lastUsedAt ? ' · ' + esc(t('mcp.lastUsed', { at: fmtDate(c.lastUsedAt) })) : ' · ' + esc(t('mcp.neverUsed'))}</p>
    ${ui.shown && ui.shown.id === c.id ? keyBlock(ui, esc) : ''}
    <div class="dlg-btns ai-actions"><button type="button" class="ghost" data-mcp="client-edit" data-id="${c.id}">${esc(t('mcp.edit'))}</button><button type="button" class="ghost" data-mcp="client-active" data-id="${c.id}" data-on="${c.active ? '0' : '1'}">${esc(c.active ? t('mcp.block') : t('mcp.unblock'))}</button><button type="button" class="ghost" data-mcp="client-rotate" data-id="${c.id}">${esc(t('mcp.rotate'))}</button><button type="button" class="ghost ai-danger" data-mcp="client-delete" data-id="${c.id}">${esc(t('mcp.delete'))}</button></div>${msgLine('c-' + c.id, ui, esc)}</div>`;
}

/** Der ganze Dialog als Markup aus dem Stand des Servers (state) und der Oberflaeche (ui). */
export function mcpMarkup(state, ui, esc) {
  if (!state) return ui.error ? `<p class="msg" role="alert">${esc(ui.error)}</p>` : `<p class="hint">${esc(t('common.loading'))}</p>`;
  const sw = `<section class="sec-sec"><h3>${esc(t('mcp.title'))}</h3><p class="hint">${esc(t('mcp.help'))}</p>
    <label class="sec-check"><span><input id="mcpOn" type="checkbox"${state.enabled ? ' checked' : ''}> ${esc(t('mcp.switch'))}</span></label>
    <p class="${state.enabled ? 'hint' : 'sec-warn'}" role="status">${esc(state.enabled ? t('mcp.on') : t('mcp.off'))}</p>${msgLine('switch', ui, esc)}</section>`;
  const clients = `<section class="sec-sec"><h3>${esc(t('mcp.clients'))}</h3><p class="hint">${esc(t('mcp.clientsHelp', { n: state.ratePerMinute }))}</p>
    ${state.clients.length ? state.clients.map((c) => clientCard(c, state, ui, esc)).join('') : `<p class="hint">${esc(t('mcp.none'))}</p>`}
    ${ui.editing === 'new' ? `<div class="ai-app">${clientForm(null, state, ui, esc)}</div>` : `<div class="dlg-btns"><button type="button" class="primary" data-mcp="client-new">${esc(t('mcp.add'))}</button></div>`}
    ${ui.shown && !state.clients.some((c) => c.id === ui.shown.id) ? keyBlock(ui, esc) : ''}${msgLine('clients', ui, esc)}</section>`;
  const calls = `<section class="sec-sec"><h3>${esc(t('mcp.calls'))}</h3>${ui.calls.length
    ? `<table class="ai-usage"><thead><tr><th>${esc(t('mcp.calls.time'))}</th><th>${esc(t('mcp.calls.client'))}</th><th>${esc(t('mcp.calls.tool'))}</th><th>${esc(t('mcp.calls.host'))}</th><th>${esc(t('mcp.calls.result'))}</th></tr></thead><tbody>${ui.calls.map((c) => `<tr><td>${esc(fmtDate(c.at))}</td><td>${esc(c.client)}</td><td>${esc(c.tool)}</td><td>${esc(c.host || '')}</td><td>${esc(c.result)}</td></tr>`).join('')}</tbody></table>`
    : `<p class="hint">${esc(t('mcp.calls.none'))}</p>`}<p class="hint">${esc(t('mcp.calls.privacy'))}</p></section>`;
  return sw + proposalsMarkup(ui.proposals, esc) + clients + calls;
}

// ---------------------------------------------------------------- Dialog

let opened = null;
let sheet = null;

/** Oeffnet das Blatt eines Vorschlags (auch fuer den Tipp auf die Push-Nachricht, #/mcp/proposal/<id>). */
export function openProposal({ api, esc, id, onDone = null }) {
  if (!sheet) sheet = createSheet(api, esc);
  sheet.open(id, onDone);
}

/** Oeffnet den Dialog (legt ihn beim ersten Mal an). api: die Funktion mit Freigabe-Wiederholung, esc: Maskierung (beide von shell.js ueber desktop.js und mobile.js). */
export function openMcp({ api, esc }) {
  if (!opened) opened = createDialog(api, esc);
  opened.open();
}

function createDialog(api, esc) {
  if (!document.querySelector('link[data-ai-css]')) {
    const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = '/ai.css'; l.dataset.aiCss = '1'; document.head.append(l);
  }
  if (!document.querySelector('link[data-mcp-css]')) {
    const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = '/mcp.css'; l.dataset.mcpCss = '1'; document.head.append(l);
  }
  const dlg = document.createElement('dialog');
  dlg.id = 'mcpDlg'; dlg.className = 'sec-dlg ai-dlg' + (document.querySelector('link[href="mobile.css"]') ? ' m3sheet' : '');
  dlg.innerHTML = `<h2>${esc(t('mcp.title'))}</h2><div id="mcpBody"></div><div class="row"><button class="ghost close" data-act="close" type="button">${esc(t('common.close'))}</button></div>`;
  document.body.append(dlg);
  const body = dlg.querySelector('#mcpBody');
  let state = null;
  const fresh = () => ({ msg: {}, calls: [], proposals: null, editing: null, form: null, shown: null, error: '' });
  let ui = fresh();

  const errText = (e) => (e && e.message) || '';
  const render = () => {
    const keep = body.contains(document.activeElement) ? document.activeElement.id : '';
    body.innerHTML = mcpMarkup(state, ui, esc);
    if (keep) { const el = body.querySelector('#' + CSS.escape(keep)); if (el) el.focus({ preventScroll: true }); }
  };
  const say = (k, text, ok = false) => { ui.msg[k] = text ? { text, ok } : undefined; render(); };

  async function load() {
    try {
      state = await api('/api/mcp');
      ui.error = '';
      ui.calls = (await api('/api/mcp/calls?limit=15').catch(() => ({ calls: [] }))).calls || [];
      ui.proposals = await api('/api/mcp/proposals').catch(() => null);
    } catch (e) { ui.error = errText(e); }
    render();
  }
  const run = async (k, fn) => { try { await fn(); ui.msg = {}; await load(); } catch (e) { say(k, errText(e)); } };
  const call = (path, method, bodyObj) => api(path, { method, body: bodyObj });

  const formFrom = (c) => ({ name: c ? c.name : '', expiry: c ? dateFromExpiry(c.expiresAt) : '', levels: c ? Object.fromEntries(c.hosts.map((h) => [h.host, h.level])) : {}, logsFree: c ? Object.fromEntries(c.hosts.map((h) => [h.host, h.logsFree])) : {} });
  const readForm = () => {
    const expiry = expiryFromDate(body.querySelector('#mcpExpiry').value);
    if (expiry === undefined) return { error: t('mcp.err.badDate') };
    const rows = [...body.querySelectorAll('select[data-host]')].map((s) => ({ host: s.dataset.host, level: s.value, logsFree: !!body.querySelector(`input[data-logsfree="${CSS.escape(s.dataset.host)}"]`)?.checked }));
    return { name: body.querySelector('#mcpName').value.trim(), expiresAt: expiry, hosts: buildHosts(rows) };
  };

  const ACTIONS = {
    'client-new': () => { ui.editing = 'new'; ui.form = formFrom(null); ui.msg = {}; render(); },
    'client-edit': (b) => { ui.editing = b.dataset.id; ui.form = formFrom(state.clients.find((c) => c.id === b.dataset.id)); ui.msg = {}; render(); },
    'form-cancel': () => { ui.editing = null; ui.form = null; render(); },
    'client-save': async () => {
      const f = readForm();
      if (f.error) return say('form', f.error);
      ui.form = { name: f.name, expiry: body.querySelector('#mcpExpiry').value, levels: Object.fromEntries(f.hosts.map((h) => [h.host, h.level])), logsFree: Object.fromEntries(f.hosts.map((h) => [h.host, h.logsFree])) };
      try {
        if (ui.editing === 'new') { const r = await call('/api/mcp/clients', 'POST', f); ui.shown = { id: r.client.id, key: r.key }; }
        else await call('/api/mcp/clients/' + ui.editing, 'PUT', f);
        ui.editing = null; ui.form = null; ui.msg = {}; await load();
      } catch (e) { say('form', errText(e)); }
    },
    'client-active': (b) => run('c-' + b.dataset.id, () => call('/api/mcp/clients/' + b.dataset.id + '/active', 'PUT', { active: b.dataset.on === '1' })),
    'client-rotate': async (b) => {
      if (!await askWindow({ title: t('mcp.rotate'), text: t('mcp.rotateAsk'), yes: t('mcp.rotate'), no: t('common.cancel'), danger: true })) return;
      try { const r = await call('/api/mcp/clients/' + b.dataset.id + '/key', 'POST'); ui.shown = { id: b.dataset.id, key: r.key }; await load(); } catch (e) { say('c-' + b.dataset.id, errText(e)); }
    },
    'client-delete': async (b) => { if (await askWindow({ title: t('mcp.delete'), text: t('mcp.deleteAsk'), yes: t('mcp.delete'), no: t('common.cancel'), danger: true })) return run('clients', () => call('/api/mcp/clients/' + b.dataset.id, 'DELETE')); },
    'copy-key': async (b) => { try { await navigator.clipboard.writeText(ui.shown.key); b.textContent = t('sec.copied'); } catch { const c = body.querySelector('.ai-appkey'); if (c) { const r = document.createRange(); r.selectNodeContents(c); const s = getSelection(); s.removeAllRanges(); s.addRange(r); } } },
    'key-done': () => { ui.shown = null; render(); },
    'proposal-open': (b) => openProposal({ api, esc, id: b.dataset.id, onDone: load }),
  };

  body.addEventListener('click', (e) => { const b = e.target.closest('[data-mcp]'); if (b && ACTIONS[b.dataset.mcp]) ACTIONS[b.dataset.mcp](b); });
  body.addEventListener('change', (e) => {
    if (e.target.id === 'mcpOn') run('switch', () => call('/api/mcp/enabled', 'PUT', { enabled: e.target.checked })).then(() => { if (state && state.enabled !== e.target.checked) render(); });
  });
  dlg.addEventListener('close', () => { ui = fresh(); });
  dlg.addEventListener('click', (e) => { if (e.target.closest('[data-act=close]')) dlg.close(); });

  return {
    open() {
      ui = fresh(); state = null; render();
      showDialog(dlg, { width: 640, resizable: true });
      load();
    },
  };
}


/** Das Blatt eines Vorschlags: wer fragt, was, auf welchem Host, der Grund (als Text des Agenten gekennzeichnet), dieselbe Warnung, dasselbe Haekchen oder derselbe Name wie im Aktionsblatt; Erlauben oder Ablehnen. */
function createSheet(api, esc) {
  for (const [attr, href] of [['data-ai-css', '/ai.css'], ['data-mcp-css', '/mcp.css']]) {
    if (!document.querySelector(`link[${attr}]`)) { const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = href; l.setAttribute(attr, '1'); document.head.append(l); }
  }
  const dlg = document.createElement('dialog');
  dlg.id = 'mcpPropDlg'; dlg.className = 'sec-dlg ai-dlg' + (document.querySelector('link[href="mobile.css"]') ? ' m3sheet' : '');
  dlg.innerHTML = `<h2>${esc(t('mcp.prop.sheetTitle'))}</h2><div id="mcpPropBody"></div><p class="msg" id="mcpPropMsg" role="alert" hidden></p>
    <div class="row"><button class="primary" id="mcpPropAllow" type="button" hidden>${esc(t('mcp.prop.allow'))}</button><button class="ghost" id="mcpPropDeny" type="button" hidden>${esc(t('mcp.prop.deny'))}</button><button class="ghost close" data-act="close" type="button">${esc(t('common.close'))}</button></div>`;
  document.body.append(dlg);
  const q = (s) => dlg.querySelector(s);
  let detail = null, current = null, onDoneCb = null, token = 0;
  const msg = (text) => { const m = q('#mcpPropMsg'); m.textContent = text || ''; m.hidden = !text; };
  const input = () => ({ checked: !!q('#hostActAck')?.checked, typed: q('#hostActTyped')?.value || '' });
  const refreshButtons = () => {
    const s = proposalSheet(detail, input());
    q('#mcpPropAllow').hidden = !s.open; q('#mcpPropDeny').hidden = !s.open;
    q('#mcpPropAllow').disabled = !s.open || !s.ready;
  };

  function draw() {
    const p = detail.proposal, s = proposalSheet(detail, input());
    const age = t('mcp.prop.age', { at: fmtDate(p.createdAt) });
    const who = `<p class="hint">${esc(t('mcp.prop.from', { client: p.client }))} · ${esc(age)}</p>`
      + (p.reason ? `<div class="mcp-reason"><span class="hint">${esc(t('mcp.prop.reason'))}</span><q>${esc(p.reason)}</q></div>` : '');
    let main;
    if (s.open) main = confirmHtml(proposalConf(detail), esc);
    else if (s.problem) main = `<p class="msg" role="alert">${esc(errText(s.problem))}</p>`;
    else main = `<p class="hint">${esc(stateText(p.state))}${p.resultCode && p.resultCode !== 'ok' ? ' (' + esc(p.resultCode) + ')' : ''}</p>`;
    q('#mcpPropBody').innerHTML = who + main;
    refreshButtons();
  }

  async function load(id) {
    const my = ++token;
    q('#mcpPropBody').innerHTML = `<p class="hint">${esc(t('common.loading'))}</p>`;
    q('#mcpPropAllow').hidden = true; q('#mcpPropDeny').hidden = true; msg('');
    try { const d = await api('/api/mcp/proposals/' + id); if (my !== token) return; detail = d; draw(); }
    catch (e) { if (my === token) q('#mcpPropBody').innerHTML = `<p class="msg" role="alert">${esc(e.code ? errText(e.code) : e.message)}</p>`; }
  }

  dlg.addEventListener('input', refreshButtons);
  dlg.addEventListener('change', refreshButtons);
  q('#mcpPropAllow').addEventListener('click', async (e) => {
    const btn = e.currentTarget, s = proposalSheet(detail, input());
    if (!s.ready) return;
    btn.disabled = true; msg('');
    try {
      await api(`/api/mcp/proposals/${current}/approve`, { method: 'POST', body: { ...s.answer, ...(q('#hostActFull')?.checked ? { full: true } : {}) } });
      if (onDoneCb) onDoneCb();
      dlg.close();
    } catch (err) {
      msg(err.code ? errText(err.code) : err.message);
      if (err.code === 'typed_mismatch' || err.code === 'confirm_required') btn.disabled = false; else { if (onDoneCb) onDoneCb(); await load(current); }
    }
  });
  q('#mcpPropDeny').addEventListener('click', async () => {
    try { await api(`/api/mcp/proposals/${current}/deny`, { method: 'POST' }); if (onDoneCb) onDoneCb(); dlg.close(); }
    catch (err) { msg(err.code ? errText(err.code) : err.message); }
  });
  dlg.addEventListener('click', (e) => { if (e.target.closest('[data-act=close]')) dlg.close(); });

  return { open(id, onDone) { current = id; onDoneCb = onDone; detail = null; showDialog(dlg, { width: 560, resizable: true }); load(id); } };
}
