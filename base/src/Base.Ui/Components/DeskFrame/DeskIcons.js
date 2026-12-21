// The icons on the wall of the desktop (decision 506) get ONE shared menu (decision 554): the page carries a single <b-context class="d-icon-menu"> (Open, Pin or Unpin, Into a folder, New folder, Remove from desk) and this script opens it for the
// icon under the pointer: a right click, Shift+F10 or the menu key on a focused icon, a long press (touch). Before it opens, the id of the icon goes into the hidden fields of the menu's forms; every line is a post to the desk page like the
// menus of the grids (ChangeDesk), so the server decides what is kept. The script also makes a folder when an icon is dragged onto another icon or onto a folder, and "New folder" picks the icon up for the next click.
// An icon can also be dragged (the shared drag helper Drag.js: a mouse after a few pixels, a finger after a long press; a finger that lets go without moving gets the menu) to any free cell of the wall's grid (decision 737, cells of 96 px from the top left of the icons; a drop on another icon is still a folder), into the taskbar (a pin, decision 822), and moved a cell with Alt+Shift+an arrow; "Sort icons" in the wall's menu puts them in order by name; the cells are kept per device
// (ChangeDesk kind icons) and written as classes (ic-c and ic-r), so the page shows them without script too. No markup is made from text (SEC-05): the names come from the page and are set with textContent only. Without this script the icons stay plain links and the menu stays hidden.
import { openMenuAt } from './menu-at.js';
import { dragGesture } from './Drag.js';

const LONG_PRESS = 500;
const SLOP = 8;
const TILE = '.d-icons .tl';
const CELL = 96;                // px from one cell to the next (an icon is 92 px and the gap 4)
const COLS = 32, ROWS = 24;     // the grid the server accepts (DeskRules.IconCols, IconRows)

