/* =====================================================================
 * Welche Oberflaeche beim Laden der Seite (docs/SHELL-UMBAU.md, Punkt 8). Nur Rechnen, kein DOM: shell.js misst und fragt, hier wird entschieden.
 *   'desktop'  breiter Bildschirm mit Maus (desktop.js)
 *   'tablet'   breiter Touch-Bildschirm: dieselbe Desktop-Oberflaeche in der Touch-Variante (desktop.js mit html.dk-touch)
 *   'phone'    alles andere (mobile.js)
 * Entschieden wird nur beim Laden: dreht man ein Tablet hochkant unter 1000 px, bleibt die Oberflaeche bis zum naechsten Laden, wie sie ist.
 * Getestet in tests/frontend/shell-pick.test.mjs.
 * ===================================================================== */

/** Ab dieser Breite (CSS-Pixel) gibt es die Desktop-Oberflaeche */
export const WIDE_MIN = 1000;
/** localStorage-Schluessel der Wahl "Tablet" unter Darstellung: 'phone' = Handy-Ansicht; fehlt er, gilt der Desktop */
export const TABLET_PREF_KEY = 'pd.shell.tablet';

/**
 * @param {{ force?: { phone?: boolean, desktop?: boolean, tablet?: boolean }, width: number, fine: boolean, coarse: boolean, tabletPref?: string }} d
 *   force: ?phone, ?desktop, ?tablet in der Adresse (zum Testen; ?tablet tut so, als waere das Geraet ein Touch-Tablet); fine: (pointer: fine) ist der Hauptzeiger; coarse: (pointer: coarse)
 * @returns {'desktop' | 'tablet' | 'phone'}
 */
export function pickShell({ force = {}, width, fine, coarse, tabletPref } = {}) {
  const wide = width >= WIDE_MIN;
  if (force.phone) return 'phone';
  if (force.tablet) return !wide || tabletPref === 'phone' ? 'phone' : 'tablet';   // so tun, als waere es ein Touch-Tablet (zum Pruefen ohne Touch); die Wahl "Tablet" gilt
  if (force.desktop) return !wide ? 'phone' : coarse && !fine ? 'tablet' : 'desktop';   // ?desktop erzwingt den Desktop, auf Touch in der Touch-Variante
  if (!wide) return 'phone';
  if (fine) return 'desktop';                                               // Laptop mit Touchscreen: der Hauptzeiger ist die Maus
  if (coarse) return tabletPref === 'phone' ? 'phone' : 'tablet';
  return 'phone';
}

/** Kann dieses Geraet ein Tablet sein (Touch als Hauptzeiger, die lange Seite mindestens 1000 px)? Dann zeigen die Einstellungen die Wahl "Tablet". */
export function tabletCapable({ fine, coarse, screenMax }) { return !!coarse && !fine && screenMax >= WIDE_MIN; }

/** Gespeicherte Wahl: 'phone' oder 'desktop' (Vorgabe) */
export const normalizeTabletPref = (v) => (v === 'phone' ? 'phone' : 'desktop');
