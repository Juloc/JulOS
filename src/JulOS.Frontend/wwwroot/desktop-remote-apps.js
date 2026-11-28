/* =====================================================================
 * Linux-Programme im Dock (docs/DOCK.md): die Fenster des Fern-Desktops mit dem Fokus, je Fenster ein Eintrag (Punkt 18; ueber 10 Fenster je Programm einer).
 * Nur das Element: keine Globalen von JulOS, kein Import aus der App. Texte (text), Symbole (glyph, genericIcon), die Ebene fuer das
 * Aufklappfenster (layer) und alle Aktionen kommen herein, die Eintraege kommen mit update (remote-apps.js rechnet sie aus). So kann der Teil spaeter nach base.
 * Alles, was vom Agenten kommt (Namen, Titel, Symbole), ist fremder Text: nur textContent und geprueftes Base64 als Bildquelle.
 * ===================================================================== */
import { clickAction, iconSrc } from './remote-apps.js';

const HOVER_MS = 300, LEAVE_MS = 250, LONG_MS = 480, DRAG_PX = 6, MAX_DOTS = 3;

/**
 * @param {{ layer: HTMLElement, text: (key: string, vars?: object) => string, glyph: (name: string) => string, genericIcon: string,
 *   actions: { launch(entry), activate(entry, winId), minimize(entry, winId), close(entry, winId), togglePin(entry), move(entry, index) } }} o
 * text-Schluessel: group, entry {name, n}, entryPinned {name}, window {title, app}, closeWindow {title}, minimize, pin, unpin, newWindow, left, right, untitled
 * genericIcon: HTML aus dem Code (kein Text von aussen) fuer Programme ohne brauchbares Symbol
 */
