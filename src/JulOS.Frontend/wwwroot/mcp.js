/* =====================================================================
 * Einstellungen, Zugang fuer KI-Agenten (docs/MCP.md, Stufe 1: nur Lesen): der Schalter (aus ist der Anfang), die Zugaenge "ueber die KI-App" (welche Hosts mit welcher Stufe) und die letzten Aufrufe.
 * Die Zugaenge entstehen von selbst: der erste Aufruf eines neuen KI-Clients der KI-App legt seinen Zugang an, mit Stufe "kein Zugriff" auf jedem Host, bis der Besitzer sie hebt. Eigene Schluessel,
 * Enddaten und das Anlegen von Hand gibt es seit Teil A6 nicht mehr (die Agenten gehen zur KI-App). Der Dialog #mcpDlg wird beim ersten Oeffnen angelegt (ai.css liefert die Bausteine), gilt fuer
 * Handy (Sheet) und Desktop (Fenster) gleich. Der obere Teil ist reines JavaScript (tests/frontend/mcp.test.mjs). Alles Geschriebene prueft und speichert der Server und verlangt dafuer die Freigabe
 * mit dem zweiten Faktor (api kommt aus shell.js mit Wiederholung). Es gibt nur die Stufen "kein Zugriff" und "lesen"; weitere Stufen kommen mit spaeteren Teilen des Plans und sind hier nicht waehlbar.
 * ===================================================================== */
import { t, tk, fmtDate } from './i18n.js';
import { showDialog, askWindow } from './desktop-window.js';

// ---------------------------------------------------------------- reine Hilfen

/** Die einzigen Stufen, die Stufe 1 anbietet. */
export const LEVELS = ['none', 'read'];
const LEVEL_LABEL = { none: tk('mcp.level.none'), read: tk('mcp.level.read') };
const levelText = (l) => (LEVEL_LABEL[l] ? t(LEVEL_LABEL[l]) : l);       // eine spaetere Stufe, die ein neuerer Server schon kennt, wird unveraendert gezeigt

/** Aus den Zeilen des Formulars ([{ host, level }]) die Liste fuer den Server: "kein Zugriff" faellt weg, unbekannte Stufen werden nicht geschickt. */
export function buildHosts(rows) {
  return (rows || []).filter((r) => r && r.host && r.level === 'read').map((r) => ({ host: r.host, level: 'read' }));
}

/** Der Zustand eines Zugangs als Schluessel des Textes und Ton fuer die Anzeige, null wenn alles gut ist. */
export const clientChip = (c) => (!c.active ? { key: tk('mcp.blocked'), tone: 'warn' } : null);

// ---------------------------------------------------------------- Markup

function msgLine(k, ui, esc) { const m = ui.msg[k]; return m ? `<p class="msg${m.ok ? ' ok' : ''}" role="${m.ok ? 'status' : 'alert'}">${esc(m.text)}</p>` : ''; }

function clientForm(c, state, ui, esc) {
  const f = ui.form;
  const rows = state.hosts.length
    ? state.hosts.map((h) => `<label class="mcp-host"><span>${esc(h.name)}</span><select data-host="${esc(h.id)}">${LEVELS.map((l) => `<option value="${l}"${(f.levels[h.id] || 'none') === l ? ' selected' : ''}>${esc(levelText(l))}</option>`).join('')}</select></label>`).join('')
    : `<p class="hint">${esc(t('mcp.noHosts'))}</p>`;
  return `<div class="ai-form" data-form="${c.id}"><div class="ai-app-head"><b>${esc(c.name)}</b></div>
    <fieldset class="ai-allowed"><legend>${esc(t('mcp.hosts'))}</legend>${rows}</fieldset><p class="hint">${esc(t('mcp.hostsHelp'))}</p>
    <div class="dlg-btns"><button type="button" class="primary" data-mcp="client-save">${esc(t('common.save'))}</button><button type="button" class="ghost" data-mcp="form-cancel">${esc(t('common.cancel'))}</button></div>${msgLine('form', ui, esc)}</div>`;
}

function clientCard(c, state, ui, esc) {
  if (ui.editing === c.id) return `<div class="ai-app">${clientForm(c, state, ui, esc)}</div>`;
  const chip = clientChip(c);
  const hosts = c.hosts.length ? c.hosts.map((h) => `${esc(h.name)} (${esc(levelText(h.level))})`).join(', ') : esc(t('mcp.noHostsLine'));
  return `<div class="ai-app${c.active ? '' : ' off'}" data-client="${c.id}"><div class="ai-app-head"><b>${esc(c.name)}</b>${chip ? `<span class="ai-chip ai-${chip.tone}">${esc(t(chip.key))}</span>` : ''}</div>
    <p class="hint">${esc(t('mcp.hostsLine'))} ${hosts}</p>
    <p class="hint">${c.lastUsedAt ? esc(t('mcp.lastUsed', { at: fmtDate(c.lastUsedAt) })) : esc(t('mcp.neverUsed'))}</p>
    <div class="dlg-btns ai-actions"><button type="button" class="ghost" data-mcp="client-edit" data-id="${c.id}">${esc(t('mcp.edit'))}</button><button type="button" class="ghost" data-mcp="client-active" data-id="${c.id}" data-on="${c.active ? '0' : '1'}">${esc(c.active ? t('mcp.block') : t('mcp.unblock'))}</button><button type="button" class="ghost" data-mcp="client-delete" data-id="${c.id}">${esc(t('mcp.delete'))}</button></div>${msgLine('c-' + c.id, ui, esc)}</div>`;
}

