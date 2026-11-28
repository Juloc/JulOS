import test from 'node:test';
import assert from 'node:assert/strict';
import { PasteGate, pendingStep, PENDING_MAX_MS, PASTE_DELAY_MS, PASTE_TIMEOUT_MS } from '../../src/JulOS.Frontend/wwwroot/clip-sync.js';

// kleine Uhr, damit kein echtes Warten noetig ist
function clock() {
  let now = 0, id = 0; const timers = new Map();
  return {
    setTimer: (f, ms) => { timers.set(++id, { f, at: now + ms }); return id; },
    clearTimer: (h) => timers.delete(h),
    advance(ms) { now += ms; for (const [h, t] of [...timers]) if (t.at <= now) { timers.delete(h); t.f(); } },
  };
}

test('ohne Meldung des Servers bleibt es bei der festen Pause', async () => {
  const c = clock(), g = new PasteGate(c);
  const p = g.wait(); c.advance(PASTE_DELAY_MS);
  assert.equal(await p, 'timer');
});

test('mit Meldung wird erst bei "angenommen" eingefuegt, nicht nach der Pause', async () => {
  const c = clock(), g = new PasteGate(c);
  g.note({ acks: true, note: 0 });
  const p = g.wait(); c.advance(PASTE_DELAY_MS + 100);
  let done = false; p.then(() => { done = true; });
  await Promise.resolve(); assert.equal(done, false);
  g.note({ acks: true, note: 8 });
  assert.equal(await p, 'accepted');
});

test('bleibt die Meldung aus, wird nach der Frist trotzdem eingefuegt', async () => {
  const c = clock(), g = new PasteGate(c);
  g.note({ acks: true, note: 0 });
  const p = g.wait(); c.advance(PASTE_TIMEOUT_MS);
  assert.equal(await p, 'timeout');
});

test('eine Ablehnung sendet nichts', async () => {
  const c = clock(), g = new PasteGate(c);
  g.note({ acks: true, note: 0 });
  const p = g.wait(); g.note({ acks: true, note: 7 });
  assert.equal(await p, 'refused');
});

test('eine neue Verbindung vergisst, dass der Server meldet', async () => {
  const c = clock(), g = new PasteGate(c);
  g.note({ acks: true, note: 0 }); g.connected();
  const p = g.wait(); c.advance(PASTE_DELAY_MS);
  assert.equal(await p, 'timer');
});

test('wartender Inhalt: Geste schreibt, solange er frisch ist, und er bleibt bis zum Gelingen', () => {
  const item = { kind: 'text', data: 'x', at: 1000 };
  const r = pendingStep(item, 'gesture', 1000 + 5000);
  assert.equal(r.write, item); assert.equal(r.pending, item);
});

test('wartender Inhalt verfaellt nach etwa einer Minute', () => {
  const item = { kind: 'image', data: {}, at: 0 };
  assert.deepEqual(pendingStep(item, 'gesture', PENDING_MAX_MS), { pending: null, write: null });
});

test('eigenes Kopieren, Neueres aus der VM und das Ende der Sitzung verwerfen ihn, nichts wird geschrieben', () => {
  const item = { kind: 'text', data: 'x', at: 0 };
  for (const ev of ['copy', 'newer', 'end']) assert.deepEqual(pendingStep(item, ev, 10), { pending: null, write: null });
});

test('ohne wartenden Inhalt geschieht nichts', () => {
  assert.deepEqual(pendingStep(null, 'gesture', 10), { pending: null, write: null });
});

/* Punkt 22: das Neueste gewinnt */
import { EchoFilter, Newest, WriteQueue, moved, fileSig, textSig, pixelSig, fnv, ECHO_MS } from '../../src/JulOS.Frontend/wwwroot/clip-sync.js';

