/* =====================================================================
 * Tasten des Terminals wie im Windows Terminal (docs/SHELL-UMBAU.md Punkt 20), reine Entscheidung ohne DOM (Tests: tests/frontend/term-keys.test.mjs).
 * termKey gibt fuer ein Tastenereignis die Aktion zurueck oder null (dann geht die Taste wie sonst an die Shell).
 * Bewusst NICHT belegt: Strg+T, Strg+W, Strg+N. In der Shell heissen sie "Zeichen tauschen", "Wort loeschen" und "naechste Zeile"; und ein Browser-Tab nimmt sie sich ohnehin.
 * Strg+V fuegt immer ein (wie das Windows Terminal), auch wenn ein Programm es selbst haette (vim: Blockmodus dann ueber Strg+Q).
 * ===================================================================== */

const ARROW = { arrowleft: 'left', arrowright: 'right', arrowup: 'up', arrowdown: 'down' };

/**
 * e: { key, ctrlKey, shiftKey, altKey, metaKey }; state: { hasSelection }.
 * Aktionen: copy, paste, search, zoom (delta 1, -1 oder 0 = zuruecksetzen), newTab, nextTab, prevTab, tab (index), closePane, split (dir 'auto' | 'right' | 'down'),
 * focus (dir), resize (dir). Rueckgabe { a, ...Angaben } oder null.
 */
export function termKey(e, state = {}) {
  const k = String(e.key || '').toLowerCase();
  const ctrl = !!e.ctrlKey, shift = !!e.shiftKey, alt = !!e.altKey, meta = !!e.metaKey;

  // Kopieren und Einfuegen
  if (ctrl && shift && !alt && k === 'c') return { a: 'copy' };
  if (ctrl && !shift && !alt && k === 'insert') return { a: 'copy' };
  if (meta && !ctrl && !shift && !alt && k === 'c' && state.hasSelection) return { a: 'copy' };
  if (ctrl && !shift && !alt && !meta && k === 'c' && state.hasSelection) return { a: 'copy', thenClear: true };       // ohne Auswahl bleibt es ^C
  if (ctrl && !alt && (k === 'v')) return { a: 'paste' };                                                              // mit und ohne Umschalt
  if (shift && !ctrl && !alt && k === 'insert') return { a: 'paste' };

  // Suchen und Schriftgroesse
  if (ctrl && shift && !alt && k === 'f') return { a: 'search' };
  if (ctrl && !alt && !meta && (k === '=' || k === '+')) return { a: 'zoom', delta: 1 };
  if (ctrl && !alt && !meta && (k === '-' || k === '_')) return { a: 'zoom', delta: -1 };
  if (ctrl && !shift && !alt && !meta && k === '0') return { a: 'zoom', delta: 0 };

  // Tabs
  if (ctrl && shift && !alt && k === 't') return { a: 'newTab' };
  if (ctrl && shift && !alt && k === 'w') return { a: 'closePane' };
  if (ctrl && !alt && k === 'tab') return { a: shift ? 'prevTab' : 'nextTab' };
  if (ctrl && shift && !alt && /^[1-9]$/.test(k)) return { a: 'tab', index: Number(k) - 1 };

  // Bereiche: Alt+Umschalt+D teilt (abwechselnd nebeneinander und untereinander), Alt+Umschalt+Plus rechts, Alt+Umschalt+Minus darunter
  if (alt && shift && !ctrl && k === 'd') return { a: 'split', dir: 'auto' };
  if (alt && shift && !ctrl && (k === '+' || k === '=')) return { a: 'split', dir: 'right' };
  if (alt && shift && !ctrl && (k === '-' || k === '_')) return { a: 'split', dir: 'down' };
  if (alt && !ctrl && !meta && ARROW[k]) return { a: shift ? 'resize' : 'focus', dir: ARROW[k] };

  return null;
}

/** Das Rad mit Strg aendert die Schriftgroesse: +1 beim Hochrollen, -1 beim Runterrollen, sonst null */
export const wheelZoom = (e) => (e.ctrlKey && e.deltaY ? (e.deltaY < 0 ? 1 : -1) : null);

/**
 * Suche im Verlauf: lines = Zeilentexte von oben nach unten; sucht ab (row, col) vorwaerts oder rueckwaerts, ohne Gross und Klein, mit Umlauf.
 * Gibt { row, col, length } oder null. from = { row, col } ist die Stelle hinter dem letzten Treffer (vorwaerts) oder davor (rueckwaerts).
 */
export function findInLines(lines, query, from, backwards = false) {
  const q = String(query || '').toLowerCase();
  if (!q || !lines.length) return null;
  const n = lines.length;
  const at = (r) => String(lines[r] || '').toLowerCase();
  if (!backwards) {
    for (let i = 0; i <= n; i++) {
      const r = (from.row + i) % n;
      const start = i === 0 ? from.col : 0;
      const c = at(r).indexOf(q, start);
      if (c >= 0 && (i < n || c < from.col)) return { row: r, col: c, length: q.length };
    }
    return null;
  }
  for (let i = 0; i <= n; i++) {
    const r = (from.row - i + n * 2) % n;
    const text = at(r);
    const limit = i === 0 ? from.col - 1 : text.length;
    const c = limit < 0 ? -1 : text.lastIndexOf(q, limit);
    if (c >= 0 && (i < n || c > from.col - 1)) return { row: r, col: c, length: q.length };
  }
  return null;
}

/** OSC 52 (Zwischenablage setzen): "c;BASE64". Nur Schreiben; die Abfrage ("?") und alles Unklare gibt null. Hoechstens 100 KB Text. */
export const OSC52_MAX = 100 * 1024;
export function parseOsc52(data) {
  const s = String(data || '');
  const i = s.indexOf(';');
  if (i < 0) return null;
  const payload = s.slice(i + 1);
  if (!payload || payload === '?' || payload.length > Math.ceil(OSC52_MAX * 4 / 3) + 4) return null;
  try {
    const bin = atob(payload);
    if (bin.length > OSC52_MAX) return null;
    const text = new TextDecoder('utf-8', { fatal: true }).decode(Uint8Array.from(bin, (ch) => ch.charCodeAt(0)));
    return text ? { text } : null;
  } catch { return null; }
}

/** Fragt das Einfuegen nach? Nur bei mehr als einer Zeile (ein Zeilenende am Ende zaehlt nicht mit) */
export const pasteNeedsConfirm = (text) => String(text || '').replace(/[\r\n]+$/, '').split(/\r\n|\r|\n/).length > 1;
