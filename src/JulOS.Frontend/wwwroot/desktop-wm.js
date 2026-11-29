import { zoneRect, zoneAt, snapStep, resizeRect, dragPosition, unsnapAt, nextWindow, LAYOUTS } from './desktop-snap.js';
import { resolveBindings, matchBinding, firesInTextField, moveKey, bindingLabel } from './desktop-keys.js';
import { t, tk } from './i18n.js';

/* =====================================================================
 * Fenstermanager, Teil mit dem Browser (docs/MULTI-SCREEN.md, Schritt 1): Ziehen mit Einrasten (Vorschau, Haelfte, Viertel, maximieren), Tastatur wie bei Windows
 * (Strg+Alt statt der Windows-Taste, die dem Betriebssystem gehoert), Maustasten 4 und 5 (zurueck und vor) im Fenster mit dem Fokus.
 * Gerechnet wird in desktop-snap.js und desktop-keys.js (getestet); hier steht nur das Verdrahten. desktop.js legt den Fenstermanager mit createWM an und gibt ihm, was es
 * ueber Fenster weiss (h): root, wins, barH, view(), area(), fit(), focusWin, minimizeWin, restoreWin, closeWin, rootOf, setMax(w, an), saveRect, keysToRemote(), notify, ls;
 * fuer das Tablet (Touch-Variante) touch (groessere Auswahl) und snapEdge (breiterer Rand zum Einrasten, Pixel).
 * canFull(w): darf das Fenster "full" (docs/SHELL-UMBAU.md Punkt 10 und 12: ohne Rahmen unter der Systemleiste; jedes Fenster ausser einem Dialog)? setMax(w, an, full) setzt dann beides.
 * Ein Fenster hat hier zwei Felder: snap (null oder die Zone, in der es steht) und restore (das Rechteck davor, solange es eingerastet oder maximiert ist).
 * ===================================================================== */

const KEY_STEP = 32, MOVE_STEP = 24;     // Pixel je Tastendruck: Groesse, Verschieben
const CHOOSER_DELAY = 400, CHOOSER_LEAVE = 250;   // Verweilen auf der Maximieren-Taste bis zur Auswahl; Gnadenfrist, wenn die Maus von der Taste in die Auswahl wechselt
const CELL_MOUSE = { w: 64, h: 42, gap: 2 }, CELL_TOUCH = { w: 150, h: 100, gap: 4 };   // ein Raster der Auswahl; auf dem Tablet so gross, dass ein Drittel 44 px breit ist
const LAYOUT_LABEL = { halves: tk('desktop.layoutHalves'), quarters: tk('desktop.layoutQuarters'), thirds: tk('desktop.layoutThirds'), twoOne: tk('desktop.layoutTwoOne'), oneTwo: tk('desktop.layoutOneTwo'), max: tk('desktop.layoutMax') };
const ZONE_LABEL = { left: tk('desktop.snapLeft'), right: tk('desktop.snapRight'), tl: tk('desktop.zoneTl'), tr: tk('desktop.zoneTr'), bl: tk('desktop.zoneBl'), br: tk('desktop.zoneBr'),
  l3: tk('desktop.zoneL3'), c3: tk('desktop.zoneC3'), r3: tk('desktop.zoneR3'), l23: tk('desktop.zoneL23'), r23: tk('desktop.zoneR23'), max: tk('desktop.layoutMax') };
const DRAG_START = 4;                    // ein eingerastetes Fenster loest sich erst nach so viel Bewegung (sonst finge ein Doppelklick an zu ziehen)
const MODIFIER_CODE = /^(Shift|Control|Alt|Meta)(Left|Right)$/;

