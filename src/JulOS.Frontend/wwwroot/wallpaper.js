/* =====================================================================
 * Eigenes Hintergrundbild (docs/SHELL-UMBAU.md Punkt 19): das Bild wird im Browser verkleinert und neu kodiert (WebP, sonst JPEG), das streift Metadaten ab und haelt es unter 4 MB;
 * der Server prueft es noch einmal an der Signatur (WallpaperRules.cs). Die Rechnung (fitSize, nextQuality) ist rein und getestet (tests/frontend/wallpaper.test.mjs).
 * ===================================================================== */
export const MAX_SIDE = 2560, MAX_BYTES = 4 * 1024 * 1024, QUALITIES = [0.85, 0.75, 0.62, 0.5];

/** Verkleinerte Groesse mit gleichem Seitenverhaeltnis: die laengere Seite hoechstens max, nie vergroessern */
export function fitSize(w, h, max = MAX_SIDE) {
  if (!(w > 0 && h > 0)) return { w: 0, h: 0 };
  const k = Math.min(1, max / Math.max(w, h));
  return { w: Math.max(1, Math.round(w * k)), h: Math.max(1, Math.round(h * k)) };
}

/** Die naechste, geringere Qualitaetsstufe, wenn das Ergebnis noch zu gross ist; null, wenn keine mehr da ist */
export function nextQuality(current, bytes, limit = MAX_BYTES) {
  if (bytes <= limit) return null;
  const i = QUALITIES.indexOf(current);
  return i >= 0 && i + 1 < QUALITIES.length ? QUALITIES[i + 1] : null;
}

/** Ein ausgewaehltes Bild vorbereiten: Blob (WebP oder JPEG) und Groesse, oder wirft einen Fehler mit lesbarem Text */
export async function prepare(file, { max = MAX_SIDE } = {}) {
  if (!file || !/^image\//.test(file.type || '')) throw new Error('type');
  const bmp = await createImageBitmap(file);
  const { w, h } = fitSize(bmp.width, bmp.height, max);
  const c = typeof OffscreenCanvas === 'function' ? new OffscreenCanvas(w, h) : Object.assign(document.createElement('canvas'), { width: w, height: h });
  c.getContext('2d').drawImage(bmp, 0, 0, w, h);
  bmp.close && bmp.close();
  const toBlob = (type, q) => (c.convertToBlob ? c.convertToBlob({ type, quality: q }) : new Promise((res) => c.toBlob(res, type, q)));
  for (const type of ['image/webp', 'image/jpeg']) {
    let q = QUALITIES[0], blob = await toBlob(type, q);
    if (!blob || blob.type !== type) continue;          // der Browser kann den Typ nicht (WebP): der naechste
    for (let n = nextQuality(q, blob.size); n; n = nextQuality(q, blob.size)) { q = n; blob = await toBlob(type, q); }
    if (blob.size <= MAX_BYTES) return { blob, w, h };
  }
  throw new Error('size');
}

const headers = (type) => ({ 'X-JulOS': '1', ...(type ? { 'Content-Type': type } : {}) });
/** Hochladen; gibt die neue Fassung zurueck */
export async function upload(blob, fetchFn = fetch) {
  const r = await fetchFn('/api/wallpaper', { method: 'PUT', headers: headers(blob.type), body: blob, credentials: 'same-origin' });
  if (!r.ok) { const e = await r.json().catch(() => ({})); throw new Error(e.error || 'status ' + r.status); }
  return (await r.json()).version;
}
export async function remove(fetchFn = fetch) {
  const r = await fetchFn('/api/wallpaper', { method: 'DELETE', headers: headers(), credentials: 'same-origin' });
  if (!r.ok && r.status !== 204) throw new Error('status ' + r.status);
}
