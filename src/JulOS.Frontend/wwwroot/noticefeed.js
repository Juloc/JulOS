/* =====================================================================
 * Die Meldungen des Servers in der Glocke (docs/SHELL-UMBAU.md Punkt 17): Hosts (Sicherheitsupdates, Platte, Dienste, Agent offline, Neustart) und
 * Sicherheit (Passkey dazu oder weg). Sie kommen aus alert_log (GET /api/notices) und stehen deshalb auf jedem Geraet und nach dem Neuladen;
 * gesehen und erledigt merkt der Server. Gefragt wird beim Start, wenn der Tab wieder sichtbar wird, alle 60 s solange er sichtbar ist,
 * und sofort, wenn eine Push-Nachricht ankommt (der Service Worker sagt es der Seite).
 * Die Texte sind dieselben wie in der Push-Nachricht (sw-push.js, geprueft in tests/frontend/noticefeed.test.mjs) und in der Liste der Einstellungen.
 * Nichts davon schreibt oder schickt eine KI.
 * ===================================================================== */
import { t, tk, fmtTime, fmtDay } from './i18n.js';
import { bellEntry, canDecide } from './approvals-logic.js';

export const RULE_TEXT = { security: tk('alerts.r.security'), disk: tk('alerts.r.disk'), service: tk('alerts.r.service'), offline: tk('alerts.r.offline'), reboot: tk('alerts.r.reboot'),
  passkey_added: tk('alerts.r.passkey_added'), passkey_removed: tk('alerts.r.passkey_removed'), test: tk('alerts.r.test') };
export const OK_TEXT = { offline: tk('alerts.ok.offline'), disk: tk('alerts.ok.disk'), service: tk('alerts.ok.service') };
/** Der Text einer Meldung ("Platte fast voll", "Agent wieder online", "Neuer Passkey eingerichtet") */
export const eventText = (row) => t((row.kind === 'ok' && OK_TEXT[row.rule]) || RULE_TEXT[row.rule] || RULE_TEXT.test);

/** Der Schalter in den Push-Einstellungen, der eine Art stumm schaltet: die Regel, bei "wieder in Ordnung" die Rueckmeldung; null: nicht stumm zu schalten (Sicherheit) */
const MUTE_KEY = { alert: { security: 'security', disk: 'disk', service: 'service', offline: 'offline', reboot: 'reboot' }, ok: { offline: 'recoverOffline', disk: 'recoverDisk', service: 'recoverService' } };
export const muteKey = (row) => (MUTE_KEY[row.kind === 'ok' ? 'ok' : 'alert'][row.rule] || null);

/**
 * Ein Eintrag der Glocke aus einer Zeile des Servers. Titel und Text wie in der Push-Nachricht: der Name (Host oder Passkey) und die Art.
 * o: { open(row) | null, openLabel }
 */
export function toEntry(row, o = {}) {
  const detail = row.detail && row.rule !== 'security' ? ` · ${row.detail}` : '';
  return {
    id: 'r' + row.id, remote: row.id, group: row.group === 'security' ? 'security' : 'hosts', rule: row.rule, kind: row.kind,
    title: String(row.host || ''), text: eventText(row) + detail, at: Date.parse(row.at) || 0, read: !!row.seen, error: false,
    action: o.open && row.hostId ? { label: o.openLabel || '', run: () => o.open(row) } : null,
  };
}

/** Laesst sich die Art eines Eintrags stumm schalten? Meldungen der Hosts (der Schalter beim Server) und Verbindungsereignisse (je Geraet); Sicherheit nie. */
export const canMute = (e) => !!e && (e.group === 'connections' || (!!e.remote && e.group === 'hosts' && !!muteKey(e)));

/** Zeit eines Eintrags: heute nur die Uhrzeit, sonst Tag und Uhrzeit (Meldungen des Servers koennen Tage alt sein) */
export function noticeTime(at, now = new Date()) {
  const d = new Date(at);
  return d.toDateString() === now.toDateString() ? fmtTime(d) : `${fmtDay(d, { day: '2-digit', month: '2-digit' })} ${fmtTime(d)}`;
}

