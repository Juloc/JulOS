// Status der vordersten Sitzung in der Leiste (docs/SHELL-UMBAU.md Punkt 29): was angezeigt wird und welche Farbe es hat, ohne Oberflaeche
// (Tests: tests/frontend/bar-status.test.js). Die Zahlen der Verbindung kommen von perf.js und link-health.js, die des Hosts von
// GET /api/hosts/{id}/status?live=1.

/** Wie lange eine Neuverbindung die Farbe noch gelb haelt */
export const RECENT_RECONNECT_MS = 5 * 60 * 1000;
/** So oft fragt die Leiste die Systemwerte des Hosts (der Server liest sie nie oefter als alle 3 s vom Agenten) */
export const HOST_POLL_MS = 3000;

/**
 * Farbe des Punktes der Verbindung: 'bad' (keine Verbindung oder gerade neu verbunden), 'warn' (Reaktion ueber 300 ms oder in den letzten 5 Minuten neu verbunden),
 * sonst 'ok'. Reaktion null (keine Eingabe in letzter Zeit) und eine ruhende Flaeche (0 Bilder/s) sind kein Grund zur Sorge.
 * st: { connected, link: { busy, count, lastAt }, sample: { reaction } | null }
 */
export function connLevel(st, now) {
  if (!st || !st.connected || (st.link && st.link.busy)) return 'bad';
  const r = st.sample && st.sample.reaction;
  if (r !== null && r !== undefined && r > 300) return 'warn';
  if (st.link && st.link.count && now - st.link.lastAt < RECENT_RECONNECT_MS) return 'warn';
  return 'ok';
}

/** Farbe eines Balkens (Prozent): ab 75 gelb, ab 90 rot */
export const levelOf = (pct) => (pct === null || pct === undefined ? 'off' : pct >= 90 ? 'bad' : pct >= 75 ? 'warn' : 'ok');

const clampPct = (v) => Math.max(0, Math.min(100, Math.round(v)));

/**
 * Last, Speicher und Platte eines Hosts aus seinen Systemwerten (HostSysinfo): Last = Lastmittel der letzten Minute je Kern (eine echte Prozessorauslastung
 * liefert der Agent nicht), Speicher belegt, Platte: "/" oder die vollste. Fehlendes ist null (der Balken fehlt, es steht kein Strich da).
 */
export function hostBars(info) {
  if (!info) return null;
  const load = Array.isArray(info.load) && info.cpuCount > 0 ? clampPct((info.load[0] / info.cpuCount) * 100) : null;
  const m = info.memory;
  const ram = m && m.totalBytes > 0 ? clampPct(((m.totalBytes - m.availableBytes) / m.totalBytes) * 100) : null;
  const disks = Array.isArray(info.disks) ? info.disks : [];
  const d = disks.find((x) => x.mount === '/') || [...disks].sort((a, b) => b.percent - a.percent)[0];
  const disk = d ? clampPct(d.percent) : null;
  return { cpu: load, ram, disk };
}

/** Soll die Leiste die Werte dieses Hosts holen? Nur mit Agent, der online ist und "sysinfo" kann. */
export function wantsLive(host) {
  const a = host && host.agent;
  return !!(a && a.online && Array.isArray(a.caps) && a.caps.includes('sysinfo'));
}

/** Zahlen der Verbindung als kurze Stuecke: ["30 B/s" ...] ohne Einheitentexte, die der Aufrufer uebersetzt; rate wird mit fmtRate lesbar gemacht */
export function connParts(sample, fmtRate) {
  if (!sample) return [];
  const parts = [`${Math.round(sample.fps)}`];
  parts.push(sample.reaction === null || sample.reaction === undefined ? '–' : `${sample.reaction} ms`);
  parts.push(fmtRate(sample.kbps));
  return parts;
}

/**
 * Ablauf der Abfragen: eine je Takt, hoechstens eine unterwegs, nur wenn gefragt werden soll (Leiste sichtbar, Sitzung vorn, Agent da); nach einem Fehler
 * (429 oder sonst) eine Pause. Der Takt kommt von aussen, die Uhr auch (so ist es ohne Zeitgeber pruefbar).
 */
export class HostPoll {
  constructor({ fetchInfo, onInfo, now = () => Date.now(), pauseMs = 30000 }) {
    this.fetchInfo = fetchInfo; this.onInfo = onInfo; this.now = now; this.pauseMs = pauseMs;
    this.hostId = null; this.busy = false; this.lastAt = -Infinity; this.pausedUntil = 0;
  }
  /** hostId: der Host, der jetzt gefragt werden soll (null: keiner). Rueckgabe: ob eine Abfrage losging. */
  async tick(hostId) {
    if (hostId !== this.hostId) { this.hostId = hostId; this.lastAt = -Infinity; this.onInfo(null); }
    if (!hostId || this.busy || this.now() < this.pausedUntil || this.now() - this.lastAt < HOST_POLL_MS - 200) return false;
    this.busy = true; this.lastAt = this.now();
    try {
      const r = await this.fetchInfo(hostId);
      if (this.hostId === hostId) this.onInfo(r && r.state === 'ok' && !r.stale ? r.info : r && r.info ? { ...r.info, stale: true } : null);
    } catch { this.pausedUntil = this.now() + this.pauseMs; if (this.hostId === hostId) this.onInfo(null); }
    finally { this.busy = false; }
    return true;
  }
}
