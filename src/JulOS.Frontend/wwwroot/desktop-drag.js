/* =====================================================================
 * Ziehen und Ablegen auf dem Desktop (docs/SHELL-UMBAU.md Punkt 13): Symbole im Dock, auf dem Desktop und in der App "Apps".
 * Jedes Element mit data-drag laesst sich ziehen. Maus: nach 5 px Weg mit gedrueckter Taste. Finger (Tablet): nach 500 ms Druecken; wer dann loslaesst,
 * ohne zu ziehen, bekommt das Kontextmenue (wie das lange Druecken sonst). Waehrend des Ziehens folgt ein Abbild dem Zeiger; was beim Loslassen passiert,
 * sagt drop(el, x, y). Der Klick nach einem Ziehen wird geschluckt. Nur das Verdrahten, keine Regeln (die stehen in desktop-apps.js und desktop-icons.js).
 * ===================================================================== */

const MOUSE_SLOP = 5, TOUCH_DELAY = 500, TOUCH_SLOP = 10;

/**
 * @param {{ layer: Element, ghost: (el: Element) => string, begin?: (el: Element) => void, move?: (el: Element, x: number, y: number) => void,
 *           drop: (el: Element, x: number, y: number) => void, end?: () => void }} h
 * layer: wohin das Abbild kommt (#desktop, dort gelten die Farben der Kacheln); ghost: HTML des Abbilds (aus dem Code, kein Text von aussen ungeprueft); begin, move, end: fuer die Hinweise (Dock zeigen, Ziel markieren)
 */
export function createDrag(h) {
  let press = null, drag = null, swallowUntil = 0;
  const clear = () => { if (press && press.timer) clearTimeout(press.timer); press = null; };

  function start(x, y) {
    const el = press.el;
    const g = document.createElement('div'); g.className = 'dk-ghost'; g.innerHTML = h.ghost(el); g.setAttribute('aria-hidden', 'true');
    h.layer.appendChild(g);
    drag = { el, g, moved: press.type !== 'touch', type: press.type };
    el.classList.add('dk-dragging');
    if (press.type === 'touch' && navigator.vibrate) navigator.vibrate(12);
    if (h.begin) h.begin(el);
    place(x, y);
  }
  function place(x, y) { drag.g.style.transform = `translate(${x}px, ${y}px)`; if (h.move) h.move(drag.el, x, y); }
  function finish(x, y, cancel) {
    const d = drag; drag = null; clear();
    if (!d) return;
    d.g.remove(); d.el.classList.remove('dk-dragging');
    swallowUntil = performance.now() + 400;
    if (cancel) { if (h.end) h.end(); return; }
    if (!d.moved) {          // Finger gedrueckt und still losgelassen: das Kontextmenue, wie sonst beim langen Druecken
      d.el.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 2 }));
      if (h.end) h.end();
      return;
    }
    h.drop(d.el, x, y);
    if (h.end) h.end();
  }

  document.addEventListener('pointerdown', (e) => {
    const el = e.target.closest && e.target.closest('[data-drag]');
    if (!el || !e.isPrimary || (e.pointerType === 'mouse' && e.button !== 0)) return;
    clear();
    press = { el, x: e.clientX, y: e.clientY, id: e.pointerId, type: e.pointerType };
    if (e.pointerType === 'touch') press.timer = setTimeout(() => { if (press) { press.timer = null; start(press.x, press.y); } }, TOUCH_DELAY);
  }, true);
  document.addEventListener('pointermove', (e) => {
    if (!press || e.pointerId !== press.id) return;
    const dist = Math.hypot(e.clientX - press.x, e.clientY - press.y);
    if (!drag) {
      if (press.type === 'touch') { if (dist > TOUCH_SLOP) clear(); return; }          // vor der Zeit bewegt: kein Ziehen (Wischen, Rollen)
      if (dist < MOUSE_SLOP || !(e.buttons & 1)) return;
      start(e.clientX, e.clientY);
    }
    if (dist > TOUCH_SLOP) drag.moved = true;
    e.preventDefault();
    place(e.clientX, e.clientY);
  }, true);
  document.addEventListener('pointerup', (e) => { if (press && e.pointerId === press.id) finish(e.clientX, e.clientY, false); }, true);
  document.addEventListener('pointercancel', (e) => { if (press && e.pointerId === press.id) finish(e.clientX, e.clientY, true); }, true);
  document.addEventListener('keydown', (e) => { if (drag && e.key === 'Escape') { e.stopPropagation(); finish(0, 0, true); } }, true);
  // der Klick nach dem Ziehen gehoert dazu: er oeffnet nichts
  document.addEventListener('click', (e) => { if (performance.now() < swallowUntil) { swallowUntil = 0; e.preventDefault(); e.stopPropagation(); } }, true);
  // ein Finger auf einem ziehbaren Element: das Druecken gehoert dem Ziehen, nicht dem Rechtsklick des Browsers
  document.addEventListener('contextmenu', (e) => { if (e.isTrusted && press && press.type === 'touch') e.preventDefault(); }, true);

  return { active: () => !!drag };
}
