/* =====================================================================
 * App-Symbole von JulOS (docs/SHELL-UMBAU.md Punkt 11, docs/ICONS.md): eigene, gefuellte Zeichen in zwei Toenen auf einer hellen Kachel in der Farbe der App (Stil C).
 *  - Jedes Zeichen liegt auf dem 24-px-Raster und zeichnet mit currentColor: der Hauptteil voll, der Nebenteil mit opacity .55. Keine Striche, keine Marken-Logos.
 *  - Die ersten fuenf (Verbindungen, Hosts, Dateien, Einstellungen, System) hat der Besitzer freigegeben (docs/assets/dock-icons-reference.svg); die anderen sind in
 *    derselben Hand gezeichnet. Alle stehen nur hier, damit Dock, Launcher, Fenstertitel und Menues dieselben zeigen.
 *  - Die Kachel bekommt nur den tiefen Ton der App (--at); hell und dunkel mischt desktop.css daraus (.dk-at).
 * Reine Daten und Zeichenketten, kein DOM.
 * ===================================================================== */
import { hasSym, symHtml } from './sym-tiles.js';

export const APP_GLYPHS = {
  // freigegeben (Referenz)
  conn: '<path fill-rule="evenodd" d="M5.5 3.5h13a3 3 0 0 1 3 3v8a3 3 0 0 1-3 3h-13a3 3 0 0 1-3-3v-8a3 3 0 0 1 3-3Zm.5 3v8h12v-8Z"/><rect x="8.5" y="18.6" width="7" height="2.4" rx="1.2" opacity=".55"/><path d="M10 8.2v4.6l4.2-2.3Z" opacity=".55"/>',
  host: '<path fill-rule="evenodd" d="M5.5 3h13a2.5 2.5 0 0 1 2.5 2.5v3a2.5 2.5 0 0 1-2.5 2.5h-13A2.5 2.5 0 0 1 3 8.5v-3A2.5 2.5 0 0 1 5.5 3Zm2 2.6a1.4 1.4 0 1 0 0 2.8 1.4 1.4 0 0 0 0-2.8Z"/><path fill-rule="evenodd" opacity=".55" d="M5.5 13h13a2.5 2.5 0 0 1 2.5 2.5v3a2.5 2.5 0 0 1-2.5 2.5h-13A2.5 2.5 0 0 1 3 18.5v-3A2.5 2.5 0 0 1 5.5 13Zm2 2.6a1.4 1.4 0 1 0 0 2.8 1.4 1.4 0 0 0 0-2.8Z"/>',
  files: '<path opacity=".55" d="M4.5 4h4.8c.6 0 1.1.3 1.5.7L12.2 6.5H19a2.5 2.5 0 0 1 2.5 2.5v1H2V6.5A2.5 2.5 0 0 1 4.5 4Z"/><path d="M2 9.2c0-.7.6-1.2 1.2-1.2h17.6c.7 0 1.2.5 1.2 1.2v8.3a2.5 2.5 0 0 1-2.5 2.5h-15A2.5 2.5 0 0 1 2 17.5Z"/>',
  settings: '<g opacity=".55"><rect x="10.6" y="1.8" width="2.8" height="4.6" rx="1.2"/><rect x="10.6" y="17.6" width="2.8" height="4.6" rx="1.2"/><rect x="1.8" y="10.6" width="4.6" height="2.8" rx="1.2"/><rect x="17.6" y="10.6" width="4.6" height="2.8" rx="1.2"/><rect x="10.6" y="1.8" width="2.8" height="4.6" rx="1.2" transform="rotate(45 12 12)"/><rect x="10.6" y="17.6" width="2.8" height="4.6" rx="1.2" transform="rotate(45 12 12)"/><rect x="1.8" y="10.6" width="4.6" height="2.8" rx="1.2" transform="rotate(45 12 12)"/><rect x="17.6" y="10.6" width="4.6" height="2.8" rx="1.2" transform="rotate(45 12 12)"/></g><path fill-rule="evenodd" d="M12 5a7 7 0 1 1 0 14 7 7 0 0 1 0-14Zm0 4.2a2.8 2.8 0 1 0 0 5.6 2.8 2.8 0 0 0 0-5.6Z"/>',
  system: '<path opacity=".55" d="M12 4a10 10 0 0 1 10 10v1.5a1.5 1.5 0 0 1-1.5 1.5h-17A1.5 1.5 0 0 1 2 15.5V14A10 10 0 0 1 12 4Z"/><path d="M11 14.6 16.6 8a1 1 0 0 1 1.5 1.3l-4.6 7a2.2 2.2 0 1 1-2.5-1.7Z"/><rect x="5" y="19" width="14" height="2.2" rx="1.1"/>',
  // in derselben Hand: Launcher, Programme, Module (eine allgemeine Desktop-, VNC- oder Terminal-App gibt es nicht, Punkt 12: Sitzungen tragen das Symbol ihrer Verbindung)
  apps: '<rect x="3" y="3" width="8" height="8" rx="2.4"/><rect x="13" y="13" width="8" height="8" rx="2.4"/><rect x="13" y="3" width="8" height="8" rx="4" opacity=".55"/><rect x="3" y="13" width="8" height="8" rx="2.4" opacity=".55"/>',
  spark: '<path d="M10.5 2.5c.6 4.9 2.6 7.3 7.5 8-4.9.7-6.9 3.1-7.5 8-.6-4.9-2.6-7.3-7.5-8 4.9-.7 6.9-3.1 7.5-8Z"/><path opacity=".55" d="M18.5 13.5c.3 2.4 1.2 3.4 3.5 3.75-2.3.35-3.2 1.35-3.5 3.75-.3-2.4-1.2-3.4-3.5-3.75 2.3-.35 3.2-1.35 3.5-3.75Z"/>',
  code: '<path d="M8.4 6.2a1.25 1.25 0 0 1 0 1.77L4.37 12l4.03 4.03a1.25 1.25 0 1 1-1.77 1.77l-4.9-4.92a1.25 1.25 0 0 1 0-1.76l4.9-4.92a1.25 1.25 0 0 1 1.77 0Z"/><path d="M15.6 6.2a1.25 1.25 0 0 0 0 1.77L19.63 12l-4.03 4.03a1.25 1.25 0 1 0 1.77 1.77l4.9-4.92a1.25 1.25 0 0 0 0-1.76l-4.9-4.92a1.25 1.25 0 0 0-1.77 0Z"/><path opacity=".55" d="M13.4 4.3a1.2 1.2 0 0 1 .87 1.45l-3.1 12.9a1.2 1.2 0 1 1-2.33-.56l3.1-12.9a1.2 1.2 0 0 1 1.45-.89Z"/>',
  widgets: '<rect x="2.5" y="3" width="9" height="18" rx="2.6"/><rect x="13.5" y="3" width="8" height="8" rx="2.6" opacity=".55"/><rect x="13.5" y="13" width="8" height="8" rx="2.6"/>',
  globe: '<path opacity=".55" fill-rule="evenodd" d="M10.5 2a8.5 8.5 0 1 1 0 17 8.5 8.5 0 0 1 0-17Zm0 0a4.2 8.5 0 0 0 0 17 2.6 8.5 0 0 1 0-17Zm0 0a4.2 8.5 0 0 1 0 17 2.6 8.5 0 0 0 0-17Z"/><path fill-rule="evenodd" d="M14.6 13.6v-1a3 3 0 0 1 6 0v1a1.6 1.6 0 0 1 1.4 1.6v5a1.8 1.8 0 0 1-1.8 1.8h-5.2a1.8 1.8 0 0 1-1.8-1.8v-5a1.6 1.6 0 0 1 1.4-1.6Zm1.7 0h2.6v-1a1.3 1.3 0 0 0-2.6 0Z"/>',
  ddns: '<path opacity=".55" d="M7 19a5 5 0 0 1-.9-9.92A6.5 6.5 0 0 1 18.4 8.5 5.25 5.25 0 0 1 17.5 19Z"/><path fill-rule="evenodd" d="M12 7.8a4.2 4.2 0 0 1 4.2 4.2c0 3.2-4.2 7.8-4.2 7.8S7.8 15.2 7.8 12A4.2 4.2 0 0 1 12 7.8Zm0 2.5a1.7 1.7 0 1 0 0 3.4 1.7 1.7 0 0 0 0-3.4Z"/>',
  store: '<path opacity=".55" d="M8 8.5V7a4 4 0 0 1 8 0v1.5h-2.2V7a1.8 1.8 0 0 0-3.6 0v1.5Z"/><path fill-rule="evenodd" d="M5.4 7.5h13.2a1.6 1.6 0 0 1 1.6 1.45l.95 10.3A2.5 2.5 0 0 1 18.66 22H5.34a2.5 2.5 0 0 1-2.49-2.75l.95-10.3A1.6 1.6 0 0 1 5.4 7.5Zm3.4 3.6a1.1 1.1 0 1 0 0 2.2 1.1 1.1 0 0 0 0-2.2Zm6.4 0a1.1 1.1 0 1 0 0 2.2 1.1 1.1 0 0 0 0-2.2Z"/>',
  containers: '<rect x="2.5" y="12.5" width="9" height="8" rx="1.8"/><rect x="12.5" y="12.5" width="9" height="8" rx="1.8"/><rect x="7.5" y="3.5" width="9" height="8" rx="1.8" opacity=".55"/>',
};