test('EchoFilter: ein eben gesendetes Bild kommt zurueck und wird erkannt, ein anderes nicht, nach der Frist auch nicht mehr', () => {
  const f = new EchoFilter();
  f.sent('i:600x400:aaaa', 1000);
  assert.equal(f.isEcho('i:600x400:aaaa', 1000 + 30000), true);          // spaetes Echo nach 30 s
  assert.equal(f.isEcho('i:500x300:bbbb', 1000 + 1000), false);          // ein anderes Bild
  assert.equal(f.isEcho('i:600x400:aaaa', 1000 + ECHO_MS), false);       // Frist um
  assert.equal(f.isEcho('', 2000), false);
  f.sent('', 2000); f.sent(null, 2000);
  assert.equal(f.list.length, 1);                                        // Unbekanntes wird nicht gemerkt
  f.sent('i:600x400:aaaa', 50000);                                       // nochmal gesendet: Frist beginnt neu, kein Doppel
  assert.equal(f.list.length, 1);
  assert.equal(f.isEcho('i:600x400:aaaa', 50000 + ECHO_MS - 1), true);
  for (let i = 0; i < 20; i++) f.sent('x' + i, 60000 + i);
  assert.ok(f.list.length <= 12);                                        // begrenzt
});

test('Newest und WriteQueue: ein spaeter fertiges aelteres Bild schreibt nicht mehr', async () => {
  const n = new Newest();
  const a = n.next(), b = n.next();
  assert.equal(n.isLatest(a), false); assert.equal(n.isLatest(b), true);
  const written = [];
  const q = new WriteQueue(() => n.n);
  const slow = (id) => () => new Promise((res) => setTimeout(() => { written.push(id); res(true); }, 5));
  const r1 = q.add(a, slow('alt'));
  const r2 = q.add(b, slow('neu'));
  assert.deepEqual(await Promise.all([r1, r2]), [false, true]);          // Nummer a war beim Start schon nicht mehr die neueste
  assert.deepEqual(written, ['neu']);
  // der Fehler eines Auftrags stoppt die Reihe nicht
  const c = n.next();
  await q.add(c, () => { throw new Error('x'); }).catch(() => {});
  const d = n.next();
  assert.equal(await q.add(d, async () => true), true);
});

test('moved: nur eine bekannte Aenderung zaehlt, Unbekanntes nicht', () => {
  assert.equal(moved('i:1x1:aa', 'i:1x1:bb'), true);
  assert.equal(moved('i:1x1:aa', 'i:1x1:aa'), false);
  assert.equal(moved(null, 'i:1x1:bb'), false);
  assert.equal(moved('t:3:abc', null), false);
});

test('Signaturen: gleiche Pixel gleiche Signatur, ein Pixel anders andere, Alpha zaehlt nicht, Dateilisten ohne Reihenfolge', () => {
  const px = (w, h, seed, alpha = 255) => { const d = new Uint8Array(w * h * 4); let r = seed; for (let i = 0; i < d.length; i += 4) { r = (r * 1664525 + 1013904223) >>> 0; d[i] = r >>> 24; d[i + 1] = r >>> 16; d[i + 2] = r >>> 8; d[i + 3] = alpha; } return d; };
  assert.equal(pixelSig(40, 30, px(40, 30, 1)), pixelSig(40, 30, px(40, 30, 1, 200)));
  assert.notEqual(pixelSig(40, 30, px(40, 30, 1)), pixelSig(40, 30, px(40, 30, 2)));
  assert.notEqual(pixelSig(40, 30, px(40, 30, 1)), pixelSig(30, 40, px(30, 40, 1)));
  const big = px(1500, 1500, 7); assert.match(pixelSig(1500, 1500, big), /^i:1500x1500:[0-9a-f]{8}$/);   // grosses Bild: Raster
  assert.equal(textSig(''), ''); assert.equal(textSig('abc'), textSig('abc')); assert.notEqual(textSig('abc'), textSig('abd'));
  assert.equal(fnv('a'), 'e40c292c');
  assert.equal(fileSig([{ name: 'b.txt', size: 2 }, { name: 'a.txt', size: 1 }, { name: 'd', dir: true }]), fileSig([{ name: 'a.txt', size: 1 }, { name: 'b.txt', size: 2 }]));
  assert.equal(fileSig([{ name: 'd', dir: true }]), ''); assert.equal(fileSig(null), '');
});

test('pendingStep: "away" (Fokus weg) verwirft den wartenden Inhalt wie "copy" und "newer"', () => {
  const item = { kind: 'image', data: 1, at: 1000 };
  for (const ev of ['away', 'copy', 'newer', 'end']) assert.deepEqual(pendingStep(item, ev, 1500), { pending: null, write: null });
  assert.equal(pendingStep(item, 'gesture', 1500).write, item);
});
