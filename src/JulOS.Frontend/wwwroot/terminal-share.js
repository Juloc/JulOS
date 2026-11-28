/* =====================================================================
 * Ein Terminal mit einem KI-Agenten teilen (docs/MCP-TERMINAL.md): Auswahl des Zugangs und der Zeit, Marke und Knopf "Teilen beenden".
 * Der obere Teil ist reines JavaScript (tests/frontend/terminal-share.test.mjs). Der Server prueft alles noch einmal (eigener, aktiver Zugang mit "lesen" auf dem Host,
 * offenes Terminal, hoechstens vier geteilte) und verlangt fuer das Teilen immer den zweiten Faktor; api kommt aus shell.js mit der Wiederholung nach der Freigabe.
 * Ob geteilt ist, sagt allein der Server ueber die Leitung des Terminals (Nachricht 5): die Kachel zeigt die Marke, solange er "an" meldet.
 * ===================================================================== */
import { t, tk, fmtDate } from './i18n.js';
import { showDialog } from './desktop-window.js';

// ---------------------------------------------------------------- reine Hilfen

/** Die Zeiten zur Wahl in Minuten; eine Stunde ist vorgewaehlt, acht Stunden sind das Hoechste (der Server prueft dasselbe). */
export const DURATIONS = [15, 30, 60, 120, 240, 480];
export const DEFAULT_MINUTES = 60;

/** Zugaenge, die dieses Terminal bekommen koennen: aktiv, nicht abgelaufen, mit "lesen" auf dem Host der Verbindung. */
export function eligibleClients(state, hostId) {
  if (!state || !Array.isArray(state.clients) || !hostId) return [];
  return state.clients.filter((c) => c && c.active && !c.expired && (c.hosts || []).some((h) => h.host === hostId && h.level === 'read'));
}

/** Nachricht 5 des Servers -> Zustand der Kachel ({ id, client, until }) oder null (nicht oder nicht mehr geteilt). */
export function shareState(info) {
  if (!info || info.on !== 1 || typeof info.id !== 'string' || !info.id) return null;
  return { id: info.id, client: String(info.client || ''), until: typeof info.until === 'string' ? info.until : null };
}

/** Beschriftung einer Zeit: "15 Minuten", "1 Stunde", "8 Stunden". */
export function durationLabel(min) {
  if (min < 60) return t('term.share.minutes', { n: min });
  return min === 60 ? t('term.share.hour') : t('term.share.hours', { n: min / 60 });
}

const REASONS = {
  owner: tk('term.share.reason.owner'), closed: tk('term.share.reason.closed'), 'sign-out': tk('term.share.reason.signOut'), blocked: tk('term.share.reason.blocked'),
  deleted: tk('term.share.reason.deleted'), no_access: tk('term.share.reason.noAccess'), 'mcp-off': tk('term.share.reason.off'), timeout: tk('term.share.reason.timeout'),
};
/** Warum das Teilen endete, als Text (unbekannte Gruende des Servers: nur "beendet"). */
export const reasonText = (reason) => (REASONS[reason] ? t(REASONS[reason]) : '');

/** Text der Marke: "Claude Code liest mit und tippt · bis 15:30". */
export function badgeText(share, time = (iso) => fmtDate(iso, { timeStyle: 'short' })) {
  if (!share) return '';
  const head = t('term.share.badge', { client: share.client });
  return share.until ? `${head} · ${t('term.share.until', { time: time(share.until) })}` : head;
}

// ---------------------------------------------------------------- Dialog

const esc = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));

/**
 * Fragt nach Zugang und Zeit und teilt das Terminal. conn: die Verbindung (id, hostId), sid: die Kennung der Sitzung im Browser (Slot des Servers).
 * Gibt die Antwort des Servers ({ id, client, until }) zurueck oder null bei Abbruch.
 */
export function openShareDialog({ api, conn, sid }) {
  const dlg = document.createElement('dialog');
  dlg.className = 'sec-dlg ai-dlg term-share-dlg' + (document.querySelector('link[href="mobile.css"]') ? ' m3sheet' : '');
  dlg.innerHTML = `<h2>${esc(t('term.share.title'))}</h2><div class="tsh-body"><p class="hint">${esc(t('common.loading'))}</p></div>`;
  document.body.append(dlg);
  const body = dlg.querySelector('.tsh-body');
  let done = null;
  const result = new Promise((resolve) => { done = resolve; });
  const finish = (value) => { const d = done; done = null; if (dlg.open) dlg.close(); dlg.remove(); if (d) d(value); };
  dlg.addEventListener('close', () => finish(null));
  const closeRow = `<div class="dlg-btns"><button type="button" class="ghost" data-tsh="cancel">${esc(t('common.close'))}</button></div>`;

  const render = (state) => {
    if (!state.enabled) { body.innerHTML = `<p class="sec-warn">${esc(t('term.share.off'))}</p>${closeRow}`; return; }
    const list = eligibleClients(state, conn.hostId);
    if (!list.length) { body.innerHTML = `<p class="hint">${esc(t('term.share.none'))}</p>${closeRow}`; return; }
    body.innerHTML = `<label>${esc(t('term.share.client'))}<select id="tshClient">${list.map((c) => `<option value="${esc(c.id)}">${esc(c.name)}</option>`).join('')}</select></label>
      <label>${esc(t('term.share.duration'))}<select id="tshMinutes">${DURATIONS.map((m) => `<option value="${m}"${m === DEFAULT_MINUTES ? ' selected' : ''}>${esc(durationLabel(m))}</option>`).join('')}</select></label>
      <p class="sec-warn">${esc(t('term.share.warn'))}</p>
      <div class="dlg-btns"><button type="button" class="primary" data-tsh="share">${esc(t('term.share.confirm'))}</button><button type="button" class="ghost" data-tsh="cancel">${esc(t('common.cancel'))}</button></div>
      <p class="msg" role="alert" hidden></p>`;
  };

  body.addEventListener('click', async (e) => {
    const b = e.target.closest('[data-tsh]');
    if (!b) return;
    if (b.dataset.tsh === 'cancel') { finish(null); return; }
    const msg = body.querySelector('.msg');
    b.disabled = true; msg.hidden = true;
    try {
      const r = await api('/api/mcp/terminals', { method: 'POST', body: { connection: conn.id, sid, client: body.querySelector('#tshClient').value, minutes: Number(body.querySelector('#tshMinutes').value) } });
      finish(r);
    } catch (err) { msg.textContent = (err && err.message) || ''; msg.hidden = false; b.disabled = false; }
  });

  showDialog(dlg, { width: 480, disposable: true });
  api('/api/mcp').then(render, (err) => { body.innerHTML = `<p class="msg" role="alert">${esc((err && err.message) || '')}</p>${closeRow}`; });
  return result;
}

/** Beendet das Teilen. Der Server antwortet immer 204; die Marke verschwindet, sobald er es ueber die Leitung meldet. */
export const endShare = (api, share) => api('/api/mcp/terminals/' + encodeURIComponent(share.id), { method: 'DELETE' });
