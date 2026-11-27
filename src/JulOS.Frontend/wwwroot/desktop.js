import { remoteApi, statusLine, getScheme, setTheme, setLanguage, getAppearance, setAppearance, resetAppearance, resetAllAppearance } from './app.js';
import { SCHEMES } from './scheme.js';
import { glyph, appIconFor, hostIconFor, connectionIcon } from './icons.js';
import { ACCENTS, ACCENT_LABEL, WALLPAPERS, SIZES, SIZE_LABEL, ICON_STYLES, STYLE_LABEL, isDefaultArea, dockHeight, wallpaperCss } from './appearance.js';
import { GROUPS, rowsFor, aboutValues } from './settings.js';
import { Sessions } from './sessions.js';
import { looksLikeAddress } from './quick.js';
import { filterByFolder, groupByFolder, recentList, folderIconSvg, folderName, setFavorite } from './folders.js';
import { remoteMenuNames, remoteMenuItems, remoteMenuLabel, sessionMenu } from './desktop-remote.js';
import { connectionState, dotClass, stateText, hostSections, hostStatusText, toggleClosed, readClosed, writeClosed } from './hosts.js';
import { t, tk, tp, fmtNumber, fmtDate, fmtTime, fmtDay, getPref, LANG_CHOICES } from './i18n.js';
import { serverMsg } from './i18n-errors.js';
import { tileKind } from './terminal-programs.js';
import { hostCardHtml, menuOpen, meters } from './hostview.js';
import { barText, barPercent, barTone, chipText, panelHtml, finishNotice } from './hosttasks.js';
import { jobFinal } from './hostactions.js';
import { loginUser, loginSaved } from './hostlogin.js';
import { filesWindowSize } from './files-explorer.js';
import { setDialogHost, openDialogWindow } from './desktop-window.js';
import { createWM } from './desktop-wm.js';
import { createPills } from './desktop-pills.js';
import { createWorkspace, fitIntoView, isZone } from './desktop-workspace.js';
import { createTaskbar } from './desktop-taskbar.js';
import { createRemoteApps } from './desktop-remote-apps.js';
import { createControlCentre, createNoticeCentre } from './desktop-centre.js';
import { createNotices, badgeText, shouldToast, connectionNotice } from './notices.js';
import { groupWindows, matchApp, validPins, togglePin, movePin, iconSrc, barLayout, PIN_LIMITS } from './remote-apps.js';
import { normalize as normalizeSpaces, nextName, addSpace, renameSpace, removeSpace, selectSpace, spaceOf, onCurrent, spaceName, MAX_SPACES, MAX_NAME } from './workspaces.js';
import { search, flatten, moveSelection, settingsEntries } from './search.js';
import { createLongPress } from './files-core.js';
import { openTouchSettings } from './touch-settings.js';
import DE from './i18n/de.js';
import EN from './i18n/en.js';

/* =====================================================================
 * Desktop-Oberflaeche (breite Bildschirme mit Maus): Menueleiste, Dock, Launcher, Home-Fenster und ein Fenster
 * fuer die laufende Sitzung. Die Verbindungslogik bleibt in app.js; hier wird nur die Huelle gebaut.
 * shell.js laedt diese Datei nur auf solchen Bildschirmen und meldet Ereignisse (Anmeldung, Verbindungen, Sitzungsende).
 * Auf dem Handy wird nichts davon geladen.
 * ===================================================================== */

const $ = (s, r = document) => r.querySelector(s);
// Touch-Variante fuer Tablets (docs/SHELL-UMBAU.md Punkt 8): shell.js setzt html.dk-touch vor dem Laden. Ziele mindestens 44 px, langes Druecken = Rechtsklick, Dock gross.
const TOUCH = document.documentElement.classList.contains('dk-touch');
const BAR_H = TOUCH ? 44 : 34;
let ctx = null;            // von shell.js: { state, esc, api, connect, edit, add, quick, folders, editHost, addHost, hostInfo, info, devices, account, nettools, alerts, signOut }
let root = null;
let wm = null;             // Fenstermanager (desktop-wm.js): Einrasten, Tastatur, Maustasten 4 und 5
let pills = null;          // duenne Pillen des eingeklappten Docks (desktop-pills.js)
let ws = null;             // Workspace pro Geraet (desktop-workspace.js): merkt sich die Fenster, stellt sie beim Start wieder her
let modulesReady = Promise.resolve();   // die Module (Caddy, DDNS ...) sind geladen: erst dann weiss das Wiederherstellen, welche Fenster es gibt
let taskbar = null;        // Taskleiste der VM im Dock (desktop-taskbar.js)
let rapps = null;          // Linux-Programme im Dock (desktop-remote-apps.js, docs/DOCK.md)
const wins = new Map();    // id -> Fenster
let zTop = 10;
const sessWins = new Map(); // Sitzungskennung -> Fenster (jede Sitzung ein Fenster)
/** Das Fenster der aktiven Sitzung (die Tasten und die Menues der oberen Leiste gehoeren ihm) und ihre Verbindung */
const activeW = () => { const a = Sessions.active; return a ? sessWins.get(a.id) || null : null; };
const activeConn = () => (Sessions.active ? Sessions.active.conn : null);

const ls = {
  get(k, d) { try { const v = localStorage.getItem('pd.dk.' + k); return v === null ? d : JSON.parse(v); } catch { return d; } },
  set(k, v) { try { localStorage.setItem('pd.dk.' + k, JSON.stringify(v)); } catch { /* egal */ } },
};
const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));

/* ---------- Symbole: die Familie steht in icons.js (Strichsymbole, 24 px) ---------- */
const ic = (n) => glyph(n, 'dk-i');
// Der Verlauf steht einmal in DEFS (versteckte SVG im Desktop); jedes Logo verweist nur darauf
const DEFS = `<svg width="0" height="0" style="position:absolute" aria-hidden="true"><defs><linearGradient id="dkl" x1="0" y1="0" x2="1" y2="1"><stop offset="0" style="stop-color:var(--dk-logo-a)"/><stop offset="1" style="stop-color:var(--dk-logo-b)"/></linearGradient></defs></svg>`;
const LOGO = `<svg viewBox="0 0 32 32" aria-hidden="true">
  <path d="M8 5.5 25.5 16 8 26.5z" fill="url(#dkl)" stroke="url(#dkl)" stroke-width="3.6" stroke-linejoin="round"/><path d="M8 5.5 25.5 16 15 16z" style="fill:var(--dk-logo-hi)" opacity=".28"/></svg>`;

/* Programme: Namen und Ziele; Symbol und Farbe kommen aus icons.js (ic, g), ebenso bei Verbindungen (appOf). soon = gibt es noch keinen Server-Teil dafuer (siehe docs/IDEAS.md). mod = nur sichtbar, wenn der Server das Modul eingeschaltet hat (docs/MODULES.md). */
const withIcon = (a) => { const i = appIconFor(a.id); return { ...a, ic: i.key, g: i.g }; };
const APPS = [
  { id: 'home', name: t('desktop.start') },
  { id: 'desktop', name: t('desktop.desktop'), sub: 'RDP' },
  { id: 'vnc', name: t('desktop.vnc'), sub: t('desktop.desktop') },
  { id: 'terminal', name: t('desktop.terminal'), sub: 'SSH' },
  { id: 'claude', name: t('prog.claude'), sub: 'SSH' },
  { id: 'codex', name: t('prog.codex'), sub: 'SSH' },
  { id: 'settings', name: t('desktop.settings') },
  { id: 'files', name: t('desktop.files') },
  { id: 'hosts', name: t('desktop.hosts'), sub: t('desktop.hostsSub') },
  { id: 'docker', name: 'Docker', soon: true },
  { id: 'widgets', name: t('desktop.widgets'), sub: t('desktop.widgetsSub'), mod: 'services' },
  { id: 'caddy', name: 'Caddy', sub: t('desktop.caddySub'), mod: 'caddy' },
  { id: 'ddns', name: 'DDNS', sub: t('desktop.ddnsSub'), mod: 'ddns' },
  { id: 'monitor', name: t('desktop.monitor') },
].map(withIcon);
const appById = (id) => APPS.find((a) => a.id === id);
/** Kachel einer Verbindung: Name der Art (Desktop, Terminal, Claude, Codex) und Symbol und Farbe aus icons.js (nach Programm, Host-Betriebssystem oder der Wahl des Nutzers) */
const appOf = (c) => { const i = connectionIcon(c, ctx && ctx.state.hosts, getAppearance()); return { ...appById(tileKind(c)), ic: i.key, g: i.g }; };
const isProg = (c) => c.kind === 'terminal' && tileKind(c) !== 'terminal';
/** Kurzer Hinweis fuer shell.js (Kachel angelegt, Fehler). */
export const toast = (msg) => notify(msg);
const kindName = (kind) => (kind === 'terminal' ? t('desktop.terminal') : kind === 'vnc' ? t('desktop.vnc') : t('desktop.desktop'));
const subName = (c) => (isProg(c) ? appOf(c).name : kindName(c.kind));      // Untertitel einer Verbindung: Programm oder Art
let modules = { caddy: false, ddns: false, services: false };   // vom Server (GET /api/modules), nach der Anmeldung geladen
const shownApps = () => APPS.filter((a) => !a.mod || modules[a.mod]);
const tile = (g, icon) => `<span class="dk-ti" style="--g1:${g[0]};--g2:${g[1]}">${ic(icon)}</span>`;

/* ---------- kleine Helfer ---------- */
function el(tag, cls, html) { const e = document.createElement(tag); if (cls) e.className = cls; if (html !== undefined) e.innerHTML = html; return e; }
const btn = (cls, html, label) => { const b = el('button', 'dk-b ' + (cls || ''), html); b.type = 'button'; if (label) b.setAttribute('aria-label', label); return b; };

let dockHinted = false;
let toastTimer = null;
/* Mitteilungen (notices.js, docs/SHELL-UMBAU.md Punkt 7): jeder Hinweis steht auch in der Liste hinter der Glocke, nur im Speicher der Seite.
 * "Nicht stoeren" (je Geraet, pd.dk.dnd) haelt die Hinweise zurueck; Fehler, die eine Aktion brauchen, kommen trotzdem. */
const notices = createNotices();
let dnd = ls.get('dnd', false);
/** Hinweis unten links und Eintrag in den Mitteilungen. opts.group: 'tasks' | 'connections' | 'system' (Standard), opts.error: ein Fehler */
function notify(msg, ms = 3200, action = null, { group = 'system', error = false } = {}) {
  if (!msg) return;
  const entry = notices.add({ group, text: msg, action, error });
  if (!root || !shouldToast(entry, dnd)) return;
  $('.dk-toast', root)?.remove();
  const t = el('div', 'dk-toast'); t.setAttribute('role', 'status');
  const span = el('span'); span.textContent = msg; t.appendChild(span);
  if (action) { const b = btn('dk-btn dk-toast-act', '', action.label); b.textContent = action.label; b.addEventListener('click', () => { t.remove(); action.run(); }); t.append(b); t.classList.add('act'); }
  root.appendChild(t);
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.remove(), ms);
}

/* ---------- Hintergrund: Pastell-Szene (Himmel, Berg, See, Bluetenzweige), erzeugt im Code ---------- */
function scene(withBlossoms) {
  let seed = 7;
  const rnd = () => { seed = (seed * 16807) % 2147483647; return seed / 2147483647; };
  let blossoms = '';
  if (withBlossoms) {
    const cluster = (cx, cy, rx, ry, n, dir) => {
      let s = `<path d="M${cx - dir * rx * 1.2} ${cy - ry * 0.5} Q ${cx} ${cy + ry * 0.2} ${cx + dir * rx * 0.8} ${cy + ry * 0.9}" style="stroke:var(--wp-branch)" stroke-opacity=".55" stroke-width="5" fill="none" stroke-linecap="round"/>`;
      for (let i = 0; i < n; i++) {
        const a = rnd() * 6.283, d = Math.sqrt(rnd());
        const x = cx + Math.cos(a) * rx * d, y = cy + Math.sin(a) * ry * d, r = 6 + rnd() * 16;
        const tone = ['var(--wp-b1)', 'var(--wp-b2)', 'var(--wp-b3)', 'var(--wp-b4)', 'var(--wp-b5)'][Math.floor(rnd() * 5)];
        s += `<circle cx="${x.toFixed(0)}" cy="${y.toFixed(0)}" r="${r.toFixed(0)}" style="fill:${tone}" opacity="${(0.45 + rnd() * 0.5).toFixed(2)}"/>`;
      }
      return s;
    };
    blossoms = `<g filter="url(#dkb)">${cluster(150, 190, 260, 170, 150, 1)}${cluster(1480, 120, 280, 150, 130, -1)}${cluster(60, 560, 150, 190, 70, 1)}</g>
      <g>${cluster(180, 210, 200, 120, 40, 1)}${cluster(1450, 130, 210, 100, 34, -1)}</g>`;
  }
  return `<svg viewBox="0 0 1600 900" preserveAspectRatio="xMidYMid slice" aria-hidden="true">
    <defs>
      <linearGradient id="dks" x1="0" y1="0" x2="0" y2="1"><stop offset="0" style="stop-color:var(--wp-s1)"/><stop offset=".42" style="stop-color:var(--wp-s2)"/><stop offset=".62" style="stop-color:var(--wp-s3)"/></linearGradient>
      <linearGradient id="dkw" x1="0" y1="0" x2="0" y2="1"><stop offset="0" style="stop-color:var(--wp-w1)"/><stop offset=".6" style="stop-color:var(--wp-w2)"/><stop offset="1" style="stop-color:var(--wp-w3)"/></linearGradient>
      <linearGradient id="dkm" x1="0" y1="0" x2="0" y2="1"><stop offset="0" style="stop-color:var(--wp-m1)"/><stop offset="1" style="stop-color:var(--wp-m2)"/></linearGradient>
      <radialGradient id="dkg" cx=".5" cy=".5" r=".5"><stop offset="0" style="stop-color:var(--wp-glow)" stop-opacity=".85"/><stop offset="1" style="stop-color:var(--wp-glow)" stop-opacity="0"/></radialGradient>
      <filter id="dkb" x="-20%" y="-20%" width="140%" height="140%"><feGaussianBlur stdDeviation="9"/></filter>
    </defs>
    <rect width="1600" height="900" fill="url(#dks)"/>
    <ellipse cx="860" cy="470" rx="620" ry="190" fill="url(#dkg)"/>
    <path d="M0 520 L180 450 L330 500 L520 420 L700 500 L900 440 L1100 510 L1300 440 L1480 500 L1600 460 V600 H0z" style="fill:var(--wp-far)" opacity=".75"/>
    <path d="M430 600 L760 330 Q800 300 840 330 L1170 600z" fill="url(#dkm)"/>
    <path d="M700 380 L760 330 Q800 300 840 330 L905 385 Q870 365 850 392 Q830 372 805 400 Q785 372 760 395 Q735 372 700 380z" style="fill:var(--wp-snow)" opacity=".88"/>
    <path d="M0 600 H1600 V900 H0z" fill="url(#dkw)"/>
    <path d="M430 600 L760 750 L1170 600z" style="fill:var(--wp-shade)" opacity=".22"/>
    <g style="fill:var(--wp-refl)" opacity=".35"><ellipse cx="500" cy="660" rx="260" ry="4"/><ellipse cx="1150" cy="700" rx="320" ry="5"/><ellipse cx="820" cy="760" rx="380" ry="5"/><ellipse cx="300" cy="820" rx="260" ry="5"/></g>
    ${blossoms}
  </svg>`;
}

/* =====================================================================
 *  Menues (Menueleiste, Dock, Schnellaktionen)
 * ===================================================================== */
let menuEl = null, menuOwner = null, subEl = null;
function closeSub() { subEl?.remove(); subEl = null; }
function closeMenu() { closeSub(); menuEl?.remove(); menuEl = null; if (menuOwner) menuOwner.classList.remove('open'); menuOwner = null; syncKeys(); }
/** Baut die Eintraege eines Menues. Eintrag: { label, icon, hint, disabled, run } | { sep: true } | { cap: 'Text' } | { label, sub: [Eintraege] } (Untermenue) */
function menuBody(items, isSub) {
  const m = el('div', 'dk-menu' + (isSub ? ' sub' : '')); m.setAttribute('role', 'menu');
  for (const it of items) {
    if (it.sep) { m.appendChild(el('div', 'dk-sepl')); continue; }
    if (it.cap) { m.appendChild(el('div', 'dk-cap')).textContent = it.cap; continue; }
    const b = btn('dk-it', (it.icon ? ic(it.icon) : '') + '<span></span>' + (it.hint || it.sub ? '<span class="dk-hint"></span>' : ''));
    b.setAttribute('role', 'menuitem'); b.querySelector('span:not(.dk-hint)').textContent = it.label;
    if (it.hint) b.querySelector('.dk-hint').textContent = it.hint;
    if (it.sub) b.querySelector('.dk-hint').innerHTML = ic('right');
    if (it.tip) { b.title = it.tip; b.setAttribute('aria-description', it.tip); }
    // grau: ohne Hinweis echt disabled; mit Hinweis nur so gezeichnet und ohne Aktion, denn ein disabled-Knopf zeigt keinen Tooltip
    if (it.disabled && it.tip) { b.setAttribute('aria-disabled', 'true'); b.classList.add('dk-dis'); b.addEventListener('mouseenter', closeSub); }
    else if (it.disabled) b.disabled = true;
    else if (it.sub) {
      const open = () => {
        if (subEl && subEl.dataset.owner === it.label) return;
        closeSub();
        const sm = menuBody(it.sub, true); sm.dataset.owner = it.label; root.appendChild(sm); subEl = sm;
        const r = b.getBoundingClientRect(), w = sm.offsetWidth, h = sm.offsetHeight;
        sm.style.left = (r.right + w + 8 > innerWidth ? Math.max(8, r.left - w - 2) : r.right + 2) + 'px';
        sm.style.top = clamp(r.top - 6, BAR_H + 4, Math.max(BAR_H + 4, innerHeight - h - 8)) + 'px';
      };
      b.addEventListener('click', open);
      b.addEventListener('mouseenter', open);
    } else {
      if (!isSub) b.addEventListener('mouseenter', closeSub);         // nur im Hauptmenue: ein Eintrag des Untermenues darf sein eigenes Untermenue nicht schliessen
      b.addEventListener('click', () => { closeMenu(); it.run && it.run(); });
    }
    m.appendChild(b);
  }
  return m;
}
function showMenu(anchor, items, pos = 'below') {
  closeMenu();
  const m = menuBody(items, false);
  root.appendChild(m); menuEl = m;
  const r = anchor.getBoundingClientRect(), w = m.offsetWidth, h = m.offsetHeight;
  m.style.left = clamp(pos === 'above' ? r.left + r.width / 2 - w / 2 : r.left, 8, innerWidth - w - 8) + 'px';
  m.style.top = (pos === 'above' ? Math.max(BAR_H + 6, r.top - h - 14) : r.bottom + 4) + 'px';
  menuOwner = anchor.classList.contains('dk-mi') ? anchor : null;
  menuOwner?.classList.add('open');
  syncKeys();
}
/** Ein Panel (Kontrollzentrum, Mitteilungen) wie ein Menue zeigen: rechtsbuendig unter dem Knopf; Klick daneben und Escape schliessen es wie ein Menue */
function showPanel(anchor, panel) {
  closeMenu(); closeLauncher();
  root.appendChild(panel); menuEl = panel;
  const r = anchor.getBoundingClientRect(), w = panel.offsetWidth;
  panel.style.left = clamp(r.right - w, 8, innerWidth - w - 8) + 'px';
  // aus der Dock-Leiste (Punkt 10) geht es nach oben auf (am unteren Rand verankert: waechst der Inhalt, waechst es nach oben), sonst unter dem Knopf
  if (anchor.closest('.dk-dockrow')) { panel.style.bottom = (root.clientHeight - r.top + 6) + 'px'; panel.style.maxHeight = Math.max(160, r.top - BAR_H - 12) + 'px'; }
  else panel.style.top = (r.bottom + 4) + 'px';
  syncKeys();
}
document.addEventListener('pointerdown', (e) => {
  if (menuEl && !e.target.closest('.dk-menu') && !e.target.closest('.dk-mi') && !e.target.closest('[data-panel]')) closeMenu();
  else if (subEl && !e.target.closest('.dk-menu.sub') && !e.target.closest('.dk-it')) closeSub();
  if (launcher && !e.target.closest('.dk-launch') && !e.target.closest('[data-launcher]')) closeLauncher();
}, true);
document.addEventListener('keydown', (e) => {
  if (e.key !== 'Escape') return;
  if (menuEl) { closeMenu(); e.stopPropagation(); } else if (launcher) { closeLauncher(); e.stopPropagation(); }
}, true);

/* =====================================================================
 *  Fenster
 * ===================================================================== */
function viewport() { return { w: root.clientWidth, h: root.clientHeight }; }
function defaultRect(id, w, h, dx = 0, dy = 0) {
  const v = viewport();
  const reserve = dockReserve();
  w = Math.min(w, v.w - 40); h = Math.min(h, v.h - BAR_H - reserve);
  return { x: Math.round((v.w - w) / 2 + dx), y: Math.round(BAR_H + Math.max(12, (v.h - BAR_H - reserve - h) / 2) + dy), w, h };
}
/** Moeglichst ganz sichtbar halten; nur wenn der Bildschirm zu klein ist, ragt etwas heraus (desktop-workspace.js, getestet) */
const fitRect = (r, minW, minH) => fitIntoView(r, viewport(), BAR_H, minW, minH);

