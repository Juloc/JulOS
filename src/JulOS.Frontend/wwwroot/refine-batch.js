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
  // Ein Rechteck wurde gestrichen: wartende Kacheln darin sind veraltet. Liegt eine Kachel (ein Lauf nebeneinanderliegender Kacheln) nur zum Teil darin, bleibt sie
  // (der Server hat die anderen Kacheln des Laufs schon als nachgebessert gemerkt, sie kaemen nie wieder) und bekommt ein Loch, das nach dem Zeichnen gestrichen wird.
  drop(rects) {
    const keep = [];
    for (const i of this.items) {
      const hit = rects.filter(([x, y, w, h]) => i.x < x + w && x < i.x + i.w && i.y < y + h && y < i.y + i.h);
      if (!hit.length) { keep.push(i); continue; }
      if (hit.some(([x, y, w, h]) => x <= i.x && y <= i.y && x + w >= i.x + i.w && y + h >= i.y + i.h)) { discard(i); continue; }   // ganz gestrichen
      i.holes = (i.holes || []).concat(hit);
      keep.push(i);
    }
    this.items = keep;
  }
  flush() {
    if (this.timer !== null) { this.clearTimer(this.timer); this.timer = null; }
    const items = this.items; this.items = [];
    if (items.length) this.commit(items);
  }
  clear() { for (const i of this.items) discard(i); this.items = []; if (this.timer !== null) { this.clearTimer(this.timer); this.timer = null; } }
}

/** Ein verworfenes Stueck gibt sein Bild frei */
function discard(item) { if (item && item.bitmap && typeof item.bitmap.close === 'function') item.bitmap.close(); }