/** Der ganze Dialog als Markup aus dem Stand des Servers (state) und der Oberflaeche (ui). */
export function mcpMarkup(state, ui, esc) {
  if (!state) return ui.error ? `<p class="msg" role="alert">${esc(ui.error)}</p>` : `<p class="hint">${esc(t('common.loading'))}</p>`;
  const sw = `<section class="sec-sec"><h3>${esc(t('mcp.title'))}</h3><p class="hint">${esc(t('mcp.help'))}</p>
    <label class="sec-check"><span><input id="mcpOn" type="checkbox"${state.enabled ? ' checked' : ''}> ${esc(t('mcp.switch'))}</span></label>
    <p class="${state.enabled ? 'hint' : 'sec-warn'}" role="status">${esc(state.enabled ? t('mcp.on') : t('mcp.off'))}</p>${msgLine('switch', ui, esc)}</section>`;
  const clients = `<section class="sec-sec"><h3>${esc(t('mcp.clients'))}</h3><p class="hint">${esc(t('mcp.clientsHelp', { n: state.ratePerMinute }))}</p>
    ${state.clients.length ? state.clients.map((c) => clientCard(c, state, ui, esc)).join('') : `<p class="hint">${esc(t('mcp.none'))}</p>`}
    ${msgLine('clients', ui, esc)}</section>`;
  const calls = `<section class="sec-sec"><h3>${esc(t('mcp.calls'))}</h3>${ui.calls.length
    ? `<table class="ai-usage"><thead><tr><th>${esc(t('mcp.calls.time'))}</th><th>${esc(t('mcp.calls.client'))}</th><th>${esc(t('mcp.calls.tool'))}</th><th>${esc(t('mcp.calls.host'))}</th><th>${esc(t('mcp.calls.result'))}</th></tr></thead><tbody>${ui.calls.map((c) => `<tr><td>${esc(fmtDate(c.at))}</td><td>${esc(c.client)}</td><td>${esc(c.tool)}</td><td>${esc(c.host || '')}</td><td>${esc(c.result)}</td></tr>`).join('')}</tbody></table>`
    : `<p class="hint">${esc(t('mcp.calls.none'))}</p>`}<p class="hint">${esc(t('mcp.calls.privacy'))}</p></section>`;
  return sw + clients + calls;
}

// ---------------------------------------------------------------- Dialog

let opened = null;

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
  const fresh = () => ({ msg: {}, calls: [], editing: null, form: null, error: '' });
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
    } catch (e) { ui.error = errText(e); }
    render();
  }
  const run = async (k, fn) => { try { await fn(); ui.msg = {}; await load(); } catch (e) { say(k, errText(e)); } };
  const call = (path, method, bodyObj) => api(path, { method, body: bodyObj });

  const formFrom = (c) => ({ levels: c ? Object.fromEntries(c.hosts.map((h) => [h.host, h.level])) : {} });
  const readForm = () => ({ hosts: buildHosts([...body.querySelectorAll('select[data-host]')].map((s) => ({ host: s.dataset.host, level: s.value }))) });

  const ACTIONS = {
    'client-edit': (b) => { ui.editing = b.dataset.id; ui.form = formFrom(state.clients.find((c) => c.id === b.dataset.id)); ui.msg = {}; render(); },
    'form-cancel': () => { ui.editing = null; ui.form = null; render(); },
    'client-save': async () => {
      const f = readForm();
      ui.form = { levels: Object.fromEntries(f.hosts.map((h) => [h.host, h.level])) };
      try { await call('/api/mcp/clients/' + ui.editing, 'PUT', f); ui.editing = null; ui.form = null; ui.msg = {}; await load(); }
      catch (e) { say('form', errText(e)); }
    },
    'client-active': (b) => run('c-' + b.dataset.id, () => call('/api/mcp/clients/' + b.dataset.id + '/active', 'PUT', { active: b.dataset.on === '1' })),
    'client-delete': async (b) => { if (await askWindow({ title: t('mcp.delete'), text: t('mcp.deleteAsk'), yes: t('mcp.delete'), no: t('common.cancel'), danger: true })) return run('clients', () => call('/api/mcp/clients/' + b.dataset.id, 'DELETE')); },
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