/** Legt ein Fenster an. opts: id, title, icon (Kachel-HTML), cls, rect, minW, minH, head (Element fuer die Titelleiste), onClose */
function createWindow(opts) {
  const w = { id: opts.id, minimized: false, maximized: false, snap: null, restore: null, opts, space: opts.dialog ? null : spaces.current };
  const e = el('div', 'dk-win ' + (opts.cls || ''));
  e.dataset.win = opts.id; e.setAttribute('role', 'dialog'); e.setAttribute('aria-label', opts.title);
  const head = el('div', 'dk-wh');
  const title = el('div', 'dk-wt', (opts.icon || '') + '<span></span>'); title.lastElementChild.textContent = opts.title; title.lastElementChild.dataset.keysLabel = t('desktop.keysBadge');   // Marke "Tastatur" am Fensterrand (desktop.css: content: attr)
  head.appendChild(title);
  const extra = el('div', 'dk-wx'); if (opts.head) extra.appendChild(opts.head); head.appendChild(extra);
  const ctl = el('div', 'dk-wc');
  const bMin = btn('', ic('minus'), t('desktop.minimize')), bMax = btn('', ic('square'), t('desktop.maximize')), bCl = btn('dk-cl', ic('x'), t('common.close'));
  if (opts.dialog) ctl.append(bCl); else ctl.append(bMin, bMax, bCl);        // ein Dialog-Fenster kennt weder Minimieren noch Maximieren (und keinen Dock-Eintrag)
  head.appendChild(ctl);
  const body = el('div', 'dk-wb');
  e.append(head, body);
  if (!opts.dialog || opts.resizable) for (const d of ['n', 's', 'w', 'e', 'nw', 'ne', 'sw', 'se']) { const z = el('div', 'dk-rz ' + d); z.dataset.dir = d; e.appendChild(z); }
  w.dialog = !!opts.dialog; w.owner = opts.owner || null;
  if (opts.dialog) e.tabIndex = -1;
  w.el = e; w.body = body; w.head = head; w.bMax = bMax;
  const saved = opts.dialog ? null : ls.get('rect.' + (opts.rectKey || opts.id), null);
  const rect = fitRect(saved || opts.rect, opts.minW || 320, opts.minH || 220);
  if (opts.cascade) { rect.x += opts.cascade; rect.y += opts.cascade; Object.assign(rect, fitRect(rect, opts.minW || 320, opts.minH || 220)); }
  Object.assign(e.style, { left: rect.x + 'px', top: rect.y + 'px', width: rect.w + 'px', height: opts.autoHeight ? 'auto' : rect.h + 'px' });
  if (opts.autoHeight) e.style.maxHeight = (viewport().h - BAR_H - dockReserve()) + 'px';
  root.appendChild(e); wins.set(opts.id, w);
  // Rahmen des neuen Fensters zeigt die Animation nur einmal; danach darf keine Animation die Transform-Matrix halten (Maus-Koordinaten)
  e.addEventListener('animationend', (ev) => { if (ev.target === e) e.style.animation = 'none'; });

  e.addEventListener('pointerdown', () => focusWin(w), true);
  bMin.addEventListener('click', () => minimizeWin(w));
  bMax.addEventListener('click', () => toggleMax(w));
  bCl.addEventListener('click', () => { if (!w.dialog) closeWin(w); else if (!w.opts.onRequestClose || w.opts.onRequestClose()) closeWin(w, true); });   // Dialog: Schliessen ist eine Abbruch-Anfrage, die der Dialog ablehnen darf
  if (!opts.dialog) {
    head.addEventListener('dblclick', (ev) => { if (!ev.target.closest('button, input')) toggleMax(w); });
    // Rechtsklick auf die Titelleiste: das Fenstermenue (dasselbe wie an der Pille)
    head.addEventListener('contextmenu', (ev) => { if (ev.target.closest('input')) return; ev.preventDefault(); focusWin(w); showMenu(title, [{ cap: e.getAttribute('aria-label') || opts.title }, ...wm.menuItems(w)]); });
    wm.wireChooser(w, bMax);
  }
  wm.wireDrag(w, head); wireResize(w);
  focusWin(w);
  renderDock();
  return w;
}

/** Das Fenster ganz oben in der Kette "gehoert zu" (ein Dialog-Fenster nennt das Fenster, das es geoeffnet hat) */
function rootOf(w) { while (w.owner && wins.has(w.owner.id)) w = w.owner; return w; }
/** Die Dialog-Fenster eines Fensters (und deren Dialoge), in der Reihenfolge des Anlegens */
const descendants = (x) => [...wins.values()].filter((o) => o.owner === x).flatMap((o) => [o, ...descendants(o)]);
/** Stapelfolge einer Kette: der Eigentuemer, dann seine Dialoge; der Zweig mit dem Fenster, das nach vorn kommt, jeweils zuletzt (ein Fenster liegt nie unter seinem eigenen Dialog) */
function stackOrder(x, branch) {
  const kids = [...wins.values()].filter((o) => o.owner === x && !o.minimized).sort((a, b) => (branch.has(a) ? 1 : 0) - (branch.has(b) ? 1 : 0));
  return [x, ...kids.flatMap((k) => stackOrder(k, branch))];
}
function focusWin(w) {
  if (w.minimized) return;
  if (!inSpace(w)) switchSpace(rootOf(w).space);          // ein Fenster einer anderen Arbeitsflaeche nach vorn holen heisst: dorthin wechseln
  const takesOver = (x) => !!(x.opts.connId && immWin.reconnect && immWin.reconnect.connId === x.opts.connId);     // die Sitzung, die gleich den Platz des immersiven Platzhalters nimmt
  if (immWin && !restoringFocus && rootOf(w) !== immWin && !w.dialog && !w.off && !takesOver(w)) setImmersive(immWin, false);     // ein anderes Fenster nach vorn: Immersiv endet (sonst laege es unsichtbar dahinter)
  const branch = new Set(); for (let o = w; o; o = o.owner && wins.has(o.owner.id) ? o.owner : null) branch.add(o);
  for (const o of stackOrder(rootOf(w), branch)) o.el.style.zIndex = ++zTop;
  for (const o of wins.values()) if (o.opts.top && !o.minimized) o.el.style.zIndex = ++zTop;      // eine Freigabe (zweiter Faktor) bleibt vor den anderen Fenstern
  for (const o of wins.values()) o.el.classList.toggle('active', o === w);
  if (w.opts.onFocus) w.opts.onFocus(w);       // Sitzungsfenster: die Sitzung wird die aktive (Tasten gehen an sie)
  // Ein Dialog-Fenster sperrt nichts, nimmt aber den Fokus in sich auf, damit Tab und Escape dort wirken (Klick auf die Titelleiste eingeschlossen)
  if (w.dialog && !w.el.contains(document.activeElement)) w.el.focus({ preventScroll: true });
  renderBar();
}
function minimizeWin(w) {
  if (w.immersive) setImmersive(w, false);
  w.minimized = true; w.el.classList.add('min'); w.el.classList.remove('active');
  if (w.opts.onVisible) w.opts.onVisible(false);          // Sitzung im Hintergrund: pausiert
  // eine andere sichtbare Sitzung bekommt die Tasten
  const next = [...sessWins.values()].filter((o) => !o.minimized && inSpace(o)).sort((a, b) => b.el.style.zIndex - a.el.style.zIndex)[0];
  if (w.session && Sessions.active === w.session && next) focusWin(next);
  renderDock(); renderBar();
}
function restoreWin(w) { w.minimized = false; w.el.classList.remove('min'); if (w.opts.onVisible) w.opts.onVisible(true); focusWin(w); renderDock(); }
/** Maximiert (CSS-Klasse max) oder nicht; die Knopf-Beschriftung folgt. Wer maximiert oder wiederherstellt, ruft toggleMax: der Fenstermanager merkt sich dabei den Zustand davor.
 *  full (docs/SHELL-UMBAU.md Punkt 10): maximiert ohne Titelleiste und Rahmen (Klasse dk-full); die Fenstertasten stehen dann in der Systemleiste. */
function setMax(w, on, full = false) {
  const was = !!w.full;
  w.maximized = on; w.full = on && full && canFull(w); w.el.classList.toggle('max', on); w.el.classList.toggle('dk-full', w.full);
  w.bMax.innerHTML = ic(on ? 'restore' : 'square'); w.bMax.setAttribute('aria-label', on ? t('desktop.restore') : t('desktop.maximize'));
  if (was !== w.full) { renderWinCtl(); if (w.session && w.session.resize) setTimeout(() => w.session.resize(), 50); }      // ohne Titelleiste ist die Bildflaeche hoeher
}
/** Desktop-Sitzungen (RDP) und ihre Platzhalter "Wieder verbinden" kennen full; VNC und Terminal bleiben frei schwebend */
function canFull(w) {
  if (!w || w.dialog) return false;
  if (w.session) return w.session.conn.kind === 'desktop';
  const c = w.reconnect && ctx.state.connections.find((x) => x.id === w.reconnect.connId);
  return !!(c && c.kind === 'desktop');
}
const toggleMax = (w) => wm.toggleMax(w);
/** Schliesst ein Fenster samt seinen Dialog-Fenstern. Ohne force fragt jeder Dialog erst (onRequestClose: false = bleibt offen, zum Beispiel der Editor mit ungespeicherten Aenderungen); dann bleibt auch das Fenster offen. */
function closeWin(w, force = false) {
  if (!wins.has(w.id)) return;
  for (const k of [...wins.values()].filter((o) => o.owner === w)) {
    if (!force && k.opts.onRequestClose && !k.opts.onRequestClose()) { focusWin([k, ...descendants(k)].sort((a, b) => a.el.style.zIndex - b.el.style.zIndex).pop()); return; }     // der Dialog hat abgelehnt (zum Beispiel eine Rueckfrage geoeffnet): das vorderste Fenster seines Zweigs zeigen
    closeWin(k, true);
  }
  w.opts.onClose && w.opts.onClose(w);
  if (w === immWin) { immWin = null; syncImmersive(); }
  const back = w.dialog && w.el.classList.contains('active') && w.owner && wins.has(w.owner.id) && !w.owner.minimized && !w.owner.off ? w.owner : null;
  w.el.remove(); wins.delete(w.id);
  if (back) focusWin(back);           // ein Dialog mit dem Fokus gibt ihn seinem Fenster zurueck (ein Fenster in full zeigt sonst die Leiste von JulOS statt seiner Menues)
  renderDock(); renderBar();
}
const saveRect = (w) => { if (!w.maximized && !w.dialog && !w.snap && !w.reconnect) ls.set('rect.' + w.id, { x: w.el.offsetLeft, y: w.el.offsetTop, w: w.el.offsetWidth, h: w.el.offsetHeight }); };

function wireResize(w) {
  for (const z of w.el.querySelectorAll('.dk-rz')) z.addEventListener('pointerdown', (ev) => {
    if (ev.button !== 0) return;
    ev.preventDefault(); ev.stopPropagation(); focusWin(w); wm.forget(w);
    const d = z.dataset.dir, sx = ev.clientX, sy = ev.clientY, r0 = { x: w.el.offsetLeft, y: w.el.offsetTop, w: w.el.offsetWidth, h: w.el.offsetHeight };
    const minW = w.opts.minW || 320, minH = w.opts.minH || 220, v = viewport();
    z.setPointerCapture(ev.pointerId); w.el.classList.add('resizing');
    const move = (m) => {
      const dx = m.clientX - sx, dy = m.clientY - sy;
      let { x, y, w: ww, h: hh } = r0;
      if (d.includes('e')) ww = r0.w + dx;
      if (d.includes('s')) hh = r0.h + dy;
      if (d.includes('w')) { ww = r0.w - dx; }
      if (d.includes('n')) { hh = r0.h - dy; }
      ww = clamp(ww, minW, v.w); hh = clamp(hh, minH, v.h - BAR_H);
      if (d.includes('w')) x = r0.x + r0.w - ww;
      if (d.includes('n')) y = Math.max(BAR_H, r0.y + r0.h - hh);
      Object.assign(w.el.style, { left: x + 'px', top: y + 'px', width: ww + 'px', height: hh + 'px' });
    };
    const up = () => { z.removeEventListener('pointermove', move); z.removeEventListener('pointerup', up); z.removeEventListener('pointercancel', up); w.el.classList.remove('resizing'); saveRect(w); };
    z.addEventListener('pointermove', move); z.addEventListener('pointerup', up); z.addEventListener('pointercancel', up);
  });
}
// Browserfenster wird kleiner: Fenster zurueck in den sichtbaren Bereich holen
window.addEventListener('resize', () => {
  if (!root) return;
  for (const w of wins.values()) {
    if (w.maximized) continue;
    if (w.snap) { wm.reflow(w); continue; }          // eingerastet: bleibt in seiner Zone
    const r = fitRect({ x: w.el.offsetLeft, y: w.el.offsetTop, w: w.el.offsetWidth, h: w.el.offsetHeight }, w.opts.minW || 320, w.opts.minH || 220);
    Object.assign(w.el.style, { left: r.x + 'px', top: r.y + 'px', width: r.w + 'px' });
    if (w.opts.autoHeight) w.el.style.maxHeight = (viewport().h - BAR_H - dockReserve()) + 'px'; else w.el.style.height = r.h + 'px';
  }
});

/* ---------- Fenster-Fabrik fuer Dialoge (desktop-window.js, docs/FILES-EXPLORER.md): ein Fenster derselben Art, aber ohne Dock-Eintrag, Minimieren und Maximieren ---------- */
let dlgSeq = 0;
/**
 * Legt ein Dialog-Fenster an: mittig ueber dem Fenster, das es geoeffnet hat (owner: ein Element darin; sonst das Fenster mit dem Fokus oder das vordere), leicht versetzt bei mehreren.
 * system: gehoert keinem Fenster (nur die Mitte richtet sich danach). top: liegt immer ueber den anderen Fenstern, auch wenn eines davon angeklickt wird (Freigabe mit dem zweiten Faktor).
 * Hoehe 0 = so hoch wie der Inhalt. onRequestClose(): darf das Fenster zu? (Schliessen-Taste und Schliessen des Eigentuemers fragen so); onClose(): es ist zu. Gibt null zurueck, solange der Desktop nicht steht.
 */
function dialogFrame({ title, w = 480, h = 0, resizable = false, owner = null, cls = '', top = false, system = false, onClose, onRequestClose }) {
  if (!root) return null;
  const from = owner || document.activeElement;
  const front = [...wins.values()].filter((o) => !o.minimized).sort((a, b) => b.el.style.zIndex - a.el.style.zIndex)[0] || null;
  const ownerWin = [...wins.values()].find((o) => from && from.nodeType && o.el.contains(from)) || (owner ? null : [...wins.values()].find((o) => o.el.classList.contains('active'))) || front;
  const link = system ? null : ownerWin;
  const n = [...wins.values()].filter((o) => o.dialog && o.owner === link).length;
  const v = viewport();
  w = Math.min(w, v.w - 40); if (h) h = Math.min(h, v.h - BAR_H - dockReserve());
  const cx = ownerWin ? ownerWin.el.offsetLeft + ownerWin.el.offsetWidth / 2 : v.w / 2, cy = ownerWin ? ownerWin.el.offsetTop + ownerWin.el.offsetHeight / 2 : (BAR_H + v.h) / 2;
  const win = createWindow({ id: 'dlg:' + (++dlgSeq), title, dialog: true, resizable, owner: link, top, cls: 'dk-dlgwin ' + cls, rect: { x: cx - w / 2, y: cy - (h || 260) / 2, w, h: h || 260 },
    minW: resizable ? 360 : 0, minH: resizable ? 240 : 0, autoHeight: !h, onClose, onRequestClose });
  const label = win.head.querySelector('.dk-wt span');
  // Der Inhalt kommt oft erst spaeter (Antwort vom Server) und macht das Fenster hoeher: es rutscht dann zurueck in den sichtbaren Bereich, statt unten abgeschnitten zu bleiben
  if (!h && typeof ResizeObserver === 'function') new ResizeObserver(() => {
    const r = fitRect({ x: win.el.offsetLeft, y: win.el.offsetTop, w: win.el.offsetWidth, h: win.el.offsetHeight }, 0, 0);
    if (r.y !== win.el.offsetTop || r.x !== win.el.offsetLeft) Object.assign(win.el.style, { left: r.x + 'px', top: r.y + 'px' });
  }).observe(win.el);
  return {
    el: win.el, body: win.body,
    setTitle(x) { if (typeof x === 'string') label.textContent = x; else label.replaceChildren(x); win.el.setAttribute('aria-label', label.textContent); },
    /** Nach dem Einfuellen des Inhalts: mittig ueber den Eigentuemer setzen (erst jetzt ist die Hoehe bekannt), jedes weitere Fenster etwas versetzt */
    place() { const r = fitRect({ x: cx - win.el.offsetWidth / 2 + 26 * n, y: cy - win.el.offsetHeight / 2 + 26 * n, w: win.el.offsetWidth, h: win.el.offsetHeight }, 0, 0); Object.assign(win.el.style, { left: r.x + 'px', top: r.y + 'px' }); },
    focus: () => focusWin(win),
    close: () => closeWin(win, true),
  };
}

/* =====================================================================
 *  Menueleiste
 * ===================================================================== */
/** Die Schluessel von MENUS sind nur Kennungen (data-menu); angezeigt wird die Beschriftung daraus */
const MENU_LABELS = { Desktop: tk('desktop.desktop'), Hosts: tk('desktop.hosts'), Dateien: tk('desktop.files'), Apps: tk('desktop.apps'), System: tk('desktop.system'), Hilfe: tk('desktop.help') };
const MENUS = () => ({
  Desktop: [
    { label: t('desktop.openStart'), icon: 'home', run: () => openHome() },
    { label: t('desktop.minimizeAll'), icon: 'minus', run: () => wins.forEach((w) => !w.dialog && inSpace(w) && minimizeWin(w)) },
    { label: t('desktop.showAll'), icon: 'restore', run: () => wins.forEach((w) => w.minimized && inSpace(w) && restoreWin(w)) },
    { label: t('desktop.sessionsSideBySide'), icon: 'grid', run: () => tileSessions(), disabled: sessWins.size < 2 },
    { label: t('desktop.sessionsOverlap'), icon: 'restore', run: () => cascadeSessions(), disabled: sessWins.size < 2 },
    { sep: true },
    { label: t('desktop.newConnectionDots'), icon: 'plus', run: () => ctx.add() },
    { label: t('desktop.quickConnectDots'), icon: 'monitor', run: () => ctx.quick() },
  ],
  Hosts: [
    ...ctx.state.hosts.map((h) => ({ label: h.name, icon: 'server', hint: stateText(!!h.online), run: () => openHome('hosts') })),
    ...(ctx.state.hosts.length ? [{ sep: true }] : []),
    { label: t('desktop.manageHosts'), icon: 'server', run: () => openHome('hosts') },
    { label: t('desktop.newHostDots'), icon: 'plus', run: () => ctx.addHost() },
  ],
  Dateien: [
    { label: t('desktop.openFiles'), icon: 'folder', run: () => openFiles() },
    { label: t('desktop.searchDots'), icon: 'search', run: () => openFiles('', true) },
  ],
  Apps: [
    { label: t('desktop.openLauncher'), icon: 'grid', run: () => openLauncher() },
    { sep: true },
    { label: t('desktop.connectDesktopDots'), icon: 'monitor', run: () => pickConnection('desktop', $('[data-menu="Apps"]', root)) },
    { label: t('desktop.connectVncDots'), icon: 'monitor', run: () => pickConnection('vnc', $('[data-menu="Apps"]', root)) },
    { label: t('desktop.connectTerminalDots'), icon: 'terminal', run: () => pickConnection('terminal', $('[data-menu="Apps"]', root)) },
    { label: t('prog.claude'), icon: 'spark', run: () => runApp('claude', $('[data-menu="Apps"]', root)) },
    { label: t('prog.codex'), icon: 'code', run: () => runApp('codex', $('[data-menu="Apps"]', root)) },
    { sep: true },
    ...shownApps().filter((a) => a.mod).map((a) => ({ label: a.name, icon: a.ic, run: () => runApp(a.id) })),
    ...APPS.filter((a) => a.soon).map((a) => ({ label: a.name, icon: a.ic, hint: t('desktop.soonAvail'), disabled: true })),
  ],
  System: [
    { label: t('desktop.accountDots'), icon: 'key', run: () => ctx.account() },
    { label: t('desktop.devicesDots'), icon: 'shield', run: () => ctx.devices() },
    { label: t('desktop.settings'), icon: 'sliders', run: () => openHome('einstellungen') },
    { label: t('desktop.systemOverview'), icon: 'activity', run: () => openHome('system') },
    { label: t('desktop.nettoolsDots'), icon: 'globe', run: () => ctx.nettools() },
    { sep: true },
    { label: t('desktop.signOut'), icon: 'power', run: () => ctx.signOut() },
  ],
  Hilfe: [
    { label: t('desktop.aboutJulos'), icon: 'info', run: () => openAbout() },
    { label: t('desktop.licenses'), icon: 'info', run: () => window.open('/licenses.txt', '_blank', 'noopener') },
    { sep: true },
    { label: t('desktop.sourceAndDocs'), icon: 'info', run: () => window.open('https://github.com/Juloc/JulOS', '_blank', 'noopener') },
  ],
});

function buildBar() {
  const bar = el('header', 'dk-bar');
  const logo = btn('dk-logo', LOGO + '<span>JulOS</span>', t('desktop.openStart')); logo.addEventListener('click', () => openHome());
  bar.appendChild(logo);
  const menus = el('div', 'dk-menus'); menus.id = 'dkMenus';
  bar.appendChild(menus);
  bar.appendChild(el('div', 'dk-sp'));
  const sess = btn('dk-ic dk-sess', '<span></span>'); sess.hidden = true; sess.id = 'dkSess'; sess.addEventListener('click', () => sessionMenu2(sess));
  // Arbeitsflaeche, Suche, Kontrollzentrum, Glocke und Uhr stehen in der Dock-Leiste (docs/SHELL-UMBAU.md Punkt 10, buildDock)
  const user = btn('dk-ic', '<span class="dk-avatar"></span>', t('desktop.account')); user.id = 'dkUser';
  user.addEventListener('click', () => showMenu(user, [
    { cap: ctx.state.user || '' },
    { label: t('desktop.accountDots'), icon: 'key', run: () => ctx.account() },
    { label: t('desktop.devicesDots'), icon: 'shield', run: () => ctx.devices() },
    { label: t('desktop.settings'), icon: 'sliders', run: () => openHome('einstellungen') },
    { sep: true },
    { label: t('desktop.signOut'), icon: 'power', run: () => ctx.signOut() },
  ]));
  const keys = el('div', 'dk-keys', ic('keyboard') + '<span></span>'); keys.id = 'dkKeys'; keys.hidden = true;
  // Hintergrund-Aufgaben (hosttasks.js): ein dezenter Eintrag mit Fortschrittsbalken; ein Klick oeffnet das Panel (eine Aufgabe) oder eine Liste (mehrere)
  const tasks = btn('dk-ic dk-tasks', '<span class="dk-tt"></span><span class="dk-tbar"><i></i></span>'); tasks.hidden = true; tasks.id = 'dkTasks';
  tasks.addEventListener('click', () => tasksMenu(tasks));
  const immx = btn('dk-ic dk-immx', ic('restore') + '<span></span>'); immx.id = 'dkImmx'; immx.hidden = true; immx.lastElementChild.textContent = t('desktop.immersiveOff');
  immx.addEventListener('click', () => { if (immWin) setImmersive(immWin, false); });
  bar.append(keys, tasks, immx, sess, user, buildWinCtl());
  return bar;
}
/* ---------- Fenstertasten in der Systemleiste (Punkt 10): ein Fenster in full hat keine Titelleiste; Minimieren, Wiederherstellen und Schliessen stehen dann hier ---------- */
/** Das Fenster in full, dem der Fokus gehoert (auch wenn gerade einer seiner Dialoge vorn ist); sonst null */
function fullFront() {
  const a = [...wins.values()].find((o) => o.el.classList.contains('active') && !o.minimized && !o.off);
  const r = a ? rootOf(a) : null;
  return r && r.full && !r.immersive && !r.minimized ? r : null;
}
function buildWinCtl() {
  const box = el('div', 'dk-winctl'); box.id = 'dkWinCtl'; box.hidden = true; box.setAttribute('role', 'group'); box.setAttribute('aria-label', t('desktop.windowButtons'));
  const act = (cls, icon, label, run) => { const b = btn('dk-ic ' + cls, ic(icon), label); b.title = label; b.addEventListener('click', () => { const w = fullFront(); if (w) run(w); }); box.appendChild(b); return b; };
  act('dk-po', 'popout', t('desktop.openOwnWindow'), (w) => { if (w.session.popped) w.session.popBack(); else w.session.popOut(); });
  act('', 'minus', t('desktop.minimize'), (w) => minimizeWin(w));
  act('', 'restore', t('desktop.restoreFloating'), (w) => toggleMax(w));
  act('dk-cl', 'x', t('common.close'), (w) => closeWin(w));
  return box;
}
function renderWinCtl() {
  const box = root && $('#dkWinCtl', root); if (!box) return;
  const w = fullFront();
  box.hidden = !w;
  if (w) box.querySelector('.dk-po').hidden = !(w.session && typeof w.session.popOut === 'function');
}

