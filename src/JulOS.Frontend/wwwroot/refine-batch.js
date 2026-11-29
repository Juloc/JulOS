// Nachbesserungskacheln sammeln und gemeinsam auflegen. Die Kacheln kommen vom Server reihenweise von oben nach unten (je Durchgang
// einige Dutzend). Einzeln gezeichnet sieht man die Schaerfe als Balken ueber das Bild laufen, nach jeder Eingabe wieder. Hier wartet
// man, bis eine Weile nichts Neues kommt (quietMs), hoechstens aber maxMs, und legt dann alles in einem Zug auf.
export class RefineBatch {
  constructor(commit, { quietMs = 120, maxMs = 700, setTimer = (fn, ms) => setTimeout(fn, ms), clearTimer = (h) => clearTimeout(h), now = () => performance.now() } = {}) {
    this.commit = commit; this.quietMs = quietMs; this.maxMs = maxMs;
    this.setTimer = setTimer; this.clearTimer = clearTimer; this.now = now;
    this.items = []; this.first = 0; this.timer = null;
  }
  add(item) {
    if (!this.items.length) this.first = this.now();
    this.items.push(item);
    if (this.timer !== null) this.clearTimer(this.timer);
    const wait = Math.max(0, Math.min(this.quietMs, this.first + this.maxMs - this.now()));
    this.timer = this.setTimer(() => this.flush(), wait);
  }
  // Ein Rechteck wurde gestrichen: wartende Kacheln darin sind veraltet
  drop(rects) {
    this.items = this.items.filter(i => !rects.some(([x, y, w, h]) => i.x < x + w && x < i.x + i.w && i.y < y + h && y < i.y + i.h));
  }
  flush() {
    if (this.timer !== null) { this.clearTimer(this.timer); this.timer = null; }
    const items = this.items; this.items = [];
    if (items.length) this.commit(items);
  }
  clear() { this.items = []; if (this.timer !== null) { this.clearTimer(this.timer); this.timer = null; } }
}
