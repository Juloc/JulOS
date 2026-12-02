/* =====================================================================
 * Einstellungen, KI (docs/AI-GATEWAY.md): die KI lebt seit Teil A6 in der KI-App (ai). Hier steht nur noch ein Hinweis darauf, das Verbinden von JulOS mit der KI-App (Adresse, Verbinden, Trennen)
 * und die Schluessel der verbundenen Apps (ansehen, Rechte aendern, sperren, entfernen). Der Dialog #aiDlg wird beim ersten Oeffnen angelegt (und ai.css geladen), gilt fuer Handy (Sheet) und
 * Desktop (Fenster) gleich. Der obere Teil ist reines JavaScript (tests/frontend/ai.test.mjs). Alles Geschriebene prueft und speichert der Server und verlangt dafuer die Freigabe mit dem zweiten
 * Faktor (api kommt aus shell.js mit Wiederholung); hier steht nur Anzeige und Eingabe. Ein Schluessel einer App wird nirgends gezeigt: er entsteht beim Verbinden der App und geht nur an sie.
 * ===================================================================== */
import { t, tk, fmtDate } from './i18n.js';
import { showDialog, askWindow } from './desktop-window.js';

// ---------------------------------------------------------------- reine Hilfen

/** Die Rechte eines App-Schluessels; "ai" gibt es nicht mehr (die KI einer App laeuft ueber die KI-App). */
export const SCOPES = ['signin', 'notify', 'bindings', 'tools'];
const SCOPE_NAMES = { signin: tk('ai.scope.signin'), notify: tk('ai.scope.notify'), bindings: tk('ai.scope.bindings'), tools: tk('ai.scope.tools') };
/** Rechte, die schon eine Wirkung haben; die anderen lassen sich nur speichern. */
export const SCOPES_ACTIVE = ['signin', 'tools', 'notify'];

/** Die Rechte aus den Haken des Formulars, in fester Reihenfolge; leer ist erlaubt (eine App nur zum Trennen). */
export const pickScopes = (checked) => SCOPES.filter((s) => checked.includes(s));

// ---------------------------------------------------------------- Markup

const msgLine = (k, ui, esc) => { const m = ui.msg[k]; return m ? `<p class="msg${m.ok ? ' ok' : ''}" role="${m.ok ? 'status' : 'alert'}">${esc(m.text)}</p>` : ''; };

function scopeForm(a, ui, esc) {
  const picked = ui.form ? ui.form.scopes : a.scopes;
  return `<div class="ai-form" data-form="${a.id}"><fieldset class="ai-scopes"><legend>${esc(t('ai.scopes'))}</legend>${SCOPES.map((id) => `<label class="sec-check"><span><input type="checkbox" data-scope="${id}"${picked.includes(id) ? ' checked' : ''}> ${esc(t(SCOPE_NAMES[id]))}${SCOPES_ACTIVE.includes(id) ? '' : ` <span class="hint">(${esc(t('ai.scope.later'))})</span>`}</span></label>`).join('')}</fieldset>
    <p class="hint">${esc(t('ai.scopes.help'))}</p>
    <div class="dlg-btns"><button type="button" class="primary" data-ai="app-save">${esc(t('common.save'))}</button><button type="button" class="ghost" data-ai="form-cancel">${esc(t('common.cancel'))}</button></div>${msgLine('form', ui, esc)}</div>`;
}

function appCard(a, ui, esc) {
  if (ui.editing === a.id) return `<div class="ai-app"><div class="ai-app-head"><b>${esc(a.name)}</b></div>${scopeForm(a, ui, esc)}</div>`;
  const where = a.origin ? ` · ${esc(a.origin)}` : '';
  return `<div class="ai-app${a.active ? '' : ' off'}" data-app="${a.id}"><div class="ai-app-head"><b>${esc(a.name)}</b>${a.active ? '' : `<span class="ai-chip ai-warn">${esc(t('ai.app.blocked'))}</span>`}${a.inAiApp ? `<span class="ai-chip">${esc(t('ai.app.inAiApp'))}</span>` : ''}<span class="hint mono">…${esc(a.keyHint)}</span></div>
    <p class="hint">${esc(t('ai.scopes.line', { scopes: a.scopes.length ? a.scopes.map((id) => t(SCOPE_NAMES[id] || id)).join(', ') : t('ai.scopes.none') }))}${where}${a.lastUsedAt ? ' · ' + esc(t('ai.app.lastUsed', { at: fmtDate(a.lastUsedAt) })) : ''}</p>
    <div class="dlg-btns ai-actions"><button type="button" class="ghost" data-ai="app-edit" data-id="${a.id}">${esc(t('ai.app.edit'))}</button><button type="button" class="ghost" data-ai="app-active" data-id="${a.id}" data-on="${a.active ? '0' : '1'}">${esc(a.active ? t('ai.app.block') : t('ai.app.unblock'))}</button><button type="button" class="ghost" data-ai="app-delete" data-id="${a.id}">${esc(t('ai.app.delete'))}</button></div>${msgLine('a-' + a.id, ui, esc)}</div>`;
}