/* ---------- Hintergrund-Aufgaben (hosttasks.js) ----------
 * Eine laufende Aktion sperrt nichts: der Eintrag in der Leiste zeigt Text und Balken, das Panel ist ein ganz normales verschiebbares Fenster (nicht modal), das man schliessen darf,
 * ohne dass die Aktion endet. Mehrere Aufgaben (auch auf verschiedenen Hosts) haben je ihr Fenster. */
const taskWins = new Map();           // Auftrag -> Fenster
const hostOfTask = (task) => ctx.state.hosts.find((h) => h.id === task.host.id) || null;
function renderTaskChip() {
  const b = $('#dkTasks', root); if (!b) return;
  const list = ctx.tasks ? ctx.tasks.list() : [];
  b.hidden = !list.length;
  if (!list.length) return;
  const pct = barPercent(list), running = list.some((x) => !jobFinal(x));
  b.dataset.tone = barTone(list);
  b.title = list.map(chipText).join('\n');
  b.querySelector('.dk-tt').textContent = barText(list);
  const bar = b.querySelector('.dk-tbar');
  bar.hidden = !running; bar.classList.toggle('ind', pct === null);
  bar.firstElementChild.style.width = pct === null ? '' : pct + '%';
}
function tasksMenu(anchor) {
  const list = ctx.tasks.list();
  if (list.length === 1) { openTask(list[0]); return; }
  showMenu(anchor, [{ cap: t('hosttask.menuTitle') }, ...list.map((task) => ({ label: chipText(task), icon: jobFinal(task) ? (task.state === 'failed' ? 'x' : 'check') : 'refresh', run: () => openTask(task) })),
    { sep: true }, { label: t('hosttask.clearDone'), icon: 'check', disabled: !list.some(jobFinal), run: () => ctx.tasks.dismissFinished() }]);
}
/** Das Fortschritts-Panel einer Aufgabe: ein Fenster (nicht modal) mit Live-Ausgabe, Fehlerzusammenfassung und aufklappbarem Protokoll */
export function openTask(task) {
  let w = taskWins.get(task.job);
  if (w) { w.minimized ? restoreWin(w) : focusWin(w); return; }
  w = createWindow({ id: 'task-' + task.job, rectKey: 'task', title: chipText(task), rect: defaultRect('task', 520, 460), minW: 360, minH: 260, cascade: 26 * taskWins.size, cls: 'dk-taskwin',
    onClose: () => taskWins.delete(task.job) });
  taskWins.set(task.job, w);
  w.body.innerHTML = '<div class="dk-tpb"></div>';
  w.body.addEventListener('click', (e) => {
    const a = e.target.closest('[data-task-act]'); if (!a) return;
    const cur = ctx.tasks.get(task.job), host = cur && hostOfTask(cur);
    if (a.dataset.taskAct === 'repair' && host) ctx.hostAction(host, 'updates.repair', null, { onDone: () => ctx.info.load(host, { fresh: true }) });
  });
  renderTaskWin(w, task);
  ctx.tasks.markSeen(task.job);
}
function renderTaskWin(w, task) {
  const sig = [task.state, task.progress, task.done, task.total, task.tail.length, task.tail[task.tail.length - 1] || '', task.error, task.result ? 1 : 0].join('|');
  if (w.sig === sig) return;
  w.sig = sig;
  w.el.setAttribute('aria-label', chipText(task));
  w.head.querySelector('.dk-wt span').textContent = chipText(task);
  const box = w.body.querySelector('.dk-tpb');
  const open = [...box.querySelectorAll('details')].map((d) => d.open), top = box.scrollTop;
  const live = box.querySelector('[data-live]'), atEnd = !live || live.scrollTop + live.clientHeight >= live.scrollHeight - 8;
  box.innerHTML = panelHtml(task, ctx.esc, hostOfTask(task));
  box.querySelectorAll('details').forEach((d, i) => { d.open = !!open[i]; });
  box.scrollTop = top;
  const nl = box.querySelector('[data-live]'); if (nl && atEnd) nl.scrollTop = nl.scrollHeight;
}
/** Zustand der Aufgaben hat sich geaendert (shell.js): Leiste und offene Panels nachziehen */
export function tasksChanged() {
  if (!root) return;
  renderTaskChip();
  for (const [job, w] of taskWins) { const task = ctx.tasks.get(job); if (task) renderTaskWin(w, task); else closeWin(w); }
}
/** Eine Aufgabe ist fertig: Hinweis mit Ergebnis und Weg zum Panel (bleibt laenger stehen als ein gewoehnlicher Hinweis) */
export function taskFinished(task) {
  if (!root) return;
  const n = finishNotice(task);
  notify(n.detail ? `${n.text} – ${n.detail}` : n.text, 12000, { label: t('hosttask.show'), run: () => openTask(task) }, { group: 'tasks', error: task.state === 'failed' });
}
/** Eine Aufgabe wurde gestartet: ein kurzer Hinweis, dass sie im Hintergrund laeuft */
export function taskStarted(task) { if (root) notify(t('hosttask.started', { action: chipText(task) }), 4200, { label: t('hosttask.show'), run: () => openTask(task) }, { group: 'tasks' }); }

/* ---------- Kontrollzentrum (desktop-centre.js, docs/SHELL-UMBAU.md Punkt 6) ----------
 * Ton und Mikrofon der Fern-Sitzung im Fokus ueber dieselben Haken wie das Menue "Ton" (remoteApi), die Schnellschalter ueber denselben Code wie in den
 * Einstellungen und im Dock-Menue. Nichts Neues geht an das Ziel. */
let cc = null, ccTimer = null;
const CC_TEXT = { title: tk('centre.title'), noSession: tk('centre.noSession'), sound: tk('app.menuSound'), volume: tk('app.menuVolume'), mic: tk('app.menuMic'), quick: tk('centre.quick') };
/** Name des Hosts einer Sitzung: die Sitzung kennt nur die Kennung der Verbindung, der Host steht an der gespeicherten Verbindung */
const hostName = (conn) => { const c = conn && ctx.state.connections.find((x) => x.id === conn.id); return (c && ctx.state.hosts.find((h) => h.id === c.hostId) || {}).name || ''; };
function controlModel() {
  const st = remoteApi.status(), a = remoteApi.audio(), ap = getAppearance();
  const reason = !st ? t('centre.noSessionWhy') : !a ? t('audio.none') : a.vnc ? t('audio.vnc') : '';
  const dark = document.documentElement.dataset.scheme === 'dark';
  return {
    session: st ? { title: [st.title, hostName(st.conn)].filter(Boolean).join(' · '), detail: statusLine(st) } : null,
    sound: { on: !!(a && a.on), volume: a ? Math.round(a.volume * 100) : 0, hint: a && a.values ? a.values.sound : '', reason },
    mic: { on: !!(a && a.micOn), hint: a && a.values ? a.values.mic : '', reason },
    switches: [
      { id: 'dark', label: t('centre.dark'), icon: 'moon', on: dark, run: () => { setTheme({ scheme: dark ? 'light' : 'dark' }); refreshControl(); } },
      { id: 'dockRemote', label: t('set.dockRemote'), icon: 'linux', on: ap.dock.remote !== false, run: () => { setDockRemote(ap.dock.remote === false); refreshControl(); } },
      { id: 'dnd', label: t('notices.dnd'), icon: 'bell', on: dnd, run: () => { setDnd(!dnd); refreshControl(); } },
      ...(TOUCH ? [{ id: 'keybar', label: t('centre.keybar'), icon: 'keyboard', on: keybarOn, run: () => { setKeybar(!keybarOn); refreshControl(); } }] : []),     // nur wo es die Leiste gibt (Tablet)
      { id: 'dock', label: t('set.dock'), icon: 'layers', choices: DOCK_MODES, value: dockMode, pick: (m) => { setDockMode(m); refreshControl(); } },
    ],
  };
}
function refreshControl() { if (cc && menuEl === cc.el) cc.update(controlModel()); }
function openControl(anchor) {
  if (cc && menuEl === cc.el) { closeMenu(); return; }
  cc = createControlCentre({ text: (k) => t(CC_TEXT[k]), glyph: (n) => ic(n), actions: {
    sound: () => Promise.resolve(remoteApi.audioAct('sound')).finally(refreshControl),
    volume: (p) => remoteApi.setVolume(p / 100),
    mic: () => Promise.resolve(remoteApi.audioAct('mic')).finally(refreshControl),
  } });
  cc.update(controlModel());
  showPanel(anchor, cc.el);
  // die Leitung aendert sich laufend: einmal je Sekunde nachziehen, solange das Panel offen ist
  clearInterval(ccTimer); ccTimer = setInterval(() => { if (cc && menuEl === cc.el) cc.detail(controlModel()); else { clearInterval(ccTimer); ccTimer = null; } }, 1000);
}

/* ---------- Mitteilungen (notices.js, desktop-centre.js) ---------- */
let nc = null;
const NC_TEXT = { title: tk('notices.title'), none: tk('notices.none'), clear: tk('notices.clear'), clearGroup: tk('notices.clearGroup'), clearAll: tk('notices.clearAll') };
const NC_GROUP = { tasks: tk('notices.groupTasks'), connections: tk('notices.groupConnections'), system: tk('notices.groupSystem') };
function setDnd(on) { dnd = !!on; ls.set('dnd', dnd); renderBell(); }
function renderBell() {
  const b = root && $('#dkBell', root); if (!b) return;
  const n = notices.unread(), badge = b.querySelector('.dk-badge');
  badge.hidden = !n; badge.textContent = badgeText(n);
  b.classList.toggle('dnd', dnd);
  const label = n ? t('notices.titleN', { n }) : t('notices.title');
  b.setAttribute('aria-label', dnd ? label + ' – ' + t('notices.dnd') : label); b.title = b.getAttribute('aria-label');
}
const ncOpen = () => !!(nc && menuEl === nc.el);
notices.subscribe(() => {
  if (ncOpen()) { notices.markRead(); nc.update(notices.grouped()); }       // offen = gelesen
  renderBell();
});
function openNotices(anchor) {
  if (ncOpen()) { closeMenu(); return; }
  nc = createNoticeCentre({ text: (k) => t(NC_TEXT[k]), glyph: (n) => ic(n), time: (at) => fmtTime(new Date(at)), groupLabel: (g) => t(NC_GROUP[g]),
    actions: { run: (e) => { closeMenu(); e.action.run(); }, remove: (id) => notices.remove(id), clearGroup: (g) => notices.clearGroup(g), clearAll: () => notices.clear() } });
  nc.update(notices.grouped());
  showPanel(anchor, nc.el);
  notices.markRead();
}
/** Ein Hinweis, der nur in die Liste gehoert (er steht schon anderswo, zum Beispiel auf dem Start-Bildschirm): shell.js nach der Pruefung der Proxy-Adressen */
let proxyNoted = false;
export function proxyHint() {
  if (!root || proxyNoted) return;
  proxyNoted = true;
  notices.add({ group: 'system', text: t('sec.hint'), action: { label: t('sec.hintOpen'), run: () => ctx.security() } });
}

/* ---------- Tastatur: wer bekommt die Tasten? ----------
 * Solange ein Fernfenster das aktive Fenster ist (und kein Menue oder Launcher offen), gehen alle Tasten in die Fernsteuerung: app.js nimmt dazu das
 * versteckte Tastaturfeld in den Fokus (auch wenn der Fokus auf einem Knopf lag). Hier wird der Fokus nach jedem Wechsel zurueckgegeben oder genommen
 * und gezeigt, wohin getippt wird. */
const keysToRemote = () => remoteActive() && !menuEl && !launcher && !(wm && wm.chooserOpen());
function syncKeys() {
  setTimeout(() => {
    if (!root) return;
    if (keysToRemote()) remoteApi.focus(); else remoteApi.blurKeys();
    markKeys();
  }, 0);
}
function markKeys() {
  if (!root) return;
  const has = remoteApi.hasKeys() && keysToRemote();
  const w = activeW();
  for (const o of wins.values()) o.el.classList.toggle('keys', o === w && has);
  const k = $('#dkKeys', root); if (!k) return;
  k.hidden = !w; k.classList.toggle('on', has);
  k.querySelector('span').textContent = has ? t('desktop.keyboardTo', { title: (Sessions.active && Sessions.active.title) || t('desktop.session') }) : t('desktop.keyboardNone');
  k.title = has ? t('desktop.keysToRemote') : t('desktop.keysToNone');
}

/** Das Fernfenster ist vorn und sichtbar: dann zeigt die Leiste seine Menues statt der normalen (wie das Programm-Menue am Mac) */
function remoteActive() {
  const w = activeW();
  return !!(w && !w.minimized && w.el.classList.contains('active'));
}
const remoteDeps = {
  win: () => activeW(),
  toggleMax: () => { const w = activeW(); if (w) toggleMax(w); },
  fullscreen: () => {
    const w = activeW(); if (!w) return;
    if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
    else w.el.requestFullscreen({ navigationUI: 'hide' }).catch(() => notify(t('desktop.fullscreenFail')));
  },
  end: () => { const w = activeW(); if (w) closeWin(w); },
  immersive: () => { const w = activeW(); if (w) setImmersive(w, !w.immersive); },
  isImmersive: () => { const w = activeW(); return !!(w && w.immersive); },
  /** Taskleiste der VM im Dock: Menue der Verbindung (desktop-remote.js) */
  taskbar: {
    session: () => { const w = activeW(); return w && w.session && w.session.setTaskbar && w.session.display ? w.session : null; },
    mark: () => { const s = remoteDeps.taskbar.session(); if (s) taskbar.mark(s); },
    off: () => { const s = remoteDeps.taskbar.session(); if (s) s.setTaskbar(null); },
  },
};
/** Fernmenues laufen, danach bekommt das Fernbild die Tastatur zurueck */
const afterRemote = (items) => items && (items.then ? items.then(afterRemote) : items.map((it) => (it.run ? { ...it, run: () => { it.run(); setTimeout(() => remoteApi.focus(), 80); } } : it.sub ? { ...it, sub: afterRemote(it.sub) } : it)));
let barKey = '';
function renderMenus() {
  const box = $('#dkMenus', root); if (!box) return;
  const remote = remoteActive();
  const sc = remote ? activeConn() : null;
  const key = remote ? 'r:' + Sessions.active.id + ':' + sc.kind + ':' + Sessions.active.title : 'n';
  if (key === barKey) return;
  barKey = key; closeMenu(); box.replaceChildren();
  const add = (name, cls, items, label = name) => {
    const b = btn('dk-mi' + (cls ? ' ' + cls : ''), ''); b.textContent = label; b.dataset.menu = name;
    const open = async () => { const list = await items(); if (barKey === key) showMenu(b, list); };
    b.addEventListener('click', () => (menuOwner === b ? closeMenu() : open()));
    b.addEventListener('mouseenter', () => { if (menuEl && menuOwner && menuOwner !== b) open(); });   // wie in einer Menueleiste: bei offenem Menue wechselt Darueberfahren
    box.appendChild(b);
  };
  if (!remote) { const menus = MENUS(); for (const name of Object.keys(menus)) add(name, '', () => MENUS()[name], t(MENU_LABELS[name])); return; }
  add(Sessions.active.title, 'dk-appname', () => afterRemote(sessionMenu(remoteDeps)));
  for (const name of remoteMenuNames(sc.kind)) add(name, '', () => afterRemote(remoteMenuItems(name, remoteDeps)), remoteMenuLabel(name));
}
function renderBar() {
  renderSpaceChip();
  renderWinCtl();
  renderMenus();
  renderPills();
  syncRemoteApps();
  syncTaskbar();
  syncKeys();
  renderDockStatus();
  const s = $('#dkSess', root); if (!s) return;
  const n = sessWins.size, a = Sessions.active;
  s.hidden = !n;
  if (n) s.querySelector('span').textContent = n === 1 ? (a ? a.title : t('desktop.session')) : t('desktop.sessionsN', { n });
}
/** Taskleiste der VM: im Dock steht die der Sitzung im Fokus; Platz am Rand belegt die im Fokus oder, sonst, eine andere sichtbare (damit der Fokuswechsel die Groesse der VM nicht aendert) */
function syncTaskbar() {
  if (!taskbar) return;
  const has = [...sessWins.values()].filter((w) => !w.minimized && inSpace(w) && w.session.taskbar && w.session.taskbar());
  const act = has.find((w) => w.el.classList.contains('active')) || null;
  for (const w of sessWins.values()) w.el.classList.toggle('dk-tb-on', w === act);
  taskbar.sync(act ? act.session : null, (act || has[0] || {}).session || null);
}
/** Menue der offenen Sitzungen (Menueleiste): wechseln, anordnen */
function sessionMenu2(anchor) {
  const items = [{ cap: t('desktop.openSessions') }];
  for (const w of sessWins.values()) {
    const s = w.session;
    items.push({ label: s.title, icon: s.kind === 'terminal' ? 'terminal' : 'monitor', hint: s.stateText, run: () => { w.minimized ? restoreWin(w) : focusWin(w); } });
  }
  items.push({ sep: true }, { label: t('desktop.arrangeSideBySide'), icon: 'grid', run: () => tileSessions(), disabled: sessWins.size < 2 }, { label: t('desktop.arrangeOverlap'), icon: 'restore', run: () => cascadeSessions(), disabled: sessWins.size < 2 });
  showMenu(anchor, items);
}
const fmtClock = () => fmtDate(new Date(), { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
function tickClock() {
  const c = $('#dkClock', root); if (c) c.textContent = TOUCH ? fmtTime(new Date()) : fmtClock();      // Tablet: nur die Uhrzeit, die Leiste braucht den Platz fuer 44-px-Ziele
  const d = new Date();
  for (const el0 of root.querySelectorAll('.dk-hero-time')) el0.textContent = fmtTime(d);
  for (const el0 of root.querySelectorAll('.dk-hero-date')) el0.textContent = fmtDay(d, { weekday: 'long', day: 'numeric', month: 'long' });
}

/* =====================================================================
 *  Immersiv (docs/SHELL-UMBAU.md Punkt 3): ein Fenster einer Verbindung fuellt die ganze Seite, Menueleiste und Dock sind weg; der Browser bleibt im normalen Fenster.
 *  Der Weg hinaus haengt an keiner Taste (die gehoeren dem Fernrechner): die Maus 400 ms am oberen Rand (2 px) oder ein Wischen von oben schiebt die Leiste herein,
 *  mit "Immersiv beenden". Verlaesst die Maus die Leiste, geht sie nach 1 s wieder. Gespeichert als Zustand "immersive" im Arbeitsplatz.
 * ===================================================================== */
const PEEK_EDGE = 2, PEEK_DWELL = 400, PEEK_HIDE = 1000, PEEK_SWIPE = 40;
let immWin = null;
const canImmersive = (w) => !!(w && !w.dialog && (w.session || w.reconnect));
/** Leiste, Dock und Pillen folgen: nur wenn das immersive Fenster auf dieser Arbeitsflaeche sichtbar ist */
function syncImmersive() {
  if (!root) return;
  const on = !!immWin && !immWin.off && !immWin.minimized;
  root.classList.toggle('dk-immersive', on);
  if (!on) { root.classList.remove('dk-peek'); clearTimeout(peekTimer); peekTimer = null; }
  const b = $('#dkImmx', root); if (b) b.hidden = !on;
}
/** quiet: ohne Hinweis (beim Wiederherstellen) */
function setImmersive(w, on, quiet = false) {
  if (!canImmersive(w) || !!w.immersive === on) return;
  if (on) {
    if (immWin && immWin !== w) setImmersive(immWin, false);
    if (w.minimized) restoreWin(w);
    w.immBefore = w.maximized ? (w.full ? 'full' : 'max') : w.snap || null;          // dahin geht es beim Beenden zurueck
    w.immersive = true; immWin = w;
    if (!w.maximized) wm.apply(w, 'max');
    w.el.classList.add('dk-imm');
    focusWin(w);
    if (!quiet) notify(t('desktop.immersiveHint'), 4200);
  } else {
    w.immersive = false; if (immWin === w) immWin = null;
    w.el.classList.remove('dk-imm');
    if (w.immBefore !== 'max' && w.immBefore !== 'full') wm.apply(w, w.immBefore || 'restore');       // aus max und full ist das Fenster noch maximiert (full behaelt seine Klasse)
    w.immBefore = null;
  }
  syncImmersive(); applyDock(); renderBar();
  setTimeout(() => { if (w.session && w.session.resize) w.session.resize(); }, 50);       // die Flaeche des Bildes hat sich geaendert
}
let peekTimer = null;
function peek(on) {
  clearTimeout(peekTimer); peekTimer = null;
  root.classList.toggle('dk-peek', on);
}
/** Maus am oberen Rand, Wischen von oben (Touch); die Leiste bleibt, solange die Maus auf ihr oder einem ihrer Menues ist */
function wireImmersivePeek() {
  document.addEventListener('pointermove', (e) => {
    if (!root || !root.classList.contains('dk-immersive') || e.pointerType === 'touch') return;
    const peeking = root.classList.contains('dk-peek');
    const onBar = e.target.closest && e.target.closest('.dk-bar, .dk-menu');
    if (peeking) {
      if (onBar || menuEl || e.clientY <= PEEK_EDGE) { clearTimeout(peekTimer); peekTimer = null; }
      else if (!peekTimer) peekTimer = setTimeout(() => { if (!menuEl) peek(false); else peekTimer = null; }, PEEK_HIDE);
    } else if (e.clientY <= PEEK_EDGE && e.buttons === 0) { if (!peekTimer) peekTimer = setTimeout(() => peek(true), PEEK_DWELL); }
    else { clearTimeout(peekTimer); peekTimer = null; }
  }, true);
  // Touch: Wischen von oben nach unten, das am oberen Rand beginnt; ein Tippen ausserhalb der Leiste blendet sie nach 1 s wieder aus
  let swipe = null;
  document.addEventListener('pointerdown', (e) => {
    if (!root || !root.classList.contains('dk-immersive') || e.pointerType !== 'touch') return;
    swipe = e.clientY <= 16 ? { id: e.pointerId, y: e.clientY } : null;
    if (root.classList.contains('dk-peek') && !(e.target.closest && e.target.closest('.dk-bar, .dk-menu'))) { clearTimeout(peekTimer); peekTimer = setTimeout(() => { if (!menuEl) peek(false); }, PEEK_HIDE); }
  }, true);
  document.addEventListener('pointermove', (e) => {
    if (!swipe || e.pointerId !== swipe.id) return;
    if (e.clientY - swipe.y >= PEEK_SWIPE) { swipe = null; peek(true); }
  }, true);
  document.addEventListener('pointerup', () => { swipe = null; }, true);
}

/* =====================================================================
 *  Touch-Variante (Tablet, docs/SHELL-UMBAU.md Punkt 8): langes Druecken (500 ms) wirkt auf den eigenen Elementen wie ein Rechtsklick.
 *  Es loest dasselbe contextmenu-Ereignis aus, das die Maus ausloest: jede Stelle mit einem Kontextmenue (Titelleiste, Dock, Pillen, Dateien ...) bekommt es ohne eigenen Code.
 *  Die Fernsitzung (.sv) hat ihre eigenen Gesten (app.js, Tablet-Modus) und bleibt aussen vor, ebenso Textfelder (dort gilt das Menue des Browsers)
 *  und die Linux-Programme im Dock (desktop-remote-apps.js hat schon ein langes Druecken).
 * ===================================================================== */
const LONG_MS = 500;
const PRESS_SKIP = '.sv, .dk-ra-i, .dk-tb, input, textarea, select, [contenteditable="true"]';
let lastPointer = 'mouse';
function wireLongPress() {
  let fired = false, swallowUntil = 0;
  const lp = createLongPress({ delay: LONG_MS, slop: 10, onFire: (target, x, y) => {
    if (!target.isConnected) return;
    fired = true;
    if (navigator.vibrate) navigator.vibrate(12);
    target.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: x, clientY: y, button: 2 }));
  } });
  const ours = (e) => !!(root && !root.hidden && e.target.closest && root.contains(e.target) && !e.target.closest(PRESS_SKIP));
  document.addEventListener('pointerdown', (e) => {
    lastPointer = e.pointerType; fired = false;
    if (e.pointerType !== 'touch' || !e.isPrimary || !ours(e)) { lp.cancel(); return; }
    lp.down(e.clientX, e.clientY, e.target);
  }, true);
  document.addEventListener('pointermove', (e) => { if (e.pointerType === 'touch') lp.move(e.clientX, e.clientY); }, true);
  const end = () => { lp.cancel(); if (fired) { fired = false; swallowUntil = performance.now() + 600; } };
  document.addEventListener('pointerup', end, true); document.addEventListener('pointercancel', end, true);
  // der Klick nach einem langen Druck gehoert dazu: er loest nichts aus (sonst ginge das Menue sofort wieder zu oder die Taste darunter an)
  document.addEventListener('click', (e) => { if (performance.now() < swallowUntil) { swallowUntil = 0; e.preventDefault(); e.stopPropagation(); } }, true);
  // der Browser macht aus einem langen Druck selbst einen Rechtsklick (Android): den verwerfen, sonst kaeme das Menue doppelt
  document.addEventListener('contextmenu', (e) => { if (e.isTrusted && lastPointer === 'touch' && ours(e)) { e.preventDefault(); e.stopPropagation(); } }, true);
}
/** Dock "automatisch" auf dem Tablet: ohne Maus gibt es kein Verweilen am Rand. Ein Tippen am unteren Rand holt ihn, ein Tippen anderswo laesst ihn wieder gehen. */
const TOUCH_EDGE = 24;
function wireDockTouch() {
  document.addEventListener('pointerdown', (e) => {
    if (e.pointerType !== 'touch' || dockMode !== 'auto' || !root || root.hidden || immWin) return;
    if (e.clientY >= innerHeight - TOUCH_EDGE - taskbar.inset().bottom) { showDock(); return; }
    if (dockShown && !(e.target.closest && e.target.closest('.dk-dockrow, .dk-pills, .dk-menu, .dk-launch')) && !hideTimer) hideTimer = setTimeout(hideDock, HIDE_DELAY);
  }, true);
}
/** Tastenleiste in den Sitzungsfenstern (nur Tablet): dieselbe Leiste wie am Handy (app.js); der Schalter im Kontrollzentrum blendet sie je Geraet aus */
let keybarOn = ls.get('keybar', true);
function setKeybar(on) {
  keybarOn = !!on; ls.set('keybar', keybarOn);
  if (root) root.classList.toggle('dk-nokeybar', !keybarOn);
  dispatchEvent(new Event('resize'));          // die Sitzungen messen ihre Bildflaeche neu
}