/** Die Apps von JulOS: Zeichen und tiefer Ton der Kachel. Farben nach dem Besitzer: violett Verbindungen, gruen Hosts, bernstein Dateien, grau Einstellungen, beere System. */
const TILES = {
  connections: ['conn', '#5b4fd6'], hosts: ['host', '#1d8352'], files: ['files', '#b86e00'], settings: ['settings', '#5d6378'], system: ['system', '#b0306a'],
  launcher: ['apps', '#3d63c9'], apps: ['store', '#7a3fc8'], claude: ['spark', '#bf5528'], codex: ['code', '#2b7660'],
  widgets: ['widgets', '#1b7aa3'], caddy: ['globe', '#12806c'], ddns: ['ddns', '#2a72c4'], docker: ['containers', '#1d6fc4'],
};
/** Kachel der Linux-Programme ohne eigenes Symbol: neutral wie die Kacheln der Programme selbst */
export const NEUTRAL = ['apps', '#6b7086'];

/** Zeichen und Ton einer App; eine unbekannte bekommt das neutrale Raster */
export const appTile = (id) => { const [glyph, tone] = TILES[id] || NEUTRAL; return { glyph, tone }; };
export const hasAppTile = (id) => Object.hasOwn(TILES, id);

/* Apps der Familie (Anmelde-Zentrale) haben kein eigenes Zeichen bei JulOS: ihre Kachel traegt den ersten Buchstaben, der Ton kommt fest aus der Kennung */
const FAMILY_TONES = ['#5b4fd6', '#1d8352', '#b86e00', '#b0306a', '#1b7aa3', '#bf5528', '#2b7660', '#7a3fc8'];
const toneOf = (id) => { let h = 0; for (const ch of String(id)) h = (h * 31 + ch.charCodeAt(0)) >>> 0; return FAMILY_TONES[h % FAMILY_TONES.length]; };
/* Apps der Familie mit eigenem Bild (icons/family/<Schluessel>.webp, docs/ICONS.md). Gefunden ueber die Kennung der App in der Anmelde-Zentrale oder ihren Namen,
 * klein und ohne Zeichen ausser Buchstaben und Ziffern; die alten Namen (Jularr, FullWorth, JuNotes) zeigen auf die neuen. */
