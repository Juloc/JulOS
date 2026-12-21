// <b-desk class="d-desk" data-save="/api/desk">: the windows of the desktop (decision 390, SHELL-03). The server writes the desk and its windows where this device left them and every program as a link; this adds what a link
// cannot do: a program the host lists (a link with data-frame) opens in a window of the desk, a window moves by its title bar, resizes from its edges and corners, snaps like Windows 11 (drag to the left or right edge: a half; to a corner: a quarter; to the top: fills the work area; rest the pointer on the maximise button and the small picker of layouts shows halves,
// thirds and quarters; Alt+Shift+arrows step through the same places), goes to the taskbar (minimise), fills the work area (maximise, double click on the title bar) and closes; the taskbar (decision 500, D1) shows one icon per app with a dot when it has a window and a short bar when it is in front; a click on
// the icon of an app with one window brings it to the front or minimises it, with several windows it lists them above the icon (hover shows the list too); the layout is kept per device (POST /api/desk, debounced). Without this script
// nothing is lost: the links open in their own tab (PAGE-01). Windows are made by cloning the server's template and set with createElement and textContent, never from markup (SEC-05); places are set through the style object, which the
// policy allows (SEC-02). At most MAX windows (on a phone at most PHONE_MAX: the oldest leaves the recents like on Android). The switcher (Switch.js, decision 395) shows the windows as thumbnails and cards by classes of this element and
// calls the few public methods below. An app in a window may ask for another window of its own origin or set its title (decision 501, D3) through ONE message listener that takes a message only from that window's own frame and exact origin
// (DeskOpenFilter.js) and draws text only; a frame that moves in the document is loaded again, so no window is ever moved out of the work area.
import { acceptOpen, placeAllowed } from './DeskOpenFilter.js';
import { frameName } from './PhoneBack.js';
import { dragGesture } from './Drag.js';
import { frontOf, groupEntries, strokes, resolve, closeTarget, startPlace, sessionsOf, activeSession, groupKeys, sessionRows, sessionTarget } from './DeskModel.js';
import { ZONES, zoneAt, snapStep } from './DeskLayouts.js';
import { resolveBindings, matchBinding, isTextTarget } from './DeskKeys.js';

const MAX = 20;
const PHONE_MAX = 6;            // the programs a phone keeps alive at once
const PHONE = '(max-width: 599px)';
const SWITCHING = ['sw-over', 'sw-cards'];     // the modes in which a window is a thumbnail or a card: it is not moved, resized or snapped
const SLOP = 4;                 // px a press must move before it is a drag
const STEP = 0.05;              // the keys move and resize in steps of 5 % of the work area
const SAVE_AFTER = 600;         // ms after the last change
const Z0 = 5;                   // the lowest z-index of a window; the taskbar stands at 20
const Z1 = 19;
const SANDBOX = 'allow-scripts allow-same-origin allow-forms allow-popups allow-popups-to-escape-sandbox allow-downloads allow-modals';
const EDGES = ['n', 's', 'e', 'w', 'ne', 'nw', 'se', 'sw'];
const STATES = ['min', 'max', ...ZONES];
const PICK_AFTER = 400;         // ms the pointer rests on the maximise button before the layouts show

// an address a program is shown at: absolute, https or http (the policy of the page then decides which origins are framed)
const web = (href) => { try { const p = new URL(href, location.href).protocol; return p === 'https:' || p === 'http:'; } catch { return false; } };
// the address for a tab of its own: an address of this server carries ?nodesk=1, so the server does not lead the visit back to the desk (decision 503)
const apart = (href) => {
  try {
    const u = new URL(href, location.href);
    if (u.origin !== location.origin) return href;
    u.searchParams.set('nodesk', '1');
    return u.pathname + u.search + u.hash;
  } catch { return href; }
};

// a link's address as an absolute one (a relative address is one of this server)
const absolute = (href) => { try { return new URL(href, location.href).href; } catch { return href; } };

// case and accents folded, as the server's app search does (AppSearch.Fold)
const fold = (s) => s.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase().trim();

const clamp = (v, lo, hi) => Math.min(Math.max(v, lo), Math.max(lo, hi));
const pct = (v) => (Math.round(v * 1000) / 10) + '%';
const round3 = (v) => Math.round(v * 1000) / 1000;

// the person's own keys, kept in this browser: { id: { code, mods } | null } (DeskKeys.js ignores any that belongs to the browser or the system)
function ownKeys() {
  try { const v = JSON.parse(localStorage.getItem('base.desk.keys') ?? 'null'); return v && typeof v === 'object' ? v : {}; } catch { return {}; }
}

class BDesk extends HTMLElement {
  #work = null;
  #hint = null;                 // the preview of a snap
  #timer = 0;
  #drag = null;
  #closedOwn = new Map();       // a closed own program window (data-own, decision 851): kept by app id so its tile opens it again with its content, never as an empty frame
  #places = '';                 // the id of the app whose own places open as windows (data-places, decision 502); '' when the desk has none
  #deskPath = '';               // the path of this desk: it never opens inside a window
  #picker = null;               // the picker of snap layouts (.d-snaps), shown under the maximise button of #pickFor
  #pickFor = null;
  #pickWin = null;              // the window the open picker is for
  #pickTimer = 0;
  #swallowUntil = 0;            // a click before this time is the release of a long press and is dropped
  #bindings = resolveBindings(ownKeys());      // the keys of the windows (DeskKeys.js): the defaults and the person's own
  #list = null;                 // the list of the windows of one app above its key in the taskbar (.d-wlist)
  #listItem = null;             // the key the list shows the windows of
  #wid = 0;                     // the counter of the ids of this desk's windows in the taskbar's model
  #remote = new Map();          // session id -> { name, windows } of the remote desks the host told about (setSession)
  #frontRemote = null;          // { session, id } of the remote window in front, or null when a window of this desk is
  #session = '';                // the remote session whose programs the remote group of the taskbar shows (the front one, else the last one; DeskModel.activeSession)
  #lastWin = new Map();         // session id -> the id of the window that was last in front there (a click on the session brings that one back)
  #hover = 0;                   // timer of the hover that opens or closes the list
  #lastOpen = new WeakMap();    // window -> the time of its last request for a window (a flood of requests costs nothing more)

  get #all() { return [...this.querySelectorAll('.d-work > .d-win')]; }