export function createWM(h) {
  const CELL = h.touch ? CELL_TOUCH : CELL_MOUSE;
  const windows = () => [...h.wins.values()].filter((w) => !w.dialog && (!h.inSpace || h.inSpace(w)));      // nur die der aktuellen Arbeitsflaeche
  const activeAny = () => [...h.wins.values()].find((w) => w.el.classList.contains('active') && !w.minimized) || null;
  const activeWin = () => { const a = activeAny(); return a && !a.dialog ? a : null; };
  const inline = (w) => ({ x: parseFloat(w.el.style.left) || 0, y: parseFloat(w.el.style.top) || 0, w: parseFloat(w.el.style.width) || w.el.offsetWidth, h: parseFloat(w.el.style.height) || w.el.offsetHeight });
  const shown = (w) => ({ x: w.el.offsetLeft, y: w.el.offsetTop, w: w.el.offsetWidth, h: w.el.offsetHeight });
  const place = (w, r) => Object.assign(w.el.style, { left: r.x + 'px', top: r.y + 'px', width: r.w + 'px', height: r.h + 'px' });
  const minSize = (w) => ({ w: w.opts.minW || 320, h: w.opts.minH || 220 });
  const bounds = () => { const v = h.view(); return { x: 0, y: h.barH, w: v.w, h: v.h - h.barH }; };
  const zoneOf = (w) => (w.maximized ? 'max' : w.snap || null);

  /* ---------- Zustand eines Fensters: frei, eingerastet oder maximiert ---------- */
  /** Der Fenstermanager vergisst Einrasten und Maximieren, ohne die Groesse zu aendern (das Fenster wird von Hand veraendert) */
  function forget(w) { if (w.maximized) h.setMax(w, false); w.snap = null; w.restore = null; }
  /** Zurueck auf Ort und Groesse vor dem Einrasten */
  function unsnap(w) {
    if (!w.maximized && !w.snap) return;
    const r = w.restore; forget(w);
    if (r) place(w, h.fit(r, minSize(w).w, minSize(w).h));
    h.saveRect(w);
  }
  /** Eine Zone (siehe desktop-snap.js ZONES), 'full' (maximiert ohne Rahmen, nur wo canFull), 'restore' oder 'minimize' auf ein Fenster anwenden */
  function apply(w, zone) {
    if (!w || w.dialog || !zone) return;
    if (w.immersive && zone !== 'max' && h.leaveImmersive) { h.leaveImmersive(w); if (zone === 'restore') return; }      // erst aus Immersiv heraus (das stellt den Zustand davor her)
    if (zone === 'minimize') { h.minimizeWin(w); const next = [...windows()].filter((o) => !o.minimized).sort((a, b) => b.el.style.zIndex - a.el.style.zIndex)[0]; if (next) h.focusWin(next); return; }
    if (w.minimized) h.restoreWin(w);
    if (zone === 'restore') { unsnap(w); h.focusWin(w); return; }
    if (!w.restore) w.restore = inline(w);          // der freie Zustand, zu dem "wiederherstellen" zurueckkehrt (inline: bei maximiert stehen dort noch Ort und Groesse davor)
    if (zone === 'full' && !(h.canFull && h.canFull(w))) zone = 'max';
    if (zone === 'max' || zone === 'full') { w.snap = null; h.setMax(w, true, zone === 'full'); }
    else { h.setMax(w, false); w.snap = zone; place(w, zoneRect(zone, h.area())); }
    h.focusWin(w);
  }
  const step = (w, dir) => apply(w, snapStep(zoneOf(w), dir));
  /** Maximieren-Taste und Doppelklick auf die Titelleiste: eingerastet oder maximiert heisst zurueck, frei heisst maximieren (eine Desktop-Sitzung: full) */
  const toggleMax = (w) => apply(w, zoneOf(w) ? 'restore' : h.canFull && h.canFull(w) ? 'full' : 'max');
  /** Die Anzeige wird kleiner oder groesser: ein eingerastetes Fenster bleibt in seiner Zone */
  function reflow(w) { if (w.snap) place(w, zoneRect(w.snap, h.area())); }

  function resizeKey(w, dir) {
    if (w.maximized) return;
    if (w.snap) { w.snap = null; w.restore = null; }                 // von Hand veraendert: gilt nicht mehr als eingerastet
    place(w, resizeRect(shown(w), dir, KEY_STEP, minSize(w), bounds()));
    h.saveRect(w);
  }
  function cycle(dir) {
    const a = activeAny(), ids = windows().map((w) => w.id);
    const target = h.wins.get(nextWindow(ids, a ? h.rootOf(a).id : null, dir));
    if (target) { if (target.minimized) h.restoreWin(target); else h.focusWin(target); }
  }

  /* ---------- Ziehen mit Einrasten ---------- */
  let preview = null;
  function showPreview(w, zone) {
    if (!preview) { preview = document.createElement('div'); preview.className = 'dk-snapprev'; preview.setAttribute('aria-hidden', 'true'); h.root.appendChild(preview); }
    if (zone) {
      const r = zoneRect(zone, h.area());
      Object.assign(preview.style, { left: r.x + 'px', top: r.y + 'px', width: r.w + 'px', height: r.h + 'px', zIndex: String(Math.max(1, (parseInt(w.el.style.zIndex, 10) || 2) - 1)) });
    }
    preview.classList.toggle('on', !!zone);
  }
  function wireDrag(w, head) {
    head.addEventListener('pointerdown', (ev) => {
      if (ev.button !== 0 || ev.target.closest('button, input')) return;
      ev.preventDefault();
      const x0 = ev.clientX, y0 = ev.clientY;
      let sx = x0, sy = y0, origin = inline(w), zone = null;
      let started = !(w.maximized || w.snap);     // ein freies Fenster folgt sofort, ein eingerastetes erst nach ein paar Pixeln
      const begin = () => { w.el.classList.add('dragging'); h.root.classList.add('dk-moving'); };
      head.setPointerCapture(ev.pointerId);
      if (started) begin();
      const move = (m) => {
        if (!started) {
          if (Math.hypot(m.clientX - x0, m.clientY - y0) < DRAG_START) return;
          started = true; begin();
          // an der Titelleiste aus Maximiert oder Einrasten gezogen: alte Groesse zurueck, der Griff bleibt an derselben Stelle der Breite
          const cur = shown(w), r = unsnapAt(w.restore || { w: Math.min(cur.w, 900), h: Math.min(cur.h, 600) }, cur, m.clientX);
          forget(w); place(w, h.fit(r, minSize(w).w, minSize(w).h));
          origin = inline(w); sx = m.clientX; sy = m.clientY;
        }
        const p = dragPosition(origin, { dx: m.clientX - sx, dy: m.clientY - sy }, { w: w.el.offsetWidth }, h.view(), { barH: h.barH });
        w.el.style.left = p.x + 'px'; w.el.style.top = p.y + 'px';
        if (!w.dialog) { zone = zoneAt({ x: m.clientX, y: m.clientY }, h.area(), { edge: h.snapEdge || 8 }); showPreview(w, zone); }
      };
      const up = (e) => {
        head.removeEventListener('pointermove', move); head.removeEventListener('pointerup', up); head.removeEventListener('pointercancel', up);
        w.el.classList.remove('dragging'); h.root.classList.remove('dk-moving');
        if (preview) preview.classList.remove('on');
        if (!started) return;
        if (zone && e.type === 'pointerup') apply(w, zone); else h.saveRect(w);
      };
      head.addEventListener('pointermove', move); head.addEventListener('pointerup', up); head.addEventListener('pointercancel', up);
    });
  }

  /* ---------- Auswahl an der Maximieren-Taste (docs/SHELL-UMBAU.md, Punkt 1) ----------
   * 400 ms ueber der Taste: ein kleines Feld mit den Layouts (LAYOUTS in desktop-snap.js), jedes als Raster; ein Klick auf ein Feld rastet das Fenster dort ein.
   * Es geht zu, wenn die Maus es verlaesst. Mit der Tastatur: Enter auf der Taste gedrueckt halten, oder im Fenstermenue "Anordnen …"; dann Pfeile, Enter, Escape.
   * h.chooserExtras(w) kann weitere Felder anhaengen ({ id, label, run }, zum Beispiel "Immersiv" fuer ein Fernfenster). */
  let chooser = null;            // { el, w, btn, leave }
  function closeChooser(refocus = false) {
    if (!chooser) return;
    const c = chooser; chooser = null;
    clearTimeout(c.leave); c.el.remove();
    if (refocus && c.btn.isConnected) c.btn.focus({ preventScroll: true });
    if (h.syncKeys) h.syncKeys();                 // ein Fernfenster bekommt die Tasten zurueck
  }
  function chooserCell(zone, label, run) {
    const b = document.createElement('button');
    b.type = 'button'; b.className = 'dk-scell'; b.dataset.zone = zone; b.setAttribute('role', 'menuitem'); b.setAttribute('aria-label', label); b.title = label;
    const r = zoneRect(zone, { x: 0, y: 0, w: CELL.w, h: CELL.h });
    Object.assign(b.style, { left: r.x + CELL.gap / 2 + 'px', top: r.y + CELL.gap / 2 + 'px', width: r.w - CELL.gap + 'px', height: r.h - CELL.gap + 'px' });
    b.addEventListener('click', () => { closeChooser(); run(); });
    return b;
  }
  function openChooser(w, btn, withKeys = false) {
    closeChooser();
    if (!w || w.dialog || !h.wins.has(w.id)) return;
    const el = document.createElement('div');
    el.className = 'dk-snapchoose'; el.setAttribute('role', 'menu'); el.setAttribute('aria-label', t('desktop.arrange'));
    const current = w.full ? 'full' : zoneOf(w);          // full ist kein Feld der Raster (es hat ein eigenes, chooserExtras)
    for (const l of LAYOUTS) {
      const g = document.createElement('div'); g.className = 'dk-slay'; g.setAttribute('role', 'group'); g.setAttribute('aria-label', t(LAYOUT_LABEL[l.id]));
      for (const z of l.zones) { const c = chooserCell(z, t(ZONE_LABEL[z]), () => apply(w, z)); if (z === current) c.classList.add('on'); g.appendChild(c); }
      el.appendChild(g);
    }
    for (const x of (h.chooserExtras ? h.chooserExtras(w) : [])) {
      const g = document.createElement('div'); g.className = 'dk-slay dk-slay-x';
      const c = chooserCell('max', x.label, x.run); c.dataset.zone = x.id; c.classList.toggle('on', !!x.on); c.innerHTML = x.icon || '';
      g.appendChild(c); el.appendChild(g);
    }
    h.root.appendChild(el);
    const r = btn.getBoundingClientRect(), v = h.view();
    el.style.left = Math.max(8, Math.min(r.right - el.offsetWidth, v.w - el.offsetWidth - 8)) + 'px';
    el.style.top = Math.min(r.bottom + 6, Math.max(h.barH, v.h - el.offsetHeight - 8)) + 'px';
    el.style.zIndex = String((parseInt(w.el.style.zIndex, 10) || 10) + 1);
    chooser = { el, w, btn, leave: null };
    if (h.syncKeys) h.syncKeys();                 // solange die Auswahl offen ist, gehen die Tasten nicht an ein Fernfenster
    // Die Maus verlaesst Feld und Taste: nach einer kurzen Frist zu (so bleibt der Weg von der Taste ins Feld frei)
    const stay = () => { if (chooser && chooser.el === el) { clearTimeout(chooser.leave); chooser.leave = null; } };
    const go = (e) => { if (e.pointerType === 'mouse' && chooser && chooser.el === el && !chooser.leave) chooser.leave = setTimeout(() => closeChooser(), CHOOSER_LEAVE); };
    el.addEventListener('pointerenter', stay); el.addEventListener('pointerleave', go);
    btn.addEventListener('pointerenter', stay); btn.addEventListener('pointerleave', go);
    const cells = () => [...el.querySelectorAll('.dk-scell')];
    el.addEventListener('keydown', (e) => {
      const list = cells(), i = list.indexOf(document.activeElement);
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); closeChooser(true); return; }
      const d = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key];
      if (!d) return;
      e.preventDefault(); e.stopPropagation();
      list[(i + d + list.length) % list.length].focus();
    });
    el.addEventListener('focusout', (e) => { if (chooser && chooser.el === el && !el.contains(e.relatedTarget) && e.relatedTarget !== btn && e.relatedTarget) closeChooser(); });
    if (withKeys) (el.querySelector('.dk-scell.on') || cells()[0]).focus({ preventScroll: true });
  }
  /** Die Maximieren-Taste eines Fensters: Klick wie bisher; Verweilen mit der Maus oder langes Enter oeffnet die Auswahl */
  function wireChooser(w, btn) {
    let hover = null, hold = null, held = false;
    btn.addEventListener('pointerenter', (e) => {
      if (e.pointerType !== 'mouse' || e.buttons || chooser) return;
      clearTimeout(hover); hover = setTimeout(() => { hover = null; if (btn.matches(':hover')) openChooser(w, btn); }, CHOOSER_DELAY);
    });
    btn.addEventListener('pointerleave', () => { clearTimeout(hover); hover = null; });
    btn.addEventListener('pointerdown', () => { clearTimeout(hover); hover = null; closeChooser(); });
    // Rechtsklick auf die Taste, auf dem Tablet langes Druecken (desktop.js macht daraus contextmenu): die Auswahl statt des Fenstermenues
    btn.addEventListener('contextmenu', (e) => { e.preventDefault(); e.stopPropagation(); openChooser(w, btn); });
    // Enter: kurz = maximieren oder zurueck (wie ein Klick), gehalten = Auswahl. Der Browser loest den Klick sonst schon beim Druecken aus.
    btn.addEventListener('keydown', (e) => {
      if (e.key !== 'Enter') return;
      e.preventDefault();
      if (e.repeat || hold) return;
      held = false; hold = setTimeout(() => { hold = null; held = true; openChooser(w, btn, true); }, CHOOSER_DELAY);
    });
    btn.addEventListener('keyup', (e) => {
      if (e.key !== 'Enter') return;
      e.preventDefault();
      if (hold) { clearTimeout(hold); hold = null; toggleMax(w); }
      else if (!held) return;
      held = false;
    });
    btn.addEventListener('blur', () => { if (hold) { clearTimeout(hold); hold = null; } });
  }
  document.addEventListener('pointerdown', (e) => { if (chooser && !chooser.el.contains(e.target) && e.target !== chooser.btn) closeChooser(); }, true);

  /* ---------- Tastatur ---------- */
  let bindings = resolveBindings(h.ls.get('keys', {}));     // eigene Belegung: localStorage pd.dk.keys = { "snap.left": { "code": "KeyH", "mods": ["alt"] } }; ein Dialog dafuer kommt spaeter
  const evOf = (e) => ({ code: e.code, ctrlKey: e.ctrlKey, altKey: e.altKey, shiftKey: e.shiftKey, metaKey: e.metaKey, altGraph: !!(e.getModifierState && e.getModifierState('AltGraph')) });
  const isTextField = (a) => !!a && a !== document.body && (a.isContentEditable || a.tagName === 'TEXTAREA' || a.tagName === 'SELECT'
    || (a.tagName === 'INPUT' && !['button', 'checkbox', 'radio', 'range', 'color', 'file', 'submit', 'reset', 'image'].includes((a.type || '').toLowerCase())));
  const visible = () => !!h.root && !h.root.hidden;

  /** Gilt die Taste dem Fenstermanager, obwohl ein Fernfenster alle Tasten bekommt? Nur der Fensterwechsel (global in der Belegung), nie im Vollbild. app.js fragt das ueber setKeyOwner. */
  const claims = (e) => { const b = matchBinding(bindings, evOf(e)); return !!(b && b.global && !document.fullscreenElement); };

  let moving = null;       // Fenster im Verschiebe-Modus (Strg+Alt+M, dann Pfeile)
  function endMove() { if (moving) { moving.el.classList.remove('kbmove'); h.saveRect(moving); moving = null; } }
  function startMove(w) {
    if (w.maximized || w.snap) unsnap(w);
    moving = w; w.el.classList.add('kbmove'); h.notify(t('desktop.moveMode'), 5000);
  }
  /** Taste im Verschiebe-Modus; true = verbraucht */
  function inMoveMode(e) {
    if (MODIFIER_CODE.test(e.code)) return false;                 // Umschalt allein beendet nichts
    if (!h.wins.has(moving.id) || !moving.el.classList.contains('active')) { endMove(); return false; }
    const k = moveKey(e);
    if (!k) { endMove(); return false; }                          // eine andere Taste: Modus aus, sie wirkt wie sonst
    e.preventDefault(); e.stopPropagation();
    if (k === 'end') { endMove(); return true; }
    const p = dragPosition(inline(moving), { dx: k.dx * MOVE_STEP, dy: k.dy * MOVE_STEP }, { w: moving.el.offsetWidth }, h.view(), { barH: h.barH });
    moving.el.style.left = p.x + 'px'; moving.el.style.top = p.y + 'px';
    return true;
  }

  function onKeyDown(e) {
    if (!visible() || e.isComposing) return;
    const b = matchBinding(bindings, evOf(e));
    if (moving && !(b && b.id === 'move') && inMoveMode(e)) return;
    if (!b) return;
    // Ein Fernfenster mit dem Fokus bekommt alle Tasten (im Vollbild auch die zum Wechseln); ein Textfeld behaelt, was dort etwas tut
    if (h.keysToRemote() && (!b.global || document.fullscreenElement)) return;
    if (isTextField(document.activeElement) && !firesInTextField(b)) return;
    const [kind, dir] = b.id.split('.');
    const w = activeWin();
    if (kind === 'next' || kind === 'prev') cycle(kind === 'next' ? 1 : -1);
    else if (!w) return;
    else if (kind === 'move') { if (moving) endMove(); else if (!e.repeat) startMove(w); }
    else if (kind === 'snap') step(w, dir);
    else if (kind === 'size') resizeKey(w, dir);
    else return;
    e.preventDefault(); e.stopPropagation();
  }

  /* ---------- Maustasten 4 und 5 (Browser zurueck und vor) ---------- */
  // Auf dem Desktop gehoeren sie JulOS: der Browser geht nie von der Seite weg (preventDefault auf mousedown, mouseup und auxclick; es gibt keine history-Eintraege).
  // Sie laufen im Fenster mit dem Fokus ueber onNavigate(dir) (dir -1 = zurueck, 1 = vor), das ein Fenster beim Anlegen (opts) oder spaeter (w.onNavigate) angeben kann.
  // Ein Fenster ohne Hook tut nichts. Ueber einer Sitzung (Fernbild, Terminal) bekommt die Sitzung die Tasten wie bisher (mouse.js sendet sie, falls das Ziel sie kennt).
  const sideButton = (e) => e.button === 3 || e.button === 4;
  function wireMouseButtons() {
    const block = (e) => { if (visible() && sideButton(e)) e.preventDefault(); };
    document.addEventListener('mousedown', block, true);
    document.addEventListener('auxclick', block, true);
    document.addEventListener('mouseup', (e) => {
      if (!visible() || !sideButton(e)) return;
      e.preventDefault();
      if (e.target.closest && e.target.closest('.dk-session')) return;
      const w = activeAny(), hook = w && (w.onNavigate || w.opts.onNavigate);
      if (hook) hook(e.button === 3 ? -1 : 1);
    }, true);
  }

  window.addEventListener('keydown', onKeyDown, true);
  document.addEventListener('pointerdown', () => endMove(), true);
  wireMouseButtons();

  /** Eintraege fuer das Menue eines Fensters (Rechtsklick auf seine Pille): der Weg mit der Maus zu den Tastenaktionen, auch fuer Fernfenster, die die Tasten selbst bekommen */
  function menuItems(w) {
    const names = { ctrl: t('desktop.keyCtrl'), alt: t('desktop.keyAlt'), shift: t('desktop.keyShift') };
    const hint = (id) => { const b = bindings.find((x) => x.id === id); return b ? bindingLabel(b, names) : ''; };
    const free = !zoneOf(w);
    return [
      { label: w.minimized ? t('desktop.restoreWindow') : t('desktop.minimize'), icon: 'minus', run: () => (w.minimized ? h.restoreWin(w) : h.minimizeWin(w)) },
      { label: t('desktop.snapLeft'), icon: 'left', hint: hint('snap.left'), run: () => apply(w, 'left') },
      { label: t('desktop.snapRight'), icon: 'right', hint: hint('snap.right'), run: () => apply(w, 'right') },
      { label: free ? t('desktop.maximizeWindow') : t('desktop.restoreWindow'), icon: free ? 'square' : 'restore', hint: free ? hint('snap.up') : hint('snap.down'), run: () => toggleMax(w) },
      { label: t('desktop.arrangeDots'), icon: 'grid', run: () => { if (w.minimized) h.restoreWin(w); openChooser(w, w.bMax, true); } },
      ...(h.menuExtras ? h.menuExtras(w) : []),
      { sep: true },
      { label: t('common.close'), icon: 'x', run: () => h.closeWin(w) },
    ];
  }

  return { wireDrag, wireChooser, openChooser, chooserOpen: () => !!chooser, closeChooser, toggleMax, apply, forget, reflow, claims, menuItems, endMove };
}