/* =====================================================================
 *  Benannte Arbeitsflaechen (workspaces.js, docs/SHELL-UMBAU.md Punkt 2): bis zu 6 je Geraet, jedes Fenster gehoert zu einer.
 *  Die Fenster der anderen Flaechen sind versteckt wie minimierte (eine Sitzung bleibt verbunden und pausiert), Dock und Pillen zeigen nur die aktuelle.
 *  Gespeichert wird im Arbeitsplatz-Dokument des Geraets (desktop-workspace.js); Fenstertitel stehen nie darin, nur Namen, die der Benutzer gibt.
 * ===================================================================== */
const defaultSpaceName = () => t('desktop.spaceN', { n: 1 });
let spaces = normalizeSpaces(null, null, t('desktop.spaceN', { n: 1 }));
/** Liegt ein Fenster auf der aktuellen Flaeche? Ein Dialog folgt dem Fenster, das ihn geoeffnet hat; einer ohne Eigentuemer (Konto, Freigabe ...) ist immer da. */
function inSpace(w) { const r = rootOf(w); return r.dialog || !r.space || onCurrent(spaces, r.space); }
/** Fenster der anderen Flaechen verstecken (Klasse dk-off: unsichtbar, Ort und Groesse bleiben), die der aktuellen zeigen; das vorderste sichtbare bekommt den Fokus */
function applySpaces() {
  if (!root) return;
  let lostFocus = false;
  for (const w of wins.values()) {
    const off = !inSpace(w);
    if (off === !!w.off) continue;
    w.off = off; w.el.classList.toggle('dk-off', off);
    if (off && w.el.classList.contains('active')) { w.el.classList.remove('active'); lostFocus = true; }
    if (!w.minimized && w.opts.onVisible) w.opts.onVisible(!off);       // wie Minimieren: die Sitzung pausiert, die Verbindung bleibt
  }
  if (lostFocus || ![...wins.values()].some((w) => w.el.classList.contains('active'))) {
    const top = [...wins.values()].filter((w) => !w.off && !w.minimized && !w.dialog).sort((a, b) => b.el.style.zIndex - a.el.style.zIndex)[0];
    if (top) focusWin(top);
  }
  syncImmersive(); renderDock(); renderBar();
}
function switchSpace(id) {
  if (id === spaces.current || !spaces.spaces.some((s) => s.id === id)) return;
  wm.closeChooser(); wm.endMove();
  spaces = selectSpace(spaces, id);
  applySpaces(); ws?.changed();
}
function newSpace() {
  const r = addSpace(spaces, nextName(spaces, (n) => t('desktop.spaceN', { n })));
  if (!r) { notify(t('desktop.spacesFull', { n: MAX_SPACES })); return null; }
  spaces = r.model; switchSpace(r.id); renderSpaceChip(); ws?.changed();
  return r.id;
}
function deleteSpace(id) {
  const r = removeSpace(spaces, id); if (!r) return;
  for (const w of wins.values()) if (w.space === id) w.space = r.target;      // die Fenster wandern auf die erste verbleibende Flaeche
  spaces = r.model; applySpaces(); ws?.changed();
  notify(t('desktop.spaceDeleted', { name: spaceName(spaces, r.target) }));
}
/** Umbenennen in einem kleinen Fenster (Eingabe 1 bis 24 Zeichen) */
function renameSpaceDialog(id) {
  const input = el('input'); input.type = 'text'; input.maxLength = MAX_NAME; input.value = spaceName(spaces, id); input.setAttribute('aria-label', t('desktop.spaceName'));
  const lab = el('label', 'dk-spacename'); lab.append(t('desktop.spaceName'), input);
  const save = () => { const m = renameSpace(spaces, id, input.value); if (!m) { input.focus(); return false; } spaces = m; renderSpaceChip(); ws?.changed(); return true; };
  const h = openDialogWindow({ title: t('desktop.spaceRename'), content: [lab], width: 360, focus: input, key: 'space-rename',
    actions: [{ id: 'cancel', label: t('common.cancel') }, { id: 'save', label: t('common.save'), kind: 'primary', keepOpen: true, onclick: () => { if (save()) h.close('save'); } }] });
  if (!h) return;
  input.addEventListener('keydown', (e) => { if (e.key === 'Enter') { e.preventDefault(); if (save()) h.close('save'); } });
  input.select();
}
/** Die Liste der Arbeitsflaechen fuer Chip und Dock-Menue: wechseln, neu, umbenennen, loeschen (die aktuelle) */
function spaceItems() {
  const count = (id) => [...wins.values()].filter((w) => !w.dialog && spaceOf(spaces, w.space) === id).length;
  return [
    { cap: t('desktop.spaces') },
    ...spaces.spaces.map((s) => ({ label: s.name, icon: s.id === spaces.current ? 'check' : 'blank', hint: String(count(s.id) || ''), run: () => switchSpace(s.id) })),
    { sep: true },
    { label: t('desktop.spaceNew'), icon: 'plus', disabled: spaces.spaces.length >= MAX_SPACES, run: () => newSpace() },
    { label: t('desktop.spaceRenameDots'), icon: 'edit', run: () => renameSpaceDialog(spaces.current) },
    { label: t('desktop.spaceDelete'), icon: 'x', disabled: spaces.spaces.length <= 1, run: () => deleteSpace(spaces.current) },
  ];
}
/** Ein Fenster auf eine andere Flaeche legen; es verschwindet von hier (der Fokus geht an das naechste) */
function moveToSpace(w, id) {
  w = rootOf(w);
  if (!spaces.spaces.some((s) => s.id === id) || w.space === id) return;
  w.space = id; applySpaces(); ws?.changed();
  notify(t('desktop.movedToSpace', { name: spaceName(spaces, id) }));
}
/** Eintraege fuer das Fenstermenue (desktop-wm.js menuItems): "Auf Arbeitsflaeche …" */
function windowMenuExtras(w) {
  if (w.dialog) return [];
  const imm = canImmersive(w) ? [{ label: w.immersive ? t('desktop.immersiveOff') : t('desktop.immersive'), icon: w.immersive ? 'restore' : 'monitor', run: () => setImmersive(w, !w.immersive) }] : [];
  const other = spaces.spaces.filter((s) => s.id !== spaceOf(spaces, w.space));
  const sub = other.map((s) => ({ label: s.name, icon: 'blank', run: () => moveToSpace(w, s.id) }));
  if (spaces.spaces.length < MAX_SPACES) sub.push(...(sub.length ? [{ sep: true }] : []), { label: t('desktop.spaceNew'), icon: 'plus', run: () => { const cur = spaces.current, id = newSpace(); if (id) { switchSpace(cur); moveToSpace(w, id); } } });
  return [...imm, { label: t('desktop.moveToSpace'), icon: 'grid', sub }];
}
function renderSpaceChip() {
  const b = root && $('#dkSpace', root); if (!b) return;
  const name = spaceName(spaces, spaces.current);
  b.querySelector('span').textContent = name;
  b.title = t('desktop.spacesTip', { name });
}

/* =====================================================================
 *  Dock
 * ===================================================================== */
/* Die Dock-Leiste (docs/SHELL-UMBAU.md Punkt 10): ueber die ganze Breite am unteren Rand. Links Launcher und Arbeitsflaeche, in der Mitte die Programme
 * (die der Sitzung mit dem Fokus gross, die Apps von JulOS dann klein daneben: barLayout in remote-apps.js), rechts der Zustand der Sitzung, Kontrollzentrum, Glocke und Uhr. */
function buildDock() {
  const row = el('div', 'dk-dockrow');
  const dock = el('nav', 'dk-dock'); dock.setAttribute('aria-label', t('desktop.dock')); dock.dataset.lead = 'julos';
  const item = (id, name, a, extra) => {
    const b = btn('dk-di', `${ic(a.ic)}<span class="dk-dot"></span><span class="dk-tip"></span>`, name);
    b.querySelector('.dk-tip').textContent = name; b.dataset.dock = id; b.style.setProperty('--g1', a.g[0]); b.style.setProperty('--g2', a.g[1]);
    b.addEventListener('click', () => dockClick(id, b));
    if (extra) b.dataset.launcher = '1';
    return b;
  };
  const left = el('div', 'dk-dl');
  const space = btn('dk-ic dk-space', ic('grid') + '<span></span>', t('desktop.spaces')); space.id = 'dkSpace'; space.addEventListener('click', () => showMenu(space, spaceItems(), 'above'));
  left.append(item('launcher', t('desktop.launcher'), withIcon({ id: 'launcher' }), true), space);
  const jo = el('div', 'dk-jo'); jo.setAttribute('role', 'group'); jo.setAttribute('aria-label', t('desktop.julosApps'));
  jo.append(
    item('home', t('desktop.start'), appById('home')),
    item('files', t('desktop.files'), appById('files')),
    item('hosts', t('desktop.hosts'), appById('hosts')),
    el('div', 'dk-dsep'),
    item('desktop', t('desktop.desktopRdp'), appById('desktop')),
    item('vnc', t('desktop.desktopVnc'), appById('vnc')),
    item('terminal', t('desktop.terminalSsh'), appById('terminal')),
    item('claude', t('prog.claude'), appById('claude')),
    item('codex', t('prog.codex'), appById('codex')),
    modDock(item),
    el('div', 'dk-dsep'),
    item('settings', t('desktop.settings'), appById('settings')),
  );
  const mid = el('div', 'dk-dm'); mid.append(jo, rapps.el);
  const right = el('div', 'dk-dr');
  // Zustand der Sitzung im Fokus: die kurze Zeile des Kontrollzentrums; ein Klick oeffnet es (dort steht alles)
  const stat = btn('dk-ic dk-stat', '<span class="dk-sdot"></span><span class="dk-st"></span>'); stat.id = 'dkStat'; stat.hidden = true; stat.dataset.panel = 'cc';
  stat.addEventListener('click', () => openControl(stat));
  // Kontrollzentrum (Punkt 6) und Mitteilungen (Punkt 7, Glocke mit der Zahl der ungelesenen), dann die Uhr
  const cc = btn('dk-ic', ic('toggles'), t('centre.title')); cc.dataset.panel = 'cc'; cc.title = t('centre.title'); cc.addEventListener('click', () => openControl(cc));
  const bell = btn('dk-ic dk-bell', ic('bell') + '<span class="dk-badge" hidden></span>', t('notices.title')); bell.id = 'dkBell'; bell.dataset.panel = 'nc'; bell.title = t('notices.title');
  bell.addEventListener('click', () => openNotices(bell));
  const clock = el('div', 'dk-clock'); clock.id = 'dkClock';
  right.append(stat, cc, bell, clock);
  dock.append(left, mid, right);
  dock.addEventListener('contextmenu', (e) => { if (e.target.closest('.dk-dr')) return; e.preventDefault(); dockMenu(dock); });
  dock.addEventListener('focusin', showDock);
  row.append(dock);
  return row;
}
/** Die kurze Zeile der Sitzung im Fokus (rechts in der Dock-Leiste): CPU und RAM des Hosts, wenn die Hosts-Ansicht sie schon geladen hat (hier wird nichts abgefragt),
 *  Bilder je Sekunde, Reaktion und Abbrueche der Leitung; die ganze Zeile des Kontrollzentrums steht im Tooltip. */
function renderDockStatus() {
  const b = root && $('#dkStat', root); if (!b) return;
  const st = remoteApi.status(), w = Sessions.active && sessWins.get(Sessions.active.id);
  b.hidden = !st || !w;
  if (b.hidden) return;
  const c = ctx.state.connections.find((x) => x.id === st.conn.id), e = c && c.hostId ? ctx.info.get(c.hostId) : null;
  const parts = meters(e && e.status && e.status.info).filter((m) => m.id === 'cpu' || m.id === 'ram').map((m) => `${m.short} ${m.value}`);
  if (st.sample) { parts.push(`${Math.round(st.sample.fps)} ${t('statusbar.perfFps')}`); if (st.sample.reaction !== null) parts.push(`${st.sample.reaction} ms`); }
  if (st.link && st.link.count) parts.push(`${t('link.label')} ${st.link.count}`);
  b.querySelector('.dk-st').textContent = parts.join(' · ') || st.state;
  b.querySelector('.dk-sdot').className = w.dot ? w.dot.className : 'dk-sdot';
  const tip = [st.title, statusLine(st)].filter(Boolean).join(' – ');
  b.title = tip; b.setAttribute('aria-label', tip);
  b.classList.toggle('dim', !remoteActive());
}
/** Caddy und DDNS im Dock: erst sichtbar, wenn der Server das Modul eingeschaltet hat (applyModules) */
function modDock(item) {
  const g = el('div', 'dk-dmods'); g.hidden = true;
  g.append(el('div', 'dk-dsep'), item('widgets', t('desktop.widgets'), appById('widgets')), item('caddy', 'Caddy', appById('caddy')), item('ddns', 'DDNS', appById('ddns')));
  for (const b of g.querySelectorAll('.dk-di')) b.hidden = true;
  return g;
}
function applyModules() {
  if (!root) return;
  for (const [id, mod] of [['widgets', 'services'], ['caddy', 'caddy'], ['ddns', 'ddns']]) { const b = $(`.dk-di[data-dock="${id}"]`, root); if (b) b.hidden = !modules[mod]; }
  const g = $('.dk-dmods', root); if (g) g.hidden = !(modules.caddy || modules.ddns || modules.services);
  if (launcher) closeLauncher();
}
function dockClick(id, anchor) {
  if (id === 'launcher') return launcher ? closeLauncher() : openLauncher();
  closeLauncher();
  runApp(id, anchor);
}
function renderDock() {
  if (!root) return;
  const state = {};
  const home = wins.get('home'); if (home) state.home = home;
  const files = wins.get('files'); if (files) state.files = files;
  if (wins.get('home') && nav.view === 'hosts') state.hosts = wins.get('home');
  for (const id of ['caddy', 'ddns']) { const w = wins.get(id); if (w) state[id] = w; }
  for (const w of sessWins.values()) { if (!inSpace(w)) continue; const k = tileKind(w.session.conn); if (!state[k] || (state[k].minimized && !w.minimized)) state[k] = w; }
  for (const k of Object.keys(state)) if (!inSpace(state[k])) delete state[k];         // der Dock zeigt nur, was auf dieser Arbeitsflaeche laeuft
  for (const b of root.querySelectorAll('.dk-di[data-dock]')) {
    const w = state[b.dataset.dock];
    b.classList.toggle('run', !!w); b.classList.toggle('hid', !!w && w.minimized);
  }
  renderPills();
}
/** Pillen: eine je Fenster (ohne Dialog-Fenster), in der Reihenfolge des Oeffnens; Verbindungen (Sitzungen) sind farblich abgesetzt */
function renderPills() {
  if (!pills) return;
  const list = [...wins.values()].filter((w) => !w.dialog && inSpace(w));
  pills.update(list.map((w) => ({ id: w.id, title: w.el.getAttribute('aria-label') || w.opts.title, icon: w.opts.icon || '', remote: !!w.session || !!w.reconnect, active: w.el.classList.contains('active') && !w.minimized, minimized: w.minimized, hint: w.minimized ? t('desktop.minimized') : '' })));
  root.classList.toggle('dk-haspills', list.length > 0);
}
/** Klick auf eine Pille: ein minimiertes Fenster kommt zurueck, das aktive wird minimiert, jedes andere kommt nach vorn */
function pillClick(id) {
  const w = wins.get(id); if (!w) return;
  if (w.minimized) restoreWin(w); else if (w.el.classList.contains('active')) minimizeWin(w); else focusWin(w);
}
/** Rechtsklick auf eine Pille: Aktionen fuer dieses Fenster, darunter das Menue des Docks wie bisher */
function pillMenu(id, anchor) {
  const w = wins.get(id); if (!w) return;
  showMenu(anchor, [{ cap: w.el.getAttribute('aria-label') || w.opts.title }, ...wm.menuItems(w), { sep: true }, { cap: t('desktop.dock') }, ...dockItems()], 'above');
}

/* =====================================================================
 *  Linux-Programme im Dock (docs/DOCK.md): die Programme des Fern-Desktops mit dem Fokus. remote-apps.js rechnet, desktop-remote-apps.js zeichnet;
 *  hier steht nur, welche Sitzung es ist und was die Aktionen tun. Abgefragt wird mit dem Zeitgeber der Sitzung (pollWindows), kein eigener.
 * ===================================================================== */
let raSess = null;         // die Sitzung, deren Programme der Dock zeigt
let raPrev = [];           // Schluessel der letzten Eintraege: die Reihenfolge bleibt zwischen den Abfragen stehen
let raPins = {};           // Einstellung dock.pins (Server, je Benutzer): { Verbindung: [Programm, ...] }
const raOn = () => getAppearance().dock.remote !== false;
/** Schalter "Linux-Programme im Dock" (Einstellungen und Kontrollzentrum) */
function setDockRemote(on) { const a = getAppearance(); setAppearance({ ...a, dock: { ...a.dock, remote: !!on } }); }
/** Nur Desktop-Sitzungen (RDP) mit Agent; ohne Agent bleibt es bei der Taskleiste aus dem Bild (desktop-taskbar.js) */
const raUsable = (s) => !!(s && s.conn && s.conn.kind === 'desktop' && !s.conn.quick && s.W && s.W.available && s.setDockWatch && sessWins.has(s.id) && inSpace(sessWins.get(s.id)));
const raFocused = (s) => !!s && remoteActive() && Sessions.active === s;
/** Welche Sitzung: die mit dem Fokus; hat ein Fenster von JulOS (Home, Dateien ...) oder ein Terminal den Fokus, bleibt die letzte, abgeblendet. */
function syncRemoteApps() {
  if (!rapps) return;
  const a = remoteActive() ? Sessions.active : null;
  const next = !raOn() ? null : raUsable(a) ? a : raUsable(raSess) ? raSess : null;
  if (next !== raSess) {
    const old = raSess;
    if (old) { old.setDockWatch(false); if (!raOn()) old.setAgentMode('desktop'); }       // Schalter aus: die Leiste der VM kommt gleich zurueck, nicht erst nach 90 s
    raSess = next; raPrev = []; rapps.close();
    if (next) {
      next.setDockWatch(true);
      next.setAgentMode('apps');                  // die Leiste der VM blendet sich aus; ohne Anfragen kommt sie nach 90 s von selbst zurueck (Agent)
      next.loadApps().then(() => { if (raSess === next) renderRemoteApps(); });
    }
  }
  renderRemoteApps();
}
function renderRemoteApps() {
  const s = raSess;
  if (!rapps) return;
  if (!s) { rapps.update({ entries: [] }); applyBarLayout(barLayout(0, false)); return; }
  const entries = groupWindows(s.W.list, s.W.apps, raPins[s.conn.id] || [], raPrev);
  raPrev = entries.map((e) => e.key);
  rapps.update({ host: s.title || s.conn.name || '', entries, dim: !raFocused(s) });
  applyBarLayout(barLayout(entries.length, raFocused(s)));
}
/** Wer in der Mitte der Dock-Leiste gross steht (barLayout): die Programme der Sitzung mit dem Fokus, sonst die Apps von JulOS */
function applyBarLayout(l) {
  const dock = root && $('.dk-dock', root); if (!dock) return;
  dock.dataset.lead = l.lead;
  $('.dk-jo', dock).classList.toggle('compact', l.julos === 'compact');
  rapps.el.classList.toggle('compact', l.remote === 'compact');
}
/** Das Sitzungsfenster nach vorn (ein Klick im Dock gilt dem Fern-Desktop, also soll man ihn auch sehen) */
function raFront(s) { const w = sessWins.get(s.id); if (!w) return; if (w.minimized) restoreWin(w); else if (!raFocused(s)) focusWin(w); }
function setPins(list) {
  const s = raSess; if (!s) return;
  const next = { ...raPins };
  if (list.length) next[s.conn.id] = list; else delete next[s.conn.id];
  if (!validPins(next)) { notify(t('dock.raPinsFull')); return; }
  raPins = next; renderRemoteApps();
  ctx.api('/api/settings/dock.pins', Object.keys(next).length ? { method: 'PUT', body: { value: next } } : { method: 'DELETE' }).catch(() => notify(t('dock.raPinsFail')));
}
function loadPins() {
  ctx.api('/api/settings').then((d) => { const p = d && d.settings && d.settings['dock.pins']; raPins = validPins(p) ? p : {}; renderRemoteApps(); }, () => { /* ohne Server bleiben die Pins leer */ });
}
const RA_TEXT = {
  group: () => t('dock.raGroup'), entry: (v) => tp('dock.raEntry', v.n, { name: v.name }), entryPinned: (v) => t('dock.raEntryPinned', v),
  closeWindow: (v) => t('dock.raCloseWindow', v), pin: () => t('dock.raPin'), unpin: () => t('dock.raUnpin'), newWindow: () => t('dock.raNewWindow'),
  left: () => t('dock.raLeft'), right: () => t('dock.raRight'), untitled: () => t('dock.raUntitled'),
};
function buildRemoteApps() {
  const pins = () => (raSess && raPins[raSess.conn.id]) || [];
  return createRemoteApps({
    layer: root,
    text: (key, v = {}) => RA_TEXT[key] ? RA_TEXT[key](v) : '',
    glyph: (n) => ic(n),
    genericIcon: tile(appIconFor('launcher').g, 'grid'),
    actions: {
      launch: (e) => { const s = raSess; if (s && e.appId) { raFront(s); s.launchApp({ id: e.appId, name: e.name }); } },
      // nach vorn, ohne zu maximieren: der Dock holt nur das Fenster, die Groesse bleibt wie in der VM
      activate: (e, id) => { const s = raSess; if (s) { raFront(s); s.activateWindow(id, false); } },
      minimize: (e, id) => { const s = raSess; if (!s) return; if (!raFocused(s)) raFront(s); else s.windowAction(id, 'minimize'); },
      close: (e, id) => { if (raSess) raSess.windowAction(id, 'close'); },
      togglePin: (e) => {
        const list = pins();
        if (!list.includes(e.appId) && list.length >= PIN_LIMITS.ids) { notify(t('dock.raPinsFull')); return; }
        setPins(togglePin(list, e.appId));
      },
      move: (e, index) => setPins(movePin(pins(), e.appId, index)),
    },
  });
}

