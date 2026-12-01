// Vorschaubilder der offenen Sitzungen am Handy (docs/SHELL-UMBAU.md Punkt 27): die Liste der Sitzungen zeigt jede als Karte mit ihrem letzten Bild, wie ein
// Handy-Browser seine Tabs. Die Idee stammt aus Matgate (Real-TTX/Matgate, MIT, tab-previews, 0.61.0 und 0.62.0), hier neu geschrieben.
// Das Bild wird einmal aufgenommen, wenn die Liste aufgeht, und nur im Speicher der Seite gehalten (nichts auf Platte, nichts zum Server).
// Reines Rechnen oben (Tests: tests/frontend/tab-previews.test.js), das Zeichnen unten.

export const PREVIEW_MAX_W = 480;
export const REFRESH_MS = 3000;

/** Groesse des Vorschaubildes: hoechstens 480 Punkte breit, nie vergroessert, mindestens 1 x 1; null ohne Bild (Breite oder Hoehe 0) */
export function scaleTo(w, h, maxW = PREVIEW_MAX_W) {
  if (!(w > 0) || !(h > 0)) return null;
  const k = Math.min(1, maxW / w);
  return { w: Math.max(1, Math.round(w * k)), h: Math.max(1, Math.round(h * k)) };
}

/** Wie das Bild in die Karte passt: ein hochkantes (Handy-Terminal) fuellt die Breite von oben, ein breites wird ganz gezeigt */
export const fitOf = (w, h) => (h > w * 1.15 ? 'top' : 'whole');

/**
 * Woher das Bild einer Sitzung kommt: 'terminal' (xterm: die sichtbaren Zeilen werden nachgezeichnet, ein WebGL-Canvas laesst sich nicht verlaesslich lesen),
 * 'canvas' (RDP oder VNC der eigenen Engine: Video und Nachbesserung zusammen), sonst 'symbol' (Dateien, Datenbanken, Seiten: nur das Zeichen, gross).
 */
export function sourceKind(s) {
  if (s && s.view && s.view.term && s.view.term.buffer) return 'terminal';
  if (s && s.client && s.client.display && typeof s.client.display.flatten === 'function') return 'canvas';
  return 'symbol';
}

/** Die sichtbaren Zeilen eines xterm-Terminals als Text (hoechstens maxRows), ohne leere Zeilen am Ende; getLine(y) wie bei xterm (translateToString) */
export function terminalLines(term, maxRows = 40) {
  const b = term.buffer.active, out = [];
  for (let y = 0; y < Math.min(term.rows, maxRows); y++) {
    const l = b.getLine(b.viewportY + y);
    out.push(l ? l.translateToString(true) : '');
  }
  while (out.length && !out[out.length - 1].trim()) out.pop();
  return out;
}

/** Die letzten Bilder: je Sitzung eines, es bleibt, wenn die Sitzung gerade nichts zeichnet (beendet, verbindet neu); Bilder geschlossener Sitzungen gehen weg */
export class PreviewStore {
  constructor() { this.map = new Map(); this.lastAt = -Infinity; }
  get(id) { return this.map.get(id) || null; }
  set(id, preview) { this.map.set(id, preview); }
  prune(openIds) { const keep = new Set(openIds); for (const id of [...this.map.keys()]) if (!keep.has(id)) this.map.delete(id); }
  /** Ist es Zeit fuer neue Bilder? (hoechstens alle REFRESH_MS, die Startseite zeichnet oft neu) */
  due(now) { return now - this.lastAt >= REFRESH_MS; }
  stamp(now) { this.lastAt = now; }
}

/* ---------- Zeichnen (Browser) ---------- */

function fromCanvas(source) {
  const size = scaleTo(source.width, source.height);
  if (!size) return null;
  const small = document.createElement('canvas'); small.width = size.w; small.height = size.h;
  small.getContext('2d').drawImage(source, 0, 0, size.w, size.h);
  return { url: small.toDataURL('image/jpeg', 0.72), fit: fitOf(source.width, source.height) };
}

function fromTerminal(term) {
  const lines = terminalLines(term);
  const theme = (term.options && term.options.theme) || {};
  const fs = 13, lh = 16, pad = 6, cols = Math.max(20, term.cols);
  const w = Math.min(PREVIEW_MAX_W, Math.round(cols * fs * 0.6) + pad * 2), h = Math.max(lh * 6, Math.min(term.rows, 40) * lh) + pad * 2;
  const c = document.createElement('canvas'); c.width = w; c.height = h;
  const g = c.getContext('2d');
  g.fillStyle = theme.background || '#000'; g.fillRect(0, 0, w, h);
  g.fillStyle = theme.foreground || '#ddd'; g.font = `${fs}px monospace`; g.textBaseline = 'top';
  lines.forEach((l, i) => g.fillText(l, pad, pad + i * lh, w - pad * 2));
  const b = term.buffer.active;
  g.fillStyle = theme.cursor || theme.foreground || '#ddd';
  g.fillRect(pad + b.cursorX * fs * 0.6, pad + b.cursorY * lh, Math.max(2, fs * 0.5), lh - 2);
  return { url: c.toDataURL('image/jpeg', 0.72), fit: fitOf(w, h) };
}

/** Das Bild dieser Sitzung jetzt; null, wenn sie gerade nichts hat (dann bleibt das letzte) */
export function capture(s) {
  try {
    const kind = sourceKind(s);
    if (kind === 'terminal') return fromTerminal(s.view.term);
    if (kind === 'canvas') return fromCanvas(s.client.display.flatten());
  } catch { /* kein Bild: die Karte zeigt das letzte oder das Zeichen */ }
  return null;
}

/** Bilder aller offenen Sitzungen aufnehmen und merken; sessions: [{ id, ... }] */
export function refresh(store, sessions, now = Date.now()) {
  store.prune(sessions.map((s) => s.id));
  for (const s of sessions) { const p = capture(s); if (p) store.set(s.id, p); }
  store.stamp(now);
}
