import { PICK_KEYS, GLYPH_LABEL, glyph, connectionIcon, hasPicture, pictureHtml } from './icons.js';
import { withOverride } from './appearance.js';
import { t } from './i18n.js';

/* =====================================================================
 * Symbol einer Verbindung waehlen (docs/ICONS.md): eine Zeile im Dialog der Verbindung (index.html, #connIconRow) mit Vorschau, "Aendern ..." (die Bilder der Familie) und "Automatisch" (zurueck auf die Zuordnung aus icons.js). Gilt sofort und auf allen Geraeten: gespeichert wird im Aussehen
 * (appearance.icons.over), nicht in der Verbindung. Gemeinsam fuer Handy und Desktop.
 * ===================================================================== */
const $ = (s) => document.querySelector(s);

/** @param {{getAppearance: () => object, setAppearance: (a: object) => void, hosts: () => object[]}} o @returns {{show: (conn: object|null) => void}} */
export function initIconPicker({ getAppearance, setAppearance, hosts }) {
  const row = $('#connIconRow'), prev = $('#connIconPrev'), pick = $('#connIconPick');
  let conn = null, open = false;

  function draw() {
    const i = connectionIcon(conn, hosts(), getAppearance());
    prev.innerHTML = hasPicture(i.key) ? pictureHtml(i.key) : glyph(i.key); prev.classList.toggle('pic', hasPicture(i.key)); prev.style.setProperty('--g1', i.g[0]); prev.style.setProperty('--g2', i.g[1]);
    $('#connIconAuto').hidden = i.auto;
    $('#connIconChange').setAttribute('aria-expanded', String(open));
    pick.hidden = !open;
    if (!open) return;
    pick.innerHTML = `<div class="glyphs" role="radiogroup" aria-label="${t('ico.title')}">${PICK_KEYS.map((k) => `<button type="button" class="pk pic" role="radio" aria-checked="${k === i.key}" data-k="${k}" aria-label="${t(GLYPH_LABEL[k])}" title="${t(GLYPH_LABEL[k])}">${hasPicture(k) ? pictureHtml(k) : glyph(k)}</button>`).join('')}</div>`;
  }
  pick.addEventListener('click', (e) => {
    const b = e.target.closest('[data-k]'); if (!b || !conn) return;
    setAppearance(withOverride(getAppearance(), conn.id, { k: b.dataset.k }));       // nur das Symbol: die Bilder tragen ihre Farbe selbst (Punkt 21)
    draw();
  });
  $('#connIconChange').addEventListener('click', () => { open = !open; draw(); });
  $('#connIconAuto').addEventListener('click', () => { if (!conn) return; setAppearance(withOverride(getAppearance(), conn.id, null)); open = false; draw(); });
  return {
    /** Beim Oeffnen des Dialogs: conn = die Verbindung (null bei einer neuen: sie hat noch keine Kennung, die Zeile bleibt weg) */
    show(c) { conn = c; open = false; row.hidden = !c; if (c) draw(); },
  };
}