/* ---------- Dock: drei Modi (localStorage "pd.dockMode"): auto = erscheint am unteren Rand (Standard), always = immer sichtbar, toggle = per Knopf einklappbar ---------- */
const DOCK_MODES = [['auto', t('desktop.dockAuto')], ['always', t('desktop.dockAlways')], ['toggle', t('desktop.dockToggle')]];
const EDGE_PX = 6, EDGE_DWELL = 300, HIDE_DELAY = 700;
const PILL_STRIP = 10;     // Streifen am unteren Rand fuer die duennen Pillen (5 px und etwas Luft); maximierte und eingerastete Fenster enden darueber
let dockMode = 'auto', dockCollapsed = false, dockShown = false, edgeTimer = null, hideTimer = null;
/** Modus und Groesse des Docks stehen im Aussehen (Server, je Benutzer, docs/APPEARANCE.md). Die alte Wahl dieses Geraets (pd.dockMode) gilt einmal weiter und wandert dorthin. */
function migrateDockMode() {
  let old = null; try { old = JSON.parse(localStorage.getItem('pd.dockMode')); localStorage.removeItem('pd.dockMode'); } catch { /* egal */ }
  const a = getAppearance();
  if (DOCK_MODES.some((m) => m[0] === old) && old !== 'auto' && isDefaultArea(a, 'dock')) setAppearance({ ...a, dock: { ...a.dock, mode: old } });
}
/** Platz am unteren Rand, den Fenster freihalten (maximiert und beim Oeffnen): nur wenn der Dock dort steht */
/** Groesse des Docks: auf dem Tablet immer gross (Ziele ab 44 px), sonst die Wahl unter Darstellung */
const dockSize = () => (TOUCH ? 'l' : getAppearance().dock.size);
function dockReserve() { return (dockMode === 'always' || (dockMode === 'toggle' && !dockCollapsed) ? dockHeight(dockSize()) : dockMode === 'toggle' ? 30 : PILL_STRIP) + (taskbar ? taskbar.inset().bottom : 0); }
function applyDock() {
  const dock = $('.dk-dockrow', root), knob = $('.dk-knob', root); if (!dock) return;
  const away = dockMode === 'auto' ? !dockShown : dockMode === 'toggle' && dockCollapsed;
  dock.classList.toggle('away', away); root.classList.toggle('dk-folded', away);      // eingeklappt: nur die duennen Pillen
  knob.hidden = dockMode !== 'toggle'; knob.classList.toggle('closed', dockCollapsed);
  knob.setAttribute('aria-label', dockCollapsed ? t('desktop.dockExpand') : t('desktop.dockCollapse')); knob.setAttribute('aria-expanded', dockCollapsed ? 'false' : 'true');
  root.style.setProperty('--dk-reserve', dockReserve() + 'px');
  root.style.setProperty('--dk-dock-h', dockHeight(dockSize()) + 'px');        // Hoehe der Dock-Leiste (Groesse unter Darstellung, Tablet gross)
  const ti = taskbar ? taskbar.inset() : { top: 0, right: 0, bottom: 0, left: 0 };       // Platz, den die Taskleiste der VM belegt (desktop-taskbar.js)
  for (const [k, v] of [['t', ti.top], ['r', ti.right], ['b', ti.bottom], ['l', ti.left]]) root.style.setProperty('--dk-tb-' + k, v + 'px');
  root.dataset.dock = dockMode;
}
function setDockMode(m, quiet) {
  if (!DOCK_MODES.some((x) => x[0] === m)) return;
  const a = getAppearance(); setAppearance({ ...a, dock: { ...a.dock, mode: m } });      // onAppearance setzt es um
  if (!quiet && m === 'auto') notify(t('desktop.dockHint'), 4200);
}
/** Das Aussehen hat sich geaendert (Einstellung hier, auf einem anderen Geraet oder Zuruecksetzen): Dock, Symbole und die offenen Ansichten nachziehen. Farben, Groessen und Hintergrund wirken ueber CSS-Variablen schon. */
function onAppearance() {
  if (!root) return;
  const m = getAppearance().dock.mode;
  if (m !== dockMode) { dockMode = m; dockShown = m !== 'auto'; clearTimeout(edgeTimer); clearTimeout(hideTimer); edgeTimer = hideTimer = null; }
  applyDock(); renderDock(); syncRemoteApps();
  for (const w of sessWins.values()) {            // Fenstertitel der Sitzungen: das Symbol kann sich geaendert haben
    w.opts.icon = sessionIcon(w.session.conn);
    const old = w.el.querySelector('.dk-wt > .dk-ti'); if (old) old.outerHTML = w.opts.icon;
  }
  renderPills();
  const hw = wins.get('home'); if (hw) { const top = hw.main.scrollTop; renderHome(); hw.main.scrollTop = top; }
}
function showDock() { if (dockMode !== 'auto') return; clearTimeout(hideTimer); hideTimer = null; if (!dockShown) { dockShown = true; applyDock(); } }       // auch ein schon geplantes Ausblenden entfaellt (Tastaturfokus im Dock)
function hideDock() {
  hideTimer = null;
  if (dockMode !== 'auto' || !dockShown) return;
  if (launcher || (menuEl && !menuOwner)) { hideTimer = setTimeout(hideDock, HIDE_DELAY); return; }   // Menue oder Launcher vom Dock offen: dableiben
  dockShown = false; applyDock();
}
/** Hover am Rand: nur ein schmaler Streifen (6 px) unten und nur nach kurzer Verweilzeit; ohne gedrueckte Taste, damit Ziehen im Fernbild nichts ausloest.
 *  Kein eigenes Element ueber dem Fenster, das Fernfenster bekommt die Maus bis zum letzten Pixel. */
function wireDockHover() {
  document.addEventListener('pointermove', (e) => {
    if (dockMode !== 'auto' || !root || root.hidden || immWin) return;          // immersiv: kein Dock
    const edge = e.clientY >= innerHeight - EDGE_PX - taskbar.inset().bottom && !(e.target.closest && e.target.closest('.dk-tb'));      // mit Taskleiste unten: der schmale Streifen ueber ihr ist der Rand, nicht sie selbst
    const keep = edge || (e.target.closest && e.target.closest('.dk-dockrow, .dk-pills, .dk-menu, .dk-launch'));
    if (dockShown) {
      if (keep) { clearTimeout(hideTimer); hideTimer = null; } else if (!hideTimer) hideTimer = setTimeout(hideDock, HIDE_DELAY);
    } else if (edge && e.buttons === 0) { if (!edgeTimer) edgeTimer = setTimeout(() => { edgeTimer = null; showDock(); }, EDGE_DWELL); }
    else { clearTimeout(edgeTimer); edgeTimer = null; }
  }, true);
  document.documentElement.addEventListener('mouseleave', () => { clearTimeout(edgeTimer); edgeTimer = null; if (dockShown && !hideTimer) hideTimer = setTimeout(hideDock, HIDE_DELAY); });
}
/** Die Eintraege des Dock-Menues (Modus waehlen, einklappen); auch unter dem Menue einer Pille */
function dockItems() {
  const items = DOCK_MODES.map(([id, label]) => ({ label, icon: id === dockMode ? 'check' : 'blank', run: () => setDockMode(id) }));
  if (dockMode === 'toggle') items.push({ sep: true }, { label: dockCollapsed ? t('desktop.expand') : t('desktop.collapse'), icon: 'blank', run: toggleDockCollapsed });
  return items;
}
function dockMenu(anchor) { showMenu(anchor, [{ cap: t('desktop.dock') }, ...dockItems(), { sep: true }, ...spaceItems()], 'above'); }
function toggleDockCollapsed() { dockCollapsed = !dockCollapsed; ls.set('dockCollapsed', dockCollapsed); applyDock(); ws?.changed(); }
function buildKnob() {
  const k = btn('dk-knob', ic('chev'), t('desktop.dockCollapse')); k.hidden = true;
  k.addEventListener('click', toggleDockCollapsed);
  k.addEventListener('contextmenu', (e) => { e.preventDefault(); dockMenu(k); });
  return k;
}

/** Startet ein Programm: Fenster oeffnen oder nach vorn holen, Verbindung waehlen */
function runApp(id, anchor) {
  const a = appById(id);
  if (a && a.soon) return notify(t('desktop.comingLater', { name: a.name }));
  if (id === 'home') return openHome();
  if (id === 'settings') return openHome('einstellungen');
  if (id === 'monitor') return openHome('system');
  if (id === 'files') return openFiles();
  if (id === 'hosts') return openHome('hosts');
  if (a && a.mod) return modules[a.mod] ? openModule(id) : notify(t('desktop.moduleOff', { name: a.name }));
  if (id === 'desktop' || id === 'terminal' || id === 'vnc') return pickConnection(id, anchor);
  if (id === 'claude' || id === 'codex') return ctx.program(id, (list) => chooseProgram(id, list, anchor));
}

/** Mehrere Kacheln mit diesem Programm: Menue zur Auswahl (ein Tipp auf "Claude" oeffnet sonst direkt). */
function chooseProgram(id, list, anchor) {
  showMenu(anchor, [{ cap: t('desktop.connectKindTo', { kind: appById(id).name }) }, ...list.map((c) => ({ label: c.name, icon: appById(id).ic, hint: Sessions.find(c.id).length ? t('desktop.nOpen', { n: Sessions.find(c.id).length }) : c.host, run: () => ctx.connect(c) }))],
    anchor && anchor.classList.contains('dk-di') ? 'above' : 'below');
}

/** Verbindung fuer Desktop oder Terminal waehlen: eine = direkt, mehrere = Menue, keine = neue anlegen */
function pickConnection(kind, anchor) {
  const label = kind === 'desktop' ? t('desktop.desktop') : kind === 'vnc' ? t('desktop.vnc') : t('desktop.terminal');
  const list = ctx.state.connections.filter((c) => c.kind === kind);
  const running = [...sessWins.values()].filter((w) => w.session.kind === kind);
  if (running.length && list.length <= 1) { const w = running.find((x) => x.session === Sessions.active) || running[0]; w.minimized ? restoreWin(w) : focusWin(w); return; }
  if (!list.length) { notify(t('desktop.noConnKind', { kind: label })); return ctx.add(); }
  if (list.length === 1) return ctx.connect(list[0]);
  showMenu(anchor, [{ cap: t('desktop.connectKindTo', { kind: label }) }, ...list.map((c) => ({ label: c.name, icon: kind === 'terminal' ? 'terminal' : 'monitor', hint: Sessions.find(c.id).length ? t('desktop.nOpen', { n: Sessions.find(c.id).length }) : c.host, run: () => ctx.connect(c) })),
    ...(list.some((c) => Sessions.find(c.id).length) ? [{ sep: true }, { cap: t('desktop.anotherSessionTo') }, ...list.filter((c) => Sessions.find(c.id).length).map((c) => ({ label: c.name, icon: 'plus', run: () => ctx.connect(c, { extra: true }) }))] : [])],
    anchor.classList.contains('dk-di') ? 'above' : 'below');
}

/* =====================================================================
 *  Launcher: Programme als Raster, mit Eingabe eine Suche ueber alles, was die Seite schon kennt (search.js, docs/SHELL-UMBAU.md Punkt 5):
 *  offene Fenster (auch die der Fern-Sitzung im Fokus), Programme (auch die Linux-Programme), Verbindungen, Hosts, Dienste, Einstellungen.
 * ===================================================================== */
let launcher = null;
function closeLauncher() { launcher?.remove(); launcher = null; syncKeys(); }
/** Die Fern-Sitzung, deren Fenster und Programme die Suche zeigt: die des Docks, sonst die aktive Desktop-Sitzung mit Agent */
const searchSession = () => raSess || (raUsable(Sessions.active) ? Sessions.active : null);
const GROUP_LABEL = { windows: tk('search.windows'), programs: tk('search.programs'), connections: tk('search.connections'), hosts: tk('search.hosts'), services: tk('search.services'), settings: tk('search.settings') };
/** Alles, was die Suche kennt, als Eintraege fuer search.js; run(anchor) fuehrt den Treffer aus */
function searchItems() {
  const items = [], s = searchSession();
  for (const w of wins.values()) {
    if (w.dialog) continue;
    items.push({ group: 'windows', label: w.el.getAttribute('aria-label') || w.opts.title, sub: w.minimized ? t('desktop.minimized') : t('search.window'), html: w.opts.icon || '', run: () => (w.minimized ? restoreWin(w) : focusWin(w)) });
  }
  if (s) for (const x of s.W.list) items.push({ group: 'windows', label: x.title || x.app || '?', keys: [x.app, x.class].filter(Boolean), sub: s.title, img: matchApp(x, s.W.apps || [])?.icon,
    run: () => { raFront(s); s.activateWindow(x.id, false); } });         // nach vorn wie aus dem Dock: das Fenster ueber den Agenten, das Sitzungsfenster in JulOS
  for (const a of shownApps()) if (!a.mod) items.push({ group: 'programs', label: a.name, keys: [a.sub].filter(Boolean), sub: a.soon ? t('desktop.soonAvail') : a.sub || t('desktop.program'), g: a.g, ic: a.ic, soon: a.soon, run: (anchor) => runApp(a.id, anchor) });
  if (s && s.W.apps) for (const a of s.W.apps) items.push({ group: 'programs', label: a.name, keys: [a.id], sub: s.title, img: a.icon, run: () => { raFront(s); s.launchApp({ id: a.id, name: a.name }); } });
  for (const c of ctx.state.connections) items.push({ group: 'connections', label: c.name, keys: [c.host, subName(c)], sub: subName(c), g: appOf(c).g, ic: appOf(c).ic, run: () => ctx.connect(c) });
  for (const h of ctx.state.hosts) items.push({ group: 'hosts', label: h.name, keys: [h.hostname].filter(Boolean), sub: stateText(!!h.online), g: appById('hosts').g, ic: hostIconFor(h).key, run: () => openHost(h) });
  for (const a of shownApps()) if (a.mod) items.push({ group: 'services', label: a.name, keys: [a.sub].filter(Boolean), sub: a.sub || '', g: a.g, ic: a.ic, run: (anchor) => runApp(a.id, anchor) });
  for (const e of settingsEntries(GROUPS, 'desktop', { de: DE, en: EN }, t, (g) => rowsFor(g, 'desktop', rowOpts()))) items.push({ ...e, g: appById('settings').g, ic: 'sliders', run: () => openSetting(e.id) });
  return items;
}
/** Ein Element in seinem Rollbereich zeigen (mittig oder nur so weit wie noetig); scrollIntoView wuerde auch #desktop verschieben und die Leiste wegrollen */
function scrollInside(box, item, center) {
  const b = box.getBoundingClientRect(), r = item.getBoundingClientRect();
  if (center) box.scrollTop += r.top - b.top - (box.clientHeight - r.height) / 2;
  else if (r.top < b.top) box.scrollTop += r.top - b.top;
  else if (r.bottom > b.bottom) box.scrollTop += r.bottom - b.bottom;
}
/** Einstellungen an einer Zeile oeffnen und sie 2 s hervorheben (die Ansicht zeichnet sich nach /api/about neu: markRow setzt es dann wieder) */
let rowHl = null;          // { id, until }
function openSetting(id) {
  rowHl = { id, until: Date.now() + 2000 };
  openHome('einstellungen');
  const w = wins.get('home'), row = w && w.main.querySelector(`[data-row="${id}"]`);
  if (row) scrollInside(w.main, row, true);
  markRow();
}
function markRow() {
  const w = wins.get('home'), left = rowHl ? rowHl.until - Date.now() : 0;
  if (!w || left <= 0) { rowHl = null; return; }
  const row = w.main.querySelector(`[data-row="${rowHl.id}"]`); if (!row) return;
  row.classList.add('dk-hl'); setTimeout(() => row.classList.remove('dk-hl'), left);
}
/** Symbol eines Treffers: Kachel, Symbol des Fensters oder das Bild des Agenten (nur nach der Pruefung in iconSrc) */
function hitIcon(h) {
  const src = h.img ? iconSrc(h.img) : null;
  if (src) { const img = el('img', 'dk-ti dk-timg'); img.alt = ''; img.src = src; return img; }
  return el('span', 'dk-hic', h.html || tile(h.g || appIconFor('launcher').g, h.ic || 'grid'));
}
function openLauncher() {
  closeMenu(); closeLauncher();
  const L = el('div', 'dk-launch'); L.setAttribute('role', 'dialog'); L.setAttribute('aria-label', t('desktop.launcherTitle'));
  L.innerHTML = `<h2>${LOGO}<span>${t('desktop.launcherTitle')}</span></h2>
    <label class="dk-q">${ic('search')}<input type="text" placeholder="${t('desktop.searchPlaceholder')}" aria-label="${t('desktop.searchPlaceholder')}" autocomplete="off" spellcheck="false"></label>
    <div class="dk-res"></div>
    <div class="dk-foot"><button type="button" class="dk-b" data-f="signout" aria-label="${t('desktop.signOut')}" title="${t('desktop.signOut')}">${ic('power')}</button><button type="button" class="dk-b" data-f="devices" aria-label="${t('desktop.devices')}" title="${t('desktop.devices')}">${ic('user')}</button></div>`;
  root.appendChild(L); launcher = L; syncKeys();
  const input = $('input', L), res = $('.dk-res', L);
  let sel = 0, hits = [];
  const s = searchSession();
  if (s && !s.W.apps) s.loadApps().then(() => { if (launcher === L && input.value.trim()) render(); });      // die Linux-Programme kommen nach (einmal je Sitzung)
  const render = () => {
    const q = input.value.trim();
    res.replaceChildren();
    if (!q) {
      const g = el('div', 'dk-grid'); hits = [];
      for (const a of shownApps()) {
        const b = btn('dk-app', tile(a.g, a.ic) + '<span class="dk-n"></span>' + (a.soon ? `<span class="dk-tag">${t('desktop.soon')}</span>` : '')); b.querySelector('.dk-n').textContent = a.name;
        if (a.soon) { b.setAttribute('aria-disabled', 'true'); b.title = t('desktop.soonTitle'); }
        b.addEventListener('click', () => { closeLauncher(); runApp(a.id, b); });
        g.appendChild(b);
      }
      res.appendChild(g); return;
    }
    const groups = search(q, searchItems());
    // Sieht die Eingabe nach einer Adresse aus: Quick Connect ohne Speichern anbieten (zuletzt, nach den Gruppen)
    const quick = looksLikeAddress(q) ? [{ label: t('desktop.quickConnectTo', { address: q }), sub: t('desktop.withoutSaving'), g: appById('desktop').g, ic: 'plus', run: () => ctx.quick(q) }] : [];
    hits = [...flatten(groups), ...quick];
    sel = moveSelection(sel, 0, hits.length);
    if (!hits.length) { res.appendChild(el('div', 'dk-none')).textContent = t('desktop.nothingFound'); return; }
    const l = el('div', 'dk-sl'); l.setAttribute('role', 'listbox'); l.setAttribute('aria-label', t('search.results'));
    let i = 0;
    const row = (h) => {
      const n = i++;
      const b = btn(n === sel ? 'sel' : '', '<span class="dk-sn"></span><i></i>'); b.setAttribute('role', 'option'); b.setAttribute('aria-selected', String(n === sel));
      b.prepend(hitIcon(h)); b.querySelector('.dk-sn').textContent = h.label; b.querySelector('i').textContent = h.sub || '';
      if (h.soon) b.style.opacity = '.55';
      b.addEventListener('click', () => { closeLauncher(); h.run(b); });
      l.appendChild(b);
    };
    for (const g of groups) { l.appendChild(el('div', 'dk-sgh')).textContent = t(GROUP_LABEL[g.group]); g.hits.forEach(row); }
    if (quick.length) quick.forEach(row);
    res.appendChild(l);
    const cur = l.querySelector('.sel'); if (cur) scrollInside(l, cur, false);
  };
  input.addEventListener('input', () => { sel = 0; render(); });
  input.addEventListener('keydown', (e) => {
    if (e.key === 'ArrowDown' || e.key === 'ArrowUp') { e.preventDefault(); sel = moveSelection(sel, e.key === 'ArrowDown' ? 1 : -1, hits.length); render(); }
    else if (e.key === 'Enter' && hits[sel]) { e.preventDefault(); const h = hits[sel]; closeLauncher(); h.run($('.dk-dock', root)); }
  });
  L.addEventListener('click', (e) => {
    const f = e.target.closest('[data-f]')?.dataset.f;
    if (f === 'signout') { closeLauncher(); ctx.signOut(); } else if (f === 'devices') { closeLauncher(); ctx.devices(); }
  });
  render(); input.focus();
}

/* =====================================================================
 *  Home-Fenster
 * ===================================================================== */
const NAV = [
  { id: 'start', name: t('desktop.start'), ic: 'home' }, { id: 'apps', name: t('desktop.apps'), ic: 'grid' }, { id: 'dienste', name: t('desktop.services'), ic: 'monitor' }, { id: 'hosts', name: t('desktop.hosts'), ic: 'server' },
  { id: 'dateien', name: t('desktop.files'), ic: 'folder' }, { id: 'system', name: t('desktop.system'), ic: 'activity' }, { id: 'einstellungen', name: t('desktop.settings'), ic: 'sliders' },
];
const nav = { view: 'start', back: [], fwd: [], hostId: null, panel: null };
const greeting = () => { const h = new Date().getHours(); return h < 5 ? t('desktop.greetNight') : h < 11 ? t('desktop.greetMorning') : h < 17 ? t('desktop.greetDay') : h < 22 ? t('desktop.greetEvening') : t('desktop.greetNight'); };

/** Groesse des Start-Fensters aus der Anzeige: gut vier Fuenftel in der Breite und Hoehe, mindestens 960 x 640 und hoechstens 1280 x 860 (eine gemerkte Groesse gilt weiter) */
const homeSize = () => { const v = viewport(); return [Math.max(960, Math.min(1280, Math.round(v.w * 0.82))), Math.max(640, Math.min(860, Math.round(v.h * 0.82)))]; };

