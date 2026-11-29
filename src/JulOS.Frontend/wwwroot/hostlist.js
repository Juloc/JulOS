/* =====================================================================
 * Die Hosts-Uebersicht (docs/SHELL-UMBAU.md Punkt 15): reine Regeln ohne DOM, getestet in tests/frontend/hostlist.test.mjs.
 * Eine Zeile kommt von GET /api/hosts/overview ({ id, state, info, updates, failedServices, dockerRestarting, failedUnits, trend }), der Host aus GET /api/hosts.
 *  - wie dringend ein Host ist (rank) und die Reihenfolge der Liste (sortRows): was Aufmerksamkeit braucht, steht oben
 *  - die Zeile ueber allem (summary), die eine Haupttaste je Host (mainAction), die Temperatur (maxTemp, hasTemps) und die Kurven (sparkPoints)
 * ===================================================================== */
import { healthIssues } from './hostinfo.js';

/** Die Daten einer Zeile in der Form, die attention() in hostview.js kennt (dieselben Hinweise wie auf der Seite des Hosts) */
export function asData(row) {
  if (!row) return {};
  const u = row.updates;
  return {
    status: { state: row.state, info: row.info || null },
    updates: u ? { updates: { count: u.count, security: u.security, securityKnown: u.securityKnown, broken: u.broken || [] } } : null,
    services: row.failedServices !== null && row.failedServices !== undefined ? { services: { count: row.failedServices } } : null,
    docker: row.dockerRestarting !== null && row.dockerRestarting !== undefined ? { docker: { available: true, restarting: row.dockerRestarting } } : null,
  };
}

const diskOf = (info) => { const d = (info && info.disks) || []; return d.find((x) => x.mount === '/') || [...d].sort((a, b) => b.percent - a.percent)[0] || null; };
const ramPct = (m) => (m && m.totalBytes > 0 ? Math.round(((m.totalBytes - m.availableBytes) / m.totalBytes) * 100) : null);

/** Die hoechste Temperatur eines echten Sensors, oder null (keine Sensoren: eine VM, ein aelterer Agent) */
export const maxTemp = (info) => { const t = (info && info.temps) || []; return t.length ? Math.max(...t.map((x) => x.c)) : null; };
/** Gibt es in der Liste ueberhaupt eine Temperatur? Sonst faellt die Spalte weg */
export const hasTemps = (rows) => (rows || []).some((r) => maxTemp(r && r.info) !== null);

/**
 * Wie dringend ein Host ist (kleiner = weiter oben): 0 getrennt oder Fehler, 1 Sicherheitsupdates oder kaputte Pakete, 2 fehlgeschlagene Dienste, Plattenproblem, volle Platte,
 * 3 Last, Speicher, Neustart noetig, neu startende Container, 4 andere Updates, 5 alles gut, 6 ohne Agent.
 */
export function rank(row, host) {
  const a = host && host.agent;
  if (!a) return 6;
  if (!a.online || !row || row.state === 'offline' || row.state === 'error') return 0;
  const i = row.info, u = row.updates;
  if (u && ((u.security || 0) > 0 || (u.broken || []).length)) return 1;
  const d = diskOf(i);
  if ((row.failedServices || 0) > 0 || healthIssues(i).length > 0 || (d && d.percent >= 90)) return 2;
  const ram = ramPct(i && i.memory), load = i && i.load && i.load[0];
  if ((ram !== null && ram >= 90) || (i && i.cpuCount && load > i.cpuCount * 1.5) || (i && i.rebootRequired) || (row.dockerRestarting || 0) > 0) return 3;
  if (u && u.count > 0) return 4;
  return 5;
}

/**
 * Die Hosts, die in der vollen Leiste (Punkt 18) neben dem Hosts-Fenster stehen: nur was Aufmerksamkeit braucht (Rang 0 bis 3), das Dringendste zuerst, hoechstens max
 * Eintraege und die Zahl der weiteren. Ist alles in Ordnung, ist die Liste leer und die Mitte der Leiste bleibt leer. tone: 'bad' bei Rang 0 und 1, sonst 'warn'.
 */
export function barHosts(hosts, rows, max = 4) {
  const all = sortRows(hosts, rows).map(({ host, row }) => ({ id: host.id, name: host.name, rank: rank(row, host) })).filter((x) => x.rank <= 3).map((x) => ({ ...x, tone: x.rank <= 1 ? 'bad' : 'warn' }));
  return { items: all.slice(0, max), more: Math.max(0, all.length - max) };
}

/** Die Reihenfolge der Liste: nach Dringlichkeit, dann nach Name. hosts: aus GET /api/hosts; rows: Map id -> Zeile */
export function sortRows(hosts, rows) {
  return [...(hosts || [])].map((h) => ({ host: h, row: rows.get(h.id) || null })).sort((x, y) => rank(x.row, x.host) - rank(y.row, y.host) || String(x.host.name).localeCompare(String(y.host.name)));
}

/** Die Zeile ueber der Liste: Hosts, wie viele Aufmerksamkeit brauchen (Rang 0 bis 3), Updates (davon Sicherheit), nicht verbunden */
export function summary(list) {
  const out = { hosts: list.length, attention: 0, updates: 0, security: 0, offline: 0 };
  for (const { host, row } of list) {
    const r = rank(row, host);
    if (r <= 3) out.attention++;
    if (r === 0) out.offline++;
    if (row && row.updates) { out.updates += row.updates.count || 0; out.security += row.updates.security || 0; }
  }
  return out;
}

/**
 * Die eine Haupttaste einer Zeile, passend zum Dringendsten: Agent pruefen (getrennt), Updates installieren, Dienst neu starten, Neu starten; sonst null.
 * Eine Aktion zeigt nur, was sinnvoll waere: ob sie erlaubt ist (Stufe, Pause, lokales Wort), entscheidet die Oberflaeche wie bisher (makeAct, blockReason).
 * { kind: 'agent' | 'updates' | 'service' | 'reboot', action?, target?, right?, count?, panel }
 */
export function mainAction(row, host) {
  const a = host && host.agent;
  if (!a) return null;
  if (!a.online || !row || row.state === 'offline') return { kind: 'agent', panel: 'agent' };
  const u = row.updates;
  if (u && ((u.security || 0) > 0 || (u.broken || []).length) && u.count > 0) return { kind: 'updates', action: 'updates.install', target: 'all', right: 'updates', count: u.count, panel: 'updates' };
  if ((row.failedUnits || []).length) return { kind: 'service', action: 'service.restart', target: row.failedUnits[0], right: 'services', panel: 'services' };
  if (row.info && row.info.rebootRequired) return { kind: 'reboot', action: 'power.reboot', target: '', right: 'reboot', panel: 'actions' };
  if (u && u.count > 0) return { kind: 'updates', action: 'updates.install', target: 'all', right: 'updates', count: u.count, panel: 'updates' };
  return null;
}

/** Die Punkte einer Kurve fuer ein SVG (polyline), w x h, Werte 0 bis 100 (CPU darueber wird gekappt); leer, wenn es weniger als zwei Punkte gibt */
export function sparkPoints(trend, key, w, h) {
  const v = (trend || []).map((p) => p[key]).filter((x) => Number.isFinite(x));
  if (v.length < 2) return '';
  const max = key === 'temp' ? Math.max(60, ...v) : 100, min = key === 'temp' ? Math.min(20, ...v) : 0;
  return v.map((x, i) => `${(i * w / (v.length - 1)).toFixed(1)},${(h - ((Math.min(max, x) - min) / (max - min)) * (h - 2) - 1).toFixed(1)}`).join(' ');
}
