/* =====================================================================
 * Integrationen (docs/INTEGRATIONS.md): gemeinsame Daten und Texte fuer Desktop (desktop-integrations.js), Handy (mobile-integrations.js) und die Karte "Heimnetz".
 * Keine Oberflaeche hier, nur Abrufe, Gruppierung und Beschriftungen (getestet in tests/frontend/integrations.test.mjs). Der Server schickt feste Namen
 * (Zustaende, Kennzahlen, Fehlercodes), die Texte entstehen hier in der Sprache der Oberflaeche. Ohne Schalter am Server gibt es weder Fenster noch Karte.
 * ===================================================================== */
import { t, tk, tp, fmtNumber } from './i18n.js';
import { fmtBytes } from './modules.js';

/** Die Ampel eines Zustands: ok, warn, bad, idle (Aus, Pause und Unbekannt sind grau). */
export const LIGHTS = ['ok', 'warn', 'bad', 'idle'];
export const lightOf = (s) => (s && LIGHTS.includes(s.light) ? s.light : 'idle');

const STATES = { up: tk('integrations.stateUp'), degraded: tk('integrations.stateDegraded'), down: tk('integrations.stateDown'), unknown: tk('integrations.stateUnknown'), off: tk('integrations.stateOff'), paused: tk('integrations.statePaused') };
export const stateText = (s) => t(STATES[s && s.state] || STATES.unknown);

const ERRORS = {
  notAllowed: tk('integrations.errNotAllowed'), timeout: tk('integrations.errTimeout'), refused: tk('integrations.errRefused'), tooLarge: tk('integrations.errTooLarge'), status: tk('integrations.errStatus'),
  invalid: tk('integrations.errInvalid'), auth: tk('integrations.errAuth'), tlsChanged: tk('integrations.errTlsChanged'), tls: tk('integrations.errTls'), notConfigured: tk('integrations.errNotConfigured'),
  notHardened: tk('integrations.errNotHardened'), busy: tk('integrations.errBusy'),
};
/** Ein fester Fehlercode des Servers als Text (nie ein Text des Ziels); bei "status" mit der HTTP-Nummer. */
export const errorText = (code, httpStatus) => (code && ERRORS[code] ? t(ERRORS[code]) + (code === 'status' && httpStatus ? ` (${httpStatus})` : '') : code ? t(ERRORS.invalid) : '');

const METRICS = {
  running: tk('integrations.mRunning'), total: tk('integrations.mTotal'), unhealthy: tk('integrations.mUnhealthy'), restarting: tk('integrations.mRestarting'),
  crashed: tk('integrations.mCrashed'), cpus: tk('integrations.mCpus'), memTotal: tk('integrations.mMemTotal'),
};
export const metricLabel = (key) => (METRICS[key] ? t(METRICS[key]) : key);
export const metricNumber = (status, key) => {
  const m = ((status && status.metrics) || []).find((x) => x.key === key);
  return m && typeof m.number === 'number' ? m.number : null;
};

/** Eine Kennzahl als Text: Zahl plain oder als Bytes. */
export function fmtMetric(m) {
  if (!m || typeof m.number !== 'number') return '–';
  return m.format === 'bytes' ? fmtBytes(m.number) : fmtNumber(m.number, Number.isInteger(m.number) ? 0 : 1);
}

/** Die Zeile zu Docker auf der Kachel: "23 von 25 laufen · 1 ungesund · 1 startet neu". Aus oder pausiert: der Zustand. */
export function dockerSummary(status) {
  if (!status) return '';
  if (status.state === 'off' || status.state === 'paused') return stateText(status);
  if (status.error && !(status.metrics || []).length) return errorText(status.error, status.httpStatus);
  const running = metricNumber(status, 'running'), total = metricNumber(status, 'total');
  if (running === null || total === null) return stateText(status);
  const parts = [t('integrations.dockerRunning', { up: running, total })];
  const unhealthy = metricNumber(status, 'unhealthy'), restarting = metricNumber(status, 'restarting'), crashed = metricNumber(status, 'crashed');
  if (unhealthy) parts.push(tp('integrations.dockerUnhealthy', unhealthy));
  if (restarting) parts.push(tp('integrations.dockerRestarting', restarting));
  if (crashed) parts.push(tp('integrations.dockerCrashed', crashed));
  if (status.stale) parts.push(t('integrations.stale'));
  return parts.join(' · ');
}