function openHome(view) {
  let w = wins.get('home');
  if (!w) {
    const head = el('div', 'dk-wx');
    head.style.flex = '1';
    const back = btn('dk-nv', ic('left'), t('common.back')), fwd = btn('dk-nv', ic('right'), t('desktop.forward'));
    back.dataset.nv = 'back'; fwd.dataset.nv = 'fwd';
    const find = btn('dk-find', ic('search') + `<span>${t('desktop.searchPlaceholder')}</span>`, t('common.search')); find.dataset.launcher = '1';
    find.addEventListener('click', () => openLauncher());
    head.append(back, fwd, find);
    const goBack = () => { if (nav.back.length) { nav.fwd.push(nav.view); nav.view = nav.back.pop(); renderHome(); } };
    const goFwd = () => { if (nav.fwd.length) { nav.back.push(nav.view); nav.view = nav.fwd.pop(); renderHome(); } };
    back.addEventListener('click', goBack); fwd.addEventListener('click', goFwd);
    w = createWindow({ id: 'home', title: t('desktop.start'), icon: `<span class="dk-ti" style="--g1:#7b78ee;--g2:#5160e6;width:22px;height:22px;border-radius:7px">${ic('home')}</span>`,
      rect: defaultRect('home', ...homeSize(), -30, 0), minW: 640, minH: 420, head, onNavigate: (dir) => (dir < 0 ? goBack() : goFwd()), onClose: () => { stopOverview(); ctx.hostPage.unmount(); nav.view = 'start'; nav.back = []; nav.fwd = []; } });
    w.head.querySelector('.dk-wt').style.minWidth = '60px';
    w.body.innerHTML = `<div class="dk-home"><nav class="dk-side" aria-label="${t('desktop.areas')}"></nav><div class="dk-main"></div></div>`;
    w.side = $('.dk-side', w.body); w.main = $('.dk-main', w.body);
    w.side.addEventListener('click', (e) => {
      const b = e.target.closest('[data-nav]'); if (!b) return;
      if (b.getAttribute('aria-disabled') === 'true') return notify(t('desktop.comingLater', { name: b.dataset.name }));
      if (b.dataset.nav === 'dateien') return openFiles();
      goto(b.dataset.nav);
    });
    w.main.addEventListener('click', onMainClick);
    w.main.addEventListener('change', onMainChange);
    if (view) nav.view = view;
    renderHome();
  } else {
    if (w.minimized) restoreWin(w); else focusWin(w);
    if (view && view !== nav.view) goto(view);
  }
  return w;
}
function goto(view) { if (view === nav.view) return; nav.back.push(nav.view); nav.fwd = []; nav.view = view; renderHome(); }

function renderHome() {
  const w = wins.get('home'); if (!w) return;
  ws?.changed();            // die Ansicht (Start, Hosts, Einstellungen ...) gehoert zum gemerkten Fenster
  w.side.replaceChildren();
  NAV.forEach((n, i) => {
    if (n.id === 'dateien') w.side.appendChild(document.createElement('hr'));
    const b = btn('dk-nav' + (n.id === (nav.view === 'host' ? 'hosts' : nav.view) ? ' sel' : ''), ic(n.ic) + '<span></span>' + (n.soon ? `<span class="dk-tag">${t('desktop.soon')}</span>` : '')); b.querySelector('span').textContent = n.name;
    b.dataset.nav = n.id; b.dataset.name = n.name; if (n.soon) b.setAttribute('aria-disabled', 'true');
    w.side.appendChild(b);
  });
  const hist = w.head.querySelectorAll('.dk-nv');
  hist[0].disabled = !nav.back.length; hist[1].disabled = !nav.fwd.length;
  const m = w.main; m.scrollTop = 0;
  stopOverview();
  if (nav.view !== 'host') ctx.hostPage.unmount();
  ({ start: renderStart, apps: renderAppsView, dienste: renderServices, hosts: renderHosts, host: renderHostPage, system: renderSystem, einstellungen: renderSettings }[nav.view] || renderStart)(m);
  tickClock();
}

const connTile = (c) => {
  const n = Sessions.find(c.id).length, open = n > 0;
  const a = appOf(c);
  return `<button type="button" class="dk-b dk-tile" data-conn="${ctx.esc(c.id)}">${tile(a.g, a.ic)}<span class="dk-tt"><b><span class="dk-sd ${dotClass(connectionState(ctx.state.hosts, c))}" title="${stateText(connectionState(ctx.state.hosts, c))}"></span>${ctx.esc(c.name)}</b><i class="${open ? 'on' : ''}">${open ? (n > 1 ? t('desktop.sessionsNOpen', { n }) : t('desktop.sessionOpen')) : subName(c) + ' · ' + ctx.esc(c.host)}</i></span></button>`;
};
function renderStart(m) {
  const conns = [...ctx.state.connections.filter((c) => c.favorite), ...ctx.state.connections.filter((c) => !c.favorite)];     // Favoriten (vom Server) zuerst
  const recent = recentList(ctx.state.connections, 4);
  m.innerHTML = `
    <section class="dk-hero"><div class="dk-wp">${scene(false)}</div>
      <div class="dk-hi"><h2>${greeting()}</h2><p>${t('desktop.tagline')}</p></div>
      <div class="dk-hd"><span class="dk-hero-date"></span><b class="dk-hero-time"></b></div></section>
    <h3>${t('desktop.yourServices')} <button type="button" class="dk-b dk-more" data-go="dienste">${t('desktop.allServices')}</button></h3>
    <div class="dk-tiles">${conns.map(connTile).join('')}<button type="button" class="dk-b dk-tile add" data-act="add"><span class="dk-ti" style="--g1:#7b78ee;--g2:#5160e6;box-shadow:none">${ic('plus')}</span><span class="dk-tt"><b>${t('desktop.tileConnection')}</b><i>${t('desktop.tileAdd')}</i></span></button></div>
    ${recent.length ? `<h3>${t('desktop.recent')}</h3><div class="dk-tiles">${recent.map(connTile).join('')}</div>` : ''}
    <h3>${t('desktop.quickActions')}</h3>
    <div class="dk-qa">
      <button type="button" class="dk-b" data-act="add">${ic('plus')}<span>${t('desktop.newConnection')}</span></button>
      <button type="button" class="dk-b" data-act="quick">${ic('monitor')}<span>${t('desktop.quickConnect')}</span></button>
      <button type="button" class="dk-b" data-act="desktop">${ic('monitor')}<span>${t('desktop.connectDesktop')}</span></button>
      <button type="button" class="dk-b" data-act="terminal">${ic('terminal')}<span>${t('desktop.openTerminal')}</span></button>
      <button type="button" class="dk-b" data-act="claude">${ic('spark')}<span>${t('prog.claude')}</span></button>
      <button type="button" class="dk-b" data-act="codex">${ic('code')}<span>${t('prog.codex')}</span></button>
      <button type="button" class="dk-b" data-act="devices">${ic('shield')}<span>${t('desktop.devicesShort')}</span></button>
      <button type="button" class="dk-b" data-act="settings">${ic('sliders')}<span>${t('desktop.settings')}</span></button>
    </div>
    <h3 class="dk-heimh" hidden>${t('heimnetz.title')}</h3><div class="dk-heim"></div>
    <h3>${t('desktop.systemOverview')} <button type="button" class="dk-b dk-more" data-go="system">${t('desktop.openMonitor')}</button></h3>
    ${overviewCards()}`;
  watchOverview(m);
  mountHeim(m);
}

/** Karte "Heimnetz" (heimnetz.js): nur, wenn der Server mindestens ein Modul eingeschaltet hat */
let heimCtl = null;
function mountHeim(m) {
  const box = $('.dk-heim', m); if (!box) return;
  heimCtl?.destroy(); heimCtl = null;
  if (!(modules.caddy || modules.ddns || modules.services)) return;
  $('.dk-heimh', m).hidden = false;
  import('./heimnetz.js').then((h) => {
    if (!box.isConnected) return;
    heimCtl = h.mountHeimnetz(box, { api: ctx.api, mods: modules, esc: ctx.esc, open: (k) => runApp({ services: 'widgets', caddy: 'caddy', ddns: 'ddns' }[k]) });
  });
}

/* ---------- System-Uebersicht: echte Messwerte des Rechners, auf dem der Server laeuft (GET /api/system/overview) ---------- */
const GIB = 1024 ** 3;
const num = (n, d = 1) => fmtNumber(n, d);
const gib = (b) => num(b / GIB, b / GIB >= 100 ? 0 : 1);
const rate = (b) => (b >= 1e6 ? num(b / 1e6) + ' MB/s' : b >= 1e3 ? num(b / 1e3, 0) + ' kB/s' : num(b, 0) + ' B/s');
const NET_TIP = t('desktop.netTip');
const pct = (a, b) => (b > 0 ? Math.round((100 * a) / b) : 0);
function overviewCards() {
  const card = (key, icon, name, tip) => `<div class="dk-sysc" data-ov="${key}"${tip ? ` title="${tip}"` : ''}><b>${ic(icon)}${name}</b><div class="dk-sv">…</div><div class="dk-bar0"><i></i></div></div>`;
  return `<div class="dk-sys">${card('cpu', 'cpu', 'CPU')}${card('ram', 'ram', 'RAM')}${card('disk', 'disk', t('desktop.disk'))}${card('net', 'network', t('desktop.networkJulos'), NET_TIP)}</div>`;
}
/** Setzt die Werte in die Karten (CPU, RAM, Festplatte, Netzwerk) und, falls vorhanden, in die Zeile mit Einzelheiten */
function fillOverview(root0, o) {
  const set = (key, text, p) => {
    const c = $(`[data-ov="${key}"]`, root0); if (!c) return;
    $('.dk-sv', c).textContent = text;
    const bar = $('.dk-bar0 i', c); if (bar) { bar.style.width = (p === null ? 0 : p) + '%'; bar.parentElement.classList.toggle('off', p === null); bar.parentElement.classList.toggle('hot', p !== null && p >= 90); }
    c.classList.toggle('off', text === '–');
  };
  if (!o) { for (const k of ['cpu', 'ram', 'disk', 'net']) set(k, '–', null); return; }
  set('cpu', o.cpuPercent == null ? t('desktop.measuring') : t('desktop.percent', { n: Math.round(o.cpuPercent) }), o.cpuPercent == null ? null : o.cpuPercent);
  set('ram', o.memoryTotal == null ? '–' : t('desktop.usage', { used: gib(o.memoryUsed), total: gib(o.memoryTotal), pct: pct(o.memoryUsed, o.memoryTotal) }), o.memoryTotal == null ? null : pct(o.memoryUsed, o.memoryTotal));
  set('disk', o.diskTotal == null ? '–' : t('desktop.usage', { used: gib(o.diskUsed), total: gib(o.diskTotal), pct: pct(o.diskUsed, o.diskTotal) }), o.diskTotal == null ? null : pct(o.diskUsed, o.diskTotal));
  set('net', o.rxBytesPerSecond == null ? t('desktop.measuring') : `↓ ${rate(o.rxBytesPerSecond)}  ↑ ${rate(o.txBytesPerSecond)}`, null);
  const d = $('[data-ov-details]', root0);
  if (d) d.textContent = o.sampledAt ? (o.cores ? t('desktop.lastMeasuredCores', { time: fmtTime(o.sampledAt, {}), cores: o.cores }) : t('desktop.lastMeasured', { time: fmtTime(o.sampledAt, {}) })) : '';
}
let ovTimer = null;
function stopOverview() { clearInterval(ovTimer); ovTimer = null; }
/** Holt alle 3 s neue Werte, solange die Ansicht offen ist (nicht bei minimiertem Fenster oder versteckter Seite) */
function watchOverview(m) {
  const tick = async () => {
    const w = wins.get('home');
    if (!w || w.minimized || document.hidden || !m.isConnected) return;
    try { fillOverview(m, await ctx.api('/api/system/overview')); }
    catch (e) { if (m.isConnected) fillOverview(m, null); if (e && e.status === 401) stopOverview(); }
  };
  tick(); ovTimer = setInterval(tick, 3000);
}
function renderSystem(m) {
  m.innerHTML = `<h3 style="margin-top:14px">${t('desktop.system')}</h3>
    ${overviewCards()}
    <p class="dk-lead" data-ov-details></p>
    <div class="dk-card" style="margin-top:14px"><h4>${t('desktop.measuredTitle')}</h4>
      <p><b>${t('desktop.measCpuRamLabel')}</b> ${t('desktop.measCpuRam')}</p>
      <p><b>${t('desktop.measDiskLabel')}</b> ${t('desktop.measDisk')}</p>
      <p style="margin-bottom:2px"><b>${t('desktop.measNetLabel')}</b> ${t('desktop.measNet', { code: '<code>network_mode: host</code>' })}</p></div>`;
  watchOverview(m);
}
const hostFilter = { id: '' };      // leer = alle Hosts (Auswahl in der Dienste-Ansicht, nur solange das Fenster lebt)
const serviceRow = (c) => {
  const a = appOf(c), n = Sessions.find(c.id).length, open = n > 0, st = connectionState(ctx.state.hosts, c);
  return `<div class="dk-row">${tile(a.g, a.ic)}<span class="dk-tt"><b><span class="dk-sd ${dotClass(st)}" title="${stateText(st)}"></span>${ctx.esc(c.name)}${open ? ` <span class="dk-tag">${n > 1 ? t('desktop.sessionsN', { n }) : t('desktop.sessionOpen')}</span>` : ''}</b><i>${isProg(c) ? appOf(c).name + ' (SSH)' : c.kind === 'terminal' ? t('desktop.terminalSsh') : c.kind === 'vnc' ? t('desktop.desktopVnc') : t('desktop.desktopRdp')} · ${ctx.esc(loginUser(c) ? loginUser(c) + '@' : '')}${ctx.esc(c.host)}:${c.port}${folderName(ctx.state.folders || [], c) ? ' · ' + ctx.esc(folderName(ctx.state.folders, c)) : ''}${loginSaved(c) ? ' · ' + t('desktop.passwordSaved') : ''}</i></span>
    <button type="button" class="dk-b dk-btn sq dk-star${c.favorite ? ' on' : ''}" data-fav="${ctx.esc(c.id)}" aria-pressed="${!!c.favorite}" aria-label="${c.favorite ? t('desktop.unfavorite') : t('desktop.pinFavorite')}" title="${c.favorite ? t('desktop.favoriteEverywhere') : t('desktop.pinFavorite')}">${ic('star')}</button>
    <button type="button" class="dk-b dk-btn pri" data-conn="${ctx.esc(c.id)}">${ic('play')}${open ? t('desktop.open') : t('desktop.connect')}</button>
    ${open ? `<button type="button" class="dk-b dk-btn sq" data-extra="${ctx.esc(c.id)}" aria-label="${t('desktop.anotherSession')}" title="${t('desktop.anotherSessionTarget')}">${ic('plus')}</button>` : ''}
    <button type="button" class="dk-b dk-btn sq" data-edit="${ctx.esc(c.id)}" aria-label="${t('common.edit')}" title="${t('common.edit')}">${ic('edit')}</button></div>`;
};
const folderFilter = { id: 'all', by: '' };   // all | fav | recent | none | Ordner-Kennung; by: 'host' | 'folder' (leer = Ordner, wenn es welche gibt)
function renderServices(m) {
  const hosts = ctx.state.hosts, conns = ctx.state.connections, folders = ctx.state.folders || [];
  if (hostFilter.id && !hosts.some((h) => h.id === hostFilter.id)) hostFilter.id = '';
  if (!['all', 'fav', 'recent', 'none'].includes(folderFilter.id) && !folders.some((f) => f.id === folderFilter.id)) folderFilter.id = 'all';
  const shown = filterByFolder(conns, folderFilter.id, folders).filter((c) => !hostFilter.id || c.hostId === hostFilter.id);
  const byFolder = folders.length > 0 && folderFilter.id === 'all' && folderFilter.by === 'folder';       // Standard: ein Abschnitt je Host; nach Ordnern nur auf Wunsch
  // Die Auswahl des Hosts gibt es erst, wenn es mehr als einen gibt; die Gruppenkoepfe zeigen den Zustand des Hosts
  const chips = hosts.length > 1 ? `<div class="dk-chips" role="group" aria-label="${t('desktop.chooseHost')}">${[{ id: '', name: t('desktop.allHosts') }, ...hosts].map((h) => `<button type="button" class="dk-b dk-chip${h.id === hostFilter.id ? ' sel' : ''}" data-hostfilter="${ctx.esc(h.id)}" aria-pressed="${h.id === hostFilter.id}">${h.id ? `<span class="dk-sd ${dotClass(h.online)}"></span>` : ''}${ctx.esc(h.name)}</button>`).join('')}</div>` : '';
  // Ordner, Favoriten, zuletzt benutzt: die Auswahl gibt es, sobald es einen Ordner, einen Favoriten oder eine Benutzung gibt
  const fchip = (id, label, svg) => `<button type="button" class="dk-b dk-chip${folderFilter.id === id ? ' sel' : ''}" data-folderfilter="${ctx.esc(id)}" aria-pressed="${folderFilter.id === id}">${svg ? `<span class="dk-fi2">${svg}</span>` : ''}${ctx.esc(label)}</button>`;
  const fchips = folders.length || conns.some((c) => c.favorite || c.lastUsedAt)
    ? `<div class="dk-chips" role="group" aria-label="${t('desktop.folder')}">${fchip('all', t('desktop.all'), '')}${fchip('fav', t('desktop.favorites'), folderIconSvg('star'))}${fchip('recent', t('desktop.recent'), '')}${folders.map((f) => fchip(f.id, f.name, folderIconSvg(f.icon))).join('')}${folders.length ? fchip('none', t('desktop.noFolder'), '') : ''}`
      + `${folders.length && folderFilter.id === 'all' ? `<button type="button" class="dk-b dk-chip" data-groupby="${byFolder ? 'host' : 'folder'}" title="${t('desktop.switchGrouping')}">${byFolder ? t('desktop.groupedByFolder') : t('desktop.groupedByHost')}</button>` : ''}</div>` : '';
  const folderHead = (g) => `<h4 class="dk-gh">${g.folder ? `<span class="dk-fi2">${folderIconSvg(g.folder.icon)}</span>` : ''}${ctx.esc(g.folder ? g.folder.name : t('desktop.noFolder'))}</h4>`;
  // Ein Abschnitt je Host: Kopf mit Zustand (online, Agent), darunter die Verbindungen und, getrennt, die Programme (Claude Code, Codex); ein Klick auf den Kopf klappt zu (pro Geraet gemerkt)
  const closed = readClosed(localStorage);
  const hostBlock = (g) => {
    const open = !closed.includes(g.key), n = g.plain.length + g.programs.length;
    const head = `<h4 class="dk-gh"><button type="button" class="dk-b dk-gh-t" data-hostclose="${ctx.esc(g.key)}" aria-expanded="${open}" aria-label="${ctx.esc((g.host ? g.host.name : t('desktop.noHost')) + ' – ' + t(open ? 'desktop.collapse' : 'desktop.expand'))}">${ic(open ? 'chev' : 'right')}${g.host ? glyph(hostIconFor(g.host).key, 'dk-i dk-hg') : ''}${g.host ? `<span class="dk-sd ${dotClass(g.host.online)}"></span>` : ''}<b>${ctx.esc(g.host ? g.host.name : t('desktop.noHost'))}</b><span class="dk-sub">${g.host ? ctx.esc(hostStatusText(g.host)) : ''}</span><span class="dk-count">${n}</span></button></h4>`;
    if (!open) return `<section class="dk-hsec closed">${head}</section>`;
    const list = (arr) => `<div class="dk-list">${arr.map(serviceRow).join('')}</div>`;
    const body = !n ? `<p class="dk-lead">${t('desktop.noConnectionsOnHost')}</p>`
      : `${g.plain.length ? (g.programs.length ? `<h5 class="dk-ph">${t('desktop.services')}</h5>` : '') + list(g.plain) : ''}${g.programs.length ? `<h5 class="dk-ph">${t('desktop.programs')}</h5>` + list(g.programs) : ''}`;
    return `<section class="dk-hsec">${head}${body}</section>`;
  };
  const filtered = folderFilter.id !== 'all' || !!hostFilter.id;
  const sections = hostSections(hosts, shown, { hideEmpty: filtered }).filter((g) => !hostFilter.id || (g.host && g.host.id === hostFilter.id));
  m.innerHTML = `<h3 style="margin-top:14px">${t('desktop.services')} <button type="button" class="dk-b dk-btn" style="margin-left:auto" data-act="folders">${ic('folder')}${t('desktop.folder')}</button><button type="button" class="dk-b dk-btn pri" data-act="add">${ic('plus')}${t('desktop.addConnection')}</button></h3>
    ${fchips}${chips}
    ${conns.length ? '' : `<p class="dk-lead">${t('desktop.noConnections')}</p>`}
    ${byFolder
    ? groupByFolder(folders, shown).map((g) => `${folderHead(g)}<div class="dk-list">${g.connections.map(serviceRow).join('') || `<p class="dk-lead">${t('desktop.noConnectionsOnHost')}</p>`}</div>`).join('')
    : sections.map(hostBlock).join('')}`;
}

/** Hosts: Rechner und Server als Karten (Zustand, Art des Agenten, Kennzahlen, Hinweise, Verbindungen); hier wird auch der Agent je Host eingerichtet. Karte: hostview.js */
function renderHosts(m) {
  const hosts = ctx.state.hosts;
  ctx.info.ensure(hosts);                // nur diese Ansicht fragt nach Systemwerten und Updates (hoechstens alle 55 s), sonst niemand
  const connection = (id) => ctx.state.connections.find((x) => x.id === id);
  m.innerHTML = `<h3 style="margin-top:14px">${t('desktop.hosts')} <button type="button" class="dk-b dk-btn pri" style="margin-left:auto" data-act="addhost">${ic('plus')}${t('desktop.addHost')}</button></h3>
    ${hosts.length ? '' : `<p class="dk-lead">${t('desktop.noHosts')}</p>`}
    <div class="hu-grid">${hosts.map((h) => hostCardHtml(h, ctx.info.get(h.id), { esc: ctx.esc, connection })).join('')}</div>`;
}
/** Die Seite eines Hosts (hostpage.js) in der Ansicht des Start-Fensters; der Pfeil bringt zur Liste zurueck */
function renderHostPage(m) {
  const h = ctx.state.hosts.find((x) => x.id === nav.hostId);
  if (!h) { nav.view = 'hosts'; renderHost_list(m); return; }
  ctx.hostPage.mount(m, h, nav.panel, { onBack: () => { const w = wins.get('home'); const b = w && w.head.querySelector('[data-nv=back]'); if (b && !b.disabled) b.click(); else goto('hosts'); } });
}
const renderHost_list = (m) => renderHosts(m);
/** Oeffnet die Seite eines Hosts (optional gleich in einem Abschnitt) im Start-Fenster */
export function openHost(host, panel) {
  nav.hostId = host.id; nav.panel = panel || null;
  const same = nav.view === 'host' && wins.get('home');
  openHome('host');
  if (same) renderHome();
}
function renderAppsView(m) {
  m.innerHTML = `<h3 style="margin-top:14px">${t('desktop.apps')}</h3><div class="dk-grid">${shownApps().map((a) => `<button type="button" class="dk-b dk-app" data-app="${a.id}"${a.soon ? ` aria-disabled="true" title="${t('desktop.soonTitle')}"` : ''}>${tile(a.g, a.ic)}<span class="dk-n">${a.name}</span>${a.soon ? `<span class="dk-tag">${t('desktop.soon')}</span>` : ''}</button>`).join('')}</div>
    <p class="dk-lead">${t('desktop.appsGrayed')}</p>`;
}
/* Einstellungen: dieselben Gruppen wie am Handy (settings.js); die Angaben des Servers (Version, Backup) kommen von /api/about */
let aboutCache = null, aboutAt = 0;
const dkChoice = (attr, opts, cur, label) => `<span class="dk-btns" role="group" aria-label="${ctx.esc(label)}">${opts.map(([id, l]) => `<button type="button" class="dk-b dk-btn${id === cur ? ' pri' : ''}" data-${attr}="${id}" aria-pressed="${id === cur}">${l}</button>`).join('')}</span>`;
/** "Zuruecksetzen" je Bereich: nur sichtbar, wenn etwas vom Standard abweicht */
const dkReset = (area, isDefault) => (isDefault ? '' : `<button type="button" class="dk-b dk-reset" data-reset-area="${area}">${t('set.reset')}</button>`);
/** Akzentfarbe: feste Farben und eine eigene; die Oberflaeche rechnet daraus Farben mit gesicherter Lesbarkeit (appearance.js) */
const dkAccent = (ap, label) => `<span class="dk-btns" role="group" aria-label="${ctx.esc(label)}">${ACCENTS.map(([id, hex]) => `<button type="button" class="dk-b dk-sw" data-pick-accent="${hex}" aria-pressed="${ap.accent === hex}" aria-label="${ctx.esc(t(ACCENT_LABEL[id]))}" title="${ctx.esc(t(ACCENT_LABEL[id]))}" style="background:${hex}">${ap.accent === hex ? ic('check') : ''}</button>`).join('')}`
  + `<label class="dk-sw dk-sw-own${ap.accent && !ACCENTS.some((a) => a[1] === ap.accent) ? ' on' : ''}" title="${ctx.esc(t('set.accentOwn'))}"><input type="color" value="${ap.accent || ACCENTS[0][1]}" data-pick-accent-own aria-label="${ctx.esc(t('set.accentOwn'))}"></label></span>`;