/** Der ganze Dialog als Markup aus dem Stand des Servers (state: { apps }) und der Oberflaeche (ui). */
export function aiMarkup(state, ui, esc) {
  if (!state) return ui.error ? `<p class="msg" role="alert">${esc(ui.error)}</p>` : `<p class="hint">${esc(t('common.loading'))}</p>`;
  const l = ui.link;
  const open = l && l.linked && l.base ? ` <a href="${esc(l.base)}" target="_blank" rel="noopener noreferrer">${esc(t('ai.open'))}</a>` : '';
  const intro = `<section class="sec-sec"><h3>${esc(t('ai.title'))}</h3><p class="hint">${esc(t('ai.help'))}${open}</p></section>`;
  const apps = `<section class="sec-sec"><h3>${esc(t('ai.apps'))}</h3><p class="hint">${esc(t('ai.appsHelp'))}</p>
    ${state.apps.length ? state.apps.map((a) => appCard(a, ui, esc)).join('') : `<p class="hint">${esc(t('ai.apps.none'))}</p>`}${msgLine('apps', ui, esc)}</section>`;
  return intro + linkSection(ui, esc) + apps;
}

/** JulOS mit der KI-App verbinden (A4): die Adresse der KI-App, der Haken fuers lokale Netz, Verbinden / Trennen. Der Schluessel der KI-App kommt nie hierher, nur der Stand. */
function linkSection(ui, esc) {
  const l = ui.link;
  if (!l) return '';
  const when = l.linkedAt ? new Date(l.linkedAt).toLocaleString() : '';
  const form = `<label>${esc(t('ai.link.url'))}<input id="aiLinkUrl" type="text" autocomplete="off" placeholder="https://ki.example.com" value="${esc(l.base || '')}"></label>
    <label>${esc(t('ai.link.inner'))}<input id="aiLinkInner" type="text" autocomplete="off" placeholder="http://ai:8080" value="${esc(l.inner || '')}"></label>
    <label class="sec-check"><span><input id="aiLinkPrivate" type="checkbox"${l.private ? ' checked' : ''}> ${esc(t('ai.link.private'))}</span></label><p class="hint">${esc(t('ai.link.privateHelp'))}</p>`;
  return `<section class="sec-sec"><h3>${esc(t('ai.link.title'))}</h3><p class="hint">${esc(t('ai.link.help'))}</p>
    ${l.linked ? `<p class="hint" role="status">${esc(t('ai.link.linked', { base: l.base, when }))}</p>` : `<p class="sec-warn" role="status">${esc(t('ai.link.none'))}</p>`}
    ${l.pending ? `<p class="sec-warn" role="status">${esc(t('ai.link.pending', { n: l.pending }))}</p>` : ''}
    ${form}<div class="dlg-btns"><button type="button" class="primary" data-ai="link-start">${esc(l.linked ? t('ai.link.again') : t('ai.link.start'))}</button>${l.linked ? `<button type="button" class="ghost" data-ai="link-cut">${esc(t('ai.link.cut'))}</button>` : ''}</div>${msgLine('link', ui, esc)}</section>`;
}

// ---------------------------------------------------------------- Dialog

let opened = null;

/** Oeffnet den Dialog (legt ihn beim ersten Mal an). api: die Funktion mit Freigabe-Wiederholung, esc: Maskierung (beide von shell.js ueber desktop.js und mobile.js). */
export function openAi({ api, esc }) {
  if (!opened) opened = createDialog(api, esc);
  opened.open();
}

