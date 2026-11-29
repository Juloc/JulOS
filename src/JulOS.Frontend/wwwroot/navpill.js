/* Die schwebende Pille des Handy-Menues (docs/SHELL-UMBAU.md Punkt 16): das Muster aus base 0.4 ("the menu on a phone"), als eigener Code nachgebaut,
 * weil JulOS das UI-Kit der Base nicht laedt. Die Namen folgen der Base (fades, centre), damit spaetere Aenderungen dort vergleichbar bleiben.
 * Rein: keine DOM-Zugriffe ausser ueber die uebergebenen Zahlen, darum in tests/frontend/navpill.test.mjs geprueft. */

/** Welche Raender ausblenden: links, wenn schon gewischt wurde, rechts, wenn noch Orte verborgen sind (4 px Spiel wie in der Base) */
export function fades(scrollLeft, scrollWidth, clientWidth) {
  return { left: scrollLeft > 4, right: scrollLeft < scrollWidth - clientWidth - 4 };
}

/** Der Wert fuer scrollLeft, der den aktuellen Ort in die Mitte stellt (begrenzt auf das, was die Leiste scrollen kann) */
export function centre(scrollLeft, scrollWidth, clientWidth, itemLeft, itemWidth, stripLeft) {
  const want = scrollLeft + itemLeft - stripLeft - (clientWidth - itemWidth) / 2;
  return Math.max(0, Math.min(scrollWidth - clientWidth, Math.round(want)));
}

/** Ein Feld, in das man tippt (dann steht die Tastatur offen und die Pille tritt zurueck): Textfelder, Textbereiche, editierbare Elemente */
const TYPED = new Set(['text', 'search', 'email', 'url', 'tel', 'password', 'number', '']);
export function isTyping(el) {
  if (!el || !el.tagName) return false;
  if (el.isContentEditable) return true;
  if (el.tagName === 'TEXTAREA') return !el.readOnly;
  if (el.tagName !== 'INPUT' || el.readOnly || el.disabled) return false;
  return TYPED.has(String(el.getAttribute('type') || '').toLowerCase());
}

/** Zahl am Ort: leer bei 0, sonst die Zahl, ab 100 "99+" */
export const badgeCount = (n) => (n > 0 ? (n > 99 ? '99+' : String(n)) : '');
