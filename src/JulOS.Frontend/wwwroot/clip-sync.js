/* =====================================================================
 * Zwischenablage, zwei kleine Entscheidungen ohne Oberflaeche (Tests: tests/frontend/clip-sync.test.mjs):
 *  - PasteGate: wann nach "Text in die VM legen" die Einfuegen-Taste gedrueckt wird (erst wenn die VM die neue Format-Liste angenommen hat);
 *  - pendingStep: wann ein Text oder Bild aus der VM, das der Browser nicht gleich ablegen durfte, noch einmal geschrieben wird;
 *  - am Ende (Punkt 22): EchoFilter, Newest, WriteQueue, moved: das Neueste gewinnt.
 * ===================================================================== */

/** Arten der Nachricht 15 des Servers, die hier zaehlen (siehe ClipNote in ClipboardBridge.cs). */
export const NOTE_REFUSED = 7, NOTE_ACCEPTED = 8;

/** Ohne Meldung des Servers (VNC, alter Server) bleibt es bei der festen Pause; mit Meldung wartet das Einfuegen hoechstens so lange, bevor es trotzdem geschieht. */
export const PASTE_DELAY_MS = 180, PASTE_TIMEOUT_MS = 600;

export class PasteGate {
  constructor({ setTimer = (f, ms) => setTimeout(f, ms), clearTimer = (h) => clearTimeout(h) } = {}) {
    this.setTimer = setTimer; this.clearTimer = clearTimer;
    this.acks = false;           // der Server dieser Verbindung meldet "Liste angenommen" (Bit 2 der Nachricht 15)
    this.waiters = new Set();
  }
  /** Eine neue Verbindung: ob der Server meldet, steht erst in ihrer ersten Nachricht 15. */
  connected() { this.acks = false; this.settleAll('timer'); }
  /** Nachricht 15: { acks, note }. */
  note(n) {
    if (n.acks) this.acks = true;
    if (n.note === NOTE_ACCEPTED) this.settleAll('accepted');
    else if (n.note === NOTE_REFUSED) this.settleAll('refused');
  }
  /** Nach dem Senden des Textes aufrufen. Ergebnis: 'accepted', 'refused', 'timeout' (Meldung blieb aus) oder 'timer' (der Server meldet nicht, feste Pause). */
  wait() {
    return new Promise((resolve) => {
      const w = { resolve, handle: null };
      const fallback = this.acks ? 'timeout' : 'timer';
      w.handle = this.setTimer(() => { this.waiters.delete(w); resolve(fallback); }, this.acks ? PASTE_TIMEOUT_MS : PASTE_DELAY_MS);
      this.waiters.add(w);
    });
  }
  settleAll(result) {
    for (const w of this.waiters) { this.clearTimer(w.handle); w.resolve(result); }
    this.waiters.clear();
  }
}

/** So lange wartet ein Inhalt aus der VM darauf, dass der Browser ihn schreiben darf. */
export const PENDING_MAX_MS = 60000;

/**
 * Was mit dem wartenden Inhalt { kind: 'text' | 'image', data, at } geschieht. Ereignisse:
 *  'gesture' (Fokus, Zeigerdruck, Tastendruck in der Sitzung): schreiben, wenn er noch frisch ist; er bleibt, bis das Schreiben gelungen ist;
 *  'copy' (der Mensch hat hier selbst kopiert oder ausgeschnitten), 'newer' (die VM hat etwas Neueres kopiert), 'end' (Sitzung zu), 'away' (die Seite hat den Fokus
 *  verloren oder ist versteckt: der Mensch ist woanders, vielleicht kopiert er dort): verwerfen.
 * Rueckgabe { pending, write }: der neue Stand und was jetzt zu schreiben ist (oder null).
 */
export function pendingStep(pending, event, now) {
  if (!pending) return { pending: null, write: null };
  if (event !== 'gesture') return { pending: null, write: null };
  if (now - pending.at >= PENDING_MAX_MS) return { pending: null, write: null };
  return { pending, write: pending };
}