export function createRemoteApps({ layer, text, glyph, genericIcon, actions }) {
  const box = document.createElement('div');
  box.className = 'dk-ra'; box.setAttribute('role', 'group'); box.setAttribute('aria-label', text('group')); box.hidden = true;
  const sep = document.createElement('div'); sep.className = 'dk-dsep';
  const host = document.createElement('span'); host.className = 'dk-ra-host';
  box.append(sep, host);
  const buttons = new Map();      // key -> Taste
  let entries = [], pending = null, pop = null, popKey = null, popSig = '', hoverTimer = null, leaveTimer = null, drag = null, swallowClick = false;

  /* ---------- Zeichnen ---------- */
  function iconEl(e) {
    const src = iconSrc(e.icon);
    if (!src) { const s = document.createElement('span'); s.className = 'dk-ra-gen'; s.innerHTML = genericIcon; return s; }
    const img = document.createElement('img'); img.alt = ''; img.src = src; img.draggable = false;
    return img;
  }
  function make(e) {
    const b = document.createElement('button');
    b.type = 'button'; b.className = 'dk-b dk-di dk-ra-i'; b.dataset.ra = e.key;
    const dots = document.createElement('span'); dots.className = 'dk-ra-dots';
    const tip = document.createElement('span'); tip.className = 'dk-tip';
    b.append(iconEl(e), dots, tip); b.icon = e.icon;
    b.addEventListener('click', (ev) => onClick(b, ev));
    // mittlere Taste: ein Fenster schliesst (die normale Anfrage, das Programm in der VM darf selbst nach Ungespeichertem fragen, wie x), ein Startknopf startet
    b.addEventListener('auxclick', (ev) => { if (ev.button !== 1) return; ev.preventDefault(); const x = entryOf(b); if (!x) return; if (x.kind === 'window') actions.close(x, x.windows[0].id); else if (x.appId) actions.launch(x); });
    b.addEventListener('mousedown', (ev) => { if (ev.button === 1) ev.preventDefault(); });       // kein Rollen mit der mittleren Taste
    b.addEventListener('contextmenu', (ev) => { ev.preventDefault(); ev.stopPropagation(); openPop(b, false); });
    b.addEventListener('keydown', (ev) => { if (ev.key === 'ContextMenu' || (ev.key === 'F10' && ev.shiftKey)) { ev.preventDefault(); ev.stopPropagation(); openPop(b, true); } });
    b.addEventListener('pointerenter', (ev) => { if (ev.pointerType !== 'mouse' || drag) return; clearTimeout(leaveTimer); if (pop && popKey === b.dataset.ra) return; clearTimeout(hoverTimer); hoverTimer = setTimeout(() => openPop(b, false), HOVER_MS); });
    b.addEventListener('pointerleave', () => { clearTimeout(hoverTimer); if (pop) leaveSoon(); });
    b.addEventListener('pointerdown', (ev) => onDown(b, ev));
    buttons.set(e.key, b);
    return b;
  }
  function paint(b, e) {
    if (b.icon !== e.icon) { b.icon = e.icon; b.firstElementChild.replaceWith(iconEl(e)); }
    const n = e.windows.length;
    const dots = b.querySelector('.dk-ra-dots');
    if (dots.childElementCount !== Math.min(n, MAX_DOTS)) dots.replaceChildren(...Array.from({ length: Math.min(n, MAX_DOTS) }, () => Object.assign(document.createElement('span'), { className: 'dk-ra-d' })));
    b.classList.toggle('run', n > 0); b.classList.toggle('act', !!e.active); b.classList.toggle('pin', !!e.pinned);
    b.classList.toggle('hid', n > 0 && e.windows.every((w) => w.minimized));
    const label = e.kind === 'window' ? text('window', { title: e.name, app: e.appName || '' }) : n ? text('entry', { name: e.name, n }) : text('entryPinned', { name: e.name });
    b.querySelector('.dk-tip').textContent = e.name;
    b.classList.toggle('win', e.kind === 'window');
    b.setAttribute('aria-label', label);
    if (e.active) b.setAttribute('aria-current', 'true'); else b.removeAttribute('aria-current');
  }
  /** Neue Eintraege: Tasten bleiben (Fokus, Hover), nur Reihenfolge und Inhalt aendern sich. Waehrend des Ziehens wartet das Neuzeichnen bis zum Loslassen. */
  function update({ host: name = '', entries: list = [], dim = false } = {}) {
    if (drag) { pending = { host: name, entries: list, dim }; return; }
    entries = list;
    box.hidden = !list.length; box.classList.toggle('dim', !!dim);
    host.textContent = name.length > 24 ? name.slice(0, 23) + '…' : name; host.title = name;
    const keys = new Set(list.map((e) => e.key));
    for (const [k, b] of buttons) if (!keys.has(k)) { b.remove(); buttons.delete(k); }
    list.forEach((e, i) => {
      const b = buttons.get(e.key) || make(e);
      const at = box.children[i + 2] || null;       // nach Trennstrich und Name des Rechners
      if (at !== b) box.insertBefore(b, at);
      paint(b, e);
    });
    if (pop) { const e = entries.find((x) => x.key === popKey); if (e) fillPop(e); else closePop(); }
  }
  const entryOf = (b) => entries.find((e) => e.key === b.dataset.ra) || null;

  /* ---------- Klick ---------- */
  function onClick(b, ev) {
    if (swallowClick) { swallowClick = false; ev.preventDefault(); return; }
    clearTimeout(hoverTimer);
    const e = entryOf(b); if (!e) return;
    const act = clickAction(e);
    if (act === 'list') { if (pop && popKey === e.key) closePop(); else openPop(b, ev.detail === 0); return; }
    closePop();
    if (act === 'launch') actions.launch(e);
    else if (act === 'activate') actions.activate(e, e.windows[0].id);
    else actions.minimize(e, e.windows[0].id);
  }

  /* ---------- Aufklappfenster: Titel der Fenster und Aktionen ---------- */
  function item(icon, label, run, disabled = false) {
    const it = document.createElement('button');
    it.type = 'button'; it.className = 'dk-b dk-it'; it.setAttribute('role', 'menuitem');
    it.innerHTML = (icon ? glyph(icon) : '') + '<span></span>';
    it.lastElementChild.textContent = label;
    if (disabled) it.disabled = true; else it.addEventListener('click', () => { closePop(); run(); });
    return it;
  }
  function fillPop(e) {
    // nur neu bauen, wenn sich am Eintrag etwas geaendert hat: update kommt bei jeder Abfrage und jedem Fokuswechsel
    const pinned = entries.filter((x) => x.pinned);
    const sig = JSON.stringify([e.name, e.pinned, e.appId, e.windows, pinned.map((x) => x.key)]);
    if (sig === popSig && pop.childElementCount) return;
    popSig = sig;
    const rows = [];
    const cap = document.createElement('div'); cap.className = 'dk-cap'; cap.textContent = e.kind === 'window' ? (e.appName || e.name) : e.name; rows.push(cap);
    for (const w of e.windows) {
      const row = document.createElement('div'); row.className = 'dk-ra-w' + (w.active ? ' act' : '') + (w.minimized ? ' min' : '');
      const title = w.title || text('untitled');
      const go = item('square', title, () => actions.activate(e, w.id)); go.title = title;
      const x = document.createElement('button'); x.type = 'button'; x.className = 'dk-b dk-ra-x'; x.innerHTML = glyph('x');
      x.setAttribute('aria-label', text('closeWindow', { title })); x.title = text('closeWindow', { title });
      x.addEventListener('click', () => actions.close(e, w.id));
      row.append(go, x); rows.push(row);
    }
    if (e.kind === 'window' && !e.windows[0].minimized) rows.push(item('minus', text('minimize'), () => actions.minimize(e, e.windows[0].id)));
    if (e.appId) {
      if (e.windows.length) rows.push(Object.assign(document.createElement('div'), { className: 'dk-sepl' }));
      const pinnedApp = e.pinned || e.pinnedApp;       // je Fenster ein Eintrag: angeheftet ist das Programm, nicht das Fenster
      rows.push(item(pinnedApp ? 'x' : 'star', pinnedApp ? text('unpin') : text('pin'), () => actions.togglePin(e)));
      rows.push(item('plus', text('newWindow'), () => actions.launch(e)));
      if (e.pinned) {
        const i = pinned.findIndex((x) => x.key === e.key);
        rows.push(item('left', text('left'), () => actions.move(e, i - 1), i <= 0));
        rows.push(item('right', text('right'), () => actions.move(e, i + 1), i >= pinned.length - 1));
      }
    }
    const focused = pop.contains(document.activeElement) ? [...pop.querySelectorAll('button')].indexOf(document.activeElement) : -1;
    pop.replaceChildren(...rows);
    if (focused >= 0) (pop.querySelectorAll('button')[focused] || pop.querySelector('button'))?.focus();
  }
  function openPop(b, keyboard) {
    const e = entryOf(b); if (!e) return;
    clearTimeout(hoverTimer); clearTimeout(leaveTimer);
    if (!pop) {
      pop = document.createElement('div'); pop.className = 'dk-menu dk-ra-pop'; pop.setAttribute('role', 'menu');
      pop.addEventListener('pointerenter', () => clearTimeout(leaveTimer));
      pop.addEventListener('pointerleave', leaveSoon);
      pop.addEventListener('keydown', onPopKey);
      layer.appendChild(pop);
    }
    if (popKey !== e.key) popSig = '';
    popKey = e.key; pop.setAttribute('aria-label', e.name);
    for (const x of buttons.values()) x.classList.toggle('open', x === b);
    fillPop(e);
    const r = b.getBoundingClientRect(), w = pop.offsetWidth, h = pop.offsetHeight;
    const side = actions.side ? actions.side() : 'bottom';       // Dock links oder rechts (Punkt 19): das Fenster geht neben der Kachel auf
    if (side === 'bottom') {
      pop.style.left = Math.max(8, Math.min(innerWidth - w - 8, r.left + r.width / 2 - w / 2)) + 'px';
      pop.style.top = Math.max(8, r.top - h - 12) + 'px';
    } else {
      pop.style.left = Math.max(8, Math.min(innerWidth - w - 8, side === 'left' ? r.right + 12 : r.left - w - 12)) + 'px';
      pop.style.top = Math.max(8, Math.min(innerHeight - h - 8, r.top + r.height / 2 - h / 2)) + 'px';
    }
    if (keyboard) pop.querySelector('button:not(:disabled)')?.focus();
  }
  function closePop(refocus = false) {
    clearTimeout(hoverTimer); clearTimeout(leaveTimer);
    if (!pop) return;
    const b = buttons.get(popKey);
    pop.remove(); pop = null; popKey = null; popSig = '';
    for (const x of buttons.values()) x.classList.remove('open');
    if (refocus && b) b.focus();
  }
  function leaveSoon() { clearTimeout(leaveTimer); leaveTimer = setTimeout(() => { if (pop && !pop.contains(document.activeElement)) closePop(); }, LEAVE_MS); }
  function onPopKey(ev) {
    if (ev.key === 'Escape') { ev.preventDefault(); ev.stopPropagation(); closePop(true); return; }
    if (ev.key !== 'ArrowDown' && ev.key !== 'ArrowUp') return;
    ev.preventDefault();
    const list = [...pop.querySelectorAll('button:not(:disabled)')], i = list.indexOf(document.activeElement);
    list[(i + (ev.key === 'ArrowDown' ? 1 : list.length - 1)) % list.length]?.focus();
  }
  const onOutside = (ev) => { if (pop && !pop.contains(ev.target) && !(ev.target.closest && ev.target.closest('.dk-ra-i'))) closePop(); };
  document.addEventListener('pointerdown', onOutside, true);

  /* ---------- Langes Druecken (Touch) und Ziehen der angehefteten (Maus) ---------- */
  function onDown(b, ev) {
    if (ev.pointerType === 'touch') {
      const timer = setTimeout(() => { swallowClick = true; openPop(b, false); }, LONG_MS);
      const stop = () => { clearTimeout(timer); b.removeEventListener('pointerup', stop); b.removeEventListener('pointercancel', stop); b.removeEventListener('pointerleave', stop); };
      b.addEventListener('pointerup', stop); b.addEventListener('pointercancel', stop); b.addEventListener('pointerleave', stop);
      return;
    }
    const e = entryOf(b);
    if (ev.pointerType !== 'mouse' || ev.button !== 0 || !e || !e.pinned) return;
    const vert = !!actions.side && actions.side() !== 'bottom';          // Dock links oder rechts: die Reihe steht senkrecht
    const pos = (m) => (vert ? m.clientY : m.clientX);
    const start = { x: pos(ev) };
    const move = (m) => {
      if (!drag) {
        if (Math.abs(pos(m) - start.x) < DRAG_PX) return;
        drag = { b, key: e.key }; b.classList.add('drag'); closePop();
      }
      // die angehefteten Nachbarn: die Taste wandert an die Stelle, ueber deren Mitte der Zeiger steht
      const pinned = [...box.querySelectorAll('.dk-ra-i.pin')];
      for (const o of pinned) {
        if (o === b) continue;
        const r = o.getBoundingClientRect(), mid = vert ? r.top + r.height / 2 : r.left + r.width / 2;
        const before = pinned.indexOf(o) < pinned.indexOf(b);
        if (before && pos(m) < mid) { box.insertBefore(b, o); break; }
        if (!before && pos(m) > mid) { box.insertBefore(b, o.nextSibling); }
      }
    };
    const up = () => {
      removeEventListener('pointermove', move); removeEventListener('pointerup', up); removeEventListener('pointercancel', up);
      if (!drag) return;
      const index = [...box.querySelectorAll('.dk-ra-i.pin')].indexOf(b);
      b.classList.remove('drag'); drag = null; swallowClick = true; setTimeout(() => { swallowClick = false; }, 0);
      const before = entries.filter((x) => x.pinned).findIndex((x) => x.key === e.key);
      if (pending) { const p = pending; pending = null; update(p); }
      if (index >= 0 && index !== before) actions.move(e, index); else update({ host: host.title, entries, dim: box.classList.contains('dim') });
    };
    // am Fenster, nicht an der Taste: bis zur Schwelle kann der Zeiger schon ueber dem Nachbarn stehen
    addEventListener('pointermove', move); addEventListener('pointerup', up); addEventListener('pointercancel', up);
  }

  return {
    el: box,
    update,
    close: () => closePop(),
    dispose() { closePop(); document.removeEventListener('pointerdown', onOutside, true); box.remove(); },
  };
}