/**
 * Die Verbindung zum Server. deps: { api(path, opts), notices (notices.js), open(row), openLabel }.
 * Gibt { start, stop, load, seen, done, doneAll } zurueck; Fehler beim Laden bleiben still (die Glocke zeigt dann, was sie hat).
 */
export function createFeed({ api, notices, open, openLabel = '', openAsk = null }) {
  let timer = 0, running = false;
  let hostRows = [], asks = [];       // the last good answers: when one source fails the other keeps its rows
  const onVisible = () => { if (!document.hidden) load(); };
  const onWorker = (e) => { if (e.data && e.data.julos === 'notices') load(); };
  async function load() {
    if (!running) return;
    let changed = false;
    try {
      const r = await api('/api/notices');
      hostRows = ((r && r.items) || []).map((row) => toEntry(row, { open, openLabel })); changed = true;
    } catch { /* bleibt, wie es ist */ }
    // Requests of AI agents that wait for a decision (docs/TOOL-STATEMENTS.md): a row each, "Review" opens the sheet; a decided one is gone at the next load
    try {
      const r = await api('/api/mcp/approvals');
      const texts = { line: (title, app) => t('ap.bell.line', { title, app }), review: t('ap.bell.review') };
      asks = ((r && r.open) || []).filter(canDecide).map((a) => bellEntry(a, texts, openAsk)); changed = true;
    } catch { /* the page of the requests shows the reason; the bell keeps what it has */ }
    if (changed) notices.setRemote([...asks, ...hostRows]);
  }
  return {
    start() {
      if (running) return; running = true; load();
      timer = setInterval(() => { if (!document.hidden) load(); }, 60000);
      document.addEventListener('visibilitychange', onVisible);
      if ('serviceWorker' in navigator) navigator.serviceWorker.addEventListener('message', onWorker);
    },
    stop() {
      running = false; clearInterval(timer);
      document.removeEventListener('visibilitychange', onVisible);
      if ('serviceWorker' in navigator) navigator.serviceWorker.removeEventListener('message', onWorker);
    },
    load,
    /** Die Liste war offen: dem Server sagen, bis wohin alles gesehen ist */
    seen() { const top = notices.remoteTop(); if (top) api('/api/notices/seen', { method: 'POST', body: { upTo: top } }).catch(() => {}); },
    done(id) { return api(`/api/notices/${id}/done`, { method: 'POST' }).catch(() => load()); },
    doneAll(group = null) { return api('/api/notices/done-all', { method: 'POST', body: { group } }).catch(() => load()); },
  };
}

/** Eine Art stumm schalten: den Schalter in den Push-Einstellungen aus (dieselben wie im Dialog Push-Meldungen); gibt die vorigen Einstellungen fuer "Rueckgaengig" zurueck */
export async function muteRule(api, row) {
  const key = muteKey(row); if (!key) return null;
  const st = await api('/api/push');
  const before = st.settings;
  await api('/api/push/settings', { method: 'PUT', body: { ...before, [key]: false } });
  return before;
}

/* Verbindungsereignisse (Abriss, Neuverbinden ...) in der Glocke: je Geraet abschaltbar ("Diese Art stummschalten" an einem solchen Eintrag,
 * wieder einschalten im Dialog Push-Meldungen). Sie bleiben nur in der Seite (Datenschutzregel aus Punkt 7), darum auch der Schalter nur hier. */
const CONN_KEY = 'pd.nc.connections';
export function connEventsOn() { try { return localStorage.getItem(CONN_KEY) !== 'off'; } catch { return true; } }
export function setConnEvents(on) { try { if (on) localStorage.removeItem(CONN_KEY); else localStorage.setItem(CONN_KEY, 'off'); } catch { /* egal */ } }