/* =====================================================================
 * Das Neueste gewinnt (docs/SHELL-UMBAU.md Punkt 22, docs/CLIPBOARD.md "The newest copy wins"): was hier steht, ist reine Entscheidung ohne Oberflaeche.
 *  - EchoFilter: was JulOS selbst eben an die VM gegeben hat (Bild, Dateien), kommt bei manchen VMs spaeter als "neue Kopie" zurueck und darf die
 *    Zwischenablage des Geraets nicht ueberschreiben; verglichen wird ueber eine Signatur (Groesse und Pruefsumme), nicht ueber die Bytes.
 *  - Newest: jede Kopie aus der VM bekommt beim Eintreffen eine Nummer; ein Bild, das noch laedt, wenn eine neuere eintrifft, wird nicht mehr geschrieben.
 *  - WriteQueue: Schreiben ins Geraet nacheinander, jedes prueft kurz davor, ob es noch das Neueste ist.
 *  - moved: hat sich die Zwischenablage des Geraets seit dem letzten bekannten Stand geaendert (der Mensch hat anderswo kopiert)?
 * ===================================================================== */

/** So lange gilt ein gesendetes Bild als moegliches Echo (die Kodierung und der Weg ueber den Agenten brauchen Sekunden, ein Klick ins Bild kommt spaeter) */
export const ECHO_MS = 120000;

export class EchoFilter {
  constructor(ttl = ECHO_MS, max = 12) { this.ttl = ttl; this.max = max; this.list = []; }
  /** JulOS hat dies eben an die VM gegeben (sig: Zeichenkette, leer = unbekannt, wird nicht gemerkt) */
  sent(sig, now) {
    if (!sig) return;
    this.list = this.list.filter((e) => now - e.at < this.ttl && e.sig !== sig);
    this.list.push({ sig, at: now });
    if (this.list.length > this.max) this.list.shift();
  }
  /** Kommt dies aus der VM zurueck, obwohl es von uns stammt? */
  isEcho(sig, now) {
    if (!sig) return false;
    return this.list.some((e) => e.sig === sig && now - e.at < this.ttl);
  }
}

/** Nummern fuer Kopien aus der VM: die neueste gewinnt */
export class Newest {
  constructor() { this.n = 0; }
  next() { return ++this.n; }
  isLatest(n) { return n === this.n; }
}

/** Schreibt nacheinander; ein Auftrag bekommt seine Nummer und laeuft nur, wenn sie beim Start noch die neueste ist (latest: () => Nummer der neuesten) */
export class WriteQueue {
  constructor(latest) { this.latest = latest; this.tail = Promise.resolve(); }
  add(n, run) {
    const job = this.tail.then(() => (n === this.latest() ? run() : false));
    this.tail = job.catch(() => {});
    return job;
  }
}

/** Hat sich die Zwischenablage des Geraets seit dem bekannten Stand geaendert? Unbekannt (null) auf einer Seite zaehlt nicht als Aenderung. */
export const moved = (known, current) => !!known && !!current && known !== current;

/** Signatur einer Dateiliste aus der VM oder an die VM: Namen und Groessen ohne Ordner, unabhaengig von der Reihenfolge */
export function fileSig(list) {
  const parts = (list || []).filter((f) => f && !f.dir).map((f) => `${f.path || f.name}:${f.size}`).sort();
  return parts.length ? 'f:' + parts.join('|') : '';
}

/** 32-Bit-Pruefsumme (FNV-1a) ueber Zeichen oder Bytes: klein, schnell, nur zum Vergleichen */
export function fnv(data) {
  let h = 0x811c9dc5;
  if (typeof data === 'string') for (let i = 0; i < data.length; i++) { h ^= data.charCodeAt(i); h = Math.imul(h, 0x01000193) >>> 0; }
  else for (let i = 0; i < data.length; i++) { h ^= data[i]; h = Math.imul(h, 0x01000193) >>> 0; }
  return h.toString(16).padStart(8, '0');
}
/** Signatur eines Textes */
export const textSig = (text) => (text ? `t:${text.length}:${fnv(String(text))}` : '');
/** Signatur eines Bildes aus Breite, Hoehe und den RGB-Werten (Raster aus hoechstens etwa 200000 Punkten; Alpha zaehlt nicht, DIB kennt es nicht immer) */
export function pixelSig(w, h, rgba) {
  const total = w * h, step = Math.max(1, Math.floor(total / 200000));
  const sample = new Uint8Array(Math.ceil(total / step) * 3);
  let k = 0;
  for (let p = 0; p < total; p += step) { const i = p * 4; sample[k++] = rgba[i]; sample[k++] = rgba[i + 1]; sample[k++] = rgba[i + 2]; }
  return `i:${w}x${h}:${fnv(sample.subarray(0, k))}`;
}