  connectedCallback() {
    this.#work = this.querySelector('.d-work');
    if (!this.#work) return;
    this.addEventListener('click', this.#click);
    this.addEventListener('dblclick', this.#dblclick);
    this.addEventListener('pointerdown', this.#pointerdown, true);
    this.addEventListener('contextmenu', this.#ctx, true);
    this.addEventListener('keydown', this.#key);
    this.addEventListener('pointerover', this.#over);
    this.addEventListener('toggle', this.#toggled, true);
    this.addEventListener('input', this.#find);
    this.addEventListener('pointerout', this.#out);
    addEventListener('click', this.#outside, true);
    document.addEventListener('fullscreenchange', this.#fullscreenChange);
    addEventListener('pagehide', this.#leave);
    addEventListener('message', this.#message);
    // a phone keeps few programs alive: what is over the cap (the oldest first, the order the server wrote) is let go
    if (matchMedia(PHONE).matches) for (const win of this.#all.slice(0, Math.max(0, this.#all.length - PHONE_MAX))) win.remove();
    for (const win of this.#all) this.#adopt(win);
    this.#picker = this.querySelector('.d-snaps');
    this.#places = this.dataset.places ?? '';
    this.#deskPath = this.dataset.deskPath ?? '';
    const front = this.#all.find((w) => w.classList.contains('focus')) ?? this.#all.filter((w) => this.#state(w) !== 'min').at(-1);
    if (front) this.#focus(front, false);
    this.#dock();
    if (this.#places) {
      document.addEventListener('click', this.#placeClick);
      const open = this.dataset.open;
      if (open) this.#deepLink(open);
    }
  }

  disconnectedCallback() {
    this.removeEventListener('click', this.#click);
    this.removeEventListener('dblclick', this.#dblclick);
    this.removeEventListener('pointerdown', this.#pointerdown, true);
    this.removeEventListener('contextmenu', this.#ctx, true);
    this.removeEventListener('keydown', this.#key);
    this.removeEventListener('pointerover', this.#over);
    this.removeEventListener('toggle', this.#toggled, true);
    this.removeEventListener('input', this.#find);
    this.removeEventListener('pointerout', this.#out);
    removeEventListener('click', this.#outside, true);
    document.removeEventListener('fullscreenchange', this.#fullscreenChange);
    removeEventListener('pagehide', this.#leave);
    removeEventListener('message', this.#message);
    clearTimeout(this.#timer);
    clearTimeout(this.#hover);
    clearTimeout(this.#pickTimer);
    document.removeEventListener('click', this.#placeClick);
  }

  // ---- what the switcher may ask (Switch.js) ----

  /** the windows of the desk in the order they were made */
  windows() { return this.#all; }

  /** a window to the front (a window in the dock comes back) */
  raise(win) { this.#focus(win); }

  /** closes a window like its close button */
  closeWindow(win) { this.#close(win); }

  /** a link of a program the host lists: its window comes to the front or is made; false: nothing was done */
  openLink(link) { return this.#open(link); }

  get #switching() { return SWITCHING.some((m) => this.classList.contains(m)); }

  // ---- what a window is ----

  #state(win) { return STATES.find((s) => win.classList.contains('st-' + s)) ?? 'normal'; }

  // a short fade-in for a window that opens or comes back from the taskbar; the class goes when the animation ends (and is not set on load)
  #arrive(win) {
    win.classList.remove('d-in');
    void win.offsetWidth;
    win.classList.add('d-in');
    setTimeout(() => win.classList.remove('d-in'), 300);
  }

  #setState(win, state) {
    if (state !== 'min' && win.classList.contains('st-min')) this.#arrive(win);
    for (const s of STATES) win.classList.remove('st-' + s);
    if (state !== 'normal') win.classList.add('st-' + state);
    if (state !== 'min') this.#live(win);
  }

  // the place a window has when it is normal (the classes of the server and what this script set after them are both the custom properties)
  #geom(win) {
    const css = getComputedStyle(win);
    const f = (name, d) => { const v = parseFloat(css.getPropertyValue(name)); return Number.isFinite(v) ? v / 100 : d; };
    return { x: f('--wx', 0.05), y: f('--wy', 0.05), w: f('--ww', 0.4), h: f('--wh', 0.5) };
  }

  #place(win, g) {
    win.style.setProperty('--wx', pct(g.x));
    win.style.setProperty('--wy', pct(g.y));
    win.style.setProperty('--ww', pct(g.w));
    win.style.setProperty('--wh', pct(g.h));
  }

  #adopt(win) {
    const bar = win.querySelector('.d-wbar');
    if (bar) bar.tabIndex = 0;
    if (!win.querySelector('.d-rs')) {
      for (const edge of EDGES) {
        const handle = document.createElement('span');
        handle.className = 'd-rs';
        handle.dataset.edge = edge;
        win.append(handle);
      }
    }
    if (this.#state(win) !== 'min') this.#live(win);
  }

  // a program the host lists is shown in its window: an iframe with the address of the window (the policy of this page frames exactly the listed origins)
  #live(win) {
    const body = win.querySelector('.d-wbody');
    const href = win.dataset.href ?? '';
    if (!body || !win.hasAttribute('data-frame') || win.hasAttribute('data-own') || body.querySelector('iframe') || !web(href)) return;
    const frame = document.createElement('iframe');
    frame.src = href;
    frame.name = frameName(matchMedia(PHONE).matches);      // the phone shell's frames say so (PhoneBack.js): the page in it leaves out its own bar of places
    frame.title = win.getAttribute('aria-label') ?? '';
    frame.setAttribute('sandbox', SANDBOX);
    frame.referrerPolicy = 'no-referrer';
    body.replaceChildren(frame);
    win.classList.add('live');
    frame.addEventListener('load', () => this.#follow(win, frame));
  }

  // the title of a window follows the title of the page it shows (decision 508): read on every load and when the page's <title> changes; a frame of another origin cannot be read and keeps what baseDesk.title says
  #follow(win, frame) {
    let doc = null;
    try { doc = frame.contentDocument; } catch { return; }
    if (!doc) return;
    const read = () => { const t = (doc.title ?? '').trim(); if (t && t !== win.dataset.title) this.#retitle(win, t); };
    read();
    const node = doc.querySelector('title');
    if (node) new MutationObserver(read).observe(node, { childList: true, characterData: true, subtree: true });
  }

  // ---- order and focus ----

  #focus(win, save = true) {
    this.#frontRemote = null;
    if (this.#state(win) === 'min') this.#setState(win, 'normal');
    const others = this.#all.filter((w) => w !== win).sort((a, b) => (parseInt(a.style.zIndex, 10) || Z0) - (parseInt(b.style.zIndex, 10) || Z0));
    others.forEach((w, i) => { w.classList.remove('focus'); w.style.zIndex = String(Math.min(Z0 + i, Z1 - 1)); });
    win.classList.add('focus');
    win.style.zIndex = String(Math.min(Z0 + others.length, Z1));
    this.#sync(save);
  }

  // after a window left or went to the dock: the one that is highest and open takes the focus
  #next() {
    const open = this.#all.filter((w) => this.#state(w) !== 'min').sort((a, b) => (parseInt(a.style.zIndex, 10) || Z0) - (parseInt(b.style.zIndex, 10) || Z0));
    if (open.length) this.#focus(open.at(-1));
    else this.#sync(true);
  }

  // the taskbar, and the layout to keep
  #sync(save) {
    this.#dock();
    if (save) {
      clearTimeout(this.#timer);
      this.#timer = setTimeout(() => this.#save(false), SAVE_AFTER);
    }
  }

  // the title of a window: what the app set (decision 501), else the name of the app
  #titleOf(win) { return win.dataset.title || win.getAttribute('aria-label') || ''; }

  // ---- the taskbar (decisions 500, 817, 819) ----
  //
  // One key per app of one session, local or remote, the same key, strokes and list. What the keys show is computed by DeskModel.js from the entries of #entries(); this draws it. The windows of this desk are real elements;
  // the windows of a remote desk are told by the host (setSession) and every action on them goes out as an event (the host acts, never this script): a menu or list is bound to the session and the window id of its row
  // and looked up again when a row is used, so a session that changed in between never receives the action of an old row.

  /** the id of a window of this desk inside the taskbar's model (a counter; never shown) */
  #idOf(win) { return win.dataset.wid ?? (win.dataset.wid = 'w' + (++this.#wid)); }

  /** every window the taskbar knows: this desk's own, then those of the remote sessions the host told about */
  #entries() {
    const frontWin = this.#frontRemote ? null : this.#all.find((w) => w.classList.contains('focus') && this.#state(w) !== 'min');
    const out = this.#all.map((win) => ({ session: '', id: this.#idOf(win), app: win.dataset.app ?? '', title: this.#titleOf(win), min: this.#state(win) === 'min', front: win === frontWin, win }));
    for (const [session, s] of this.#remote) {
      for (const w of s.windows) out.push({ session, id: w.id, app: w.app, title: w.title || s.name || w.app, min: !!w.min, front: !!this.#frontRemote && this.#frontRemote.session === session && this.#frontRemote.id === w.id });
    }
    return out;
  }

  /** the remote desk's windows, told by the host (the Remote app): <list> = [{ id, app, title, min }] for the session <id> named <name>; an empty list or no list forgets the session. The front window is set by activateRemote. */
  setSession(id, name, list) {
    if (typeof id !== 'string' || !id) return;
    const windows = Array.isArray(list) ? list.filter((w) => w && typeof w.id === 'string' && typeof w.app === 'string').map((w) => ({ id: w.id, app: w.app, title: typeof w.title === 'string' ? w.title.slice(0, 120) : '', min: !!w.min })) : [];
    if (windows.length) this.#remote.set(id, { name: typeof name === 'string' ? name.slice(0, 80) : '', windows });
    else this.#remote.delete(id);
    if (this.#frontRemote && !this.#remote.get(this.#frontRemote.session)?.windows.some((w) => w.id === this.#frontRemote.id)) this.#frontRemote = null;      // a window that is gone is no longer in front
    this.#dock();
  }

  /** the host says a remote window is now the one in front (and so no window of this desk is) */
  activateRemote(session, id) {
    if (!this.#remote.get(session)?.windows.some((w) => w.id === id)) return;
    this.#frontRemote = { session, id };
    this.#lastWin.set(session, id);
    for (const w of this.#all) w.classList.remove('focus');
    this.#dock();
  }

  // the host acts on a remote window: the desk only says what the person asked, with the session and the window id of the row it was asked at
  #askRemote(action, ref) {
    this.dispatchEvent(new CustomEvent('desk-remote', { bubbles: true, detail: { action, session: ref.session, id: ref.id } }));
  }

  // the windows of a taskbar entry: those of its app id, and those that show the entry's own address (a window of an own place has the id of the desk's app, not of the pinned entry; same origin, and for this server the same path or one under it)
  #windowsOf(id) {
    const item = [...this.querySelectorAll('.d-keys a.d-dk[data-app]')].find((a) => a.dataset.app === id && !a.hasAttribute('data-extra') && !a.dataset.session);
    return this.#all.filter((w) => w.dataset.app === id || (item && this.#shows(item, w)));
  }

  #shows(item, win) {
    try {
      const u = new URL(item.getAttribute('href') ?? '', location.href), v = new URL(win.dataset.href ?? '', location.href);
      if (v.origin !== u.origin) return false;
      if (u.origin !== location.origin) return true;
      const base = u.pathname.replace(/\/$/, '');
      return v.pathname === u.pathname || (base !== '' && v.pathname.startsWith(base + '/'));
    } catch { return false; }
  }

  // the entries a key stands for: its remote session's windows of that app, or the windows of this desk that belong to it
  #entriesOf(item, entries) {
    const session = item.dataset.session ?? '';
    if (session) return entries.filter((e) => e.session === session && e.app === item.dataset.app);
    const wins = this.#windowsOf(item.dataset.app);
    return entries.filter((e) => !e.session && wins.includes(e.win));
  }

  // the strokes under a key: one accent stroke for each window of the active app, a short grey one for an app in the background; the count of notices is not here (a number on a key is for notices)
  #mark(item, list, front) {
    const { accent, grey } = strokes(list, front);
    if (list.length) item.setAttribute('data-running', ''); else item.removeAttribute('data-running');
    if (accent) item.setAttribute('data-focused', ''); else item.removeAttribute('data-focused');
    const sig = accent + (grey ? 'g' : '');
    let box = item.querySelector(':scope > .d-strokes');
    if (!box) { box = document.createElement('span'); box.className = 'd-strokes'; box.setAttribute('aria-hidden', 'true'); item.append(box); }
    if (box.dataset.sig !== sig) {
      box.dataset.sig = sig;
      box.replaceChildren(...Array.from({ length: accent || (grey ? 1 : 0) }, () => { const i = document.createElement('i'); if (accent) i.className = 'on'; return i; }));
    }
    const name = item.getAttribute('aria-label') ?? '';
    item.title = list.length === 1 ? list[0].title || name : name;
  }

  #dock() {
    const entries = this.#entries();
    const front = frontOf(entries);
    const room = this.querySelector('.d-keys .d-open');
    const active = this.#session = activeSession(entries, this.#session);      // the one session the remote group shows
    const seen = new Set(), covered = new Set();
    for (const item of this.querySelectorAll('.d-keys a.d-dk[data-app]')) {
      const extra = item.hasAttribute('data-extra');
      const remote = !!item.dataset.session;
      let list = this.#entriesOf(item, entries);
      if (extra && !remote) list = list.filter((e) => !covered.has(e.win));      // a window that a pinned entry shows gives no extra key
      if (extra && (!list.length || (remote && item.dataset.session !== active))) { item.closest('b-context.d-item')?.remove(); continue; }      // a key of a session that is not the shown one is not in the group
      this.#mark(item, list, front);
      this.#fillMenu(item, list, front);
      seen.add((item.dataset.session ?? '') + '|' + item.dataset.app);
      if (!extra && !remote) for (const e of list) covered.add(e.win);
    }
    if (room) {
      for (const [key, list] of groupEntries(entries.filter((e) => !e.session && !(e.win && covered.has(e.win))))) {
        if (seen.has(key)) continue;
        seen.add(key);
        const first = list[0];
        const key_ = this.#extraKey(first, list);
        if (!key_) continue;
        room.append(key_.closest('b-context.d-item') ?? key_);
        this.#mark(key_, this.#entriesOf(key_, entries), front);
        this.#fillMenu(key_, this.#entriesOf(key_, entries), front);
      }
    }
    this.#remoteGroup(entries, front, active, seen);
    this.#refreshList(entries, front);
  }

  // The remote group (the owner's reference of 18 Dec): ONE pill at the end of the keys, the remote key first, then the programs of the active session only (no space kept for another session). A local app in front leaves the last
  // session in the group, a little dimmed (away); no session with a window, no group. The programs' keys are the same keys as the local ones (#extraKey).
  #remoteGroup(entries, front, active, seen) {
    const keys = this.querySelector('.d-keys');
    let group = keys?.querySelector(':scope > .d-rgroup') ?? null;
    if (!keys || !active) { group?.remove(); return; }
    if (!group) {
      group = document.createElement('span');
      group.className = 'd-rgroup';
      group.setAttribute('role', 'group');
      const key = document.createElement('button');
      key.type = 'button';
      key.className = 'd-dk d-rkey';
      key.append(this.#remoteIcon());
      const room = document.createElement('span');
      room.className = 'd-rkeys';
      group.append(key, room);
      keys.append(group);
    }
    const name = this.#remote.get(active)?.name ?? '';
    const key = group.querySelector('.d-rkey');
    group.classList.toggle('away', !(front && front.session === active));
    group.setAttribute('aria-label', name);
    key.setAttribute('aria-label', name);
    this.#mark(key, entries.filter((e) => e.session === active), null);      // open, never active: a short grey stroke
    key.title = name;
    const room = group.querySelector('.d-rkeys');
    for (const { app, list } of groupKeys(entries, active)) {
      if (seen.has(active + '|' + app)) continue;
      seen.add(active + '|' + app);
      const a = this.#extraKey(list[0], list);
      if (!a) continue;
      room.append(a.closest('b-context.d-item') ?? a);
      this.#mark(a, this.#entriesOf(a, entries), front);
      this.#fillMenu(a, this.#entriesOf(a, entries), front);
    }
  }

  // an app that is open and not pinned: its key stands at the end of the pinned ones while a window is open (the key is the server's own template, K01: an empty key is never made; remote sessions' keys the same)
  #extraKey(first, list) {
    const template = this.querySelector('template#d-keytpl');
    if (!template) return null;
    const holder = document.importNode(template.content.firstElementChild, true);
    const a = holder.querySelector('a.d-dk');
    if (!a) return null;
    const remote = !!first.session;
    const name = remote ? (this.#remote.get(first.session)?.name || first.app) : (first.win?.getAttribute('aria-label') ?? '');
    a.href = remote ? '#' : (first.win?.dataset.href ?? '');
    if (!remote) { a.target = '_blank'; a.rel = 'noopener noreferrer'; } else { a.removeAttribute('target'); a.removeAttribute('rel'); }
    a.setAttribute('aria-label', remote ? `${name}` : name);
    a.title = name;
    a.dataset.app = first.app;
    if (remote) a.dataset.session = first.session;
    a.setAttribute('data-frame', '');
    a.setAttribute('data-extra', '');
    const icon = remote ? this.#appIcon(first.app) : first.win?.querySelector('.d-wbar .ico');
    const own = a.querySelector('.ico');
    if (icon) (own ? own.replaceWith(icon.cloneNode(true)) : a.prepend(icon.cloneNode(true)));
    else if (own) own.remove();
    // the menu lines that only a local, unpinned app has: open it, pin it (the id goes into the form); a remote key has the windows and their actions only
    for (const part of holder.querySelectorAll('.menu > *')) {
      if (part.matches('form') && part.elements.kind?.value === 'pin') { if (remote) part.hidden = true; else part.elements.value.value = first.app; }
      else if (remote && part.matches('a[href="#open"], .menu-sep')) part.hidden = true;
    }
    return a;
  }

  // the icon of a program of a remote session: the picture of the same app on this desk when it has a key (pinned), else the remote picture
  #appIcon(app) {
    const own = [...this.querySelectorAll('.d-keys a.d-dk[data-app]')].find((a) => a.dataset.app === app && !a.dataset.session)?.querySelector('.ico');
    return own ? own.cloneNode(true) : this.#remoteIcon();
  }

  // the remote picture the host gave (data-remote-icon, a path of this server) over the monitor symbol, which stays under it while it loads
  #remoteIcon() {
    const shell = document.createElement('span');
    shell.className = 'ico themed';
    shell.setAttribute('aria-hidden', 'true');
    const svg = this.querySelector('.d-sw-btn svg');
    if (svg) shell.append(svg.cloneNode(true));
    const src = this.dataset.remoteIcon ?? '';
    if (/^\/(?!\/)[^\\]*$/.test(src) && !src.includes('..')) {
      const img = document.createElement('img');
      img.className = 'ico-img';
      img.alt = '';
      img.width = img.height = 128;
      img.src = src;
      shell.classList.add('has-img');
      shell.append(img);
    }
    return shell;
  }

  // ---- the window lines of a key's menu and the list above a key ----

  // one row of a window list or a menu: the server's own row (template#d-rowtpl) with the title as text and the id of its window and session on it
  #row(e, front) {
    const template = this.querySelector('template#d-rowtpl');
    const row = template ? document.importNode(template.content.firstElementChild, true) : null;
    if (!row) return null;
    row.dataset.sid = e.session || '';
    row.dataset.wid = e.id;
    const current = e === front;
    row.classList.toggle('cur', current);
    row.classList.toggle('min', !!e.min);
    const title = row.querySelector('.wrow-t > span');
    if (title) title.textContent = e.title;
    const t = row.querySelector('.wrow-t');
    if (current) t.setAttribute('aria-current', 'true'); else t.removeAttribute('aria-current');
    const x = row.querySelector('.rx');
    if (x) x.setAttribute('aria-label', (x.getAttribute('aria-label') ?? '').replace('{name}', e.title));
    return row;
  }

  // the right-click menu of a key lists its windows first (one row each, the same row as the list), then the server's lines; kept current by every #dock
  #fillMenu(item, list, front) {
    const menu = item.closest('b-context')?.querySelector('.menu');
    if (!menu) return;
    let box = menu.querySelector(':scope > .d-wrows');
    if (!list.length) { box?.remove(); }
    else {
      if (!box) { box = document.createElement('div'); box.className = 'd-wrows'; box.setAttribute('role', 'group'); menu.prepend(box); }
      box.replaceChildren(...list.map((e) => this.#row(e, front)).filter(Boolean));
    }
    // the lines of a window (layouts, maximise, minimise, full screen) are only for an app that has a window of this desk
    const local = list.some((e) => e.win);
    for (const a of menu.querySelectorAll('a[href="#layouts"], a[href="#max"], a[href="#min"], a[href="#full"]')) a.hidden = !local;
  }

  #entriesOfKey(item) { return this.#entriesOf(item, this.#entries()); }

  // the remote key: one session brings its window back; several show the list of the sessions
  #remoteKey(key) {
    const entries = this.#entries();
    if (sessionsOf(entries).size > 1) {
      if (this.#listItem === key && this.#list && !this.#list.hidden) this.#closeList(); else this.#showList(key, true);
      return;
    }
    this.#pickSession(this.#session);
  }

  // a session's row (or the remote key of the only session) was used: the host brings the window that was last in front there, or the first one; a session that is gone does nothing
  #pickSession(session) {
    this.#closeList();
    const t = sessionTarget(this.#entries(), session, this.#lastWin.get(session));
    if (t) this.#askRemote('activate', t);
    else this.#dock();
  }

  // a click on the key of an app that has windows: one window comes to the front, or goes to the taskbar when it is in front already; several: their list. False: the app has no window, the link opens one.
  #taskbar(item) {
    const entries = this.#entries();
    const list = this.#entriesOf(item, entries);
    if (!list.length) return !!item.dataset.session;      // a remote key never follows its link
    if (list.length === 1) {
      const e = list[0];
      if (e.session) this.#askRemote(e.front ? 'minimise' : 'activate', e);
      else if (e.front) { this.#setState(e.win, 'min'); e.win.classList.remove('focus'); this.#next(); } else this.#focus(e.win);
      return true;
    }
    if (this.#listItem === item && this.#list && !this.#list.hidden) this.#closeList(); else this.#showList(item, true);
    return true;
  }

  // the rows of an app's windows above its key: titles as text only (SEC-05), each with its round X
  #showList(item, focus) {
    const entries = this.#entries();
    const rows = this.#listRows(item, entries, frontOf(entries));
    if (rows.length < 2) { this.#closeList(); return; }
    if (!this.#list) {
      this.#list = document.createElement('div');
      this.#list.className = 'd-wlist';
      this.#list.setAttribute('role', 'menu');
      if (this.dataset.windowList) this.#list.setAttribute('aria-label', this.dataset.windowList);
      this.#list.addEventListener('pointerleave', () => this.#later(() => this.#closeList()));
      this.#list.addEventListener('pointerenter', () => clearTimeout(this.#hover));
      this.append(this.#list);
    }
    this.#listItem = item;
    this.#list.hidden = false;
    this.#list.replaceChildren(...rows);
    const desk = this.getBoundingClientRect();
    const at = item.getBoundingClientRect();
    const w = this.#list.offsetWidth;
    this.#list.style.left = Math.round(clamp(at.left - desk.left + at.width / 2 - w / 2, 8, desk.width - w - 8)) + 'px';
    if (focus) this.#list.querySelector('.wrow-t')?.focus();
  }

  // the rows a list shows: the windows of an app's key (one row each), or, for the remote key, the sessions (one row each, the active one marked; no X: a session is not closed here)
  #listRows(item, entries, front) {
    if (item.classList.contains('d-rkey')) return sessionRows(entries, this.#session).map((s) => this.#sessionRow(s)).filter(Boolean);
    return this.#entriesOf(item, entries).map((e) => this.#row(e, front)).filter(Boolean);
  }

  #sessionRow(s) {
    const e = { session: s.session, id: '', title: this.#remote.get(s.session)?.name || s.session, min: s.min };
    const row = this.#row(e, s.current ? e : null);
    if (!row) return null;
    row.dataset.pick = '1';
    row.querySelector('.rx')?.remove();
    return row;
  }

  // a window came or went while the list is open: the rows follow; the list is gone when fewer than two windows are left (a stale row is dropped with it)
  #refreshList(entries, front) {
    if (!this.#list || this.#list.hidden || !this.#listItem) return;
    const rows = this.#listItem.isConnected ? this.#listRows(this.#listItem, entries, front) : [];
    if (rows.length < 2) { this.#closeList(); return; }
    const focused = this.#list.contains(document.activeElement);
    this.#list.replaceChildren(...rows);
    if (focused) this.#list.querySelector('.wrow-t')?.focus();
  }

  #closeList() {
    clearTimeout(this.#hover);
    if (this.#list) this.#list.hidden = true;
    this.#listItem = null;
  }

  #later(fn) { clearTimeout(this.#hover); this.#hover = setTimeout(fn, 280); }

  // a row of the list or of a menu was used: the title activates its window, the X closes ONLY that window (not switching to it first); the row is looked up again here, so a row whose session or window is gone does nothing
  #rowAct(act, row) {
    if (row.dataset.pick) { this.#pickSession(row.dataset.sid ?? ''); return; }
    const entries = this.#entries();
    const ref = { session: row.dataset.sid ?? '', id: row.dataset.wid ?? '' };
    const target = act === 'close' ? closeTarget(entries, ref) : resolve(entries, ref);
    if (!target) { this.#dock(); return; }      // stale: the rows are drawn again from what exists now
    const e = resolve(entries, ref);
    if (act === 'close') {
      if (e.session) this.#askRemote('close', e); else this.#close(e.win);
      return;
    }
    this.#closeList();
    row.closest('details')?.removeAttribute('open');
    if (e.session) this.#askRemote('activate', e); else this.#focus(e.win);
  }

  // hovering the key of an app with several windows shows the list, leaving it closes it a moment later
  #over = (e) => {
    if (e.pointerType === 'touch') return;
    const max = e.target.closest?.('.d-wc[data-act="max"]');
    if (max) { if (!this.#switching && this.#picker) this.#pickLater(max); return; }
    if (e.target.closest?.('.d-snaps')) { clearTimeout(this.#pickTimer); return; }
    const item = e.target.closest?.('.d-keys a.d-dk[data-app]');
    if (!item || this.#switching) return;
    if ((this.#listItem !== item || this.#list?.hidden) && this.#entriesOfKey(item).length > 1) this.#later(() => this.#showList(item, false));
    else clearTimeout(this.#hover);
  };

  #out = (e) => {
    if (e.pointerType === 'touch') return;
    if (e.target.closest?.('.d-wc[data-act="max"], .d-snaps')) {
      clearTimeout(this.#pickTimer);
      if (!e.relatedTarget?.closest?.('.d-wc[data-act="max"], .d-snaps')) this.#pickTimer = setTimeout(() => this.#closePicker(), 280);
      return;
    }
    if (e.target.closest?.('.d-keys a.d-dk[data-app]') && !e.relatedTarget?.closest?.('.d-wlist, .d-keys a.d-dk[data-app]')) this.#later(() => this.#closeList());
  };

  // ---- the start panel (K09) ----

  // the search field has the focus as soon as the panel opens, and what was typed before is gone when it closes
  #toggled = (e) => {
    const panel = e.target;
    if (!(panel instanceof HTMLElement) || panel.id !== 'd-start') return;
    const input = panel.querySelector('.grid-search input[name="q"]');
    if (!input) return;
    if (e.newState === 'open') input.focus();
    else if (input.value) { input.value = ''; this.#found(panel, ''); }
  };

  // the apps filter while typing: the tiles that match, from every row and folder, stand in one row of their own; the form still searches on the server (Enter)
  #find = (e) => {
    const input = e.target;
    if (!(input instanceof HTMLInputElement) || !input.matches('#d-start .grid-search input[name="q"]')) return;
    this.#found(input.closest('#d-start'), input.value);
  };

  #found(panel, text) {
    const grid = panel.querySelector('.grid');
    if (!grid) return;
    const q = fold(text);
    let box = grid.querySelector(':scope > .grid-found');
    if (!q) { box?.remove(); grid.classList.remove('finding'); return; }
    if (!box) { box = document.createElement('div'); box.className = 'tiles grid-found'; grid.append(box); }
    const seen = new Set();
    const hits = [];
    for (const a of grid.querySelectorAll('a.tl[href]')) {
      if (a.closest('.grid-found')) continue;
      const key = a.getAttribute('href') + '\n' + a.textContent;
      if (seen.has(key) || !fold(a.textContent + ' ' + (a.getAttribute('aria-label') ?? '')).includes(q)) continue;
      seen.add(key);
      hits.push(a.cloneNode(true));
    }
    box.replaceChildren(...hits);
    grid.classList.add('finding');
  }

  // ---- the picker of snap layouts: six layouts, shown by hover, right-click, long press, the keyboard or the window menu (decision 820) ----

  // the pointer rests on the maximise button of a window: after a moment the layouts show under it; the zones are plain buttons the server wrote (every word is its)
  #pickLater(button) {
    clearTimeout(this.#pickTimer);
    if (this.#pickFor === button && !this.#picker.hidden) return;
    this.#pickTimer = setTimeout(() => {
      const win = button.closest('.d-work > .d-win');
      if (!win || this.#drag || this.#switching || !button.isConnected) return;
      this.#pickFor = button;
      this.#openPicker(win, button.getBoundingClientRect(), 'below', false);
    }, PICK_AFTER);
  }

  // the picker for <win> at <at> (a rectangle: the maximise button, a key of the taskbar, the title bar); <side> says where it opens; <focus>: the keyboard goes into it (arrows move between the zones, Enter snaps, Escape closes)
  #openPicker(win, at, side = 'below', focus = true) {
    if (!this.#picker || this.#switching) return;
    clearTimeout(this.#pickTimer);
    this.#pickWin = win;
    const desk = this.getBoundingClientRect();
    this.#picker.hidden = false;
    const w = this.#picker.offsetWidth, h = this.#picker.offsetHeight;
    this.#picker.style.left = Math.round(clamp(at.left - desk.left + at.width / 2 - w / 2, 8, desk.width - w - 8)) + 'px';
    this.#picker.style.top = Math.round(side === 'above' ? Math.max(8, at.top - desk.top - h - 8) : Math.min(at.bottom - desk.top + 6, desk.height - h - 8)) + 'px';
    if (focus) this.#picker.querySelector('button[data-zone]')?.focus();
  }

  #closePicker() {
    clearTimeout(this.#pickTimer);
    if (this.#picker) this.#picker.hidden = true;
    this.#pickFor = null;
    this.#pickWin = null;
  }

  // the arrows inside the open picker: left and right go from field to field, up and down from layout to layout; Escape closes and gives the keyboard back to the window
  #pickKey(e) {
    const fields = [...this.#picker.querySelectorAll('button[data-zone]')];
    const at = fields.indexOf(document.activeElement);
    if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); const win = this.#pickWin; this.#closePicker(); win?.querySelector('.d-wbar')?.focus(); return; }
    if (at < 0 || !['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(e.key)) return;
    e.preventDefault();
    const groups = [...this.#picker.querySelectorAll('.d-sl')];
    const g = groups.findIndex((x) => x.contains(document.activeElement));
    if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') fields[(at + (e.key === 'ArrowRight' ? 1 : -1) + fields.length) % fields.length].focus();
    else groups[(g + (e.key === 'ArrowDown' ? 1 : -1) + groups.length) % groups.length].querySelector('button[data-zone]')?.focus();
  }

  // a window into a place of the work area (a half, a third, a quarter)
  #snapTo(win, zone) {
    if (!ZONES.includes(zone) && zone !== 'max') return;
    this.#setState(win, zone);
    this.#focus(win);
  }

  // a press outside the taskbar and its list closes the list
  #outside = (e) => {
    if (this.#list && !this.#list.hidden && !e.target.closest?.('.d-wlist, .d-keys a.d-dk[data-app], .d-rkey')) this.#closeList();
  };

  // ---- the places of the app itself as windows (decision 502, D2) ----

  // a path of THIS server that may be a window: not this desk, not a door or the API (the server refuses the same on a deep link, DeskPlaces)
  #placeAt(href) {
    let u;
    try { u = new URL(href, location.href); } catch { return null; }
    if (u.origin !== location.origin || u.username || u.password) return null;
    if (!placeAllowed(u.pathname, this.#deskPath)) return null;
    return u.pathname + u.search + u.hash;
  }

  // a window of the app itself at <path>; one that shows it already comes to the front. Null: no room, or the address is no place
  #openPlace(href, title, symbol) {
    const path = this.#placeAt(href);
    if (!path || !this.#places) return null;
    const have = this.#all.find((w) => w.dataset.app === this.#places && absolute(w.dataset.href ?? '') === absolute(path));
    if (have) { if (title) this.#retitle(have, title); this.#focus(have); return have; }
    const name = this.dataset.placesName ?? '';
    const win = this.#make(this.#places, name, path, symbol ?? this.querySelector('template#d-ptpl')?.content.querySelector('.ico'));
    if (win && title) this.#retitle(win, title);
    return win;
  }

  // the symbol of the link a place was opened from (its own .ico, or the icon of a menu item in an .ico shell): the window and its taskbar item show it, not the app's; null when the link has none (decision 550)
  #symbolOf(a) {
    const own = a.querySelector('.ico');
    if (own) return own;
    const svg = a.querySelector('svg.icon');
    if (!svg) return null;
    const shell = document.createElement('span');
    shell.className = 'ico themed';
    shell.setAttribute('aria-hidden', 'true');
    shell.append(svg.cloneNode(true));
    return shell;
  }

  // ?open= of a deep link (decision 503): the desk of a phone shows no place as a window yet, so it sends the visit on to the page itself
  #deepLink(open) {
    if (matchMedia(PHONE).matches) {
      const path = this.#placeAt(open);
      if (path) location.replace(apart(path));      // nodesk=1 goes in the query, before a #hash (decision 509)
      return;
    }
    this.#openPlace(open, '');
    history.replaceState(null, '', location.pathname);      // the address is the desk's again: a reload does not open the window a second time
  }

  // a link to a place of this server, clicked in the desk, its panels or its menus, opens a window instead of leaving the desk
  #placeClick = (e) => {
    if (e.defaultPrevented || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey || matchMedia(PHONE).matches || this.#switching) return;
    const a = e.target.closest?.('a[href]');
    if (!a || a.hasAttribute('data-frame') || a.hasAttribute('download') || (a.target && a.target !== '_self') || !a.closest('b-desk, .d-spot, .d-notices, .menu.d-menu')) return;
    if (!this.#openPlace(a.getAttribute('href') ?? '', (a.getAttribute('aria-label') || a.textContent || '').trim().replace(/\s+/g, ' '), this.#symbolOf(a))) return;
    e.preventDefault();
    for (const p of document.querySelectorAll('[popover]:popover-open')) p.hidePopover?.();
    document.querySelector('.d-spot[open]')?.close?.();
  };

  // ---- what an app in a window may ask (decision 501, D3) ----

  // the origin of the address a window shows (never taken from a message); '' when it has none
  #originOf(win) { try { return new URL(win.dataset.href ?? '', location.href).origin; } catch { return ''; } }

  #frameOf(win) { return win.querySelector(':scope > .d-wbody > iframe'); }

  #message = (e) => {
    if (matchMedia(PHONE).matches) return;      // the phone's desk is for a later round
    // the window is found by the source of the message: the frame this desk made, never a name in the message
    const win = this.#all.find((w) => { const f = this.#frameOf(w); return f && f.contentWindow && f.contentWindow === e.source; });
    if (!win) return;
    const ask = acceptOpen(e, this.#frameOf(win).contentWindow, this.#originOf(win));
    if (!ask) return;
    const now = Date.now();
    if (now - (this.#lastOpen.get(win) ?? 0) < 100) return;
    this.#lastOpen.set(win, now);
    if (ask.kind === 'title') this.#retitle(win, ask.title);
    else this.#openUrl(win, ask.url, ask.title);
  };

  // the title of a window: the bar and the taskbar's list show it; an empty one is the name of the app again
  #retitle(win, title) {
    if (title) win.dataset.title = title; else delete win.dataset.title;
    const label = win.querySelector('.d-wbar b');
    if (label) label.textContent = this.#titleOf(win);
    this.#dock();
  }

  // a new window of the app of <from> at an address of its origin; one that shows the same address already comes to the front instead
  #openUrl(from, url, title) {
    // an address of the desk's own origin (a window of an own place) is a place like any other: the same filter as a click on a link
    if (this.#originOf(from) === location.origin) { const path = this.#placeAt(url); if (!path) return null; url = absolute(path); }
    const have = this.#all.find((w) => w.dataset.app === from.dataset.app && absolute(w.dataset.href ?? '') === url);
    if (have) { if (title) this.#retitle(have, title); this.#focus(have); return have; }
    const win = this.#make(from.dataset.app, from.getAttribute('aria-label') ?? '', url, from.querySelector('.d-wbar .ico'));
    if (!win) return null;
    if (title) this.#retitle(win, title);
    return win;
  }

  // a window of this server is kept by its path (the server writes such a window back as a place of the app, decision 502)
  #kept(href) {
    try { const u = new URL(href, location.href); return u.origin === location.origin ? u.pathname + u.search + u.hash : href; } catch { return href; }
  }

  async #save(leaving) {
    const url = this.dataset.save;
    this.#timer = 0;
    if (!url) return;
    const windows = this.#all.map((w) => {
      const g = this.#geom(w);
      return { app: w.dataset.app, href: this.#kept(w.dataset.href ?? ''), x: round3(g.x), y: round3(g.y), w: round3(g.w), h: round3(g.h), state: this.#state(w) };
    });
    try {
      await fetch(url, { method: 'POST', credentials: 'same-origin', keepalive: leaving, headers: { 'Content-Type': 'application/json', 'X-Base': '1' }, body: JSON.stringify({ kind: 'windows', windows }) });
    } catch { /* the layout is kept the next time; nothing to tell the person */ }
  }

  #leave = () => { if (this.#timer) { clearTimeout(this.#timer); this.#save(true); } };

  // ---- opening ----

  // a link of a program the host lists: the window of the app comes to the front (the one that shows this address when the app has several), or is made. False: nothing was done, the link works as it is (a new tab).
  #open(link) {
    const id = link.dataset.app;
    const href = absolute(link.getAttribute('href') ?? '');
    const have = this.#windowsOf(id);
    if (have.length) { this.#focus(have.find((w) => absolute(w.dataset.href ?? '') === href) ?? have.at(-1)); return true; }
    const kept = this.#closedOwn.get(id);
    if (kept) { this.#closedOwn.delete(id); this.#work.append(kept); this.#focus(kept); return true; }      // an own program comes back with its content
    const name = link.getAttribute('aria-label') || link.textContent.trim();
    return !!this.#make(id, name, href, link.querySelector('.ico'));
  }

  // a new window: the server's template, set by property (never markup). <icon> is the themed icon of the app (decision 468), copied. Null: no room, or no template (a page without windows of programs).
  #make(id, name, href, icon) {
    const template = this.querySelector('template#d-wtpl');      // by its id: the grid's folder forms are templates too
    if (!id || !template || !web(href)) return null;
    if (this.#all.length >= (matchMedia(PHONE).matches ? PHONE_MAX : MAX)) {
      // a phone lets the oldest program go (the lowest one), a desktop refuses the window
      if (!matchMedia(PHONE).matches) return null;
      [...this.#all].sort((a, b) => (parseInt(a.style.zIndex, 10) || Z0) - (parseInt(b.style.zIndex, 10) || Z0))[0]?.remove();
    }
    const win = document.importNode(template.content.firstElementChild, true);
    win.setAttribute('aria-label', name);
    win.dataset.app = id;
    win.dataset.href = href;
    const label = win.querySelector('.d-wbar b');
    if (label) label.textContent = name;
    const mark = win.querySelector('.d-wbar .ico');
    if (mark && icon) mark.replaceWith(icon.cloneNode(true));
    const open = win.querySelector('.d-wbar a.menu-item');
    if (open) { open.setAttribute('href', apart(href)); open.setAttribute('target', '_blank'); open.setAttribute('rel', 'noopener noreferrer'); }
    this.#place(win, startPlace(this.#all.length, this.#work.getBoundingClientRect().height));      // under the wall's icon row (decision 843)
    this.#work.append(win);
    this.#adopt(win);
    this.#focus(win);
    this.#arrive(win);
    return win;
  }

  // closing a window changes the front only when it was the one in front: closing another one (from the window list) never switches to anything
  #close(win) {
    const wasFront = win.classList.contains('focus');
    const had = wasFront || win.contains(document.activeElement);
    if (win.hasAttribute('data-own') && win.dataset.app) { win.classList.remove('focus'); this.#closedOwn.set(win.dataset.app, win); }
    win.remove();
    if (wasFront) this.#next(); else this.#sync(true);
    if (had) this.#enter(this.#all.find((w) => w.classList.contains('focus')));
  }

  // the stops of the keyboard in a window: what can take the focus and is shown; an embedded frame is one stop
  #stops(win) {
    return [...win.querySelectorAll('a[href], button, input, select, textarea, summary, iframe, [tabindex]')]
      .filter((el) => !el.disabled && !(el.localName === 'input' && el.type === 'hidden') && el.tabIndex >= 0 && !el.closest('[inert]') && el.checkVisibility({ visibilityProperty: true, contentVisibilityAuto: true }));
  }

  // keyboard focus into a window (its first stop), with no window left into the main area of the desk or the first item of the dock
  #enter(win) {
    const to = (win ? this.#stops(win)[0] : null) ?? (win ? win.querySelector('.d-wbar') : null)
      ?? this.querySelector('.d-dock a.d-dk') ?? this.#work;
    if (!to) return;
    if (to.tabIndex < 0 && !to.hasAttribute('tabindex')) to.setAttribute('tabindex', '-1');
    to.focus({ preventScroll: true });
  }

  // a line of a key's menu: it acts on the window of the app the key stands for (the one in front, else the last)
  #keyAct(what, item) {
    if (!item) return;
    if (what === '#open') { if (!this.#open(item)) window.open(item.href, '_blank', 'noopener'); return; }
    const wins = this.#entriesOf(item, this.#entries()).filter((e) => e.win).map((e) => e.win);
    const win = wins.find((w) => w.classList.contains('focus') && this.#state(w) !== 'min') ?? wins.at(-1);
    if (!win) return;
    if (what === '#max') { this.#toggleMax(win); return; }
    if (what === '#min') { this.#setState(win, 'min'); win.classList.remove('focus'); this.#next(); return; }
    if (what === '#full') { this.#fullscreen(win); return; }
    if (what === '#layouts') {
      if (this.#state(win) === 'min') this.#focus(win);
      this.#openPicker(win, item.getBoundingClientRect(), 'above');
    }
  }

  // true full screen (decision 819): the window covers the whole screen, taskbar and all, and the browser's own full screen is asked for; Escape or the browser's way out ends it. Never saved (a snapped or maximised window keeps its place).
  #fullscreen(win) {
    const on = !win.classList.contains('fs');
    for (const w of this.#all) w.classList.remove('fs');
    this.classList.toggle('has-fs', on);
    if (on) { win.classList.add('fs'); this.#focus(win); this.requestFullscreen?.().catch(() => {}); }
    else if (document.fullscreenElement) document.exitFullscreen?.().catch(() => {});
  }

  #fullscreenChange = () => { if (!document.fullscreenElement) { for (const w of this.#all) w.classList.remove('fs'); this.classList.remove('has-fs'); } };

  #toggleMax(win) {
    this.#setState(win, this.#state(win) === 'max' ? 'normal' : 'max');
    this.#focus(win);
  }

  // ---- the events ----

  #click = (e) => {
    if (performance.now() < this.#swallowUntil) { this.#swallowUntil = 0; e.preventDefault(); e.stopPropagation(); return; }      // the release after a long press on the maximise button
    const wline = e.target.closest?.('b-context[data-context="window"] .menu a[href^="#"]');
    if (wline) {
      e.preventDefault();
      e.stopPropagation();
      wline.closest('details')?.removeAttribute('open');
      const win = wline.closest('.d-work > .d-win');
      if (win && wline.getAttribute('href') === '#layouts') this.#openPicker(win, win.querySelector('.d-wbar').getBoundingClientRect(), 'below');
      else if (win && wline.getAttribute('href') === '#full') this.#fullscreen(win);
      return;
    }
    const rowBtn = e.target.closest?.('.wrow [data-act]');
    if (rowBtn) {
      e.preventDefault();
      e.stopPropagation();
      this.#rowAct(rowBtn.dataset.act, rowBtn.closest('.wrow'));
      return;
    }
    const line = e.target.closest?.('b-context[data-context="dock"] .menu a[href^="#"]');
    if (line) {
      e.preventDefault();
      e.stopPropagation();
      line.closest('details')?.removeAttribute('open');
      this.#keyAct(line.getAttribute('href'), line.closest('b-context').querySelector('a.d-dk'));
      return;
    }
    const zone = e.target.closest?.('.d-snaps button[data-zone]');
    if (zone) {
      const win = this.#pickWin ?? this.#pickFor?.closest('.d-work > .d-win');
      this.#closePicker();
      if (win) this.#snapTo(win, zone.dataset.zone);
      return;
    }
    const rk = e.target.closest?.('.d-rkey');
    if (rk && e.button === 0) { e.preventDefault(); this.#remoteKey(rk); return; }
    const tb = e.target.closest?.('.d-keys a.d-dk[data-app]');
    if (tb && e.button === 0 && !e.metaKey && !e.ctrlKey && !e.shiftKey && !e.altKey && this.#taskbar(tb)) { e.preventDefault(); return; }
    const act = e.target.closest('[data-act]');
    const win = e.target.closest('.d-work > .d-win');
    if (act && win) {
      e.preventDefault();
      if (act.dataset.act === 'close') this.#close(win);
      else if (act.dataset.act === 'min') { this.#setState(win, 'min'); win.classList.remove('focus'); this.#next(); }
      else if (act.dataset.act === 'max') { this.#closePicker(); this.#toggleMax(win); }
      else if (act.dataset.act === 'split') { this.#pickFor = act; this.#openPicker(win, act.getBoundingClientRect(), 'below', e.detail === 0); }      // the layouts under the split button (decision 850)
      return;
    }
    // the icons on the wall (decision 506): one click selects, a double-click or Enter (a click without a count) opens; without this script an icon is a plain link
    const folder = e.target.closest('.d-icons button.tl.folder');
    if (folder && e.button === 0 && !e.metaKey && !e.ctrlKey && !e.shiftKey && !e.altKey) {
      // a folder: the same select and open as an app; its own click would toggle the panel, so the two clicks of a double-click would open and shut it
      e.preventDefault();
      this.querySelector('.d-icons .sel')?.classList.remove('sel');
      folder.classList.add('sel');
      const panel = document.getElementById(folder.getAttribute('popovertarget') ?? '');
      if (e.detail !== 1 && panel && !panel.matches(':popover-open')) panel.showPopover?.();
      return;
    }
    const icon = e.target.closest('.d-icons a.tl');
    if (!e.target.closest('.d-icons .tl')) this.querySelector('.d-icons .sel')?.classList.remove('sel');
    if (icon && e.button === 0 && !e.metaKey && !e.ctrlKey && !e.shiftKey && !e.altKey) {
      this.querySelector('.d-icons .sel')?.classList.remove('sel');
      icon.classList.add('sel');
      if (e.detail === 1) { e.preventDefault(); return; }
    }
    const link = e.target.closest('a[data-frame]');
    if (!link || e.button !== 0 || e.metaKey || e.ctrlKey || e.shiftKey || e.altKey) return;
    if (this.#open(link)) {
      e.preventDefault();
      link.closest('[popover]')?.hidePopover?.();
    }
  };

  #dblclick = (e) => {
    if (this.#switching) return;
    const bar = e.target.closest('.d-wbar');
    if (bar && !e.target.closest('button, a, summary, .menu')) this.#toggleMax(bar.closest('.d-win'));
  };

  // a right click on the maximise button shows the layouts (the same picker as the hover, for a person with a mouse who does not wait)
  #ctx = (e) => {
    const max = e.target.closest?.('.d-wc[data-act="max"]');
    if (!max || this.#switching) return;
    const win = max.closest('.d-work > .d-win');
    if (!win) return;
    e.preventDefault();
    e.stopPropagation();
    this.#pickFor = max;
    this.#openPicker(win, max.getBoundingClientRect(), 'below', e.clientX === 0 && e.clientY === 0);
  };

  // a finger held on the maximise button shows the layouts (a finger cannot hover); the release after it does not maximise
  #holdMax(e, max) {
    const from = { x: e.clientX, y: e.clientY };
    const stop = () => { clearTimeout(timer); removeEventListener('pointermove', move, true); removeEventListener('pointerup', stop, true); removeEventListener('pointercancel', stop, true); };
    const move = (m) => { if (Math.hypot(m.clientX - from.x, m.clientY - from.y) > 10) stop(); };
    const timer = setTimeout(() => {
      stop();
      const win = max.closest('.d-work > .d-win');
      if (!win) return;
      this.#swallowUntil = performance.now() + 900;
      this.#pickFor = max;
      this.#openPicker(win, max.getBoundingClientRect(), 'below', false);
    }, 450);
    addEventListener('pointermove', move, true);
    addEventListener('pointerup', stop, true);
    addEventListener('pointercancel', stop, true);
  }

  #pointerdown = (e) => {
    if (e.pointerType === 'mouse' && e.button !== 0) return;
    if (this.#switching) return;      // a thumbnail or a card is chosen, not moved (Switch.js)
    const win = e.target.closest('.d-work > .d-win');
    if (!win) return;
    const maxButton = e.pointerType === 'touch' ? e.target.closest('.d-wc[data-act="max"]') : null;
    if (maxButton) this.#holdMax(e, maxButton);
    if (!win.classList.contains('focus')) this.#focus(win);
    const handle = e.target.closest('.d-rs');
    if (handle) { if (e.pointerType !== 'touch') e.preventDefault(); this.#start(e, win, 'resize', handle.dataset.edge); return; }
    if (e.target.closest('.d-wbar') && !e.target.closest('button, a, summary, .menu')) {
      // a mouse: no text selection and no ghost picture from the first press; a finger: a long press drags, and the long press is not the menu host's (the helper opens the menu when the finger lets go without moving)
      if (e.pointerType === 'touch') e.stopPropagation(); else e.preventDefault();
      this.#start(e, win, 'move', '');
    }
  };

  #key = (e) => {
    if (this.#switching) return;
    // Tab goes round inside the active window: from its last stop to its first, Shift+Tab the other way
    if (e.key === 'Tab' && !e.altKey && !e.ctrlKey && !e.metaKey) {
      const inside = e.target.closest?.('.d-work > .d-win.focus');
      if (inside) {
        const stops = this.#stops(inside);
        const from = stops.indexOf(e.target);
        if (stops.length && ((!e.shiftKey && from === stops.length - 1) || (e.shiftKey && from === 0))) {
          e.preventDefault();
          stops[e.shiftKey ? stops.length - 1 : 0].focus();
          return;
        }
      }
    }
    if (e.key === 'Escape' && this.#list && !this.#list.hidden) { const back = this.#listItem; e.preventDefault(); this.#closeList(); back?.focus(); return; }
    if (e.key === 'Escape' && this.classList.contains('has-fs') && !document.fullscreenElement) { const fs = this.#all.find((w) => w.classList.contains('fs')); if (fs) { e.preventDefault(); this.#fullscreen(fs); return; } }
    const maxKey = e.target.closest?.('.d-wc[data-act="max"]');
    if (maxKey && (e.key === 'ArrowDown' || e.key === 'ContextMenu' || (e.shiftKey && e.key === 'F10'))) {
      const win = maxKey.closest('.d-work > .d-win');
      if (win) { e.preventDefault(); e.stopPropagation(); this.#pickFor = maxKey; this.#openPicker(win, maxKey.getBoundingClientRect(), 'below'); return; }
    }
    // the open picker has its own keys
    if (this.#picker && !this.#picker.hidden && (e.target.closest?.('.d-snaps') || e.key === 'Escape')) { this.#pickKey(e); if (e.defaultPrevented) return; }
    // the desk's own keys (DeskKeys.js: configurable, never a key of the browser or the system, never in a text field) act on the window in front
    if (!isTextTarget(e.target) && (e.altKey || e.shiftKey)) {
      const hit = matchBinding(this.#bindings, e);
      const front = hit ? this.#all.find((w) => w.classList.contains('focus') && this.#state(w) !== 'min') : null;
      if (hit && front) {
        e.preventDefault();
        if (hit.id === 'layouts') this.#openPicker(front, front.querySelector('.d-wbar')?.getBoundingClientRect() ?? front.getBoundingClientRect(), 'below');
        else if (hit.id === 'full') this.#fullscreen(front);
        else {
          const next = snapStep(this.#state(front), 'Arrow' + hit.id.slice(5).replace(/^./, (c) => c.toUpperCase()));
          if (next === 'min') { this.#setState(front, 'min'); front.classList.remove('focus'); this.#next(); return; }
          this.#setState(front, next);
          this.#focus(front);
        }
        return;
      }
    }
    const bar = e.target.closest?.('.d-wbar');
    const win = bar?.closest('.d-win');
    if (!win) return;
    // plain arrows on the title bar move the window, with Shift they resize it (the keyboard's way to do what the pointer does)
    if (e.target !== bar || this.#state(win) !== 'normal' || e.altKey || e.ctrlKey || e.metaKey) return;
    const dx = e.key === 'ArrowLeft' ? -STEP : e.key === 'ArrowRight' ? STEP : 0;
    const dy = e.key === 'ArrowUp' ? -STEP : e.key === 'ArrowDown' ? STEP : 0;
    if (!dx && !dy) return;
    e.preventDefault();
    const g = this.#geom(win);
    const rect = this.#work.getBoundingClientRect();
    if (e.shiftKey) {
      g.w = clamp(g.w + dx, Math.min(320, rect.width * 0.9) / rect.width, 1 - g.x);
      g.h = clamp(g.h + dy, Math.min(200, rect.height * 0.9) / rect.height, 1 - g.y);
    } else {
      g.x = clamp(g.x + dx, 0, 1 - g.w);
      g.y = clamp(g.y + dy, 0, 1 - g.h);
    }
    this.#place(win, g);
    this.#sync(true);
  };

  // ---- moving and resizing ----

  #show(kind) {
    if (!this.#hint) {
      this.#hint = document.createElement('div');
      this.#hint.className = 'd-snap';
      this.#work.append(this.#hint);
    }
    this.#hint.className = 'd-snap' + (kind ? ' ' + kind : '');
  }

  // a window moves or resizes: the gesture (slop, long press of a finger, Escape, one write a frame, no text selection) is the shared helper's (Drag.js); what it means is here
  #start(e, win, mode, edge) {
    if (this.#drag) return;
    const rect = this.#work.getBoundingClientRect();
    const was = this.#state(win);
    const bar = win.getBoundingClientRect();
    const grab = bar.width ? (e.clientX - bar.left) / bar.width : 0.5;
    let base = this.#geom(win);
    const start = { ...base };    // where the window was: a cancelled drag puts it back
    const minW = Math.min(320, rect.width * 0.9) / rect.width;
    const minH = Math.min(200, rect.height * 0.9) / rect.height;
    let origin = { x: e.clientX, y: e.clientY };
    let took = false;             // a snapped or filling window has been taken out under the pointer
    let snap = null;
    let shift = { x: 0, y: 0 };
    let want = null;              // the place a resize wrote last
    const head = e.target.closest?.('.d-wbar');
    const gesture = dragGesture(e, {
      hold: mode === 'resize' ? 0 : undefined,
      onStart: () => {
        this.classList.add('dragging');
        win.classList.add('moving');
      },
      onMove: (p) => {
        // a snapped or filling window is taken out under the pointer, by the same share of its width where it was held (at the first move: a long press alone changes nothing)
        if (mode === 'move' && was !== 'normal' && !took) {
          took = true;
          this.#setState(win, 'normal');
          base = { ...base, x: clamp((p.x - rect.left) / rect.width - base.w * grab, 0, 1 - base.w), y: clamp((p.y - rect.top) / rect.height, 0, 1 - base.h) };
          origin = { x: p.x, y: p.y };
          this.#place(win, base);
          return;
        }
        const dx = (p.x - origin.x) / rect.width;
        const dy = (p.y - origin.y) / rect.height;
        if (mode === 'move') {
          // move: the window is shifted by the compositor (translate), nothing is laid out again
          const x = clamp(base.x + dx, 0, 1 - base.w), y = clamp(base.y + dy, 0, 1 - base.h);
          shift = { x: (x - base.x) * rect.width, y: (y - base.y) * rect.height };
          win.style.translate = `${shift.x}px ${shift.y}px`;
          snap = zoneAt(p.x - rect.left, p.y - rect.top, rect);
          this.#show(snap);
          return;
        }
        let { x, y, w, h } = base;
        if (edge.includes('e')) w = clamp(base.w + dx, minW, 1 - base.x);
        if (edge.includes('s')) h = clamp(base.h + dy, minH, 1 - base.y);
        if (edge.includes('w')) { x = clamp(base.x + dx, 0, base.x + base.w - minW); w = base.x + base.w - x; }
        if (edge.includes('n')) { y = clamp(base.y + dy, 0, base.y + base.h - minH); h = base.y + base.h - y; }
        want = { x, y, w, h };
        this.#place(win, want);      // resize changes the box: written once a frame (the helper calls this once a frame)
      },
      // a finger that long-pressed the title bar and let go without moving gets the window menu, as a long press of a menu host does anywhere
      onTap: (p) => { if (mode === 'move' && head) head.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: p.x, clientY: p.y, button: 2 })); },
      onAbort: () => { this.#drag = null; },      // a click that never became a drag
      onEnd: (p, cancelled) => {
        this.classList.remove('dragging');
        this.#show(null);
        this.#drag = null;
        // written back: a cancelled move goes back to where it was; a snap is set one frame later, so it glides from where the window was dropped
        if (cancelled) { win.style.translate = ''; this.#setState(win, was); this.#place(win, start); win.classList.remove('moving'); }
        else if (mode === 'move') {
          const g = { ...base, x: clamp(base.x + shift.x / rect.width, 0, 1 - base.w), y: clamp(base.y + shift.y / rect.height, 0, 1 - base.h) };
          win.style.translate = '';
          this.#place(win, g);
          const to = snap;
          requestAnimationFrame(() => { win.classList.remove('moving'); if (to) { this.#setState(win, to); this.#sync(true); } });
        } else { if (want) this.#place(win, want); win.classList.remove('moving'); }
        this.#sync(true);
      },
    });
    this.#drag = { win, gesture };
  }

  #geomOf(g) { return { x: g.x, y: g.y, w: g.w, h: g.h }; }
}

customElements.define('b-desk', BDesk);
