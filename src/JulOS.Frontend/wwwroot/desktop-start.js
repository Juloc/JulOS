/* =====================================================================
 * Startmenue fuer die Programme der VM (docs/SHELL-UMBAU.md Punkt 30): nur das Element. Das Rechnen steht in start-menu.js, die Programmliste kommt vom Agenten.
 * Alles, was vom Agenten kommt (Namen, Symbole), ist fremder Text: nur textContent und geprueftes Base64 als Bildquelle (remote-apps.js iconSrc).
 * ===================================================================== */
import { iconSrc } from './remote-apps.js';
import { sections, search, resolve, moveSel } from './start-menu.js';

const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text !== undefined) e.textContent = text; return e; };

/**
 * @param {{ apps: object[]|null, pinned: string[], recent: string[], text: (key: string, vars?: object) => string, glyph: (name: string) => string,
 *   genericIcon: string, actions: { launch(app), togglePin(app) } }} o   apps null: die Liste ist noch nicht da
 * text-Schluessel: title, search, pinned, recent, recentNote, all, empty, loading, noResult, pin, unpin, group.<schluessel>
 * @returns {{ el: HTMLElement, focus(): void, update(o): void }}
 */
export function createStartMenu(o) {
  const root = el('div', 'dk-menu dk-start'); root.setAttribute('role', 'dialog'); root.setAttribute('aria-label', o.text('title'));
  const q = el('input', 'dk-st-q'); q.type = 'search'; q.placeholder = o.text('search'); q.setAttribute('aria-label', o.text('search')); q.autocomplete = 'off'; q.spellcheck = false;
  const body = el('div', 'dk-st-body');
  root.append(q, body);
  let state = o, sel = -1, items = [];

  const icon = (a) => {
    const src = iconSrc(a.icon);
    if (!src) { const s = el('span', 'dk-st-gen'); s.innerHTML = state.genericIcon; return s; }
    const img = el('img'); img.alt = ''; img.src = src; img.draggable = false; return img;
  };
  function row(a, big) {
    const wrap = el('div', 'dk-st-r' + (big ? ' big' : ''));
    const b = el('button', 'dk-b dk-st-i'); b.type = 'button'; b.append(icon(a), el('span', 'dk-st-n', a.name));
    b.addEventListener('click', () => state.actions.launch(a));
    const pinned = state.pinned.includes(a.id);
    const p = el('button', 'dk-b dk-st-pin' + (pinned ? ' on' : '')); p.type = 'button'; p.innerHTML = state.glyph('star');
    p.setAttribute('aria-pressed', String(pinned)); p.setAttribute('aria-label', state.text(pinned ? 'unpin' : 'pin', { name: a.name })); p.title = state.text(pinned ? 'unpin' : 'pin', { name: a.name });
    p.addEventListener('click', (e) => { e.stopPropagation(); state.actions.togglePin(a); });
    wrap.append(b, p); items.push(b);
    return wrap;
  }
  const head = (txt, extra) => { const h = el('div', 'dk-cap', txt); if (extra) h.classList.add(extra); return h; };

  function render() {
    items = []; body.replaceChildren();
    const apps = state.apps;
    if (!apps) { body.append(el('div', 'dk-st-note', state.text('loading'))); return; }
    const query = q.value;
    if (query.trim()) {
      const hits = search(apps, query);
      if (!hits.length) { body.append(el('div', 'dk-st-note', state.text('noResult'))); return; }
      const list = el('div', 'dk-st-list'); for (const a of hits) list.append(row(a)); body.append(list);
      if (sel >= items.length) sel = items.length - 1;
      mark(); return;
    }
    if (!apps.length) { body.append(el('div', 'dk-st-note', state.text('empty'))); return; }
    const pins = resolve(apps, state.pinned);
    if (pins.length) { body.append(head(state.text('pinned'))); const g = el('div', 'dk-st-grid'); for (const a of pins) g.append(row(a, true)); body.append(g); }
    const rec = resolve(apps, state.recent).filter((a) => !state.pinned.includes(a.id));
    if (rec.length) { body.append(head(state.text('recent'))); const l = el('div', 'dk-st-list'); for (const a of rec) l.append(row(a)); body.append(l); }
    body.append(head(state.text('all')));
    for (const s of sections(apps)) {
      body.append(head(s.group ? state.text('group.' + s.group) : s.letter, 'dk-st-sec'));
      const l = el('div', 'dk-st-list'); for (const a of s.apps) l.append(row(a)); body.append(l);
    }
    mark();
  }
  function mark() { items.forEach((b, i) => b.classList.toggle('sel', i === sel)); if (items[sel]) items[sel].scrollIntoView({ block: 'nearest' }); }

  q.addEventListener('input', () => { sel = q.value.trim() ? 0 : -1; render(); });
  root.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); sel = moveSel(sel, e.key, items.length); mark(); if (sel < 0) q.focus(); else items[sel].focus({ preventScroll: true }); return; }
    if (e.key === 'Enter' && document.activeElement === q) {
      // nur ein Treffer der Suche oder eine gewaehlte Zeile startet etwas; ohne Suche und ohne Auswahl tut Enter nichts
      const b = q.value.trim() ? items[Math.max(0, sel)] : items[sel]; if (b) { e.preventDefault(); b.click(); }
    }
  });
  render();
  return {
    el: root,
    focus() { q.focus({ preventScroll: true }); },
    update(next) { state = { ...state, ...next }; render(); },
  };
}