/** Hintergruende als kleine Vorschauen mit Namen */
const dkBackgrounds = (ap, label) => `<span class="dk-btns" role="group" aria-label="${ctx.esc(label)}">${WALLPAPERS.map((w) => `<button type="button" class="dk-b dk-btn${w.id === ap.bg ? ' pri' : ''}" data-pick-bg="${w.id}" aria-pressed="${w.id === ap.bg}"><span class="dk-bgchip" style="background:${w.light ? wallpaperCss(w.id, document.documentElement.dataset.scheme === 'dark') : 'var(--dk-hero-bg)'}"></span>${t(w.label)}</button>`).join('')}</span>`;
const dkDef = (area) => isDefaultArea(getAppearance(), area);
/** Welche Zeilen die Einstellungen hier zeigen: die Touch-Zeile auf dem Tablet, die Wahl "Tablet" nur auf einem Geraet, das eines sein kann */
const rowOpts = () => ({ touch: TOUCH, tablet: !!(ctx && ctx.tablet && ctx.tablet.capable) });
/** Wahl "Tablet": gilt erst nach dem Neuladen (nie mitten in einer Sitzung) */
function pickTablet(v) { ctx.tablet.set(v); notify(t('set.tabletReload'), 6000); renderHome_ifOpen(); }
function dkSettingRow(r, ab) {
  const label = t(r.label); let help = t(r.help), ctl = '', reset = '';
  const ap = getAppearance();
  switch (r.id) {
    case 'user': ctl = `<b>${ctx.esc(ctx.state.user || '')}</b>`; break;
    case 'scheme': ctl = dkChoice('scheme', SCHEMES, getScheme(), label); reset = dkReset('scheme', getScheme() === 'auto'); break;
    case 'lang': ctl = dkChoice('lang', LANG_CHOICES.map(([id, l]) => [id, id === 'system' ? t('lang.system') : l]), getPref(), label); break;
    case 'dock': ctl = dkChoice('dockmode', DOCK_MODES, dockMode, label); reset = dkReset('dock', dkDef('dock')); break;
    case 'dockSize': if (TOUCH) { help = t('set.dockSizeTouch'); break; } ctl = dkChoice('pick-docksize', SIZES.map((v) => [v, t(SIZE_LABEL[v])]), ap.dock.size, label); reset = dkReset('dock', dkDef('dock')); break;
    case 'dockRemote': ctl = dkChoice('pick-dockremote', [['on', t('set.on')], ['off', t('set.off')]], ap.dock.remote ? 'on' : 'off', label); reset = dkReset('dock', dkDef('dock')); break;
    case 'iconSize': ctl = dkChoice('pick-iconsize', SIZES.map((v) => [v, t(SIZE_LABEL[v])]), ap.icons.size, label); reset = dkReset('icons', dkDef('icons')); break;
    case 'iconStyle': ctl = dkChoice('pick-iconstyle', ICON_STYLES.map((v) => [v, t(STYLE_LABEL[v])]), ap.icons.style, label); reset = dkReset('icons', dkDef('icons')); break;
    case 'accent': ctl = dkAccent(ap, label); reset = dkReset('accent', dkDef('accent')); break;
    case 'bg': ctl = dkBackgrounds(ap, label); reset = dkReset('bg', dkDef('bg')); break;
    case 'iconOver': { const n = Object.keys(ap.icons.over).length; help = n ? t('set.iconOverN', { n }) : t('set.iconOverNone'); ctl = n ? `<button type="button" class="dk-b dk-btn" data-act="iconOver" aria-label="${ctx.esc(label + ': ' + t(r.action))}">${t(r.action)}</button>` : ''; break; }
    case 'tablet': ctl = dkChoice('pick-tablet', [['desktop', t('set.tabletDesktop')], ['phone', t('set.tabletPhone')]], ctx.tablet.get(), label); break;
    case 'wsRemember': ctl = dkChoice('ws', [['remember:on', t('set.on')], ['remember:off', t('set.off')]], 'remember:' + ws.option('remember'), label); break;
    case 'wsReconnect': ctl = dkChoice('ws', [['reconnect:ask', t('set.wsAsk')], ['reconnect:auto', t('set.wsAuto')]], 'reconnect:' + ws.option('reconnect'), label); break;
    case 'backup': case 'backupCopy': {
      const info = r.id === 'backup' ? ab.backup : ab.copy; if (!info) return '';
      if (!info.next && !info.details) help = info.line;
      ctl = `<span class="dk-tag dk-t-${info.tone}">${ctx.esc(info.chip)}</span>`; break;
    }
    case 'version': case 'build': case 'transfer': { const v = ab[r.id]; if (!v && r.optional) return ''; ctl = `<span class="dk-val">${ctx.esc(v || t('common.loading'))}</span>`; break; }
    case 'licenses': ctl = `<a class="dk-btn" href="/licenses.txt" target="_blank" rel="noopener" aria-label="${ctx.esc(label + ': ' + t(r.action))}">${t(r.action)}</a>`; break;
    case 'source': if (!ab.repository) return ''; ctl = `<a class="dk-btn" href="${ctx.esc(ab.repository)}" target="_blank" rel="noopener" aria-label="${ctx.esc(label + ': ' + t(r.action))}">${t(r.action)}</a>`; break;
    default: if (r.ctl === 'button') ctl = `<button type="button" class="dk-b dk-btn${r.danger ? ' dk-danger' : ''}" data-act="${r.id === 'password' ? 'account' : r.id}" aria-label="${ctx.esc(label + ': ' + t(r.action))}">${t(r.action)}</button>`;
  }
  return `<div class="dk-srow" data-row="${r.id}"><div class="dk-st"><b>${ctx.esc(label)}</b><i>${ctx.esc(help)}</i>${reset}</div>${ctl ? `<div class="dk-sc">${ctl}</div>` : ''}</div>`;
}
const dkBackupNotes = (ab) => [ab.backup, ab.copy].filter((i) => i && (i.next || i.details)).map((i) => `<div class="dk-msg dk-t-${i.tone}" role="${i.tone === 'error' ? 'alert' : 'status'}"><b>${ctx.esc(i.line)}</b>${i.next ? `<span>${ctx.esc(i.next)}</span>` : ''}${i.details ? `<details><summary>${t('set.details')}</summary><pre>${ctx.esc(i.details)}</pre></details>` : ''}</div>`).join('');
function renderSettings(m) {
  const ab = aboutValues(aboutCache);
  m.innerHTML = `<h3 style="margin-top:14px">${t('desktop.settings')}</h3>${GROUPS.map((g) => {
    const rows = rowsFor(g, 'desktop', rowOpts()).map((r) => dkSettingRow(r, ab)).filter(Boolean);
    if (!rows.length) return '';
    return `<section class="dk-sg${g.danger ? ' dk-danger-zone' : ''}" aria-labelledby="dk-set-${g.id}"><h4 id="dk-set-${g.id}">${ctx.esc(t(g.title))}</h4><p class="dk-sh">${ctx.esc(t(g.help))}</p><div class="dk-card dk-rows">${rows.join('')}</div>${g.id === 'backup' ? dkBackupNotes(ab) : ''}</section>`;
  }).join('')}`;
  markRow();
  if (!aboutCache || Date.now() - aboutAt > 60000) {
    aboutAt = Date.now();
    ctx.api('/api/about').then((a) => {
      aboutCache = a;
      const w = wins.get('home'); if (!w || nav.view !== 'einstellungen') return;
      const top = w.main.scrollTop; renderHome(); w.main.scrollTop = top;
    }, () => { /* ohne Angaben bleiben die Werte leer */ });
  }
}
/** Eigene Akzentfarbe: erst wenn die Auswahl geschlossen wird (change), nicht bei jedem Zug im Farbfeld */
function onMainChange(e) { const i = e.target.closest && e.target.closest('[data-pick-accent-own]'); if (i) setAppearance({ ...getAppearance(), accent: i.value }); }
function onMainClick(e) {
  const t = e.target.closest('[data-conn],[data-edit],[data-extra],[data-act],[data-go],[data-app],[data-dockmode],[data-ws],[data-scheme],[data-lang],[data-pick-accent],[data-pick-bg],[data-pick-docksize],[data-pick-dockremote],[data-pick-tablet],[data-pick-iconsize],[data-pick-iconstyle],[data-reset-area],[data-hostfilter],[data-folderfilter],[data-groupby],[data-hostclose],[data-fav],[data-hostedit],[data-hostagent],[data-hostinfo],[data-hcact]'); if (!t || t === document.documentElement) return;      // html selbst traegt data-scheme, data-bg ... und ist kein Knopf
  const find = (id) => ctx.state.connections.find((c) => c.id === id);
  const host = (id) => ctx.state.hosts.find((h) => h.id === id);
  if (t.dataset.lang) { if (t.dataset.lang !== getPref()) setLanguage(t.dataset.lang); }
  else if (t.dataset.scheme) setTheme({ scheme: t.dataset.scheme });   // das Ereignis julos:scheme (app.js) zeichnet die Einstellungen neu
  else if (t.dataset.dockmode) setDockMode(t.dataset.dockmode);
  else if (t.dataset.pickAccent) setAppearance({ ...getAppearance(), accent: t.dataset.pickAccent });
  else if (t.dataset.pickBg) setAppearance({ ...getAppearance(), bg: t.dataset.pickBg });
  else if (t.dataset.pickDocksize) { const a = getAppearance(); setAppearance({ ...a, dock: { ...a.dock, size: t.dataset.pickDocksize } }); }
  else if (t.dataset.pickDockremote) setDockRemote(t.dataset.pickDockremote === 'on');
  else if (t.dataset.pickTablet) pickTablet(t.dataset.pickTablet);
  else if (t.dataset.pickIconsize) { const a = getAppearance(); setAppearance({ ...a, icons: { ...a.icons, size: t.dataset.pickIconsize } }); }
  else if (t.dataset.pickIconstyle) { const a = getAppearance(); setAppearance({ ...a, icons: { ...a.icons, style: t.dataset.pickIconstyle } }); }
  else if (t.dataset.resetArea) { if (t.dataset.resetArea === 'scheme') setTheme({ scheme: 'auto' }); else resetAppearance(t.dataset.resetArea); }
  else if (t.dataset.act === 'iconOver') resetAppearance('iconsOver');
  else if (t.dataset.act === 'appearanceReset') resetAllAppearance();
  else if (t.dataset.ws) { const [k, v] = t.dataset.ws.split(':'), mm = wins.get('home')?.main, y = mm ? mm.scrollTop : 0; ws.setOption(k, v); renderHome(); if (mm) mm.scrollTop = y; }
  else if (t.dataset.act === 'wsForget') forgetDevice();
  else if (t.dataset.hostfilter !== undefined) { hostFilter.id = t.dataset.hostfilter; renderHome(); }
  else if (t.dataset.folderfilter !== undefined) { folderFilter.id = t.dataset.folderfilter; renderHome(); }
  else if (t.dataset.groupby) { folderFilter.by = t.dataset.groupby; renderHome(); }
  else if (t.dataset.hostclose !== undefined) { const mm = wins.get('home')?.main, y = mm ? mm.scrollTop : 0; writeClosed(localStorage, toggleClosed(readClosed(localStorage), t.dataset.hostclose)); renderHome(); if (mm) mm.scrollTop = y; }
  else if (t.dataset.fav) { const c = find(t.dataset.fav); c && setFavorite(ctx.api, c, !c.favorite).then(() => renderHome(), (err) => notify(serverMsg(err.message), undefined, null, { error: true })); }
  else if (t.dataset.act === 'folders') ctx.folders();
  else if (t.dataset.hostedit || t.dataset.hostagent) { const h = host(t.dataset.hostedit || t.dataset.hostagent); h && ctx.editHost(h); }
  else if (t.dataset.hcact) { const h = host(t.dataset.host); h && ctx.hostAction(h, t.dataset.hcact, t.dataset.htarget || null, { onDone: () => ctx.info.load(h, { fresh: true }) }); }
  else if (t.dataset.hostinfo) { const h = host(t.dataset.hostinfo); h && ctx.hostInfo(h, t.dataset.hpage || null); }
  else if (t.dataset.act === 'addhost') ctx.addHost();
  else if (t.dataset.conn) { const c = find(t.dataset.conn); c && ctx.connect(c); }
  else if (t.dataset.extra) { const c = find(t.dataset.extra); c && ctx.connect(c, { extra: true }); }
  else if (t.dataset.edit) { const c = find(t.dataset.edit); c && ctx.edit(c); }
  else if (t.dataset.go) goto(t.dataset.go);
  else if (t.dataset.app) runApp(t.dataset.app, t);
  else if (t.dataset.act === 'add') ctx.add();
  else if (t.dataset.act === 'quick') ctx.quick();
  else if (t.dataset.act === 'devices') ctx.devices();
  else if (t.dataset.act === 'nettools') ctx.nettools();
  else if (t.dataset.act === 'alerts') ctx.alerts();
  else if (t.dataset.act === 'account') ctx.account();
  else if (t.dataset.act === 'security') ctx.security();
  else if (t.dataset.act === 'ai') import('./ai.js').then((m) => m.openAi({ api: ctx.api, esc: ctx.esc }));     // KI-Zugang (ai.js), erst beim Oeffnen geladen
  else if (t.dataset.act === 'mcp') import('./mcp.js').then((m) => m.openMcp({ api: ctx.api, esc: ctx.esc }));     // Zugang fuer KI-Agenten (mcp.js), erst beim Oeffnen geladen
  else if (t.dataset.act === 'oidcApps') import('./oidc-apps.js').then((m) => m.openOidcApps(ctx));
  else if (t.dataset.act === 'signout') ctx.signOut();
  else if (t.dataset.act === 'touch') openTouchSettings();
  else if (t.dataset.act === 'settings') goto('einstellungen');
  else if (t.dataset.act === 'desktop' || t.dataset.act === 'terminal' || t.dataset.act === 'vnc') pickConnection(t.dataset.act, t);
  else if (t.dataset.act === 'claude' || t.dataset.act === 'codex') runApp(t.dataset.act, t);
}


/* =====================================================================
 *  Dateien-Fenster (gemeinsamer Ordner und Hosts per SFTP; der Inhalt steckt in desktop-files.js und files-app.js)
 * ===================================================================== */
async function openFiles(path, focusSearch) {
  const old = wins.get('files');
  if (old) { old.minimized ? restoreWin(old) : focusWin(old); if (path !== undefined && old.files) old.files.go(path); if (focusSearch) $('.f-search input', old.el)?.focus(); return old; }
  const a = appById('files');
  const w = createWindow({ id: 'files', title: t('desktop.files'), icon: `<span class="dk-ti" style="--g1:${a.g[0]};--g2:${a.g[1]};width:22px;height:22px;border-radius:7px">${ic(a.ic)}</span>`,
    rect: (() => { const v = viewport(), sz = filesWindowSize({ w: v.w - 40, h: v.h - BAR_H - dockReserve() }); return defaultRect('files', sz.w, sz.h, 20, 12); })(), minW: 560, minH: 340, cls: 'dk-files' });   // 70 % der Flaeche, mindestens 860 x 540; eine gemerkte Groesse (rect.files) gilt weiter
  w.body.innerHTML = `<div class="dk-fempty">${t('common.loading')}</div>`;
  try {
    const m = await import('./desktop-files.js');
    if (!wins.has('files')) return w;   // schon wieder geschlossen
    w.files = m.mount(w.body, { api: ctx.api, getState: () => ({ connections: ctx.state.connections, hosts: ctx.state.hosts }), notify });
    w.onNavigate = (dir) => w.files.navigate(dir);        // Maustasten 4 und 5: der Verlauf der Ordner (wie Alt+Links und Alt+Rechts)
    if (focusSearch) $('.f-search input', w.el)?.focus();
  } catch { w.body.innerHTML = `<div class="dk-fempty">${t('desktop.filesLoadFailed')}</div>`; }
  return w;
}

/* =====================================================================
 *  Module Caddy und DDNS (nur lesen; der Inhalt steckt in desktop-modules.js)
 * ===================================================================== */
async function openModule(id) {
  const old = wins.get(id);
  if (old) { old.minimized ? restoreWin(old) : focusWin(old); old.mod?.reload(); return old; }
  const a = appById(id);
  const w = createWindow({ id, title: a.name, icon: `<span class="dk-ti" style="--g1:${a.g[0]};--g2:${a.g[1]};width:22px;height:22px;border-radius:7px">${ic(a.ic)}</span>`,
    rect: defaultRect(id, 680, 480, 30, 20), minW: 460, minH: 300, cls: 'dk-modwin' });
  w.body.innerHTML = `<div class="dk-fempty">${t('common.loading')}</div>`;
  try {
    const m = await import('./desktop-modules.js');
    if (!wins.has(id)) return w;   // schon wieder geschlossen
    w.mod = m.mountModule(id, w.body, { el, btn, ic, api: ctx.api });
  } catch { w.body.innerHTML = `<div class="dk-fempty">${t('desktop.moduleLoadFailed', { name: a.name })}</div>`; }
  return w;
}

/* ---------- Ueber JulOS ---------- */
const backupText = (b) => !b ? '' : b.state === 'ok' ? `${fmtDate(b.lastAt)}, ${b.bytes < 1048576 ? Math.max(1, Math.round(b.bytes / 1024)) + ' KB' : (b.bytes / 1048576).toFixed(1) + ' MB'}`
  : b.state === 'off' ? t('desktop.backupOff') : b.state === 'pending' ? t('desktop.backupPending', { time: b.time }) : b.state === 'failed' ? t('desktop.backupFailed', { message: b.message || '' }) : t('desktop.backupNotSetUp', { message: b.message || '' });
const copyText = (b) => { const c = b && b.copy; if (!c || c.state === 'off') return '';
  const at = c.lastAt ? fmtDate(c.lastAt) : '';
  return c.state === 'ok' ? t('desktop.copyOk', { at }) : c.state === 'failed' ? t('desktop.copyFailed', { message: c.message || '' }) + (at ? t('desktop.copyLastOk', { at }) : '') : t('desktop.copyNone'); };
async function openAbout() {
  const old = wins.get('about'); if (old) return old.minimized ? restoreWin(old) : focusWin(old);
  const w = createWindow({ id: 'about', title: t('desktop.aboutJulos'), icon: LOGO, rect: defaultRect('about', 420, 460), minW: 340, minH: 340 });
  let a = null;
  try { const r = await fetch('/api/about'); if (r.ok) a = await r.json(); } catch { /* ohne Angaben */ }
  const e = ctx.esc;
  const row = (k, v) => v ? `<div class="dk-ab-row"><span>${k}</span><b>${e(v)}</b></div>` : '';
  const built = a && a.built ? fmtDate(a.built) : '';
  const stream = a ? (a.engines.stream ? `Stream (${a.engines.encoder || 'H.264'})` : t('desktop.notAvailable')) : '';
  w.body.innerHTML = `<div class="dk-about"><div class="dk-ab-logo">${LOGO}</div><h2>JulOS</h2>
    <p class="dk-lead">${a ? t('desktop.version', { v: e(a.version) }) : t('desktop.versionUnknown')}</p>
    <p class="dk-lead">${t('desktop.aboutText')}</p>
    <div class="dk-ab-rows">${row('Build', a && [a.commit, built].filter(Boolean).join(' · '))}${row(t('desktop.aboutStream'), stream)}${row(t('desktop.aboutBackup'), a && backupText(a.backup))}${row(t('desktop.aboutBackupCopy'), a && copyText(a.backup))}${row(t('desktop.aboutRuntime'), a && a.runtime)}${row(t('desktop.system'), a && a.os)}${row(t('desktop.aboutLicense'), a && a.license + ' ' + t('desktop.seeLicenses'))}</div>
    <p class="dk-ab-links"><a href="/licenses.txt" target="_blank" rel="noopener">${t('desktop.licenses')}</a><a href="${a ? e(a.repository) : 'https://github.com/Juloc/JulOS'}" target="_blank" rel="noopener">${t('desktop.sourceAndDocs')}</a></p></div>`;
}

/* =====================================================================
 *  Sitzungsfenster: jede Sitzung (app.js, sessions.js) haengt in einem eigenen Fenster
 * ===================================================================== */