/** Kurze Zahlen fuer die Kachel (zwei bis vier): [{label, value}]. */
export function tileFigures(status) {
  if (!status || status.state === 'off' || status.state === 'paused') return [];
  const out = [];
  for (const k of ['running', 'unhealthy', 'memTotal']) {
    const m = (status.metrics || []).find((x) => x.key === k);
    if (m && typeof m.number === 'number' && (k !== 'unhealthy' || m.number > 0)) out.push({ label: metricLabel(k), value: fmtMetric(m) });
  }
  return out;
}

const ITEM_STATES = { running: tk('integrations.cRunning'), exited: tk('integrations.cExited'), paused: tk('integrations.cPaused'), restarting: tk('integrations.cRestarting'), created: tk('integrations.cCreated'), dead: tk('integrations.cDead'), removing: tk('integrations.cRemoving') };
const HEALTH = { healthy: tk('integrations.hHealthy'), unhealthy: tk('integrations.hUnhealthy'), starting: tk('integrations.hStarting') };
export const itemStateText = (i) => {
  const base = t(ITEM_STATES[i.state] || ITEM_STATES.created);
  const h = i.fields && HEALTH[i.fields.health];
  const exit = i.state === 'exited' && i.fields && i.fields.exitCode && i.fields.exitCode !== '0' ? ' (' + i.fields.exitCode + ')' : '';
  return base + exit + (h ? ' · ' + t(h) : '');
};
export const itemLight = (i) => (LIGHTS.includes(i && i.level) ? i.level : 'idle');

const RANK = { idle: 0, ok: 1, warn: 2, bad: 3 };
const worstOf = (levels) => levels.reduce((a, b) => (RANK[b] > RANK[a] ? b : a), 'idle');

/** Die Container nach Stack: benannte Stacks alphabetisch zuerst, "ohne Stack" zuletzt; je Gruppe die Ampel (die schlechteste) und die Zahl der laufenden. */
export function groupByStack(items) {
  const groups = new Map();
  for (const i of items || []) {
    const key = i.group || '';
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push(i);
  }
  const keys = [...groups.keys()].sort((a, b) => (a === '' ? 1 : b === '' ? -1 : a.localeCompare(b)));
  return keys.map((k) => {
    const list = groups.get(k).slice().sort((a, b) => a.name.localeCompare(b.name));
    return { stack: k, items: list, light: worstOf(list.map(itemLight)), running: list.filter((i) => i.state === 'running').length };
  });
}

/** Die Eintraege, bei denen etwas nicht stimmt, die schlimmsten zuerst (fuer die Liste "Aufmerksamkeit"). */
export function attention(items, limit = 5) {
  return (items || []).filter((i) => itemLight(i) === 'bad' || itemLight(i) === 'warn').sort((a, b) => RANK[itemLight(b)] - RANK[itemLight(a)] || a.name.localeCompare(b.name)).slice(0, limit);
}

export const fmtCpu = (p) => (typeof p === 'number' ? fmtNumber(p, p >= 100 ? 0 : 1) + ' %' : '–');
export const fmtMem = (s) => (s && typeof s.memoryBytes === 'number' ? fmtBytes(s.memoryBytes) + (typeof s.memoryPercent === 'number' ? ` (${fmtNumber(s.memoryPercent, 1)} %)` : '') : '–');