// <b-icons></b-icons> stands after the wall's icons and their menu; it carries the script (no shadow DOM) and is the only mark of it in the page
function start() {
const icons = document.querySelector('.d-icons');
const box = document.querySelector('.d-icon-menu');
const desk = icons?.closest('b-desk');

if (icons && box && desk) {
  const details = () => box.querySelector(':scope > b-menu > details');
  const live = (() => { const n = document.createElement('div'); n.className = 'sr-only'; n.setAttribute('role', 'status'); n.setAttribute('aria-live', 'polite'); desk.append(n); return n; })();
  const fold = (s) => s.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().trim();
  const nameOf = (tile) => tile.querySelector('span:last-child')?.textContent?.trim() || tile.dataset.app || '';
  const panelOf = (button) => document.getElementById(button.getAttribute('popovertarget') ?? '');
  const membersOf = (button) => [...(panelOf(button)?.querySelectorAll('a.tl[data-app]') ?? [])].map((t) => t.dataset.app);
  const folderName = (button) => panelOf(button)?.querySelector('.ft')?.textContent ?? nameOf(button);

  let current = null;       // the icon the menu is open for
  let pick = null;          // an icon picked up by "New folder": the next click on another icon makes the folder
  let dragged = null;       // the icon under a drag

  const close = () => { const d = details(); if (d) d.open = false; };
  const pinned = (id) => !!document.querySelector(`.d-dock a.d-dk[data-app="${CSS.escape(id)}"]:not([data-extra])`);

  // the menu for one icon: what does not apply is hidden, the id goes into the forms
  const fill = (tile) => {
    current = tile;
    const folder = tile.matches('button.folder');
    const id = tile.dataset.app ?? '';
    const parts = [...box.querySelectorAll('.menu > *')];
    for (const part of parts) {
      const open = part.matches('a[href="#open"]');
      part.hidden = folder ? !open : false;
      if (folder || !part.matches('form')) continue;
      const kind = part.elements.kind?.value;
      if (kind === 'pin') {
        part.hidden = pinned(id) === (part.elements.on.value === '1');
        part.elements.value.value = id;
      } else if (kind === 'home') part.elements.value.value = id;
      else if (kind === 'folder') [...part.querySelectorAll('input[name="apps"]')].at(-1).value = id;
    }
    // a heading with no line under it, and lines between nothing, are hidden too
    for (const part of parts) {
      if (!part.matches('.menu-sep, .menu-label') || part.hidden) continue;
      const next = parts.slice(parts.indexOf(part) + 1).find((p) => !p.hidden);
      const before = parts.slice(0, parts.indexOf(part)).reverse().find((p) => !p.hidden);
      if (!next || !before || (part.matches('.menu-sep') && next.matches('.menu-sep'))) part.hidden = true;
    }
  };

  const openFor = (tile, x, y) => {
    if (!tile) return;
    icons.querySelector('.sel')?.classList.remove('sel');
    tile.classList.add('sel');
    fill(tile);
    openMenuAt(details(), x, y);
  };

  // ---- the cells of the wall ----

  // the grid as it is on this screen: where cell 0,0 is and how many cells fit (the widgets keep their own room on the right)
  const grid = () => {
    const r = icons.getBoundingClientRect();
    const right = desk.querySelector('.d-widgets')?.getBoundingClientRect().left ?? desk.getBoundingClientRect().right;
    return { x: r.left, y: r.top, cols: Math.max(1, Math.min(COLS, Math.floor((right - r.left + 4) / CELL))), rows: Math.max(1, Math.min(ROWS, Math.floor((r.height + 4) / CELL))) };
  };
  const cellOfTile = (tile) => { const g = grid(), r = tile.getBoundingClientRect(); return { col: Math.round((r.left - g.x) / CELL), row: Math.round((r.top - g.y) / CELL) }; };
  const occupied = (col, row, except) => [...icons.querySelectorAll(TILE)].some((t) => { if (t === except) return false; const c = cellOfTile(t); return c.col === col && c.row === row; });
  const cellAt = (x, y) => {
    const g = grid(), col = Math.floor((x - g.x) / CELL), row = Math.floor((y - g.y) / CELL);
    return col >= 0 && row >= 0 && col < g.cols && row < g.rows ? { col, row } : null;
  };
  const isPlaced = (t) => [...t.classList].some((c) => /^ic-c\d+$/.test(c));

  // the cells of every placed icon are kept (a failed save shows the page as the server has it)
  const save = async () => {
    const url = desk.dataset.save;
    if (!url) return;
    const list = [...icons.querySelectorAll('a.tl[data-app]')].filter(isPlaced).map((t) => { const c = cellOfTile(t); return { app: t.dataset.app, col: c.col, row: c.row }; });
    try {
      const r = await fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-Base': '1' }, body: JSON.stringify({ kind: 'icons', icons: list }) });
      if (!r.ok) location.reload();
    } catch { location.reload(); }
  };

  // an icon in a cell: its classes change at once, then the cells are kept
  const put = async (tile, col, row) => {
    for (const c of [...tile.classList]) if (/^ic-[cr]\d+$/.test(c)) tile.classList.remove(c);
    tile.classList.add(`ic-c${col}`, `ic-r${row}`);
    await save();
  };

  let marker = null;      // the cell a dragged icon would drop into
  const showCell = (cell) => {
    if (!cell) { marker?.remove(); marker = null; return; }
    if (!marker) { marker = document.createElement('div'); marker.className = 'd-cell'; desk.append(marker); }
    const g = grid(), d = desk.getBoundingClientRect();
    marker.style.left = (g.x - d.left + cell.col * CELL) + 'px';
    marker.style.top = (g.y - d.top + cell.row * CELL) + 'px';
    marker.style.width = marker.style.height = '92px';
  };
  // ---- dragging an icon (decision 822): onto a free cell, onto another icon (a folder), into the taskbar (a pin) ----

  let ghost = null, hover = null;
  const dock = () => desk.querySelector('.d-dock');
  const clearHover = () => { hover?.classList.remove('drop-on'); hover = null; dock()?.classList.remove('drop-pin'); };
  const pinned_ = (id) => pinned(id);

  // what is under the pointer: the taskbar (a pin), another icon (a folder), a free cell of the wall; a window, a widget or a panel is none
  const targetAt = (x, y, tile) => {
    const el = document.elementFromPoint(x, y);
    if (!el) return { kind: 'none' };
    if (el.closest('.d-dock')) return { kind: 'dock' };
    const other = el.closest(TILE);
    if (other && other !== tile) return { kind: 'tile', tile: other };
    if (el.closest('.d-win, .d-widgets, .d-bar, [popover], .d-snaps')) return { kind: 'none' };
    const cell = cellAt(x, y);
    return cell && !occupied(cell.col, cell.row, tile) ? { kind: 'cell', cell } : { kind: 'none' };
  };

  // an icon dropped on the taskbar is pinned: the same change as the menu's "Pin to the taskbar" (kind pin), then the page is written again with the key in its place
  const pin = async (id) => {
    const url = desk.dataset.save;
    if (!url || !id || pinned_(id)) return;
    try {
      const r = await fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-Base': '1' }, body: JSON.stringify({ kind: 'pin', value: id, on: true }) });
      if (r.ok) location.reload();
    } catch { /* nothing changed */ }
  };

  const moveGhost = (p) => { if (ghost) { ghost.style.left = p.x + 'px'; ghost.style.top = p.y + 'px'; } };
  const endDrag = () => { ghost?.remove(); ghost = null; dragged?.classList.remove('dragging'); dragged = null; clearHover(); showCell(null); };

  icons.addEventListener('pointerdown', (e) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    const tile = e.target.closest(TILE);
    if (!tile) return;
    if (e.pointerType === 'touch') e.stopPropagation(); else e.preventDefault();      // a finger: the wall's own context menu would start a press of its own; a mouse: no text selection, no ghost picture of the link
    const app = tile.matches('a.tl[data-app]');
    dragGesture(e, {
      onStart: (p) => {
        if (!app) return;       // a folder opens or gets its menu, it is not moved
        dragged = tile;
        tile.classList.add('dragging');
        ghost = tile.cloneNode(true);
        ghost.classList.add('d-ghost');
        ghost.removeAttribute('href');
        ghost.setAttribute('aria-hidden', 'true');
        desk.append(ghost);
        moveGhost(p);
      },
      onMove: (p) => {
        if (!dragged) return;
        moveGhost(p);
        clearHover();
        const t = targetAt(p.x, p.y, dragged);
        if (t.kind === 'tile') { hover = t.tile; hover.classList.add('drop-on'); showCell(null); }
        else if (t.kind === 'dock') { if (desk.dataset.save && !pinned_(dragged.dataset.app)) dock()?.classList.add('drop-pin'); showCell(null); }
        else showCell(t.kind === 'cell' ? t.cell : null);
      },
      // a finger held and let go without moving: the icon's menu, as a long press does everywhere
      onTap: (p) => openFor(tile, p.x, p.y),
      onEnd: (p, cancelled) => {
        const tileEl = dragged;
        const t = tileEl && !cancelled ? targetAt(p.x, p.y, tileEl) : { kind: 'none' };
        endDrag();
        if (!tileEl) return;
        if (t.kind === 'cell') put(tileEl, t.cell.col, t.cell.row);
        else if (t.kind === 'tile') combine(tileEl.dataset.app, t.tile);
        else if (t.kind === 'dock') pin(tileEl.dataset.app);
      },
    });
  });

  // "Sort icons" in the wall's menu: the icons stand in order by name, top to bottom and then the next column, and the cells are kept
  desk.addEventListener('click', (e) => {
    const sort = e.target.closest?.('b-context[data-context="desk"] .menu a[href="#sort"]');
    if (!sort) return;
    e.preventDefault();
    sort.closest('details')?.removeAttribute('open');
    const g = grid();
    const tiles = [...icons.querySelectorAll('a.tl[data-app]')].sort((a, b) => nameOf(a).localeCompare(nameOf(b), document.documentElement.lang || undefined, { sensitivity: 'base' }));
    tiles.forEach((t, i) => { for (const c of [...t.classList]) if (/^ic-[cr]\d+$/.test(c)) t.classList.remove(c); t.classList.add(`ic-c${Math.floor(i / g.rows)}`, `ic-r${i % g.rows}`); });
    save();
  });
  // ---- the ways to open it ----

  icons.addEventListener('contextmenu', (e) => {
    const tile = e.target.closest(TILE);
    if (!tile) return;
    e.preventDefault();
    e.stopPropagation();
    if (e.clientX === 0 && e.clientY === 0) { const r = tile.getBoundingClientRect(); openFor(tile, r.left, r.bottom); } else openFor(tile, e.clientX, e.clientY);
  });

  icons.addEventListener('keydown', (e) => {
    const tile = e.target.closest(TILE);
    if (e.key === 'Escape' && pick) { pick = null; icons.querySelector('.pick')?.classList.remove('pick'); return; }
    if (tile?.dataset.app && e.altKey && e.shiftKey && !e.ctrlKey && !e.metaKey && e.key.startsWith('Arrow')) {
      const at = cellOfTile(tile);
      const to = { col: at.col + (e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0), row: at.row + (e.key === 'ArrowDown' ? 1 : e.key === 'ArrowUp' ? -1 : 0) };
      e.preventDefault();
      e.stopPropagation();
      if (to.col >= 0 && to.row >= 0 && to.col < grid().cols && to.row < grid().rows && !occupied(to.col, to.row, tile)) put(tile, to.col, to.row);
      return;
    }
    if (!tile || !(e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10'))) return;
    e.preventDefault();
    e.stopPropagation();
    const r = tile.getBoundingClientRect();
    openFor(tile, r.left, r.bottom);
  });

  // ---- the lines that are not forms ----

  box.addEventListener('click', (e) => {
    const open = e.target.closest('a[href="#open"]');
    const make = e.target.closest('a[href="#folder"]');
    if (!open && !make) return;
    e.preventDefault();
    const tile = current;
    close();
    if (!tile) return;
    if (open) { tile.click(); return; }       // the click of the icon itself: a window, or the folder's panel (Desk.js)
    pick = tile.dataset.app ?? null;
    if (pick) {
      tile.classList.add('pick');
      live.textContent = (desk.dataset.wallPick ?? '').replace('{name}', nameOf(tile));
    }
  });

  // ---- a folder from two icons ----

  const send = async (step) => {
    const url = desk.dataset.save;
    if (!url) return;
    try {
      const r = await fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-Base': '1' }, body: JSON.stringify(step) });
      if (r.ok) location.reload();       // the page is written again with the folder; the windows are kept by the desk's own pagehide
    } catch { /* nothing changed; the icons stay where they are */ }
  };

  const newName = () => {
    const base = desk.dataset.folderName || 'Folder';
    const taken = new Set([...icons.querySelectorAll('button.folder')].map((b) => fold(folderName(b))));
    let name = base;
    for (let n = 2; taken.has(fold(name)); n++) name = `${base} ${n}`;
    return name;
  };

  // an icon dropped on another icon: a folder of both; on a folder: it joins
  const combine = (id, target) => {
    if (!id || !target || target.dataset.app === id) return;
    if (target.matches('button.folder')) {
      const name = folderName(target);
      send({ kind: 'folder', name, was: name, apps: [...membersOf(target).filter((a) => a !== id), id] });
    } else if (target.dataset.app) send({ kind: 'folder', name: newName(), apps: [target.dataset.app, id] });
  };

  icons.addEventListener('click', (e) => {
    if (!pick) return;
    const tile = e.target.closest(TILE);
    const id = pick;
    pick = null;
    icons.querySelector('.pick')?.classList.remove('pick');
    if (!tile || tile.dataset.app === id) return;
    e.preventDefault();
    e.stopPropagation();       // the click that drops is not the click that selects or opens
    combine(id, tile);
  }, true);

}
}

customElements.define('b-icons', class extends HTMLElement {
  #done = false;
  connectedCallback() { if (!this.#done) { this.#done = true; start(); } }
});