const SESSION_RECT = { w: 1000, h: 680 };
const sessionIcon = (c) => { const a = appOf(c); return `<span class="dk-ti" style="--g1:${a.g[0]};--g2:${a.g[1]};width:22px;height:22px;border-radius:7px">${ic(a.ic)}</span>`; };
const stateClass = (st) => (st === 'connected' ? 'ok' : st === 'connecting' || st === 'reconnecting' ? 'busy' : 'bad');
/** Wird bei jeder neuen Sitzung gerufen (vom Verwalter, vor dem Verbinden): Fenster anlegen, Sitzung einhaengen. n = wie viele Sitzungen es jetzt gibt. */
export function sessionOpened(session, n) {
  const c = session.conn;
  const w = createWindow({ id: 's:' + session.id, rectKey: 'session.' + c.id, connId: c.id, title: session.title, cls: 'dk-session', icon: sessionIcon(c),
    rect: defaultRect('session', SESSION_RECT.w, SESSION_RECT.h, 20, 0), cascade: Math.max(0, sessWins.size) * 36, minW: 520, minH: 360,
    onFocus: () => Sessions.activate(session.id),
    onVisible: (on) => session.setVisible(on),
    onClose: () => { Sessions.close(session.id); } });
  w.session = session; sessWins.set(session.id, w);
  // Eigenes Browserfenster (Pop-out): nur Fernsteuer-Sitzungen, und dieses Layout gibt es nur auf grossen Bildschirmen mit Maus
  if (typeof session.popOut === 'function') {
    const pop = btn('dk-po', ic('popout'), t('desktop.openOwnWindow')); pop.title = t('desktop.openOwnWindow');
    pop.addEventListener('click', (ev) => { ev.stopPropagation(); if (session.popped) session.popBack(); else session.popOut(); });
    w.head.querySelector('.dk-wc').prepend(pop);
  }
  const dot = el('span', 'dk-sdot busy'); dot.title = session.stateText; w.head.querySelector('.dk-wt').prepend(dot);
  w.dot = dot;
  session.addEventListener('titlechange', (e) => { w.head.querySelector('.dk-wt span:last-child').textContent = e.detail.title; w.el.setAttribute('aria-label', e.detail.title); renderBar(); });
  session.addEventListener('taskbarchange', () => renderBar());
  session.addEventListener('windowschange', () => syncRemoteApps());        // neue Fensterliste (alle 2 s) oder der Agent ist jetzt da
  let lastState = '';
  session.addEventListener('statechange', (e) => { dot.className = 'dk-sdot ' + stateClass(e.detail.state); dot.title = e.detail.text; noteConnection(session, e.detail, lastState); lastState = e.detail.state; });
  session.mount(w.body);
  // Eine Desktop-Sitzung oeffnet in full (Punkt 10), ausser sie nimmt den Platz eines Platzhalters ein: dann gilt dessen Zustand. Wiederherstellen gibt das schwebende Fenster.
  if (!takePlaceholder(w, c.id) && canFull(w)) wm.apply(w, 'full');
  renderBar(); renderDock(); renderHome_ifOpen();
}
/** Verbindungsereignisse in die Mitteilungen (notices.js connectionNotice, dieselbe Regel wie am Handy). Nur in die Liste, ohne Hinweis: das Sitzungsfenster zeigt den Zustand selbst. */
function noteConnection(session, detail, prev) { const e = connectionNotice(session.title, detail, prev); if (e) notices.add(e); }
/** Die aktive Sitzung hat sich geaendert (Klick auf ein Fenster, neue Sitzung, anderes Fenster nach dem Schliessen). reveal = soll gezeigt werden. */
export function sessionActivated(session, reveal) {
  const w = sessWins.get(session.id); if (!w) return;
  if (reveal && w.minimized) restoreWin(w);
  else if (!w.minimized && !w.el.classList.contains('active')) focusWin(w);
  else if (reveal) focusWin(w);
  for (const o of sessWins.values()) o.dot && (o.el.classList.toggle('dk-sfocus', o === w));
  session.focus();
  renderBar();
}
/** Eine Sitzung ist zu Ende (Fenster geschlossen, Fehler, "Sitzung beenden"): ihr Fenster schliessen und die Meldung zeigen */
export function sessionClosed(session, message) {
  const w = sessWins.get(session.id);
  sessWins.delete(session.id);
  if (session === raSess && session.setAgentMode) session.setAgentMode('desktop');      // die Leiste der VM kommt zurueck (best effort)
  if (w) { w.opts.onClose = null; closeWin(w); }
  renderBar(); renderDock(); renderHome_ifOpen();
  const a = Sessions.active; const aw = a && sessWins.get(a.id);
  if (aw && !aw.minimized) { focusWin(aw); a.focus(); }
  notify(message, undefined, null, { group: 'connections' });
}
export function sessionsChanged() { renderBar(); renderHome_ifOpen(); }
const renderHome_ifOpen = () => { if (wins.has('home')) renderHome(); };

/* Anordnen: nebeneinander (Kacheln) oder ueberlappend (versetzt). Betrifft nur die Sitzungsfenster, die nicht minimiert sind. */
function placeWindows(list, rects) {
  list.forEach((w, i) => {
    wm.forget(w);
    Object.assign(w.el.style, { left: rects[i].x + 'px', top: rects[i].y + 'px', width: rects[i].w + 'px', height: rects[i].h + 'px' });
    saveRect(w);
  });
}
function tileSessions() {
  const list = [...sessWins.values()].filter((w) => !w.minimized && inSpace(w));
  if (!list.length) return;
  const v = viewport(), gap = 8, top = BAR_H + gap, bottom = v.h - Math.max(dockReserve(), dockHeight(dockSize())) - gap, width = v.w - gap * 2;      // ueber der Dock-Leiste
  const cols = list.length <= 3 ? list.length : Math.ceil(Math.sqrt(list.length)), rowsN = Math.ceil(list.length / cols);
  const cw = Math.floor((width - gap * (cols - 1)) / cols), ch = Math.floor((bottom - top - gap * (rowsN - 1)) / rowsN);
  placeWindows(list, list.map((_, i) => ({ x: gap + (i % cols) * (cw + gap), y: top + Math.floor(i / cols) * (ch + gap), w: cw, h: ch })));
}
function cascadeSessions() {
  const list = [...sessWins.values()].filter((w) => !w.minimized && inSpace(w));
  const r0 = defaultRect('session', SESSION_RECT.w, SESSION_RECT.h, -80, -20);
  placeWindows(list, list.map((_, i) => fitRect({ x: r0.x + i * 36, y: r0.y + i * 36, w: r0.w, h: r0.h }, 520, 360)));
  list.forEach((w) => focusWin(w));
}
/** Sitzungsfenster anordnen ('tile' nebeneinander, 'cascade' ueberlappend); auch fuer Tests. */
export function arrange(mode) { if (mode === 'tile') tileSessions(); else cascadeSessions(); }
export function isRunning(c) { return Sessions.find(c.id).length > 0; }

/* =====================================================================
 *  Workspace pro Geraet (desktop-workspace.js): welche Fenster und Verbindungen offen sind und wo sie liegen, wird gemerkt und beim Start wiederhergestellt.
 *  Die Fenster der Apps kommen an ihren Platz zurueck; eine Verbindung wird nicht still wieder verbunden, sondern als Fenster "Wieder verbinden" angelegt
 *  (Passwort, Host-Schluessel und Bestaetigung gehoeren dem Benutzer). Nur mit der Einstellung "Automatisch" und einem gespeicherten Passwort verbindet es von selbst.
 * ===================================================================== */
// Die Ansicht des Start-Fensters (home) steht im Dokument als App: start = home, die anderen heissen wie ihr Bereich
const HOME_APP = { start: 'home', dienste: 'services', host: 'hosts', hosts: 'hosts', system: 'system', einstellungen: 'settings', apps: 'apps' };
const HOME_VIEW = { home: 'start', services: 'dienste', hosts: 'hosts', system: 'system', settings: 'einstellungen', apps: 'apps' };
const appToken = (w) => (w.id === 'home' ? HOME_APP[nav.view] || 'home' : ['files', 'about', 'caddy', 'ddns'].includes(w.id) ? w.id : null);
/** Die Kennung des Fensters, das zu einer App des Dokuments gehoert (null: gibt es hier nicht, zum Beispiel ein Modul, das der Server ausgeschaltet hat) */
const appKey = (token) => (HOME_VIEW[token] ? 'home' : token === 'files' || token === 'about' ? token : (token === 'caddy' || token === 'ddns') && modules[token] ? token : null);
const styleRect = (w) => ({ x: parseFloat(w.el.style.left) || 0, y: parseFloat(w.el.style.top) || 0, w: parseFloat(w.el.style.width) || w.el.offsetWidth, h: parseFloat(w.el.style.height) || w.el.offsetHeight });

/** Die offenen Fenster fuers Dokument: Apps, Sitzungen und Platzhalter, in der Reihenfolge der Pillen (kein Dialog, keine Aufgaben-Panels) */
function workspaceList() {
  const out = [];
  for (const w of wins.values()) {
    if (w.dialog) continue;
    const conn = w.session ? w.session.conn.id : w.reconnect ? w.reconnect.connId : null, app = conn ? null : appToken(w);
    if (!conn && !app) continue;
    out.push({ id: w.id, kind: conn ? 'connection' : 'app', app, connectionId: conn, ...styleRect(w), z: parseInt(w.el.style.zIndex, 10) || 0,
      minimized: w.minimized, maximized: w.maximized, full: !!w.full, snap: w.maximized ? 'max' : w.snap, restore: w.restore, active: w.el.classList.contains('active') && inSpace(w), space: w.space, immersive: !!w.immersive });
  }
  return out;
}

async function openAppByToken(token) {
  if (token === 'files') return openFiles();
  if (token === 'caddy' || token === 'ddns') return openModule(token);
  if (token === 'about') { await openAbout(); return wins.get('about') || null; }
  return HOME_VIEW[token] ? openHome(HOME_VIEW[token]) : null;
}

/** Ort, Groesse und Zustand aus dem Dokument auf ein Fenster legen; ausserhalb des sichtbaren Bereichs (kleinerer Bildschirm) wird es hineingeschoben, eingerastete Fenster folgen ihrer Zone */
function placeFromDoc(w, e, view) {
  const r = fitIntoView(e.state === 'normal' ? e : e.restore || e, view, BAR_H, w.opts.minW || 320, w.opts.minH || 220);
  wm.forget(w);
  Object.assign(w.el.style, { left: r.x + 'px', top: r.y + 'px', width: r.w + 'px', height: r.h + 'px' });
  saveRect(w);
  const zone = e.state === 'max' ? 'max' : e.state === 'full' ? 'full' : e.snap;
  if ((e.state === 'max' || e.state === 'full' || e.state === 'snapped' || e.state === 'min') && (zone === 'max' || zone === 'full' || isZone(zone))) wm.apply(w, zone);      // full nur, wo canFull: sonst macht der Fenstermanager max daraus
  if (e.state === 'min') minimizeWin(w);
  if (e.state === 'immersive' && canImmersive(w)) setImmersive(w, true, true);
  w.space = spaceOf(spaces, e.space);          // erst jetzt: Einrasten holt das Fenster nach vorn, und das wuerde vorher auf seine Flaeche wechseln
  applySpaces();
}

/** Nach dem Wiederherstellen: Reihenfolge der Pillen, Stapelfolge und Fokus wie gespeichert */
let restoringFocus = false;      // waehrend finishRestore die Stapelfolge setzt, beendet das Nach-vorn-Holen kein Immersiv
function finishRestore(entries, order, focusId) {
  restoringFocus = true;
  try { finishRestoreFocus(entries, order, focusId); } finally { restoringFocus = false; }
  if (immWin && !immWin.off) focusWin(immWin);
}
function finishRestoreFocus(entries, order, focusId) {
  const now = (w) => { while (w.replacedBy) w = w.replacedBy; return w; };       // ein Platzhalter kann schon durch seine Sitzung ersetzt sein
  const list = entries.map(({ win, entry }) => ({ w: now(win), id: entry.id, z: entry.z })).filter((x) => wins.has(x.w.id));
  const ordered = order.map((id) => list.find((x) => x.id === id)?.w).filter(Boolean);
  const rest = [...wins.values()].filter((o) => !ordered.includes(o));
  wins.clear(); for (const o of [...ordered, ...rest]) wins.set(o.id, o);
  for (const x of [...list].sort((a, b) => a.z - b.z)) if (!x.w.minimized && inSpace(x.w)) focusWin(x.w);
  const f = list.find((x) => x.id === focusId);
  if (f && !f.w.minimized && inSpace(f.w)) focusWin(f.w);
  else { for (const o of wins.values()) o.el.classList.remove('active'); renderBar(); }       // nichts hatte den Fokus
  renderPills();
}

/* ---------- Platzhalter "Wieder verbinden" ---------- */
let reconSeq = 0;
function openReconnect(connId) {
  const c = ctx.state.connections.find((x) => x.id.toLowerCase() === connId);
  if (!c) return null;
  const w = createWindow({ id: 'r:' + (++reconSeq), title: c.name, cls: 'dk-reconwin', icon: sessionIcon(c), rect: defaultRect('session', SESSION_RECT.w, SESSION_RECT.h, 20, 0), minW: 360, minH: 220 });
  w.reconnect = { connId: c.id };
  const box = el('div', 'dk-recon'), name = el('b'), text = el('p'), go = btn('dk-btn pri', ic('play') + '<span></span>');
  name.textContent = c.name; text.textContent = t('ws.reconnectText'); go.lastElementChild.textContent = t('ws.reconnect');
  go.addEventListener('click', () => reconnectWin(w));
  box.append(name, text, go); w.body.appendChild(box);
  return w;
}
/** Der Knopf (oder die Einstellung "Automatisch"): verbinden wie von der Startseite; schon eine Sitzung dieser Verbindung offen, wird es eine weitere */
function reconnectWin(w) {
  const c = ctx.state.connections.find((x) => x.id === w.reconnect.connId);
  if (!c) { notify(t('ws.gone')); return closeWin(w, true); }
  w.reconnect.clicked = true;
  ctx.connect(c, Sessions.find(c.id).length ? { extra: true } : {});
}
/** Eine neue Sitzung nimmt den Platz eines Platzhalters ihrer Verbindung ein (zuerst den, dessen Knopf gedrueckt wurde) und ersetzt ihn */
function takePlaceholder(w, connId) {
  const ph = [...wins.values()].filter((o) => o.reconnect && o.reconnect.connId === connId).sort((a, b) => (b.reconnect.clicked ? 1 : 0) - (a.reconnect.clicked ? 1 : 0))[0];
  if (!ph) return false;
  const r = styleRect(ph);
  Object.assign(w.el.style, { left: r.x + 'px', top: r.y + 'px', width: r.w + 'px', height: r.h + 'px' });
  w.snap = ph.snap; w.restore = ph.restore; w.space = ph.space;
  if (ph.maximized) setMax(w, true, ph.full);
  if (ph.minimized) minimizeWin(w);
  ph.replacedBy = w;
  const before = [...wins.values()], imm = ph.immersive, immBefore = ph.immBefore;
  closeWin(ph, true);
  applySpaces();
  if (imm) { setImmersive(w, true, true); w.immBefore = immBefore; }      // der Platzhalter war immersiv: die Sitzung ist es auch, mit dem Zustand davor
  if (w.off && !w.minimized) focusWin(w);          // der Platzhalter lag auf einer anderen Arbeitsflaeche: dorthin wechseln, die neue Sitzung soll man sehen
  const order = before.filter((o) => o !== w).map((o) => (o === ph ? w : o));       // die Sitzung steht in der Reihenfolge der Pillen dort, wo der Platzhalter stand
  wins.clear(); for (const o of order) wins.set(o.id, o);
  renderPills();
  return true;
}

/** Einstellungen, "Dieses Geraet vergessen" */
async function forgetDevice() {
  const ok = await ws.forget();
  notify(ok ? t('ws.forgotten') : t('ws.forgetFailed'), 6000);
}
async function startWorkspace() {
  const n = await ws.start();
  if (!n && !wins.size) openHome();
}

/* =====================================================================
 *  Schnittstelle zu shell.js
 * ===================================================================== */
export async function init(context) {
  ctx = context;
  await Promise.all(['desktop.css', 'dialogwin.css'].map((href) => new Promise((done) => {
    const l = document.createElement('link'); l.rel = 'stylesheet'; l.href = href; l.onload = l.onerror = done; document.head.appendChild(l);
  })));
  document.documentElement.classList.add('desktop');
  setDialogHost(dialogFrame);
  // Die Wahl Hell / Dunkel / System (auch vom Handy oder vom Server) steht in den Einstellungen: nur die Knoepfe nachziehen, der Fokus bleibt
  document.addEventListener('julos:scheme', () => {
    const cur = getScheme();
    for (const b of document.querySelectorAll('#desktop [data-scheme]')) { const on = b.dataset.scheme === cur; b.classList.toggle('pri', on); b.setAttribute('aria-pressed', String(on)); }
  });
  root = $('#desktop');
  root.replaceChildren();
  taskbar = createTaskbar({ barH: BAR_H, focusRemote: () => remoteApi.focus(), notify: (m, ms) => notify(m, ms), onInset: () => applyDock() });
  wm = createWM({ root, wins, barH: BAR_H, view: viewport, area: () => { const v = viewport(), ti = taskbar.inset(); return { x: ti.left, y: BAR_H + ti.top, w: v.w - ti.left - ti.right, h: v.h - BAR_H - ti.top - dockReserve() }; }, fit: fitRect,
    focusWin, minimizeWin, restoreWin, closeWin: (w) => closeWin(w), rootOf, setMax, saveRect, keysToRemote: () => keysToRemote(), notify: (m, ms) => notify(m, ms), ls, syncKeys: () => syncKeys(),
    inSpace: (w) => inSpace(w), menuExtras: (w) => windowMenuExtras(w),
    chooserExtras: (w) => [
      ...(canFull(w) ? [{ id: 'full', label: t('desktop.full'), icon: ic('square'), on: !!w.full, run: () => wm.apply(w, 'full') }] : []),
      ...(canImmersive(w) ? [{ id: 'immersive', label: t('desktop.immersive'), icon: ic('monitor'), on: !!w.immersive, run: () => setImmersive(w, true) }] : []),
    ],
    leaveImmersive: (w) => setImmersive(w, false), canFull, touch: TOUCH, snapEdge: TOUCH ? 20 : 8 });
  pills = createPills({ label: t('desktop.pillsLabel'), onClick: pillClick, onMenu: pillMenu });
  rapps = buildRemoteApps();
  ws = createWorkspace({ root, ls, storage: localStorage, channel: (id) => (typeof BroadcastChannel === 'function' ? new BroadcastChannel('julos-workspace-' + id) : null),
    collect: () => ({ list: workspaceList(), view: viewport(), collapsed: dockCollapsed, spaces }),
    spaces: (list, current) => { spaces = normalizeSpaces(list, current, defaultSpaceName()); applySpaces(); }, appKey, connectionIds: () => new Set(ctx.state.connections.map((c) => c.id.toLowerCase())),
    whenReady: () => modulesReady.catch(() => {}), openApp: openAppByToken, openConnection: openReconnect, reconnect: reconnectWin,
    canAutoConnect: (id) => { const c = ctx.state.connections.find((x) => x.id.toLowerCase() === id); return !!c && c.kind !== 'vnc' && loginSaved(c); },     // nur mit gespeichertem Passwort: sonst braucht es den Benutzer
    place: placeFromDoc, finish: finishRestore });
  pills.el.addEventListener('focusin', showDock);          // mit der Tastatur auf eine Pille: der Dock klappt auf
  const wp = el('div', 'dk-wp'); wp.innerHTML = scene(true);
  root.insertAdjacentHTML('afterbegin', DEFS);
  dockMode = getAppearance().dock.mode; dockCollapsed = ls.get('dockCollapsed', false); dockShown = dockMode !== 'auto';
  document.addEventListener('julos:appearance', onAppearance);
  root.append(wp, buildBar(), buildDock(), pills.el, taskbar.el, buildKnob());
  applyDock(); renderBar(); renderBell(); wireDockHover(); wireImmersivePeek();
  if (TOUCH) { wireLongPress(); wireDockTouch(); root.classList.toggle('dk-nokeybar', !keybarOn); }
  remoteApi.setKeyOwner((e) => keysToRemote() && !(e && wm.claims(e)), () => setTimeout(markKeys, 0));   // die Tasten zum Wechseln des Fensters gehen nie ins Fernfenster (kein Tastaturfang)
  document.addEventListener('focusin', () => setTimeout(markKeys, 0));
  document.addEventListener('focusout', () => setTimeout(markKeys, 0));
  document.addEventListener('close', () => syncKeys(), true);      // ein Dialog (zum Beispiel Text senden, Kombination bearbeiten) wurde geschlossen
  // Ein Klick auf einen Knopf, die Leiste, den Dock oder eine Titelleiste darf den Fokus nicht vom Tastaturfeld wegnehmen
  root.addEventListener('mousedown', (e) => { if (e.target.closest && e.target.closest('button, .dk-bar, .dk-dockrow, .dk-wh, .dk-menu') && !e.target.closest('input, textarea, select, [contenteditable="true"]')) e.preventDefault(); });
  setInterval(tickClock, 15000); tickClock();
  setInterval(() => { if (root && !root.hidden && document.visibilityState === 'visible' && !$('.dk-dockrow', root).classList.contains('away')) renderDockStatus(); }, 2000);   // nur lokale Werte, nichts geht ans Netz
  // Beim Wegklicken auf den Hintergrund: Menues zu (Fenster nehmen den Fokus selbst)
  wp.addEventListener('pointerdown', () => { for (const w of wins.values()) w.el.classList.remove('active'); renderBar(); });
}
/** Nach Anmeldung (oder wenn die Seite die Startansicht zeigt): Konto setzen, Home-Fenster oeffnen */
export function userChanged(user, message) {
  modulesReady = import('./modules.js').then((m) => m.loadModules(ctx.api)).then((m) => { modules = m; applyModules(); const hw = wins.get('home'); if (hw && nav.view === 'start') mountHeim(hw.main); });
  const av = $('#dkUser .dk-avatar', root); if (av) av.textContent = (user || '?').slice(0, 1);
  migrateDockMode();
  loadPins();
  if (!wins.size) startWorkspace();
  if (dockMode === 'auto' && !dockHinted) { dockHinted = true; showDock(); hideTimer = setTimeout(hideDock, 3500); }
  notify(message);
}
export function connectionsChanged() { if (root) { renderHome_ifOpen(); wins.get('files')?.files?.refreshPlaces(); } }
/** Neue Zustaende der Hosts (kommen alle 30 s): die Ansichten, die sie zeigen, neu zeichnen, ohne dass das Fenster nach oben springt */
export function hostsChanged() {
  if (!root || menuOpen()) return;       // ein offenes Menue einer Host-Karte wuerde beim Neuzeichnen zuklappen
  const w = wins.get('home');
  if (w && ['start', 'dienste', 'hosts'].includes(nav.view)) { const top = w.main.scrollTop; renderHome(); w.main.scrollTop = top; }
  if (menuEl && menuOwner?.dataset.menu === 'Hosts') { const o = menuOwner; closeMenu(); o.click(); }
}
/** Neue Systemwerte oder Updates eines Hosts (hostinfo.js): die Host-Ansicht neu zeichnen, ohne dass das Fenster nach oben springt */
export function hostInfoChanged() {
  const w = wins.get('home');
  if (root && w && nav.view === 'hosts' && !menuOpen()) { const top = w.main.scrollTop; renderHome(); w.main.scrollTop = top; }
}
/** Abgemeldet oder Anmeldung noetig: alle Fenster zu */
export function reset() {
  if (!root) return;
  ws.stop();           // die Fenster werden gleich abgeraeumt: das darf nicht als leerer Desktop gespeichert werden
  closeMenu(); closeLauncher(); wm.endMove();
  for (const w of [...wins.values()]) { if (!w.dialog) w.opts.onClose = null; closeWin(w, true); }     // ein Dialog-Fenster meldet beim Schliessen "abgebrochen" (sein Versprechen endet)
  sessWins.clear(); taskWins.clear(); renderTaskChip();
  raPins = {}; syncRemoteApps();
  notices.clear(); proxyNoted = false;          // ein anderer Benutzer sieht die Mitteilungen des vorigen nicht
  modules = { caddy: false, ddns: false, services: false }; applyModules();
  heimCtl?.destroy(); heimCtl = null; import('./heimnetz.js').then((h) => h.resetHeimnetz());
  nav.view = 'start'; nav.back = []; nav.fwd = [];
  spaces = normalizeSpaces(null, null, defaultSpaceName()); renderSpaceChip();
}