function createDialog(api, esc) {
  if (!document.querySelector('link[data-ai-css]')) {
    const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = '/ai.css'; l.dataset.aiCss = '1'; document.head.append(l);
  }
  const dlg = document.createElement('dialog');
  dlg.id = 'aiDlg'; dlg.className = 'sec-dlg ai-dlg' + (document.querySelector('link[href="mobile.css"]') ? ' m3sheet' : '');       // am Handy als Sheet wie die anderen Dialoge
  dlg.innerHTML = `<h2>${esc(t('ai.title'))}</h2><div id="aiBody"></div><div class="row"><button class="ghost close" data-act="close" type="button">${esc(t('common.close'))}</button></div>`;
  document.body.append(dlg);
  const body = dlg.querySelector('#aiBody');
  let state = null;
  const fresh = () => ({ msg: {}, editing: null, form: null, link: null, error: '' });
  let ui = fresh();

  const errText = (e) => (e && e.message) || '';       // der Text des Servers kommt schon in der Sprache der Oberflaeche (serverMsg)
  const say = (k, text, ok = false) => { ui.msg[k] = text ? { text, ok } : undefined; render(); };
  const render = () => {
    // Eingaben der offenen Felder merken, damit ein Neuzeichnen sie nicht loescht
    const keep = body.contains(document.activeElement) ? document.activeElement.id : '';
    body.innerHTML = aiMarkup(state, ui, esc);
    if (keep) { const el = body.querySelector('#' + CSS.escape(keep)); if (el) el.focus({ preventScroll: true }); }
  };

  async function load() {
    try {
      state = await api('/api/ai/apps');
      ui.error = '';
      ui.link = await api('/api/ai/link').catch(() => null);
    } catch (e) { ui.error = errText(e); }
    render();
  }

  const run = async (k, fn, okText) => {
    try { await fn(); ui.msg = {}; await load(); if (okText) say(k, okText, true); }
    catch (e) { say(k, errText(e)); }
  };
  const call = (path, method, bodyObj) => api(path, { method, body: bodyObj });

  const ACTIONS = {
    'link-start': async () => {
      const url = body.querySelector('#aiLinkUrl').value.trim(), inner = body.querySelector('#aiLinkInner').value.trim(), priv = body.querySelector('#aiLinkPrivate').checked;
      if (!url) return say('link', t('ai.link.err.url'));
      try { const r = await call('/api/ai/link/start', 'POST', { url, inner: inner || null, private: priv }); window.location.assign(r.location); }
      catch (e) { say('link', errText(e)); }
    },
    'link-cut': async () => {
      if (!await askWindow({ title: t('ai.link.cut'), text: t('ai.link.cutAsk'), yes: t('ai.link.cut'), no: t('common.cancel'), danger: true })) return;
      try { await call('/api/ai/link', 'DELETE'); ui.msg = {}; await load(); } catch (e) { say('link', errText(e)); }
    },
    'app-edit': (b) => { ui.editing = b.dataset.id; ui.form = { scopes: [...(state.apps.find((a) => a.id === b.dataset.id)?.scopes || [])] }; ui.msg = {}; render(); },
    'form-cancel': () => { ui.editing = null; ui.form = null; render(); },
    'app-save': async () => {
      const scopes = pickScopes([...body.querySelectorAll('[data-scope]')].filter((c) => c.checked).map((c) => c.dataset.scope));
      try { await call('/api/ai/apps/' + ui.editing, 'PUT', { scopes }); ui.editing = null; ui.form = null; ui.msg = {}; await load(); }
      catch (e) { say('form', errText(e)); }
    },
    'app-active': (b) => run('a-' + b.dataset.id, () => call('/api/ai/apps/' + b.dataset.id + '/active', 'PUT', { active: b.dataset.on === '1' })),
    'app-delete': async (b) => { if (await askWindow({ title: t('ai.app.delete'), text: t('ai.app.deleteAsk'), yes: t('ai.app.delete'), no: t('common.cancel'), danger: true })) return run('apps', () => call('/api/ai/apps/' + b.dataset.id, 'DELETE')); },
  };

  body.addEventListener('click', (e) => { const b = e.target.closest('[data-ai]'); if (b && ACTIONS[b.dataset.ai]) ACTIONS[b.dataset.ai](b); });
  dlg.addEventListener('click', (e) => { if (e.target.closest('[data-act=close]')) dlg.close(); });
  dlg.addEventListener('close', () => { ui = fresh(); });

  return {
    open() {
      ui = fresh(); state = null; render();
      showDialog(dlg, { width: 640, resizable: true });
      load();
    },
  };
}