/** Die Stufen, die die Oberflaeche anbieten darf: nie mehr als die Obergrenze des Servers (der Server prueft es noch einmal). */
export function levelChoices(info) {
  const order = ['off', 'read', 'control'];
  return order.slice(0, Math.max(0, order.indexOf(info && info.ceiling)) + 1);
}
const LEVELS = { off: tk('integrations.levelOff'), read: tk('integrations.levelRead'), control: tk('integrations.levelControl') };
export const levelText = (l) => t(LEVELS[l] || LEVELS.off);

const CHECKS = { version: tk('integrations.chVersion'), containers: tk('integrations.chContainers'), info: tk('integrations.chInfo'), hardened: tk('integrations.chHardened'), connect: tk('integrations.chConnect') };
/** Eine Pruefung der Test-Verbindung als Zeile: Name, Ergebnis. */
export const checkRow = (c) => ({ name: t(CHECKS[c.name] || CHECKS.connect), ok: !!c.ok, text: c.ok ? t('integrations.ok') : errorText(c.error) });

/** Verlauf: die Zeile zu einem Eintrag (Zeit schon formatiert). */
const ACTIONS = { config: tk('integrations.aConfig'), level: tk('integrations.aLevel'), secret: tk('integrations.aSecret'), pin: tk('integrations.aPin'), pause: tk('integrations.aPause'), resume: tk('integrations.aResume'), test: tk('integrations.aTest') };
export function auditRow(e, fmtDate) {
  const what = t(ACTIONS[e.action] || ACTIONS.config);
  return { title: what + (e.target ? ' · ' + e.target : ''), sub: [e.detail, e.userName, e.trigger === 'auto' ? t('integrations.byServer') : ''].filter(Boolean).join(' · '), when: fmtDate(e.at), ok: !!e.ok, state: e.ok ? t('integrations.ok') : t('integrations.refused') };
}

/* ---------- Karte "Heimnetz": Docker und Updates ---------- */

/** Zeile der Karte zu Docker: { level, text }. Aus oder noch nicht eingerichtet: grau. */
export function dockerRow(status) {
  if (!status) return { level: 'idle', text: t('integrations.heimUnknown') };
  if (status.state === 'off') return { level: 'idle', text: t('integrations.heimOff') };
  return { level: lightOf(status), text: dockerSummary(status) };
}

/** Updates ueber alle Ziele: { count, security, restart, level, hosts: [{name, count, security, restart}] }; null, wenn es keine Quelle gibt. */
export function updatesSummary(updates) {
  const list = (updates || []).filter((u) => u && typeof u.count === 'number');
  if (!list.length) return null;
  const count = list.reduce((a, u) => a + u.count, 0), security = list.reduce((a, u) => a + (u.securityCount || 0), 0);
  return { count, security, restart: list.some((u) => u.restartRequired), level: security > 0 ? 'bad' : count > 0 ? 'warn' : 'ok',
    hosts: list.filter((u) => u.count > 0).map((u) => ({ name: u.target, count: u.count, security: u.securityCount || 0, restart: !!u.restartRequired })) };
}
export function updatesText(s) {
  if (!s) return '';
  if (!s.count) return t('integrations.updatesNone');
  const head = tp('integrations.updatesCount', s.count) + (s.security ? ' · ' + tp('integrations.updatesSecurity', s.security) : '') + (s.restart ? ' · ' + t('integrations.updatesRestart') : '');
  return head + ' · ' + s.hosts.slice(0, 4).map((h) => `${h.name}: ${h.count}`).join(', ');
}

/* ---------- Abrufe ---------- */

/** Die Integrationen, die der Server anbietet (sonst []); jeder Fehler (auch 404, 401) heisst: keine. */
export async function loadIntegrations(api) {
  try { return (await api('/api/integrations')).integrations || []; } catch { return []; }
}
export const findKind = (list, kind) => (list || []).find((i) => i.kind === kind && !i.virtual) || null;