const FAMILY_IMAGES = new Set(['arr', 'worth', 'notes', 'caddy', 'calendar', 'finance', 'pages', 'todo', 'drift', 'cook', 'drive', 'photos', 'health', 'life',
  'pantry', 'paper', 'piano', 'receipts', 'renovate', 'wishlist', 'watch', 'read', 'ani', 'home']);
const FAMILY_ALIASES = { jularr: 'arr', fullworth: 'worth', junotes: 'notes', kalender: 'calendar', finanzen: 'finance', kochen: 'cook', fotos: 'photos', wunschliste: 'wishlist' };
const famKey = (v) => { const k = String(v || '').toLowerCase().replace(/[^a-z0-9]/g, ''); const a = FAMILY_ALIASES[k] || k; return FAMILY_IMAGES.has(a) ? a : null; };
/** Der Schluessel des Bildes einer App der Familie, oder null (dann Buchstabe) */
export const familyImageKey = (app) => famKey(app?.id) || famKey(app?.name);

/** Kachel einer App der Familie: ihr Bild, sonst der Buchstabe in ihrem Ton (esc: der Name kommt vom Server) */
export function familyTileHtml(app, esc, cls = 'dk-ti') {
  const key = familyImageKey(app);
  if (key && hasSym('family', key)) return `<span class="${cls} dk-img dk-fam">${symHtml('family', key)}</span>`;
  const letter = (String(app.name || '?').trim()[0] || '?').toUpperCase();
  return `<span class="${cls} dk-at dk-fam" style="--at:${toneOf(app.id)}"><b>${esc(letter)}</b></span>`;
}

/** Das SVG eines Zeichens (gefuellt, currentColor); cls: zusaetzliche Klasse */
export const appGlyph = (key, cls = '') => `<svg class="ag${cls ? ' ' + cls : ''}" viewBox="0 0 24 24" aria-hidden="true">${APP_GLYPHS[key] || ''}</svg>`;

/** Apps mit einem fertigen Bild (gläserne Kachel, vom Besitzer freigegeben, docs/ICONS.md): icons/app/<id>.webp. Die anderen zeigen weiter die gezeichnete Kachel. */
export const IMAGE_TILES = new Set(['launcher', 'connections', 'hosts', 'files', 'settings', 'apps', 'system', 'widgets', 'caddy', 'ddns', 'docker', 'claude', 'codex']);

/** Die Kachel einer App als HTML: das Bild der App, sonst Stil C (helle Flaeche im Ton der App, das Zeichen im tiefen Ton). cls: Klassen fuer die Groesse (dk-ti) */
export function appTileHtml(id, cls = 'dk-ti') {
  if (IMAGE_TILES.has(id)) return `<span class="${cls} dk-img">${symHtml('app', id)}</span>`;
  const { glyph, tone } = appTile(id);
  return `<span class="${cls} dk-at" style="--at:${tone}">${appGlyph(glyph)}</span>`;
}
