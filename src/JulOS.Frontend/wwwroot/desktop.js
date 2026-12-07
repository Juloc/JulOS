import { remoteApi, statusLine, getScheme, setTheme, setLanguage, getAppearance, setAppearance, resetAppearance, resetAllAppearance } from './app.js';
import { SCHEMES } from './scheme.js';
import { glyph, hostIconFor, connectionIcon, hasPicture, pictureHtml } from './icons.js';
import { prepare as prepareWallpaper, upload as uploadWallpaper, remove as removeWallpaper } from './wallpaper.js';
import { symHtml } from './sym-tiles.js';
import { effectiveSide, dockInset, workArea, atEdge, swipeIn } from './dock-side.js';
import { appTile, appTileHtml, appGlyph, familyTileHtml, NEUTRAL, IMAGE_TILES } from './app-icons.js';
import { PINS_KEY, appPins, toggleAppPin, insertPin, dropIndex, catalog, familyOpen, dockApps, dockAway, canFull as kindCanFull, rememberedState, opensFull, restoreApp } from './desktop-apps.js';
import { ACCENTS, ACCENT_LABEL, WALLPAPERS, SIZES, SIZE_LABEL, ICON_STYLES, STYLE_LABEL, isDefaultArea, dockHeight, wallpaperCss } from './appearance.js';
import { GROUPS, rowsFor, aboutValues } from './settings.js';
import { Sessions } from './sessions.js';
import { looksLikeAddress } from './quick.js';
import { filterByFolder, groupByFolder, folderIconSvg, folderName, setFavorite } from './folders.js';
import { remoteMenuNames, remoteMenuItems, remoteMenuLabel, sessionMenu } from './desktop-remote.js';
import { connectionState, dotClass, stateText, hostSections, hostStatusText, toggleClosed, readClosed, writeClosed } from './hosts.js';
import { t, tk, tp, fmtNumber, fmtDate, fmtTime, fmtDay, getPref, LANG_CHOICES } from './i18n.js';
import { serverMsg } from './i18n-errors.js';
import { tileKind } from './terminal-programs.js';
import { badgeText as shareBadgeText } from './terminal-share.js';
import { hostRowHtml, menuOpen } from './hostview.js';
import { sortRows, summary as hostSummary, hasTemps, barHosts } from './hostlist.js';
import { pickTerminal } from './hostinfo.js';
import { connLevel, levelOf, hostBars, wantsLive, connParts, HostPoll } from './bar-status.js';
import { formatRate } from './perf.js';
import { createStartMenu } from './desktop-start.js';
import { addRecent, cleanRecent } from './start-menu.js';
import { barText, barPercent, barTone, chipText, panelHtml, finishNotice } from './hosttasks.js';
import { jobFinal } from './hostactions.js';
import { loginUser, loginSaved } from './hostlogin.js';
import { filesWindowSize } from './files-explorer.js';
import { setDialogHost, openDialogWindow } from './desktop-window.js';
import { createWM } from './desktop-wm.js';
import { createWorkspace, fitIntoView, isZone } from './desktop-workspace.js';
import { createTaskbar } from './desktop-taskbar.js';
import { createRemoteApps } from './desktop-remote-apps.js';
import { createControlCentre, createNoticeCentre } from './desktop-centre.js';
import { createNotices, badgeText, shouldToast, connectionNotice, REMOTE_GROUPS } from './notices.js';
import { createFeed, canMute, muteRule, noticeTime, connEventsOn, setConnEvents } from './noticefeed.js';
import { groupWindows, windowEntries, matchApp, validPins, togglePin, movePin, iconSrc, barLayout, PIN_LIMITS } from './remote-apps.js';
import { normalize as normalizeSpaces, nextName, addSpace, renameSpace, removeSpace, selectSpace, spaceOf, onCurrent, spaceName, MAX_SPACES, MAX_NAME } from './workspaces.js';
import { search, flatten, moveSelection, settingsEntries } from './search.js';
import { createLongPress } from './files-core.js';
import { gridSize, cellAt, layout, placeIcon, addIcon, cleanIcons, compactIcons, iconKey, cellPos, CELL } from './desktop-icons.js';
import { createDrag } from './desktop-drag.js';
import { openTouchSettings } from './touch-settings.js';
import DE from './i18n/de.js';
import EN from './i18n/en.js';

/* =====================================================================
 * Desktop-Oberflaeche (breite Bildschirme mit Maus): Menueleiste, Dock, Launcher, die Fenster der Apps und ein Fenster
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

/* Programme: Namen und Ziele. Die Apps von JulOS haben ihre eigenen gefuellten Zeichen (app-icons.js, Punkt 11); Verbindungen ihr Symbol und ihre Farbe aus icons.js (appOf).
 * soon = gibt es noch keinen Server-Teil dafuer (siehe docs/IDEAS.md). mod = nur sichtbar, wenn der Server das Modul eingeschaltet hat (docs/MODULES.md).
 * Verbindungen, Hosts, System und Einstellungen sind je ein eigenes Fenster (APP_WINS), Dateien und die Module haben ihr eigenes schon lange.
 * Eine allgemeine App "Desktop", "VNC" oder "Terminal" gibt es nicht (Punkt 12): eine Sitzung steht unter ihrer Verbindung, mit deren Namen, Symbol und Farbe. */
const APPS = [
  { id: 'connections', name: t('desktop.services') },
  { id: 'hosts', name: t('desktop.hosts'), sub: t('desktop.hostsSub') },
  { id: 'files', name: t('desktop.files') },
  { id: 'apps', name: t('desktop.apps'), sub: t('apps.sub') },
  { id: 'system', name: t('desktop.system') },
  { id: 'settings', name: t('desktop.settings') },
  { id: 'claude', name: t('prog.claude'), sub: 'SSH' },
  { id: 'codex', name: t('prog.codex'), sub: 'SSH' },
  { id: 'docker', name: 'Docker', soon: true },
  { id: 'widgets', name: t('desktop.widgets'), sub: t('desktop.widgetsSub'), mod: 'services' },
  { id: 'caddy', name: 'Caddy', sub: t('desktop.caddySub'), mod: 'caddy' },
  { id: 'ddns', name: 'DDNS', sub: t('desktop.ddnsSub'), mod: 'ddns' },
];
const appById = (id) => APPS.find((a) => a.id === id);
/** Kachel einer Verbindung: Name der Art (Desktop, Terminal, Claude, Codex) und Symbol und Farbe aus icons.js (nach Programm, Host-Betriebssystem oder der Wahl des Nutzers) */
const appOf = (c) => { const i = connectionIcon(c, ctx && ctx.state.hosts, getAppearance()); return { ...appById(tileKind(c)), ic: i.key, g: i.g }; };
const isProg = (c) => c.kind === 'terminal' && tileKind(c) !== 'terminal';
/** Kurzer Hinweis fuer shell.js (Kachel angelegt, Fehler). */
export const toast = (msg) => notify(msg);
const kindName = (kind) => (kind === 'terminal' ? t('desktop.terminal') : kind === 'vnc' ? t('desktop.vnc') : t('desktop.desktop'));
const subName = (c) => (isProg(c) ? appOf(c).name : kindName(c.kind));      // Untertitel einer Verbindung: Programm oder Art
let serverModules = { caddy: false, ddns: false, services: false };   // vom Server (GET /api/modules), nach der Anmeldung geladen
let modules = { ...serverModules };     // davon die, die die Person nicht in der App "Apps" ausgeschaltet hat (Punkt 13; der Server bleibt das Tor)
let family = [];                        // Apps der Familie, die die Person oeffnen darf (GET /api/apps/family): { id, name, url }
let library = { family: [], modulesOff: [], open: {} };      // Einstellung apps.library (open: wie eine App der Familie aufgeht, Punkt 14)
const effectiveModules = () => ({ ...Object.fromEntries(['caddy', 'ddns', 'services'].map((k) => [k, !!serverModules[k] && !library.modulesOff.includes(k)])), modes: serverModules.modes });
const shownApps = () => APPS.filter((a) => !a.mod || modules[a.mod]);
/** Kachel einer Verbindung oder eines Hosts im Stil der App-Kacheln (Punkt 11): hell in ihrer Farbe, das Strichsymbol im tiefen Ton */
/** Kachel einer Verbindung oder eines Hosts: das Bild des Schluessels (icons/conn, Punkt 21), nur ohne Bild die gezeichnete Kachel mit dem Strichsymbol */
const tile = (g, icon, cls = 'dk-ti') => (hasPicture(icon) ? `<span class="${cls} dk-img">${pictureHtml(icon)}</span>` : `<span class="${cls} dk-at" style="--at:${g[1]}">${ic(icon)}</span>`);
/** Kachel einer App von JulOS (app-icons.js); klein fuer Fenstertitel und Menues */
const appIcon = (id) => appTileHtml(id);
/** Kleine Kachel einer Verbindung fuer Menues: ihr Symbol und ihre Farbe wie auf ihrer Kachel */
const connTile = (c) => { const a = appOf(c); return tile(a.g, a.ic, 'dk-mic'); };
const titleIcon = (id) => appTileHtml(id, 'dk-ti dk-tsm');

/* ---------- kleine Helfer ---------- */
function el(tag, cls, html) { const e = document.createElement(tag); if (cls) e.className = cls; if (html !== undefined) e.innerHTML = html; return e; }
const btn = (cls, html, label) => { const b = el('button', 'dk-b ' + (cls || ''), html); b.type = 'button'; if (label) b.setAttribute('aria-label', label); return b; };

let dockHinted = false;
let toastTimer = null;
/* Mitteilungen (notices.js, docs/SHELL-UMBAU.md Punkt 7): jeder Hinweis steht auch in der Liste hinter der Glocke, nur im Speicher der Seite.
 * "Nicht stoeren" (je Geraet, pd.dk.dnd) haelt die Hinweise zurueck; Fehler, die eine Aktion brauchen, kommen trotzdem. */
const notices = createNotices();
let dnd = ls.get('dnd', false);
/** Hinweis unten links und, wenn er dorthin gehoert (notices.js keepNotice), Eintrag in den Mitteilungen.
 *  opts.group: 'tasks' | 'connections' | 'security' | 'system' (Standard), opts.error: ein Fehler, opts.list: false = nur der Hinweis, opts.direct: auch bei Nicht stoeren */
function notify(msg, ms = 3200, action = null, { group = 'system', error = false, list = true, direct = false } = {}) {
  if (!msg) return;
  const entry = list ? notices.add({ group, text: msg, action, error }) : null;
  if (!root || (!direct && !shouldToast(entry || { error, action }, dnd))) return;      // direct: die Antwort auf einen eigenen Klick ("Rueckgaengig") kommt auch bei Nicht stoeren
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
/** Baut die Eintraege eines Menues. Eintrag: { label, icon | app (Kachel einer App) | tile (Kachel als HTML aus dem Code), hint, disabled, run } | { sep: true } | { cap: 'Text' } | { label, sub: [Eintraege] } (Untermenue) */
function menuBody(items, isSub) {
  const m = el('div', 'dk-menu' + (isSub ? ' sub' : '')); m.setAttribute('role', 'menu');
  for (const it of items) {
    if (it.sep) { m.appendChild(el('div', 'dk-sepl')); continue; }
    if (it.cap) { m.appendChild(el('div', 'dk-cap')).textContent = it.cap; continue; }
    const b = btn('dk-it', (it.tile ? it.tile : it.app ? appTileHtml(it.app, 'dk-mic') : it.icon ? ic(it.icon) : '') + '<span></span>' + (it.hint || it.sub ? '<span class="dk-hint"></span>' : ''));
    b.setAttribute('role', 'menuitem'); b.querySelector('span:not(.dk-hint):not(.dk-at):not(.dk-img):not(.symt)').textContent = it.label;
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
  const r = anchor.getBoundingClientRect(), w = m.offsetWidth, h = m.offsetHeight, side = dockSide();
  if (pos === 'above' && side !== 'bottom' && anchor.closest('.dk-dockrow')) {      // Dock links oder rechts (Punkt 19): das Menue oeffnet neben der Kachel
    m.style.left = clamp(side === 'left' ? r.right + 12 : r.left - w - 12, 8, innerWidth - w - 8) + 'px';
    m.style.top = clamp(r.top + r.height / 2 - h / 2, BAR_H + 6, Math.max(BAR_H + 6, innerHeight - h - 8)) + 'px';
  } else {
    m.style.left = clamp(pos === 'above' ? r.left + r.width / 2 - w / 2 : r.left, 8, innerWidth - w - 8) + 'px';
    m.style.top = (pos === 'above' ? Math.max(BAR_H + 6, r.top - h - 14) : r.bottom + 4) + 'px';
  }
  menuOwner = anchor.classList.contains('dk-mi') || anchor.classList.contains('dk-logo') ? anchor : null;
  menuOwner?.classList.add('open');
  syncKeys();
}
/** Ein Panel (Kontrollzentrum, Mitteilungen) wie ein Menue zeigen: rechtsbuendig unter dem Knopf; Klick daneben und Escape schliessen es wie ein Menue */
function showPanel(anchor, panel) {
  closeMenu(); closeLauncher();
  root.appendChild(panel); menuEl = panel;
  const r = anchor.getBoundingClientRect(), w = panel.offsetWidth, side = dockSide();
  panel.style.left = clamp(r.right - w, 8, innerWidth - w - 8) + 'px';
  if (anchor.closest('.dk-dockrow') && side !== 'bottom') {        // Dock links oder rechts (Punkt 19): neben dem Knopf, am unteren Rand verankert
    panel.style.left = clamp(side === 'left' ? r.right + 12 : r.left - w - 12, 8, innerWidth - w - 8) + 'px';
    panel.style.bottom = '12px'; panel.style.maxHeight = Math.max(160, innerHeight - BAR_H - 24) + 'px';
  }
  // aus der Dock-Leiste (Punkt 10) geht es nach oben auf (am unteren Rand verankert: waechst der Inhalt, waechst es nach oben), sonst unter dem Knopf
  else if (anchor.closest('.dk-dockrow')) { panel.style.bottom = (root.clientHeight - r.top + 6) + 'px'; panel.style.maxHeight = Math.max(160, r.top - BAR_H - 12) + 'px'; }
  else panel.style.top = (r.bottom + 4) + 'px';
  syncKeys();
}
document.addEventListener('pointerdown', (e) => {
  if (menuEl && !e.target.closest('.dk-menu') && !e.target.closest('.dk-mi, .dk-logo') && !e.target.closest('[data-panel]')) closeMenu();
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
/** Die Arbeitsflaeche der Fenster ohne Menueleiste, Dock am gewaehlten Rand und Taskleiste der VM (dock-side.js, Punkt 19) */
function area() { const ti = taskbar ? taskbar.inset() : { top: 0, right: 0, bottom: 0, left: 0 }; return workArea(viewport(), BAR_H, dockInset(dockSide(), dockReservePx()), ti); }
function defaultRect(id, w, h, dx = 0, dy = 0) {
  const a = area();
  w = Math.min(w, a.w - 40); h = Math.min(h, a.h);
  return { x: Math.round(a.x + (a.w - w) / 2 + dx), y: Math.round(a.y + Math.max(12, (a.h - h) / 2) + dy), w, h };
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
    // Rechtsklick auf die Titelleiste: das Fenstermenue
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
let restoringState = false;       // waehrend ein Arbeitsplatz zurueckkommt, gilt sein Zustand nicht als Wahl des Benutzers
function setMax(w, on, full = false) {
  const was = !!w.full;
  w.maximized = on; w.full = on && full && canFull(w); w.el.classList.toggle('max', on); w.el.classList.toggle('dk-full', w.full);
  w.bMax.innerHTML = ic(on ? 'restore' : 'square'); w.bMax.setAttribute('aria-label', on ? t('desktop.restore') : t('desktop.maximize'));
  if (was !== w.full) { renderWinCtl(); renderDock(); if (w.session && w.session.resize) setTimeout(() => w.session.resize(), 50); }      // ohne Titelleiste ist die Bildflaeche hoeher
  if (!restoringState) rememberState(w);
}
/** Die Art eines Fensters fuer full und das Gedaechtnis (desktop-apps.js): Apps, Sitzungen nach ihrer Verbindung, Platzhalter, Aufgaben, Dialoge */
function winKind(w) {
  if (!w || w.dialog) return 'dialog';
  if (w.session) return w.session.conn.kind === 'terminal' ? 'terminal' : w.session.conn.kind;          // desktop (RDP) | vnc | terminal (auch Claude und Codex)
  if (w.reconnect) return 'placeholder';
  return w.id.startsWith('task-') ? 'task' : 'app';
}
/** Jedes Fenster ausser einem Dialog kennt full (Punkt 12): ohne Rahmen unter der Systemleiste, die Fenstertasten stehen dann dort */
const canFull = (w) => kindCanFull(winKind(w));
/* ---------- Letzter Zustand (Punkt 12): Apps, VNC und Terminal merken sich full oder schwebend je App bzw. Verbindung (dieses Geraet, wie die Groesse rect.*) ---------- */
const memKey = (w) => 'state.' + (w.opts.rectKey || w.id);
function rememberState(w) { const st = rememberedState(winKind(w), !!w.full); if (st) ls.set(memKey(w), st); }
/** Beim Oeffnen: full, wenn die Art es will (Desktop-Sitzung) oder das Fenster zuletzt full war */
function openRemembered(w) { if (opensFull(winKind(w), ls.get(memKey(w), null))) wm.apply(w, 'full'); }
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
  renderDesk();          // das Raster der Symbole folgt der Flaeche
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
    { label: t('desktop.openLauncher'), app: 'launcher', run: () => openLauncher() },
    { label: t('desktop.minimizeAll'), icon: 'minus', run: () => wins.forEach((w) => !w.dialog && inSpace(w) && minimizeWin(w)) },
    { label: t('desktop.showAll'), icon: 'restore', run: () => wins.forEach((w) => w.minimized && inSpace(w) && restoreWin(w)) },
    { label: t('desktop.sessionsSideBySide'), icon: 'grid', run: () => tileSessions(), disabled: sessWins.size < 2 },
    { label: t('desktop.sessionsOverlap'), icon: 'restore', run: () => cascadeSessions(), disabled: sessWins.size < 2 },
    { sep: true },
    { label: t('desktop.newConnectionDots'), icon: 'plus', run: () => ctx.add() },
    { label: t('desktop.quickConnectDots'), icon: 'monitor', run: () => ctx.quick() },
    { sep: true },
    ...spaceItems(),          // Arbeitsflaechen wechseln (Punkt 11: der Chip im Dock ist weg)
  ],
  Hosts: [
    ...ctx.state.hosts.map((h) => ({ label: h.name, icon: 'server', hint: stateText(!!h.online), run: () => openHost(h) })),
    ...(ctx.state.hosts.length ? [{ sep: true }] : []),
    { label: t('desktop.manageHosts'), app: 'hosts', run: () => openApp('hosts') },
    { label: t('desktop.newHostDots'), icon: 'plus', run: () => ctx.addHost() },
  ],
  Dateien: [
    { label: t('desktop.openFiles'), app: 'files', run: () => openFiles() },
    { label: t('desktop.searchDots'), icon: 'search', run: () => openFiles('', true) },
  ],
  Apps: [
    { label: t('desktop.openLauncher'), app: 'launcher', run: () => openLauncher() },
    { label: t('desktop.services'), app: 'connections', run: () => openApp('connections') },
    { sep: true },
    { label: t('prog.claude'), app: 'claude', run: () => runApp('claude', $('[data-menu="Apps"]', root)) },
    { label: t('prog.codex'), app: 'codex', run: () => runApp('codex', $('[data-menu="Apps"]', root)) },
    { sep: true },
    ...shownApps().filter((a) => a.mod).map((a) => ({ label: a.name, app: a.id, run: () => runApp(a.id) })),
    ...APPS.filter((a) => a.soon).map((a) => ({ label: a.name, app: a.id, hint: t('desktop.soonAvail'), disabled: true })),
  ],
  System: [
    { label: t('desktop.accountDots'), icon: 'key', run: () => ctx.account() },
    { label: t('desktop.devicesDots'), icon: 'shield', run: () => ctx.devices() },
    { label: t('desktop.settings'), app: 'settings', run: () => openApp('settings') },
    { label: t('desktop.systemOverview'), app: 'system', run: () => openApp('system') },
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
  // Das JulOS-Menue (Punkt 11): das Konto steht hier statt oben rechts
  const logo = btn('dk-logo', LOGO + '<span>JulOS</span>', t('desktop.julosMenu')); logo.setAttribute('aria-haspopup', 'menu');
  logo.addEventListener('click', () => (menuOwner === logo ? closeMenu() : showMenu(logo, julosMenu())));
  bar.appendChild(logo);
  const menus = el('div', 'dk-menus'); menus.id = 'dkMenus';
  bar.appendChild(menus);
  bar.appendChild(el('div', 'dk-sp'));
  const sess = btn('dk-ic dk-sess', '<span></span>'); sess.hidden = true; sess.id = 'dkSess'; sess.addEventListener('click', () => sessionMenu2(sess));
  // Suche, Kontrollzentrum, Glocke und Uhr stehen im Dock (docs/SHELL-UMBAU.md Punkt 10 und 11, buildDock)
  const keys = el('div', 'dk-keys', ic('keyboard') + '<span></span>'); keys.id = 'dkKeys'; keys.hidden = true;
  // Hintergrund-Aufgaben (hosttasks.js): ein dezenter Eintrag mit Fortschrittsbalken; ein Klick oeffnet das Panel (eine Aufgabe) oder eine Liste (mehrere)
  const tasks = btn('dk-ic dk-tasks', '<span class="dk-tt"></span><span class="dk-tbar"><i></i></span>'); tasks.hidden = true; tasks.id = 'dkTasks';
  tasks.addEventListener('click', () => tasksMenu(tasks));
  const immx = btn('dk-ic dk-immx', ic('restore') + '<span></span>'); immx.id = 'dkImmx'; immx.hidden = true; immx.lastElementChild.textContent = t('desktop.immersiveOff');
  immx.addEventListener('click', () => { if (immWin) setImmersive(immWin, false); });
  bar.append(keys, tasks, immx, sess, buildWinCtl());
  return bar;
}
/** Das JulOS-Menue am linken Ende der Systemleiste: Konto und Abmelden (vorher der Knopf oben rechts), Launcher, Einstellungen, Ueber JulOS */
function julosMenu() {
  return [
    { cap: ctx.state.user || '' },
    { label: t('desktop.accountDots'), icon: 'key', run: () => ctx.account() },
    { label: t('desktop.devicesDots'), icon: 'shield', run: () => ctx.devices() },
    { sep: true },
    { label: t('desktop.openLauncher'), app: 'launcher', run: () => openLauncher() },
    { label: t('desktop.settings'), app: 'settings', run: () => openApp('settings') },
    { label: t('desktop.aboutJulos'), icon: 'info', run: () => openAbout() },
    { sep: true },
    { label: t('desktop.signOut'), icon: 'power', run: () => ctx.signOut() },
  ];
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
const NC_TEXT = { title: tk('notices.title'), none: tk('notices.none'), clear: tk('notices.clear'), clearGroup: tk('notices.clearGroup'), clearAll: tk('notices.clearAll'), mute: tk('notices.mute') };
const NC_GROUP = { agents: tk('notices.groupAgents'), hosts: tk('notices.groupHosts'), tasks: tk('notices.groupTasks'), connections: tk('notices.groupConnections'), security: tk('notices.groupSecurity'), system: tk('notices.groupSystem') };
/* Die Meldungen des Servers in der Glocke (noticefeed.js, Punkt 17): ab der Anmeldung, bis zum Abmelden */
let feed = null;
function startFeed() {
  if (feed) return;
  feed = createFeed({ api: (...a) => ctx.api(...a), notices, openLabel: t('notices.open'), openAsk: (id) => window.open('/approvals.html#' + id, '_blank', 'noopener'),
    open: (row) => { const h = ctx.state.hosts.find((x) => x.id === row.hostId); if (h) openHost(h); } });
  feed.start();
}
/** "Erledigt" fuer einen Eintrag, eine Gruppe oder alles: Eintraege des Servers merkt sich der Server */
function noticeDone(id) { const e = notices.remove(id); if (e && e.remote && feed) feed.done(e.remote); }
function noticeDoneGroup(g) { notices.clearGroup(g); if (REMOTE_GROUPS.includes(g) && feed) feed.doneAll(g); }
function noticeDoneAll() { notices.clear(); if (feed) feed.doneAll(null); }
/** "Diese Art stummschalten": eine Regel der Push-Meldungen (beim Server) oder die Verbindungsereignisse (dieses Geraet); mit Rueckgaengig */
async function noticeMute(e) {
  if (e.group === 'connections') {
    setConnEvents(false); notices.clearGroup('connections');
    notify(t('notices.mutedConnections'), 6000, { label: t('notices.undo'), run: () => setConnEvents(true) }, { list: false, direct: true });
    return;
  }
  try {
    const before = await muteRule((...a) => ctx.api(...a), e);
    if (!before) return;
    notify(t('notices.muted', { what: e.text.split(' · ')[0] }), 6000, { label: t('notices.undo'), run: () => ctx.api('/api/push/settings', { method: 'PUT', body: before }).catch((err) => notify(err.message)) }, { list: false, direct: true });
  } catch (err) { notify(err.message, 4200, null, { error: true }); }
}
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
  nc = createNoticeCentre({ text: (k) => t(NC_TEXT[k]), glyph: (n) => ic(n), time: (at) => noticeTime(at), groupLabel: (g) => t(NC_GROUP[g]),
    actions: { run: (e) => { closeMenu(); e.action.run(); }, remove: noticeDone, clearGroup: noticeDoneGroup, clearAll: noticeDoneAll, muteable: canMute, mute: (e) => { closeMenu(); noticeMute(e); } } });
  nc.update(notices.grouped());
  showPanel(anchor, nc.el);
  notices.markRead(); if (feed) feed.seen();
}
/** Ein Hinweis, der nur in die Liste gehoert (er steht schon anderswo, zum Beispiel auf dem Start-Bildschirm): shell.js nach der Pruefung der Proxy-Adressen */
let proxyNoted = false;
export function proxyHint() {
  if (!root || proxyNoted) return;
  proxyNoted = true;
  notices.add({ group: 'security', text: t('sec.hint'), action: { label: t('sec.hintOpen'), run: () => ctx.security() } });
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
  session: () => { const w = activeW(); return w ? w.session : null; },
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
  renderWinCtl();
  renderMenus();
  renderDock();
  syncRemoteApps();
  syncTaskbar();
  syncKeys();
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
    items.push({ label: s.title, tile: connTile(s.conn), hint: s.stateText, run: () => { w.minimized ? restoreWin(w) : focusWin(w); } });
  }
  items.push({ sep: true }, { label: t('desktop.arrangeSideBySide'), icon: 'grid', run: () => tileSessions(), disabled: sessWins.size < 2 }, { label: t('desktop.arrangeOverlap'), icon: 'restore', run: () => cascadeSessions(), disabled: sessWins.size < 2 });
  showMenu(anchor, items);
}
const fmtClock = () => fmtDate(new Date(), { weekday: 'short', day: 'numeric', month: 'short', hour: '2-digit', minute: '2-digit' });
function tickClock() {
  const c = $('#dkClock', root); if (c) c.textContent = TOUCH || dockSide() !== 'bottom' ? fmtTime(new Date()) : fmtClock();      // Tablet: nur die Uhrzeit, die Leiste braucht den Platz fuer 44-px-Ziele
}

/* =====================================================================
 *  Status der vordersten Sitzung in der Leiste (Punkt 29, bar-status.js rechnet). Die Zahlen der Verbindung kommen aus dem Zaehler der Sitzung (kein eigener Zeitgeber
 *  dafuer), die des Hosts holt ein Takt von 3 s von GET /api/hosts/{id}/status?live=1, nur solange die Leiste zu sehen ist, die Sitzung vorn liegt und ihr Host einen Agenten
 *  mit sysinfo hat. Der Server liest dann alle 3 s vom Agenten, sonst alle 60 s (docs/HOST-AGENT.md).
 * ===================================================================== */
let bsInfo = null, bsInfoFor = null;      // die Werte und der Host, zu dem sie gehoeren
const bsPoll = new HostPoll({ fetchInfo: (id) => ctx.api(`/api/hosts/${id}/status?live=1`), onInfo: (i) => { bsInfo = i; bsInfoFor = bsPoll.hostId; } });
const bsSession = () => (remoteActive() && Sessions.active) || null;
function bsHost(s) { const c = s && ctx.state.connections.find((x) => x.id === s.conn.id); return (c && ctx.state.hosts.find((h) => h.id === c.hostId)) || null; }
function renderBarStatus() {
  const box = root && $('.dk-bs', root); if (!box) return;
  const s = bsSession(), st = s && remoteApi.status();
  if (!st) { box.hidden = true; return; }
  box.hidden = false;
  const hostNow = bsHost(s); if (bsInfoFor !== (hostNow ? hostNow.id : null)) bsInfo = null;      // nach einem Wechsel der Sitzung nicht die Balken des vorigen Hosts zeigen
  const lvl = connLevel(st, Date.now());
  const dot = box.querySelector('.dk-sdot'); dot.className = 'dk-sdot ' + (lvl === 'ok' ? 'ok' : lvl === 'warn' ? 'busy' : 'bad');
  const parts = connParts(st.sample, formatRate);
  box.querySelector('.dk-bs-n').textContent = parts.join(' · ');
  const bars = bsInfo && hostBars(bsInfo), names = { cpu: t('barstat.cpu'), ram: t('barstat.ram'), disk: t('barstat.disk') }, tip = [statusLine(st)];
  const box2 = box.querySelector('.dk-bs-b'); box2.hidden = !bars;
  for (const k of ['cpu', 'ram', 'disk']) {
    const m = box.querySelector(`.dk-mb[data-k="${k}"]`), v = bars ? bars[k] : null;
    m.hidden = v === null; m.className = 'dk-mb ' + levelOf(v) + (bsInfo && bsInfo.stale ? ' stale' : ''); m.firstElementChild.style.width = (v || 0) + '%';
    if (v !== null) tip.push(`${names[k]} ${v} %`);
  }
  box.title = tip.join(' · ');
}
/** Die Leiste ist wirklich zu sehen: nicht eingefahren (Dock automatisch oder eingeklappt) und kein immersives Fenster (dort ist die Reihe des Docks ganz weg, auch beim Hereinschieben der Menueleiste) */
const barVisible = () => !!root && !root.classList.contains('dk-folded') && !root.classList.contains('dk-immersive');
function barStatusTick(n) {
  renderBarStatus();
  if (n % 3) return;                                                        // die Verbindung zeigt jede Sekunde, der Host alle 3 s
  const s = bsSession(), h = bsHost(s);
  const watching = !document.hidden && barVisible() && s && wantsLive(h);
  bsPoll.tick(watching ? h.id : null);
}

/* =====================================================================
 *  Immersiv (docs/SHELL-UMBAU.md Punkt 3): ein Fenster einer Verbindung fuellt die ganze Seite, Menueleiste und Dock sind weg; der Browser bleibt im normalen Fenster.
 *  Der Weg hinaus haengt an keiner Taste (die gehoeren dem Fernrechner): die Maus 400 ms am oberen Rand (2 px) oder ein Wischen von oben schiebt die Leiste herein,
 *  mit "Immersiv beenden". Verlaesst die Maus die Leiste, geht sie nach 1 s wieder. Gespeichert als Zustand "immersive" im Arbeitsplatz.
 * ===================================================================== */
const PEEK_EDGE = 2, PEEK_DWELL = 400, PEEK_HIDE = 1000, PEEK_SWIPE = 40;
let immWin = null;
const canImmersive = (w) => !!(w && !w.dialog && (w.session || w.reconnect));
/** Leiste und Dock folgen: nur wenn das immersive Fenster auf dieser Arbeitsflaeche sichtbar ist */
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
 *  Es loest dasselbe contextmenu-Ereignis aus, das die Maus ausloest: jede Stelle mit einem Kontextmenue (Titelleiste, Dock, Dateien ...) bekommt es ohne eigenen Code.
 *  Die Fernsitzung (.sv) hat ihre eigenen Gesten (app.js, Tablet-Modus) und bleibt aussen vor, ebenso Textfelder (dort gilt das Menue des Browsers)
 *  und die Linux-Programme im Dock (desktop-remote-apps.js hat schon ein langes Druecken).
 * ===================================================================== */
const LONG_MS = 500;
const PRESS_SKIP = '.sv, .dk-ra-i, .dk-tb, [data-drag], input, textarea, select, [contenteditable="true"]';      // [data-drag]: dort startet langes Druecken das Ziehen (desktop-drag.js)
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
const SWIPE_UP = 24;
function wireDockTouch() {
  let swipe = null;          // Wischen nach oben, das am unteren Rand beginnt (Punkt 12): holt die Insel auch ueber einem Fenster in full
  document.addEventListener('pointerdown', (e) => {
    swipe = null;
    if (e.pointerType !== 'touch' || !autoHide() || !root || root.hidden || immWin) return;
    const side = dockSide(), ti = taskbar.inset(), off = side === 'bottom' ? ti.bottom : side === 'left' ? ti.left : ti.right;
    if (atEdge(side, { x: e.clientX, y: e.clientY }, { w: innerWidth, h: innerHeight }, TOUCH_EDGE, off)) { swipe = { id: e.pointerId, x: e.clientX, y: e.clientY }; if (!fullOn) showDock(); return; }      // ohne full reicht wie bisher ein Tippen
    if (dockShown && !(e.target.closest && e.target.closest('.dk-dockrow, .dk-menu, .dk-launch')) && !hideTimer) hideTimer = setTimeout(hideDock, HIDE_DELAY);
  }, true);
  document.addEventListener('pointermove', (e) => { if (swipe && e.pointerId === swipe.id && swipeIn(dockSide(), { x: swipe.x, y: swipe.y }, { x: e.clientX, y: e.clientY }, { w: innerWidth, h: innerHeight }, innerWidth + innerHeight, SWIPE_UP)) { swipe = null; showDock(); } }, true);
  document.addEventListener('pointerup', () => { swipe = null; }, true);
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
 *  Die Fenster der anderen Flaechen sind versteckt wie minimierte (eine Sitzung bleibt verbunden und pausiert), der Dock zeigt nur die aktuelle.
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
  spaces = r.model; switchSpace(r.id); ws?.changed();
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
  const save = () => { const m = renameSpace(spaces, id, input.value); if (!m) { input.focus(); return false; } spaces = m; ws?.changed(); return true; };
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
/* =====================================================================
 *  Dock
 * ===================================================================== */
/* Der Dock (docs/SHELL-UMBAU.md Punkt 10 bis 12): immer eine schwebende Insel in der Mitte, so breit wie ihr Inhalt. Links der Launcher mit der Suche, in der Mitte
 * die Apps von JulOS, die offenen Sitzungen unter ihrer Verbindung und die Linux-Programme der Sitzung (alle in voller Groesse), rechts Kontrollzentrum, Glocke und Uhr.
 * Steht ein Fenster in full vorn, geht die Insel in jedem Modus weg und kommt am unteren Rand wieder (dockAway in desktop-apps.js). */
function buildDock() {
  const row = el('div', 'dk-dockrow');
  const dock = el('nav', 'dk-dock'); dock.setAttribute('aria-label', t('desktop.dock')); dock.dataset.lead = 'julos';
  const left = el('div', 'dk-dl');
  const launch = dockItem('launcher', t('desktop.launcher')); launch.dataset.launcher = '1';
  left.append(launch);
  const jo = el('div', 'dk-jo'); jo.setAttribute('role', 'group'); jo.setAttribute('aria-label', t('desktop.julosApps'));
  const hb = el('div', 'dk-hb'); hb.id = 'dkHostBar'; hb.hidden = true; hb.setAttribute('role', 'group'); hb.setAttribute('aria-label', t('hostlist.barGroup'));
  // Startmenue der VM (Punkt 30): ganz links in der Mitte (bei einem Dock am Rand oben), nur mit der Sitzung, deren Agent die Programme kennt
  const startBtn = btn('dk-ic dk-start-btn', ic('grid'), t('start.label')); startBtn.hidden = true; startBtn.dataset.panel = 'start'; startBtn.title = t('start.label');
  startBtn.addEventListener('click', () => openStart(startBtn));
  const mid = el('div', 'dk-dm'); mid.append(startBtn, jo, rapps.el, hb);
  const right = el('div', 'dk-dr');
  // Kontrollzentrum (Punkt 6) und Mitteilungen (Punkt 7, Glocke mit der Zahl der ungelesenen), dann die Uhr
  const cc = btn('dk-ic', ic('toggles'), t('centre.title')); cc.dataset.panel = 'cc'; cc.title = t('centre.title'); cc.addEventListener('click', () => openControl(cc));
  const bell = btn('dk-ic dk-bell', ic('bell') + '<span class="dk-badge" hidden></span>', t('notices.title')); bell.id = 'dkBell'; bell.dataset.panel = 'nc'; bell.title = t('notices.title');
  bell.addEventListener('click', () => openNotices(bell));
  const clock = el('div', 'dk-clock'); clock.id = 'dkClock';
  // Status der vordersten Sitzung (Punkt 29): Punkt, Bilder/s, Reaktion, Datenrate und dünne Balken für Last, Speicher, Platte des Hosts; ein Klick öffnet das Kontrollzentrum
  const bs = btn('dk-bs', '<span class="dk-sdot"></span><span class="dk-bs-n"></span><span class="dk-bs-b"><i class="dk-mb" data-k="cpu"><b></b></i><i class="dk-mb" data-k="ram"><b></b></i><i class="dk-mb" data-k="disk"><b></b></i></span>', t('barstat.label'));
  bs.hidden = true; bs.dataset.panel = 'cc'; bs.addEventListener('click', () => openControl(bs));      // data-panel: ein zweiter Klick schliesst das Kontrollzentrum, statt es nach dem Schliessen neu zu oeffnen
  right.append(bs, cc, bell, clock);
  dock.append(left, mid, right);
  dock.addEventListener('contextmenu', (e) => {
    if (e.target.closest('.dk-dr')) return;
    e.preventDefault();
    const b = e.target.closest('.dk-jo .dk-di[data-tok]');
    if (!b) dockMenu(dock);
    else if (b.dataset.conn && connWins(b.dataset.conn).length) connMenu(b.dataset.conn, b);
    else entryMenu(tokenEntry(b.dataset.tok), b, 'above');
  });
  dock.addEventListener('focusin', showDock);
  row.append(dock);
  return row;
}
/** Ein Eintrag im Dock: die Kachel der App (Stil C), Punkt fuer "laeuft", Tooltip */
function dockItem(id, name) {
  const img = IMAGE_TILES.has(id);
  const b = btn(img ? 'dk-di dk-img' : 'dk-di dk-at', `${img ? symHtml('app', id) : appGlyph(appTile(id).glyph)}<span class="dk-dot"></span><span class="dk-tip"></span>`, name);
  b.querySelector('.dk-tip').textContent = name; b.dataset.dock = id; b.dataset.tok = id; b.style.setProperty('--at', appTile(id).tone);
  b.addEventListener('click', () => dockClick(id, b));
  return b;
}
/* ---------- Angeheftet (Punkt 11 und 13): Apps von JulOS, Verbindungen ("c:<Kennung>") und Apps der Familie ("f:<Kennung>"), in der Einstellung dock.pins
 * unter dem Schluessel "julos", neben den Linux-Programmen je Verbindung. Die Reihenfolge ist die der Person (Ziehen im Dock). ---------- */
let appPinList = appPins(undefined);
const appShown = (id) => { const a = appById(id); return !!a && !a.soon && (!a.mod || !!modules[a.mod]); };
function setAppPins(list) {
  appPinList = list;
  const next = { ...raPins };
  if (list.length) next[PINS_KEY] = list; else delete next[PINS_KEY];        // leer: beim naechsten Laden gelten wieder die Standard-Apps
  if (!validPins(next)) { notify(t('dock.raPinsFull')); return; }
  raPins = next; renderDock();
  ctx.api('/api/settings/dock.pins', Object.keys(next).length ? { method: 'PUT', body: { value: next } } : { method: 'DELETE' }).catch(() => notify(t('dock.raPinsFail')));
}

/* ---------- Eintraege (Punkt 13): eine App von JulOS (k 'a'), eine Verbindung ('c') oder eine App der Familie ('f'); dieselben auf dem Desktop, im Dock und in der App "Apps" ---------- */
const entryToken = (e) => (e.k === 'a' ? e.id : e.k + ':' + e.id);
const tokenEntry = (tok) => (/^[cf]:/.test(tok) ? { k: tok[0], id: tok.slice(2) } : { k: 'a', id: tok });
const connById = (id) => ctx.state.connections.find((c) => c.id === id) || null;
const familyById = (id) => family.find((f) => f.id === id) || null;
/** Name und Kachel eines Eintrags, oder null, wenn es ihn hier nicht (mehr) gibt (geloeschte Verbindung, ausgeschaltetes Modul ...) */
function entryInfo(e) {
  if (e.k === 'a') { const a = appById(e.id); return a && appShown(e.id) ? { name: a.name, tile: (cls) => appTileHtml(e.id, cls) } : null; }
  if (e.k === 'c') { const c = connById(e.id); if (!c) return null; const a = appOf(c); return { name: c.name, tile: (cls) => tile(a.g, a.ic, cls) }; }
  const f = familyById(e.id); return f ? { name: f.name, tile: (cls) => familyTileHtml(f, ctx.esc, cls) } : null;
}
function openEntry(e, anchor) {
  if (e.k === 'a') runApp(e.id, anchor);
  else if (e.k === 'c') connClick(e.id, anchor, true);
  else openFamily(e.id);
}
/** Rechtsklick auf einen Eintrag (Dock, Desktop, Launcher, App "Apps"): oeffnen, ins Dock, auf den Desktop; extra: was nur dort gilt */
function entryMenu(e, anchor, pos = 'below', extra = []) {
  const info = entryInfo(e); if (!info) return;
  const tok = entryToken(e), pinned = appPinList.includes(tok), onDesk = deskHas(e);
  showMenu(anchor, [{ cap: info.name }, { label: t('desktop.open'), tile: info.tile('dk-mic'), run: () => openEntry(e, anchor) },
    { label: pinned ? t('desktop.unpinDock') : t('desktop.pinDock'), icon: pinned ? 'x' : 'plus', run: () => setAppPins(toggleAppPin(appPinList, tok)) },
    { label: onDesk ? t('desktop.offDesktop') : t('desktop.onDesktop'), icon: onDesk ? 'x' : 'plus', run: () => (onDesk ? removeDeskIcon(e) : addDeskIcon(e)) },
    ...(e.k === 'f' ? familyChoices(e.id) : []), ...extra, ...(pos === 'above' ? [{ sep: true }, { cap: t('desktop.dock') }, ...dockItems()] : [])], pos);
}
const appMenu = (id, anchor, pos) => entryMenu({ k: 'a', id }, anchor, pos);
function applyModules() {
  if (!root) return;
  renderDock(); renderDesk(); refreshApps('apps');
  if (launcher) closeLauncher();
}
function dockClick(id, anchor) {
  if (id === 'launcher') return launcher ? closeLauncher() : openLauncher();
  closeLauncher();
  runApp(id, anchor);
}
/** Welche App ein Fenster ist (fuer den Punkt im Dock): die Fenster der Apps heissen wie ihre App, Sitzungen nach ihrer Art (Desktop, Terminal, Claude ...) */
/** Die Kennung, unter der eine Sitzung im Dock steht: ihre Verbindung (Quick Connect ohne Kennung: die Sitzung selbst) */
const connKey = (w) => (w.session ? w.session.conn.id || 's:' + w.session.id : w.reconnect ? w.reconnect.connId : null);
let dockKey = '';
function renderDock() {
  if (!root) return;
  const jo = $('.dk-jo', root); if (!jo) return;
  const state = {}, conns = new Map();
  for (const w of wins.values()) {
    if (w.dialog || !inSpace(w)) continue;          // der Dock zeigt nur, was auf dieser Arbeitsflaeche laeuft
    const ck = connKey(w);
    if (ck) { if (!conns.has(ck)) conns.set(ck, []); conns.get(ck).push(w); continue; }
    if (appById(w.id)) state[w.id] = w;
    else if (w.id.startsWith('fam:')) state['f:' + w.id.slice(4)] = w;          // eine App der Familie im Fenster von JulOS
  }
  // angeheftete zuerst (Apps, Verbindungen, Apps der Familie in der Reihenfolge der Person), dann offene Apps, dann offene Verbindungen, die nicht angeheftet sind
  const shown = (tok) => !!entryInfo(tokenEntry(tok));
  const toks = dockApps(appPinList, Object.keys(state), shown);
  for (const k of conns.keys()) if (!toks.includes('c:' + k)) toks.push('c:' + k);
  const connOf = (k) => { const list = conns.get(k); return connById(k) || (list && list[0].session ? list[0].session.conn : { id: k, name: list ? list[0].opts.title : '' }); };
  const key = toks.map((tok) => tok + (appPinList.includes(tok) ? '+' : '') + (tok.startsWith('c:') ? '=' + connOf(tok.slice(2)).name + '|' + ((conns.get(tok.slice(2)) || [])[0]?.opts.icon || '') : '')).join();
  if (key !== dockKey) {
    dockKey = key;
    jo.replaceChildren(...toks.map((tok) => {
      const b = tok.startsWith('c:') ? connItem(tok.slice(2), connOf(tok.slice(2))) : tok.startsWith('f:') ? familyItem(familyById(tok.slice(2))) : dockItem(tok, appById(tok).name);
      b.dataset.tok = tok;
      if (appPinList.includes(tok)) { b.classList.add('pin'); b.dataset.drag = 'dock'; }        // angeheftete lassen sich ziehen (Punkt 13)
      return b;
    }));
  }
  for (const b of jo.querySelectorAll('.dk-di')) {
    const list = b.dataset.conn ? conns.get(b.dataset.conn) || [] : state[b.dataset.tok] ? [state[b.dataset.tok]] : [];
    b.classList.toggle('run', list.length > 0); b.classList.toggle('hid', list.length > 0 && list.every((w) => w.minimized));
    b.classList.toggle('act', list.some((w) => !w.minimized && w.el.classList.contains('active')));
  }
  syncFullFront();
  renderBarMid();
}
/** Eine Verbindung im Dock: ihr Symbol und ihre Farbe wie auf ihrer Kachel, ihr Name als Tooltip (keine allgemeine App "Desktop", Punkt 12) */
function connItem(key, conn) {
  const a = appOf(conn);
  const pic = hasPicture(a.ic);
  const b = btn(pic ? 'dk-di dk-img dk-conn' : 'dk-di dk-at dk-conn', `${pic ? pictureHtml(a.ic) : ic(a.ic)}<span class="dk-dot"></span><span class="dk-tip"></span>`, conn.name);
  b.querySelector('.dk-tip').textContent = conn.name; b.dataset.conn = key; if (!pic) b.style.setProperty('--at', a.g[1]);
  b.addEventListener('click', () => connClick(key, b));
  return b;
}
/** Eine App der Familie im Dock: ihre Kachel mit Buchstaben; ein Klick oeffnet sie */
function familyItem(f) {
  const b = btn('dk-di dk-famdi', familyTileHtml(f, ctx.esc, 'dk-ti') + '<span class="dk-dot"></span><span class="dk-tip"></span>', f.name);
  b.querySelector('.dk-tip').textContent = f.name;
  b.addEventListener('click', () => openFamily(f.id));
  return b;
}
const connWins = (key) => [...wins.values()].filter((w) => !w.dialog && inSpace(w) && connKey(w) === key);
/** Klick: ein Fenster kommt zurueck, das aktive wird minimiert, ein anderes kommt nach vorn; mehrere Sitzungen dieser Verbindung: die Liste; keine: verbinden (angeheftet, Desktop) */
function connClick(key, anchor, fromDesk = false) {
  closeLauncher();
  const list = connWins(key);
  if (!list.length) { const c = connById(key); if (c) ctx.connect(c); return; }
  if (list.length > 1) { showMenu(anchor, connWinItems(list), fromDesk ? 'below' : 'above'); return; }
  const w = list[0];
  if (w.minimized) restoreWin(w); else if (w.el.classList.contains('active') && !fromDesk) minimizeWin(w); else focusWin(w);
}
const connWinItems = (list) => list.map((w) => ({ label: w.el.getAttribute('aria-label') || w.opts.title, tile: w.opts.icon, hint: w.minimized ? t('desktop.minimized') : w.session ? w.session.stateText : '', run: () => (w.minimized ? restoreWin(w) : focusWin(w)) }));
/** Rechtsklick auf eine offene Verbindung: ihre Sitzungen, bei einer auch das Fenstermenue, dann Dock und Desktop */
function connMenu(key, anchor) {
  const list = connWins(key); if (!list.length) return;
  const e = { k: 'c', id: key }, tok = 'c:' + key, pinned = appPinList.includes(tok);
  showMenu(anchor, [{ cap: list[0].opts.title }, ...connWinItems(list), ...(list.length === 1 ? [{ sep: true }, ...wm.menuItems(list[0])] : []),
    ...(connById(key) ? [{ sep: true }, { label: pinned ? t('desktop.unpinDock') : t('desktop.pinDock'), icon: pinned ? 'x' : 'plus', run: () => setAppPins(toggleAppPin(appPinList, tok)) },
      { label: deskHas(e) ? t('desktop.offDesktop') : t('desktop.onDesktop'), icon: deskHas(e) ? 'x' : 'plus', run: () => (deskHas(e) ? removeDeskIcon(e) : addDeskIcon(e)) }] : [])], 'above');
}
/** Ein Fenster in full vorn (fullFront): im Modus "automatisch" ist der Dock weg, bis der Rand ihn holt; "immer" zeigt ihn weiter, das Fenster endet darueber (Punkt 13) */
let fullOn = false;
function syncFullFront() {
  const on = !!fullFront();
  if (on === fullOn) return;
  fullOn = on;
  clearTimeout(edgeTimer); clearTimeout(hideTimer); edgeTimer = hideTimer = null;
  if (dockMode === 'auto') dockShown = false;
  applyDock();
}
const autoHide = () => dockMode === 'auto';
/** Die Mitte der vollen Leiste (Punkt 18): bei den Hosts die Hosts, die Aufmerksamkeit brauchen (hostlist.js barHosts); sonst nichts, Sitzungen fuellen sie mit ihren Fenstern (Linux-Programme) */
function renderBarMid() {
  const box = root && $('#dkHostBar', root); if (!box) return;
  const f = fullFront();
  const hosts = f && f.id === 'hosts' ? barHosts(ctx.state.hosts, overview.rows) : { items: [], more: 0 };
  box.hidden = !hosts.items.length;
  const sig = JSON.stringify(hosts);
  if (box.dataset.sig === sig) return;
  box.dataset.sig = sig;
  box.replaceChildren(...hosts.items.map((h) => {
    const b = btn('dk-hb-i ' + h.tone, `<span class="dk-hb-d"></span><span class="dk-hb-n"></span>`, h.name);
    b.querySelector('.dk-hb-n').textContent = h.name; b.title = h.name + ': ' + [t('hostlist.barReason0'), t('hostlist.barReason1'), t('hostlist.barReason2'), t('hostlist.barReason3')][h.rank];
    b.addEventListener('click', () => { const host = ctx.state.hosts.find((x) => x.id === h.id); if (host) openHost(host); });
    return b;
  }), ...(hosts.more ? [Object.assign(el('span', 'dk-hb-more'), { textContent: t('hostlist.barMore', { n: hosts.more }) })] : []));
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
    if (old) { old.setDockWatch(false); old.setPanelCut(false); }       // die Leiste der VM steht wieder im Bild dieser Sitzung
    raSess = next; raPrev = []; rapps.close();
    if (next) {
      next.setDockWatch(true);
      // Punkt 18: die Leiste der VM wird aus dem Bild geschnitten (Arbeitsbereich vom Agenten 0.12.0), statt sie am Rechner per xfconf auszublenden (frueher "Apps-Modus" vom Dock aus)
      next.setPanelCut(true);
      next.loadApps().then(() => { if (raSess === next) renderRemoteApps(); });
    }
  }
  renderRemoteApps();
}
function renderRemoteApps() {
  const s = raSess;
  if (!rapps) return;
  const sb = root && $('.dk-start-btn', root); if (sb) sb.hidden = !s;
  if (!s) { rapps.update({ entries: [] }); applyBarLayout(barLayout(0, false)); return; }
  const groups = groupWindows(s.W.list, s.W.apps, raPins[s.conn.id] || [], raPrev);
  raPrev = groups.map((e) => e.key);
  const entries = windowEntries(groups);          // je Fenster ein Eintrag (Punkt 18), ueber 10 Fenster je Programm einer
  rapps.update({ host: s.title || s.conn.name || '', entries, dim: !raFocused(s) });
  applyBarLayout(barLayout(entries.length, raFocused(s)));
}
/** Wer in der Mitte vorn steht (barLayout): nur zur Kennzeichnung; geschrumpft wird nichts mehr (Punkt 12, alle Symbole in voller Groesse) */
function applyBarLayout(l) {
  const dock = root && $('.dk-dock', root); if (!dock) return;
  dock.dataset.lead = l.lead;
}
/** Das Sitzungsfenster nach vorn (ein Klick im Dock gilt dem Fern-Desktop, also soll man ihn auch sehen) */
function raFront(s) { const w = sessWins.get(s.id); if (!w) return; if (w.minimized) restoreWin(w); else if (!raFocused(s)) focusWin(w); }
function setPins(list, sess = raSess) {
  const s = sess; if (!s) return;
  const next = { ...raPins };
  if (list.length) next[s.conn.id] = list; else delete next[s.conn.id];
  if (!validPins(next)) { notify(t('dock.raPinsFull')); return; }
  raPins = next; renderRemoteApps();
  ctx.api('/api/settings/dock.pins', Object.keys(next).length ? { method: 'PUT', body: { value: next } } : { method: 'DELETE' }).catch(() => notify(t('dock.raPinsFail')));
}
function loadPins() {
  ctx.api('/api/settings').then((d) => {
    const p = d && d.settings && d.settings['dock.pins']; raPins = validPins(p) ? p : {};
    appPinList = appPins(raPins[PINS_KEY]);
    desk = cleanIcons(d && d.settings && d.settings['desktop.icons']); deskLoaded = true; pruneDesk();
    const lib = d && d.settings && d.settings['apps.library'];
    library = { family: Array.isArray(lib?.family) ? lib.family : [], modulesOff: Array.isArray(lib?.modulesOff) ? lib.modulesOff : [], open: lib && lib.open && typeof lib.open === 'object' ? lib.open : {} };
    modules = effectiveModules(); applyModules(); renderRemoteApps();
  }, () => { /* ohne Server bleiben die Pins leer, die Apps die Standard-Apps */ });
}
const RA_TEXT = {
  group: () => t('dock.raGroup'), entry: (v) => tp('dock.raEntry', v.n, { name: v.name }), entryPinned: (v) => t('dock.raEntryPinned', v),
  window: (v) => t('dock.raWindow', v), minimize: () => t('dock.raMinimize'),
  closeWindow: (v) => t('dock.raCloseWindow', v), pin: () => t('dock.raPin'), unpin: () => t('dock.raUnpin'), newWindow: () => t('dock.raNewWindow'),
  left: () => t('dock.raLeft'), right: () => t('dock.raRight'), untitled: () => t('dock.raUntitled'),
};
function buildRemoteApps() {
  const pins = () => (raSess && raPins[raSess.conn.id]) || [];
  return createRemoteApps({
    layer: root,
    text: (key, v = {}) => RA_TEXT[key] ? RA_TEXT[key](v) : '',
    glyph: (n) => ic(n),
    genericIcon: `<span class="dk-ti dk-at" style="--at:${NEUTRAL[1]}">${appGlyph(NEUTRAL[0])}</span>`,
    actions: {
      side: () => dockSide(),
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

/* ---------- Startmenue der VM (Punkt 30; start-menu.js rechnet, desktop-start.js zeichnet) ---------- */
const START_TEXT = {
  title: tk('start.title'), search: tk('start.search'), pinned: tk('start.pinned'), recent: tk('start.recent'), all: tk('start.all'), empty: tk('start.empty'), loading: tk('start.loading'),
  noResult: tk('start.noResult'), pin: tk('start.pin'), unpin: tk('start.unpin'),
  'group.office': tk('start.group.office'), 'group.internet': tk('start.group.internet'), 'group.graphics': tk('start.group.graphics'), 'group.media': tk('start.group.media'),
  'group.dev': tk('start.group.dev'), 'group.games': tk('start.group.games'), 'group.system': tk('start.group.system'), 'group.tools': tk('start.group.tools'),
  'group.science': tk('start.group.science'), 'group.other': tk('start.group.other'),
};
let startMenu = null;
/** Zuletzt ueber JulOS gestartet: je Verbindung im Browser (der Agent kennt nur, was er gestartet hat, nicht was in der VM von Hand gestartet wurde) */
const recentKey = (s) => 'pd.start.recent.' + s.conn.id;
function readRecent(s) { try { return cleanRecent(JSON.parse(localStorage.getItem(recentKey(s)))); } catch { return []; } }
function openStart(anchor) {
  if (startMenu && menuEl === startMenu.el) { closeMenu(); startMenu = null; return; }
  const s = raSess; if (!s) return;
  let recent = readRecent(s);
  const pinnedNow = () => raPins[s.conn.id] || [];
  const menu = createStartMenu({
    apps: s.W.apps || null, pinned: pinnedNow(), recent, text: (k, v) => t(START_TEXT[k], v), glyph: (n) => ic(n),
    genericIcon: `<span class="dk-ti dk-at" style="--at:${NEUTRAL[1]}">${appGlyph(NEUTRAL[0])}</span>`,
    actions: {
      launch: (a) => {
        recent = addRecent(recent, a.id); try { localStorage.setItem(recentKey(s), JSON.stringify(recent)); } catch { /* ohne Speicher keine Liste */ }
        closeMenu(); startMenu = null; raFront(s); s.launchApp(a);
      },
      togglePin: (a) => {
        const list = pinnedNow();
        if (!list.includes(a.id) && list.length >= PIN_LIMITS.ids) { notify(t('dock.raPinsFull')); return; }
        setPins(togglePin(list, a.id), s); menu.update({ pinned: pinnedNow() });
      },
    },
  });
  startMenu = menu;
  showPanel(anchor, menu.el);
  if (dockSide() === 'bottom') { const w = menu.el.offsetWidth; menu.el.style.left = clamp(anchor.getBoundingClientRect().left, 8, innerWidth - w - 8) + 'px'; }      // links bündig mit dem Knopf
  menu.focus();
  if (!s.W.apps) s.loadApps().then(() => { if (menuEl === menu.el) menu.update({ apps: s.W.apps || [] }); });
}

/* ---------- Dock: drei Modi (localStorage "pd.dockMode"): auto = erscheint am unteren Rand (Standard), always = immer sichtbar, toggle = per Knopf einklappbar ---------- */
const DOCK_MODES = [['auto', t('desktop.dockAuto')], ['always', t('desktop.dockAlways')], ['toggle', t('desktop.dockToggle')]];
const EDGE_PX = 6, EDGE_DWELL = 300, HIDE_DELAY = 700;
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
/** Die Insel (Punkt 11 und 12) schwebt mit Abstand ueber dem Rand */
const ISLAND_GAP = 10;
/** Mit einem Fenster in full vorn ist der Dock die volle Leiste (Punkt 18): ohne Abstand zum Rand, das Fenster endet direkt darueber */
const dockTop = () => dockHeight(dockSize()) + (fullOn ? 0 : ISLAND_GAP);
/** Der Rand des Docks (Punkt 19): unten, links oder rechts; auf dem Tablet gibt es links nicht */
const SIDE_LABEL = { bottom: tk('set.sideBottom'), left: tk('set.sideLeft'), right: tk('set.sideRight') };
const dockSide = () => effectiveSide(getAppearance().dock.side, TOUCH);
/** Platz, den der Dock dauerhaft freihaelt (px): nur im Modus immer, eingeklappbar offen (Griff, wenn zu) */
const dockReservePx = () => (dockMode === 'always' || (dockMode === 'toggle' && !dockCollapsed) ? dockTop() : dockMode === 'toggle' ? 30 : 0);
/** Platz am unteren Rand (Hoehe), den maximierte und full-Fenster freihalten: der Dock nur, wenn er unten steht, dazu die Taskleiste der VM */
function dockReserve() { return (dockSide() === 'bottom' ? dockReservePx() : 0) + (taskbar ? taskbar.inset().bottom : 0); }
/** Was der Dock an der linken und rechten Seite freihaelt (px) */
const dockSideReserve = () => { const i = dockInset(dockSide(), dockReservePx()); return { l: i.l, r: i.r }; };
function applyDock() {
  const dock = $('.dk-dockrow', root), knob = $('.dk-knob', root); if (!dock) return;
  const away = dockAway({ mode: dockMode, shown: dockShown, collapsed: dockCollapsed });
  dock.classList.toggle('away', away); root.classList.toggle('dk-folded', away);      // eingeklappt: unten ist nichts, der Rand holt den Dock
  root.classList.toggle('dk-fullfront', fullOn); dock.classList.toggle("bar", fullOn);
  knob.hidden = dockMode !== 'toggle'; knob.classList.toggle('closed', dockCollapsed);
  knob.setAttribute('aria-label', dockCollapsed ? t('desktop.dockExpand') : t('desktop.dockCollapse')); knob.setAttribute('aria-expanded', dockCollapsed ? 'false' : 'true');
  root.style.setProperty('--dk-reserve', dockReserve() + 'px');
  root.style.setProperty('--dk-dock-h', dockHeight(dockSize()) + 'px');        // Hoehe des Docks (Groesse unter Darstellung, Tablet gross)
  root.style.setProperty('--dk-dock-gap', (fullOn ? 0 : ISLAND_GAP) + 'px');
  const botGap = dockSide() === 'bottom' ? dockTop() : 12;      // Abstand der Hinweise und Meldungen vom unteren Rand: nur ein Dock unten schiebt sie nach oben (Punkt 19)
  root.style.setProperty('--dk-dock-top', dockTop() + 'px'); root.style.setProperty('--dk-dock-bot', botGap + 'px'); document.documentElement.style.setProperty('--dk-dock-top', botGap + 'px');                   // vom unteren Rand bis zur Oberkante des Docks: Launcher und Hinweise stehen darueber
  const ti = taskbar ? taskbar.inset() : { top: 0, right: 0, bottom: 0, left: 0 };       // Platz, den die Taskleiste der VM belegt (desktop-taskbar.js)
  const sr = dockSideReserve();      // ein Dock links oder rechts macht den Rand fuer maximierte Fenster wie eine Taskleiste frei (desktop.css rechnet --dk-tb-l und -r ein)
  root.style.setProperty('--dk-vm-l', ti.left + 'px'); root.style.setProperty('--dk-vm-r', ti.right + 'px');      // nur die Taskleiste der VM, ohne den Dock
  for (const [k, v] of [['t', ti.top], ['r', ti.right + sr.r], ['b', ti.bottom], ['l', ti.left + sr.l]]) root.style.setProperty('--dk-tb-' + k, v + 'px');
  root.dataset.side = dockSide(); dock.dataset.side = dockSide(); tickClock();
  root.dataset.dock = dockMode;
  const deskKey = dockTop() + dockSide();
  if (deskKey !== deskTop) { deskTop = deskKey; renderDesk(); }      // nur wenn sich die Flaeche der Symbole aendert (ein Neuzeichnen mitten im Ziehen verloere das Element)
}
let deskTop = '';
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
  renderDock();          // die offenen Verbindungen im Dock tragen dieselben Symbole
  refreshApps();
}
function showDock() { if (!autoHide()) return; clearTimeout(hideTimer); hideTimer = null; if (!dockShown) { dockShown = true; applyDock(); } }       // auch ein schon geplantes Ausblenden entfaellt (Tastaturfokus im Dock)
function hideDock() {
  hideTimer = null;
  if (!autoHide() || !dockShown) return;
  if (dragging) { hideTimer = setTimeout(hideDock, HIDE_DELAY); return; }     // waehrend des Ziehens bleibt der Dock als Ziel
  if (launcher || (menuEl && !menuOwner)) { hideTimer = setTimeout(hideDock, HIDE_DELAY); return; }   // Menue oder Launcher vom Dock offen: dableiben
  dockShown = false; applyDock();
}
/** Hover am Rand: nur ein schmaler Streifen (6 px) unten und nur nach kurzer Verweilzeit; ohne gedrueckte Taste, damit Ziehen im Fernbild nichts ausloest.
 *  Kein eigenes Element ueber dem Fenster, das Fernfenster bekommt die Maus bis zum letzten Pixel. */
function wireDockHover() {
  document.addEventListener('pointermove', (e) => {
    if (!autoHide() || !root || root.hidden || immWin) return;          // immersiv: kein Dock; mit einem Fenster in full vorn holt der Rand den Dock in jedem Modus
    const side = dockSide(), ti = taskbar.inset(), edge = atEdge(side, { x: e.clientX, y: e.clientY }, { w: innerWidth, h: innerHeight }, EDGE_PX, side === 'bottom' ? ti.bottom : side === 'left' ? ti.left : ti.right) && !(e.target.closest && e.target.closest('.dk-tb'));      // mit Taskleiste unten: der schmale Streifen ueber ihr ist der Rand, nicht sie selbst
    const keep = edge || (e.target.closest && e.target.closest('.dk-dockrow, .dk-menu, .dk-launch'));
    if (dockShown) {
      if (keep) { clearTimeout(hideTimer); hideTimer = null; } else if (!hideTimer) hideTimer = setTimeout(hideDock, HIDE_DELAY);
    } else if (edge && e.buttons === 0) { if (!edgeTimer) edgeTimer = setTimeout(() => { edgeTimer = null; showDock(); }, EDGE_DWELL); }
    else { clearTimeout(edgeTimer); edgeTimer = null; }
  }, true);
  document.documentElement.addEventListener('mouseleave', () => { clearTimeout(edgeTimer); edgeTimer = null; if (autoHide() && dockShown && !hideTimer) hideTimer = setTimeout(hideDock, HIDE_DELAY); });
}
/** Die Eintraege des Dock-Menues (Modus waehlen, einklappen) */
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
  if (APP_WINS[id]) return openApp(id);
  if (id === 'files') return openFiles();
  if (a && a.mod) return modules[a.mod] ? openModule(id) : notify(t('desktop.moduleOff', { name: a.name }));
  if (id === 'claude' || id === 'codex') return ctx.program(id, (list) => chooseProgram(id, list, anchor));
}

/** Mehrere Kacheln mit diesem Programm: Menue zur Auswahl (ein Tipp auf "Claude" oeffnet sonst direkt). */
function chooseProgram(id, list, anchor) {
  showMenu(anchor, [{ cap: t('desktop.connectKindTo', { kind: appById(id).name }) }, ...list.map((c) => ({ label: c.name, tile: connTile(c), hint: Sessions.find(c.id).length ? t('desktop.nOpen', { n: Sessions.find(c.id).length }) : c.host, run: () => ctx.connect(c) }))],
    anchor && anchor.classList.contains('dk-di') ? 'above' : 'below');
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
  for (const a of shownApps()) if (!a.mod) items.push({ group: 'programs', label: a.name, keys: [a.sub].filter(Boolean), sub: a.soon ? t('desktop.soonAvail') : a.sub || t('desktop.program'), app: a.id, soon: a.soon, run: (anchor) => runApp(a.id, anchor) });
  if (s && s.W.apps) for (const a of s.W.apps) items.push({ group: 'programs', label: a.name, keys: [a.id], sub: s.title, img: a.icon, run: () => { raFront(s); s.launchApp({ id: a.id, name: a.name }); } });
  for (const c of ctx.state.connections) items.push({ group: 'connections', label: c.name, keys: [c.host, subName(c)], sub: subName(c), g: appOf(c).g, ic: appOf(c).ic, run: () => ctx.connect(c) });
  for (const h of ctx.state.hosts) items.push({ group: 'hosts', label: h.name, keys: [h.hostname].filter(Boolean), sub: stateText(!!h.online), g: hostIconFor(h).g, ic: hostIconFor(h).key, run: () => openHost(h) });
  for (const a of shownApps()) if (a.mod) items.push({ group: 'services', label: a.name, keys: [a.sub].filter(Boolean), sub: a.sub || '', app: a.id, run: (anchor) => runApp(a.id, anchor) });
  for (const e of settingsEntries(GROUPS, 'desktop', { de: DE, en: EN }, t, (g) => rowsFor(g, 'desktop', rowOpts()))) items.push({ ...e, app: 'settings', run: () => openSetting(e.id) });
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
  const w = openApp('settings'), row = w.main.querySelector(`[data-row="${id}"]`);
  if (row) scrollInside(w.main, row, true);
  markRow();
}
function markRow() {
  const w = wins.get('settings'), left = rowHl ? rowHl.until - Date.now() : 0;
  if (!w || left <= 0) { rowHl = null; return; }
  const row = w.main.querySelector(`[data-row="${rowHl.id}"]`); if (!row) return;
  row.classList.add('dk-hl'); setTimeout(() => row.classList.remove('dk-hl'), left);
}
/** Symbol eines Treffers: Kachel, Symbol des Fensters oder das Bild des Agenten (nur nach der Pruefung in iconSrc) */
function hitIcon(h) {
  const src = h.img ? iconSrc(h.img) : null;
  if (src) { const img = el('img', 'dk-ti dk-timg'); img.alt = ''; img.src = src; return img; }
  return el('span', 'dk-hic', h.html || (h.app ? appIcon(h.app) : h.g ? tile(h.g, h.ic || 'grid') : appIcon('launcher')));
}
function openLauncher() {
  closeMenu(); closeLauncher();
  const L = el('div', 'dk-launch'); L.setAttribute('role', 'dialog'); L.setAttribute('aria-label', t('desktop.launcherTitle'));
  L.innerHTML = `<h2>${LOGO}<span>${t('desktop.launcherTitle')}</span></h2>
    <label class="dk-q">${ic('search')}<input type="text" placeholder="${t('desktop.searchPlaceholder')}" aria-label="${t('desktop.searchPlaceholder')}" autocomplete="off" spellcheck="false"></label>
    <div class="dk-res"></div>
    <div class="dk-foot"><button type="button" class="dk-b" data-f="signout" aria-label="${t('desktop.signOut')}" title="${t('desktop.signOut')}">${ic('power')}</button><button type="button" class="dk-b" data-f="devices" aria-label="${t('desktop.devices')}" title="${t('desktop.devices')}">${ic('user')}</button></div>`;
  root.appendChild(L); launcher = L; syncKeys();
  // ueber dem Knopf des Launchers: die Insel steht in der Mitte, die Leiste beginnt links
  const lb = $('.dk-di[data-dock="launcher"]', root);
  if (lb) L.style.left = clamp(lb.getBoundingClientRect().left - 10, 8, Math.max(8, root.clientWidth - L.offsetWidth - 8)) + 'px';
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
        const b = btn('dk-app', appIcon(a.id) + '<span class="dk-n"></span>' + (a.soon ? `<span class="dk-tag">${t('desktop.soon')}</span>` : '')); b.querySelector('.dk-n').textContent = a.name;
        if (a.soon) { b.setAttribute('aria-disabled', 'true'); b.title = t('desktop.soonTitle'); }
        b.addEventListener('click', () => { closeLauncher(); runApp(a.id, b); });
        if (!a.soon) b.addEventListener('contextmenu', (e) => { e.preventDefault(); appMenu(a.id, b); });     // im Dock behalten oder entfernen
        g.appendChild(b);
      }
      res.appendChild(g); return;
    }
    const groups = search(q, searchItems());
    // Sieht die Eingabe nach einer Adresse aus: Quick Connect ohne Speichern anbieten (zuletzt, nach den Gruppen)
    const quick = looksLikeAddress(q) ? [{ label: t('desktop.quickConnectTo', { address: q }), sub: t('desktop.withoutSaving'), app: 'connections', run: () => ctx.quick(q) }] : [];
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
 *  Die Apps von JulOS als eigene Fenster (docs/SHELL-UMBAU.md Punkt 11): Verbindungen, Hosts (mit der Seite eines Hosts), System, Einstellungen.
 *  Das fruehere Start-Fenster mit seiner Seitenleiste gibt es nicht mehr; was es oeffnete, oeffnet den Launcher. Jedes Fenster haelt seinen Inhalt in w.main,
 *  renderApp zeichnet ihn neu, ohne dass er nach oben springt. Dateien und die Module haben ihr eigenes Fenster (openFiles, openModule).
 * ===================================================================== */
const APP_WINS = {
  connections: { size: [920, 660], min: [560, 380], render: (m) => renderServices(m) },
  hosts: { size: [1000, 700], min: [600, 400], render: (m, w) => (w.hostId ? renderHostPage(m, w) : renderHosts(m)) },
  apps: { size: [900, 640], min: [520, 380], render: (m) => renderAppsApp(m) },
  system: { size: [780, 600], min: [480, 360], render: (m) => renderSystem(m) },
  settings: { size: [880, 720], min: [560, 400], render: (m) => renderSettings(m) },
};
/** Groesse beim ersten Oeffnen: der Wunsch der App, hoechstens 82 % der Breite und 90 % der freien Hoehe (eine gemerkte Groesse gilt weiter) */
const appSize = (id) => { const a = area(), [w, h] = APP_WINS[id].size; return [Math.min(w, Math.round(a.w * 0.82)), Math.min(h, Math.round(a.h * 0.9))]; };
let appSeq = 0;
/** Oeffnet eine App in ihrem Fenster oder holt es nach vorn */
function openApp(id) {
  let w = wins.get(id);
  if (w) { if (w.minimized) restoreWin(w); else focusWin(w); return w; }
  const spec = APP_WINS[id], n = appSeq++ % 4;          // jedes weitere etwas versetzt, damit sie sich nicht genau decken
  w = createWindow({ id, title: appById(id).name, icon: titleIcon(id), rect: defaultRect(id, ...appSize(id), 28 * n - 42, 22 * n - 20), minW: spec.min[0], minH: spec.min[1], cls: 'dk-appwin',
    onNavigate: (dir) => { if (dir < 0 && w.hostId) hostBack(w); },          // Maustaste 4 auf der Seite eines Hosts: zurueck zur Liste
    onClose: () => { if (id === 'system') { stopOverview(); heimCtl?.destroy(); heimCtl = null; } if (id === 'hosts') ctx.hostPage.unmount(); } });
  w.body.innerHTML = '<div class="dk-main"></div>';
  w.main = $('.dk-main', w.body);
  w.main.addEventListener('click', (e) => onMainClick(e, w));
  w.main.addEventListener('change', onMainChange);
  if (id === 'apps') w.main.addEventListener('contextmenu', (e) => { const t0 = e.target.closest('[data-entry]'); if (!t0) return; e.preventDefault(); libraryMenu(t0); });
  renderApp(id, false);
  openRemembered(w);          // schwebend, ausser die App war zuletzt full (Punkt 12)
  return w;
}
/** Zeichnet den Inhalt einer offenen App neu; keep: an derselben Stelle bleiben */
function renderApp(id, keep = true) {
  const w = wins.get(id); if (!w || !w.main) return;
  const top = w.main.scrollTop;
  if (id === 'system') stopOverview();
  if (id === 'hosts' && !w.hostId) ctx.hostPage.unmount();
  APP_WINS[id].render(w.main, w);
  w.main.scrollTop = keep ? top : 0;
}
/** Die offenen Apps neu zeichnen (ohne Kennungen: alle) */
const refreshApps = (...ids) => { for (const id of ids.length ? ids : Object.keys(APP_WINS)) renderApp(id); };

let heimCtl = null;
function mountHeim(m) {
  const box = m && $('.dk-heim', m); if (!box) return;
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
    const w = wins.get('system');
    if (!w || w.minimized || w.off || document.hidden || !m.isConnected) return;
    try { fillOverview(m, await ctx.api('/api/system/overview')); }
    catch (e) { if (m.isConnected) fillOverview(m, null); if (e && e.status === 401) stopOverview(); }
  };
  tick(); ovTimer = setInterval(tick, 3000);
}
/* =====================================================================
 *  Die App "Apps" (docs/SHELL-UMBAU.md Punkt 13): Bibliothek (was die Person hat) und Store (was dazukommen kann). catalog in desktop-apps.js (getestet) teilt auf.
 *  Module: der Server bestimmt weiter, welche es gibt (docs/MODULES.md, Umgebung); hier schaltet die Person ein angebotenes Modul fuer sich aus und wieder ein
 *  (Einstellung apps.library, modulesOff). Ein Modul, das der Server nicht anbietet, steht im Store nur mit dem Hinweis, wo es eingeschaltet wird.
 *  Apps der Familie: die der Anmelde-Zentrale, die die Person oeffnen darf; "Hinzufuegen" legt sie in die Bibliothek (apps.library, family).
 * ===================================================================== */
const MODULE_APP = { services: 'widgets', caddy: 'caddy', ddns: 'ddns' };
const MODULE_ENV = { services: 'JULOS_SERVICES', caddy: 'JULOS_CADDY', ddns: 'JULOS_DDNS' };
const libEntry = (it) => (it.kind === 'family' ? { k: 'f', id: it.id } : { k: 'a', id: it.kind === 'module' ? MODULE_APP[it.id] : it.id });
function renderAppsApp(m) {
  const c = catalog({ apps: APPS.filter((a) => !a.mod && !a.soon).map((a) => a.id), modules: { services: !!serverModules.services, caddy: !!serverModules.caddy, ddns: !!serverModules.ddns },
    off: library.modulesOff, family, added: library.family });
  const libTile = (it) => {
    const e = libEntry(it), info = it.kind === 'module' ? { name: appById(e.id).name, tile: (cls) => appTileHtml(e.id, cls) } : entryInfo(e);
    if (!info) return '';
    return `<button type="button" class="dk-b dk-app" data-drag="lib" data-entry="${ctx.esc(e.k + ':' + e.id)}"${it.kind === 'module' ? ` data-module="${it.id}"` : ''}>${info.tile('dk-ti')}<span class="dk-n">${ctx.esc(info.name)}</span></button>`;
  };
  const storeRow = (it) => {
    if (it.kind === 'module') {
      const a = appById(MODULE_APP[it.id]), sw = serverModules.switches || {}, forced = (sw.forcedOff || []).includes(it.id);
      // angeboten (nur fuer diese Person aus): wieder an; am Server aus: der Eigentuemer schaltet es dort ein (Punkt 14), sonst nur der Hinweis
      const act = it.available ? `<button type="button" class="dk-b dk-btn pri" data-mod-on="${it.id}">${t('apps.switchOn')}</button>`
        : sw.canSwitch && !forced ? `<button type="button" class="dk-b dk-btn pri" data-mod-server="${it.id}" title="${ctx.esc(t('apps.serverOnTip'))}">${t('apps.switchOn')}</button>`
        : `<span class="dk-tag" title="${ctx.esc(forced ? t('apps.forcedOffTip', { env: MODULE_ENV[it.id] }) : t('apps.serverOffTip', { env: MODULE_ENV[it.id] }))}">${t('apps.serverOff')}</span>`;
      return `<div class="dk-row">${appTileHtml(a.id)}<span class="dk-tt"><b>${ctx.esc(a.name)}</b><i>${ctx.esc(a.sub || '')}</i></span>${act}</div>`;
    }
    const f = familyById(it.id); if (!f) return '';
    return `<div class="dk-row">${familyTileHtml(f, ctx.esc)}<span class="dk-tt"><b>${ctx.esc(f.name)}</b><i>${ctx.esc(f.url)}</i></span><button type="button" class="dk-b dk-btn pri" data-fam-add="${ctx.esc(f.id)}">${t('apps.add')}</button></div>`;
  };
  m.innerHTML = `<h3 style="margin-top:14px">${t('apps.library')}</h3><p class="dk-lead">${t('apps.libraryHelp')}</p>
    <div class="dk-grid dk-lib">${c.library.map(libTile).join('')}</div>
    <h3>${t('apps.store')}</h3>${c.store.length ? `<div class="dk-list">${c.store.map(storeRow).join('')}</div>` : `<p class="dk-lead">${t('apps.storeEmpty')}</p>`}`;
}
/** Klicks in der App "Apps"; true, wenn der Klick hierher gehoerte */
function appsAppClick(e) {
  const on = e.target.closest('[data-mod-on]'), add = e.target.closest('[data-fam-add]'), tile0 = e.target.closest('[data-entry]'), srv = e.target.closest('[data-mod-server]');
  if (srv) { switchModule(srv.dataset.modServer, true); return true; }
  if (on) { setLibrary({ ...library, modulesOff: library.modulesOff.filter((x) => x !== on.dataset.modOn) }); return true; }
  if (add) { setLibrary({ ...library, family: [...library.family.filter((x) => x !== add.dataset.famAdd), add.dataset.famAdd] }); return true; }
  if (tile0) { openEntry(tokenEntry(tile0.dataset.entry.startsWith('a:') ? tile0.dataset.entry.slice(2) : tile0.dataset.entry), tile0); return true; }
  return false;
}
/** Rechtsklick in der Bibliothek: wie ueberall (oeffnen, Dock, Desktop), dazu Modul ausschalten oder App der Familie entfernen */
function libraryMenu(el) {
  const e = tokenEntry(el.dataset.entry.startsWith('a:') ? el.dataset.entry.slice(2) : el.dataset.entry), mod = el.dataset.module;
  // Ausschalten: der Eigentuemer schaltet das Modul am Server aus (fuer alle, Punkt 14); jede andere Person blendet es nur fuer sich aus
  const off = serverModules.switches && serverModules.switches.canSwitch ? { label: t('apps.switchOffServer'), icon: 'power', run: () => switchModule(mod, false) }
    : { label: t('apps.switchOff'), icon: 'power', run: () => setLibrary({ ...library, modulesOff: [...library.modulesOff, mod] }) };
  const extra = mod ? [{ sep: true }, off]
    : e.k === 'f' ? [{ sep: true }, { label: t('apps.remove'), icon: 'x', run: () => setLibrary({ ...library, family: library.family.filter((x) => x !== e.id) }) }] : [];
  if (mod && !appShown(e.id)) return showMenu(el, [{ cap: appById(e.id).name }, ...extra.slice(1)]);
  entryMenu(e, el, 'below', extra);
}
function setLibrary(next) {
  library = next; modules = effectiveModules(); applyModules();
  ctx.api('/api/settings/apps.library', { method: 'PUT', body: { value: library } }).catch(() => notify(t('apps.saveFail'), undefined, null, { error: true }));
}
/** Der Schalter am Server (Punkt 14): nur der Eigentuemer; der Server verlangt den zweiten Faktor (ctx.api fragt danach). Danach gilt der neue Stand fuer alle. */
async function switchModule(id, on) {
  try {
    await ctx.api('/api/security/modules/' + id, { method: 'PUT', body: { on } });
    if (on && library.modulesOff.includes(id)) setLibrary({ ...library, modulesOff: library.modulesOff.filter((x) => x !== id) });       // auch fuer sich selbst wieder sichtbar
    serverModules = await (await import('./modules.js')).loadModules(ctx.api); modules = effectiveModules(); applyModules(); mountHeim(wins.get('system')?.main);
    const name = appById(MODULE_APP[id]).name;
    notify(on ? t('apps.serverOnDone', { name }) : t('apps.serverOffDone', { name }));
  } catch (err) { if (err && err.code !== 'step_up_required') notify(serverMsg(err.message), undefined, null, { error: true }); }
}

/* ---------- Apps der Familie oeffnen (Punkt 14): im Fenster von JulOS, wenn die App zugestimmt hat (about, embed.hub) und dieselbe Site ist (familyOpen, getestet), sonst im eigenen
 * Browserfenster. Die Wahl je App steht in apps.library (open). Der Rahmen hat eine sandbox, die nur das Noetige erlaubt; die CSP von JulOS laesst nur die zustimmenden Apps zu. ---------- */
const FAMILY_SANDBOX = 'allow-scripts allow-same-origin allow-forms allow-popups allow-downloads';
const familyMode = (f) => familyOpen(f, library.open[f.id], location.origin);
function openFamily(id, how) {
  const f = familyById(id); if (!f) return;
  if ((how || familyMode(f)) === 'hub' && familyOpen(f, 'hub', location.origin) === 'hub') return openFamilyWindow(f);
  window.open(f.url, 'julos-family-' + f.id, 'noopener,popup,width=1280,height=860');
}
/** Die Wahl im Rechtsklick: In JulOS oeffnen (nur, wo es geht) und In eigenem Fenster oeffnen; gemerkt je Person */
function familyChoices(id) {
  const f = familyById(id); if (!f) return [];
  const remember = (how) => { setLibrary({ ...library, open: { ...library.open, [id]: how } }); openFamily(id, how); };
  const can = familyOpen(f, 'hub', location.origin) === 'hub', cur = familyMode(f);
  return [{ sep: true }, ...(can ? [{ label: t('apps.openInJulos'), icon: cur === 'hub' ? 'check' : 'blank', run: () => remember('hub') }] : []),
    { label: t('apps.openOwnWindow'), icon: cur === 'window' ? 'check' : 'blank', tip: can ? '' : t('apps.ownWindowOnly'), run: () => remember('window') }];
}
function openFamilyWindow(f) {
  const id = 'fam:' + f.id, old = wins.get(id);
  if (old) { if (old.minimized) restoreWin(old); else focusWin(old); return old; }
  const own = btn('dk-po', ic('popout'), t('apps.openOwnWindow')); own.title = t('apps.openOwnWindow');
  const w = createWindow({ id, title: f.name, icon: familyTileHtml(f, ctx.esc, 'dk-ti dk-tsm'), rect: defaultRect(id, 1100, 760, 20, 0), minW: 420, minH: 300, cls: 'dk-famwin', rectKey: 'family.' + f.id });
  w.head.querySelector('.dk-wc').prepend(own);
  own.addEventListener('click', (ev) => { ev.stopPropagation(); closeWin(w); openFamily(f.id, 'window'); });
  const frame = el('iframe', 'dk-famframe');
  frame.setAttribute('sandbox', FAMILY_SANDBOX); frame.setAttribute('referrerpolicy', 'strict-origin'); frame.title = f.name;
  frame.src = f.url + '/';
  w.body.appendChild(frame);
  openRemembered(w);
  return w;
}
// Laesst die CSP dieser Seite den Rahmen nicht zu (die App hat erst nach dem Laden der Seite zugestimmt), sagt das Fenster es und bietet das eigene Fenster an
document.addEventListener('securitypolicyviolation', (e) => {
  if (e.effectiveDirective !== 'frame-src' || !root) return;
  for (const w of wins.values()) {
    const fr = w.id.startsWith('fam:') && w.body.querySelector('iframe.dk-famframe'); if (!fr || !e.blockedURI || !fr.src.startsWith(new URL(e.blockedURI, location.href).origin)) continue;
    const box = el('div', 'dk-recon'), p = el('p'), reload = btn('dk-btn', '<span></span>'), own = btn('dk-btn pri', '<span></span>');
    p.textContent = t('apps.frameBlocked'); reload.lastElementChild.textContent = t('apps.reloadPage'); own.lastElementChild.textContent = t('apps.openOwnWindow');
    reload.addEventListener('click', () => location.reload());
    own.addEventListener('click', () => { const fid = w.id.slice(4); closeWin(w); openFamily(fid, 'window'); });
    box.append(p, reload, own); fr.replaceWith(box);
  }
});

/* =====================================================================
 *  Symbole auf dem Desktop (Punkt 13): Verbindungen, Apps von JulOS und der Familie im Raster (desktop-icons.js, getestet), gespeichert in desktop.icons (Server).
 *  Doppelklick (Tippen auf dem Tablet) oeffnet, Rechtsklick hat Oeffnen, Ins Dock legen, Vom Desktop entfernen; Ziehen legt um (desktop-drag.js).
 *  Neue Verbindungen kommen von selbst dazu, solange "Neue Verbindungen auf den Desktop legen" an ist; eine geloeschte geht mit.
 * ===================================================================== */
let desk = cleanIcons(null), deskLoaded = false, knownConns = null;
const deskHas = (e) => desk.items.some((it) => iconKey(it) === iconKey(e));
/** Die Flaeche der Symbole: unter der Systemleiste, ueber der Insel */
const deskArea = () => { const side = dockSide(), t = dockTop(), i = dockInset(side, t); return { x: i.l, y: BAR_H, w: root.clientWidth - i.l - i.r, h: root.clientHeight - BAR_H - i.b }; };
const deskGrid = () => gridSize(deskArea());
function saveDesk() {
  if (!deskLoaded) return;
  ctx.api('/api/settings/desktop.icons', { method: 'PUT', body: { value: compactIcons(desk) } }).catch(() => notify(t('desk.saveFail'), undefined, null, { error: true }));
}
function setDesk(items) { if (items === desk.items) return; desk = { ...desk, items }; renderDesk(); saveDesk(); }
const addDeskIcon = (e) => setDesk(addIcon(desk.items, e, deskGrid()));
const removeDeskIcon = (e) => setDesk(desk.items.filter((it) => iconKey(it) !== iconKey(e)));
function setDeskAuto(on) { desk = { ...desk, auto: !!on }; saveDesk(); refreshApps('settings'); }
/** Eine geloeschte Verbindung nimmt ihr Symbol mit (erst wenn die Verbindungen und die Einstellung da sind) */
function pruneDesk() {
  if (!deskLoaded || !knownConns) return renderDesk();
  const items = desk.items.filter((it) => it.k !== 'c' || knownConns.has(it.id));
  if (items.length !== desk.items.length) setDesk(items); else renderDesk();
}
function renderDesk() {
  const layer = root && $('.dk-icons', root); if (!layer) return;
  const shown = layout(desk.items.filter((it) => entryInfo(it)), deskGrid());
  layer.replaceChildren(...shown.map((it) => {
    const info = entryInfo(it), pos = cellPos(it.cell);
    const b = btn('dk-dicon', info.tile('dk-ti') + '<span class="dk-dn"></span>', info.name);
    b.querySelector('.dk-dn').textContent = info.name; b.dataset.icon = iconKey(it); b.dataset.drag = 'desk';
    Object.assign(b.style, { left: pos.left + 'px', top: pos.top + 'px', width: CELL.w + 'px' });
    return b;
  }));
}
function wireDesk(layer) {
  const entryOf = (b) => { const [k, ...rest] = b.dataset.icon.split(':'); return { k, id: rest.join(':') }; };
  layer.addEventListener('click', (e) => {
    const b = e.target.closest('.dk-dicon'); if (!b) return;
    if (lastPointer === 'touch') { openEntry(entryOf(b), b); return; }          // Tablet: Tippen oeffnet
    for (const o of layer.querySelectorAll('.dk-dicon.sel')) o.classList.remove('sel');
    b.classList.add('sel');
  });
  layer.addEventListener('dblclick', (e) => { const b = e.target.closest('.dk-dicon'); if (b) openEntry(entryOf(b), b); });
  layer.addEventListener('keydown', (e) => { const b = e.target.closest('.dk-dicon'); if (b && e.key === 'Enter') { e.preventDefault(); openEntry(entryOf(b), b); } });
  layer.addEventListener('contextmenu', (e) => { const b = e.target.closest('.dk-dicon'); if (!b) return; e.preventDefault(); entryMenu(entryOf(b), b); });
}

/* ---------- Ziehen (Punkt 13): aus dem Dock, vom Desktop und aus der Bibliothek; ablegen im Dock (an der Stelle), auf dem Desktop (in der Zelle) oder daneben ---------- */
let dragging = false;
const dragEntry = (el) => (el.dataset.tok ? tokenEntry(el.dataset.tok) : el.dataset.icon ? tokenEntry(el.dataset.icon.startsWith('a:') ? el.dataset.icon.slice(2) : el.dataset.icon)
  : tokenEntry(el.dataset.entry.startsWith('a:') ? el.dataset.entry.slice(2) : el.dataset.entry));
/** Was unter dem Zeiger liegt: der Dock, der freie Desktop (Hintergrund oder ein Symbol) oder etwas anderes (ein Fenster, die Leiste) */
function dropTarget(x, y) {
  const row = $('.dk-dockrow', root), r = $('.dk-dock', root).getBoundingClientRect();
  if (!row.classList.contains('away') && x >= r.left - 24 && x <= r.right + 24 && y >= r.top - 28 && y <= r.bottom + 12) return 'dock';
  const hit = document.elementsFromPoint(x, y).find((n) => !n.closest('.dk-ghost'));
  return hit && (hit.closest('.dk-wp') || hit.closest('.dk-dicon')) ? 'desk' : null;
}
function dropAt(el, x, y) {
  const e = dragEntry(el), tok = entryToken(e), from = el.dataset.drag, where = dropTarget(x, y);
  if (where === 'dock') {
    const vert = dockSide() !== 'bottom';
    const mids = [...$('.dk-jo', root).querySelectorAll('.dk-di.pin')].filter((b) => b !== el).map((b) => { const r = b.getBoundingClientRect(); return vert ? r.top + r.height / 2 : r.left + r.width / 2; });
    setAppPins(insertPin(appPinList, tok, dropIndex(mids, vert ? y : x)));
    return;
  }
  if (from === 'dock') setAppPins(appPinList.filter((t0) => t0 !== tok));            // aus dem Dock gezogen: geloest (auf den Desktop gezogen: liegt dann dort)
  if (where === 'desk') {
    const a = deskArea();
    setDesk(placeIcon(desk.items, e, cellAt(x - a.x - CELL.w / 2, y - a.y - 30, deskGrid()), deskGrid()));
  }
}
function wireDrag() {
  createDrag({
    layer: root,
    ghost: (el) => { const info = entryInfo(dragEntry(el)); return info ? info.tile('dk-ti') : ''; },
    begin: () => { dragging = true; closeMenu(); closeLauncher(); showDock(); },
    move: (el, x, y) => { $('.dk-dock', root).classList.toggle('drop', dropTarget(x, y) === 'dock'); },
    drop: dropAt,
    end: () => { dragging = false; $('.dk-dock', root).classList.remove('drop'); if (autoHide() && dockShown && !hideTimer) hideTimer = setTimeout(hideDock, HIDE_DELAY); },
  });
}

/** System: die Karte Heimnetz (nur mit einem Modul), dann die Messwerte des Rechners, auf dem der Server laeuft */
function renderSystem(m) {
  m.innerHTML = `<h3 class="dk-heimh" style="margin-top:14px" hidden>${t('heimnetz.title')}</h3><div class="dk-heim"></div>
    <h3 style="margin-top:14px">${t('desktop.systemOverview')}</h3>
    ${overviewCards()}
    <p class="dk-lead" data-ov-details></p>
    <div class="dk-card" style="margin-top:14px"><h4>${t('desktop.measuredTitle')}</h4>
      <p><b>${t('desktop.measCpuRamLabel')}</b> ${t('desktop.measCpuRam')}</p>
      <p><b>${t('desktop.measDiskLabel')}</b> ${t('desktop.measDisk')}</p>
      <p style="margin-bottom:2px"><b>${t('desktop.measNetLabel')}</b> ${t('desktop.measNet', { code: '<code>network_mode: host</code>' })}</p></div>`;
  watchOverview(m);
  mountHeim(m);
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
    const head = `<h4 class="dk-gh"><button type="button" class="dk-b dk-gh-t" data-hostclose="${ctx.esc(g.key)}" aria-expanded="${open}" aria-label="${ctx.esc((g.host ? g.host.name : t('desktop.noHost')) + ' – ' + t(open ? 'desktop.collapse' : 'desktop.expand'))}">${ic(open ? 'chev' : 'right')}${g.host ? (hasPicture(hostIconFor(g.host).key) ? pictureHtml(hostIconFor(g.host).key, 'dk-hgp') : glyph(hostIconFor(g.host).key, 'dk-i dk-hg')) : ''}${g.host ? `<span class="dk-sd ${dotClass(g.host.online)}"></span>` : ''}<b>${ctx.esc(g.host ? g.host.name : t('desktop.noHost'))}</b><span class="dk-sub">${g.host ? ctx.esc(hostStatusText(g.host)) : ''}</span><span class="dk-count">${n}</span></button></h4>`;
    if (!open) return `<section class="dk-hsec closed">${head}</section>`;
    const list = (arr) => `<div class="dk-list">${arr.map(serviceRow).join('')}</div>`;
    const body = !n ? `<p class="dk-lead">${t('desktop.noConnectionsOnHost')}</p>`
      : `${g.plain.length ? (g.programs.length ? `<h5 class="dk-ph">${t('desktop.services')}</h5>` : '') + list(g.plain) : ''}${g.programs.length ? `<h5 class="dk-ph">${t('desktop.programs')}</h5>` + list(g.programs) : ''}`;
    return `<section class="dk-hsec">${head}${body}</section>`;
  };
  const filtered = folderFilter.id !== 'all' || !!hostFilter.id;
  const sections = hostSections(hosts, shown, { hideEmpty: filtered }).filter((g) => !hostFilter.id || (g.host && g.host.id === hostFilter.id));
  m.innerHTML = `<h3 style="margin-top:14px">${t('desktop.services')} <button type="button" class="dk-b dk-btn" style="margin-left:auto" data-act="folders">${ic('folder')}${t('desktop.folder')}</button><button type="button" class="dk-b dk-btn" data-act="quick">${ic('monitor')}${t('desktop.quickConnect')}</button><button type="button" class="dk-b dk-btn pri" data-act="add">${ic('plus')}${t('desktop.addConnection')}</button></h3>
    ${fchips}${chips}
    ${conns.length ? '' : `<p class="dk-lead">${t('desktop.noConnections')}</p>`}
    ${byFolder
    ? groupByFolder(folders, shown).map((g) => `${folderHead(g)}<div class="dk-list">${g.connections.map(serviceRow).join('') || `<p class="dk-lead">${t('desktop.noConnectionsOnHost')}</p>`}</div>`).join('')
    : sections.map(hostBlock).join('')}`;
}

/** Hosts: Rechner und Server als Karten (Zustand, Art des Agenten, Kennzahlen, Hinweise, Verbindungen); hier wird auch der Agent je Host eingerichtet. Karte: hostview.js */
/* ---------- Hosts-Uebersicht (Punkt 15): eine Zeile je Host, das Dringendste oben (hostlist.js), Werte aus GET /api/hosts/overview (hoechstens alle 55 s, waehrend die Liste offen ist) ---------- */
let overview = { at: 0, rows: new Map(), loading: false, failed: false };
async function loadOverview(force = false) {
  if (overview.loading || (!force && Date.now() - overview.at < 55000)) return;
  overview.loading = true;
  try { const r = await ctx.api('/api/hosts/overview'); overview = { at: Date.now(), rows: new Map(((r && r.hosts) || []).map((x) => [x.id, x])), loading: false, failed: false }; }
  catch { overview = { ...overview, at: Date.now(), loading: false, failed: true }; }
  hostInfoChanged(); renderBarMid();
}
function renderHosts(m) {
  const hosts = ctx.state.hosts;
  loadOverview();
  const list = sortRows(hosts, overview.rows), sum = hostSummary(list), temps = hasTemps([...overview.rows.values()]);
  const chip = (n, text, tone = '') => `<span class="hl-sum${tone ? ' ' + tone : ''}"><b>${n}</b>${ctx.esc(text)}</span>`;
  const head = hosts.length ? `<div class="hl-sums">${chip(sum.hosts, tp('hostlist.hosts', sum.hosts))}${sum.attention ? chip(sum.attention, tp('hostlist.attention', sum.attention), 'bad') : ''}${sum.updates ? chip(sum.updates, sum.security ? t('hostlist.updatesSec', { n: sum.security }) : tp('hostlist.updates', sum.updates), sum.security ? 'bad' : 'warn') : ''}${sum.offline ? chip(sum.offline, t('hostlist.offline')) : ''}</div>` : '';
  const cols = `<div class="hl-head${temps ? ' t' : ''}"><span>${t('hostlist.colHost')}</span><span>${t('hostview.cpu')}</span><span>${t('hostview.ram')}</span><span>${t('hostview.disk')}</span>${temps ? `<span>${t('hostlist.temp')}</span>` : ''}<span>${t('hostview.pUpdates')}</span><span>${t('hostlist.colNotes')}</span><span></span></div>`;
  const rows = list.map(({ host, row }) => hostRowHtml(host, row, { esc: ctx.esc, paused: !!ctx.state.actionsPaused, temps, terminal: (id) => pickTerminal(ctx.state.connections, id) })).join('');
  m.innerHTML = `<h3 style="margin-top:14px">${t('hostlist.title')} <button type="button" class="dk-b dk-btn pri" style="margin-left:auto" data-act="addhost">${ic('plus')}${t('desktop.addHost')}</button></h3>
    ${hosts.length ? '' : `<p class="dk-lead">${t('desktop.noHosts')}</p>`}${head}
    ${hosts.length ? `<div class="hl-list${temps ? ' t' : ''}">${cols}${rows}</div><p class="dk-lead hl-foot">${t('hostlist.foot')}</p>` : ''}`;
}
/** Terminal und Dateien eines Hosts aus der Uebersicht: die zuletzt benutzte Shell-Verbindung, der erste Ort des Hosts in Dateien */
function openHostTerminal(hostId) { const c = pickTerminal(ctx.state.connections, hostId); if (c) ctx.connect(c); else notify(t('hostlist.noTerminal')); }
async function openHostFiles(hostId) {
  const w = await openFiles();
  if (w && w.files && !w.files.enterHost(hostId)) notify(t('hostlist.noFiles'));
}
/** Die Seite eines Hosts (hostpage.js) im Fenster der App Hosts; der Pfeil der Seite bringt zur Liste zurueck */
function renderHostPage(m, w) {
  const h = ctx.state.hosts.find((x) => x.id === w.hostId);
  if (!h) { w.hostId = null; renderHosts(m); return; }
  ctx.hostPage.mount(m, h, w.panel, { onBack: () => hostBack(w) });
}
function hostBack(w) { w.hostId = null; w.panel = null; renderApp('hosts', false); }
/** Oeffnet die Seite eines Hosts (optional gleich in einem Abschnitt) im Fenster der App Hosts */
export function openHost(host, panel) {
  const w = openApp('hosts');
  w.hostId = host.id; w.panel = panel || null;
  renderApp('hosts', false);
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
const dkBackgrounds = (ap, label) => `<span class="dk-btns" role="group" aria-label="${ctx.esc(label)}">${ap.bgv > 0 ? `<button type="button" class="dk-b dk-btn${ap.bg === 'own' ? ' pri' : ''}" data-pick-bg="own" aria-pressed="${ap.bg === 'own'}"><span class="dk-bgchip dk-bgown"></span>${t('bg.own')}</button>` : ''}${WALLPAPERS.map((w) => `<button type="button" class="dk-b dk-btn${w.id === ap.bg ? ' pri' : ''}" data-pick-bg="${w.id}" aria-pressed="${w.id === ap.bg}"><span class="dk-bgchip" style="background:${w.light ? wallpaperCss(w.id, document.documentElement.dataset.scheme === 'dark') : 'var(--dk-hero-bg)'}"></span>${t(w.label)}</button>`).join('')}</span>`;
const dkDef = (area) => isDefaultArea(getAppearance(), area);
/** Welche Zeilen die Einstellungen hier zeigen: die Touch-Zeile auf dem Tablet, die Wahl "Tablet" nur auf einem Geraet, das eines sein kann */
const rowOpts = () => ({ touch: TOUCH, tablet: !!(ctx && ctx.tablet && ctx.tablet.capable) });
/** Wahl "Tablet": gilt erst nach dem Neuladen (nie mitten in einer Sitzung) */
function pickTablet(v) { ctx.tablet.set(v); notify(t('set.tabletReload'), 6000); refreshApps('settings'); }
function dkSettingRow(r, ab) {
  const label = t(r.label); let help = t(r.help), ctl = '', reset = '';
  const ap = getAppearance();
  switch (r.id) {
    case 'user': ctl = `<b>${ctx.esc(ctx.state.user || '')}</b>`; break;
    case 'scheme': ctl = dkChoice('scheme', SCHEMES, getScheme(), label); reset = dkReset('scheme', getScheme() === 'auto'); break;
    case 'lang': ctl = dkChoice('lang', LANG_CHOICES.map(([id, l]) => [id, id === 'system' ? t('lang.system') : l]), getPref(), label); break;
    case 'dock': ctl = dkChoice('dockmode', DOCK_MODES, dockMode, label); reset = dkReset('dock', dkDef('dock')); break;
    case 'dockSize': if (TOUCH) { help = t('set.dockSizeTouch'); break; } ctl = dkChoice('pick-docksize', SIZES.map((v) => [v, t(SIZE_LABEL[v])]), ap.dock.size, label); reset = dkReset('dock', dkDef('dock')); break;
    case 'dockSide': ctl = dkChoice('pick-dockside', (TOUCH ? ['bottom', 'right'] : ['bottom', 'left', 'right']).map((v) => [v, t(SIDE_LABEL[v])]), dockSide(), label); reset = dkReset('dock', dkDef('dock')); if (TOUCH) help = t('set.dockSideTouch'); break;
    case 'desktopIcons': ctl = dkChoice('pick-deskauto', [['on', t('set.on')], ['off', t('set.off')]], desk.auto ? 'on' : 'off', label); break;
    case 'dockRemote': ctl = dkChoice('pick-dockremote', [['on', t('set.on')], ['off', t('set.off')]], ap.dock.remote ? 'on' : 'off', label); reset = dkReset('dock', dkDef('dock')); break;
    case 'iconSize': ctl = dkChoice('pick-iconsize', SIZES.map((v) => [v, t(SIZE_LABEL[v])]), ap.icons.size, label); reset = dkReset('icons', dkDef('icons')); break;
    case 'iconStyle': ctl = dkChoice('pick-iconstyle', ICON_STYLES.map((v) => [v, t(STYLE_LABEL[v])]), ap.icons.style, label); reset = dkReset('icons', dkDef('icons')); break;
    case 'accent': ctl = dkAccent(ap, label); reset = dkReset('accent', dkDef('accent')); break;
    case 'bg': ctl = dkBackgrounds(ap, label); reset = dkReset('bg', dkDef('bg')); break;
    case 'bgOwn': ctl = `<button type="button" class="dk-b dk-btn" data-act="wallChoose" aria-label="${ctx.esc(label + ': ' + t('set.bgOwnChoose'))}">${t('set.bgOwnChoose')}</button>${ap.bgv > 0 ? `<button type="button" class="dk-b dk-btn" data-act="wallRemove" aria-label="${ctx.esc(label + ': ' + t('set.bgOwnRemove'))}">${t('set.bgOwnRemove')}</button>` : ''}`; if (ap.bgv > 0) help = t('set.bgOwnHas'); break;
    case 'bgDim': ctl = `<input type="range" class="dk-range" min="0" max="60" step="5" value="${ap.dim}" data-pick-dim aria-label="${ctx.esc(label)}"><span class="dk-rangev" data-dimv>${ap.dim} %</span>`; reset = ap.dim ? `<button type="button" class="dk-b dk-reset" data-act="dimReset">${t('set.reset')}</button>` : ''; break;
    case 'iconOver': { const n = Object.keys(ap.icons.over).length; help = n ? t('set.iconOverN', { n }) : t('set.iconOverNone'); ctl = n ? `<button type="button" class="dk-b dk-btn" data-act="iconOver" aria-label="${ctx.esc(label + ': ' + t(r.action))}">${t(r.action)}</button>` : ''; break; }
    case 'tablet': ctl = dkChoice('pick-tablet', [['desktop', t('set.tabletDesktop')], ['phone', t('set.tabletPhone')]], ctx.tablet.get(), label); break;
    case 'wsRemember': ctl = dkChoice('ws', [['remember:on', t('set.on')], ['remember:off', t('set.off')]], 'remember:' + ws.option('remember'), label); break;
    case 'wsReconnect': ctl = dkChoice('ws', [['reconnect:ask', t('set.wsAsk')], ['reconnect:auto', t('set.wsAuto')]], 'reconnect:' + ws.option('reconnect'), label); break;
    case 'backup': case 'backupCopy': case 'restoreTest': {
      const info = r.id === 'backup' ? ab.backup : r.id === 'backupCopy' ? ab.copy : ab.restoreTest; if (!info) return '';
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
const dkBackupNotes = (ab) => [ab.backup, ab.copy, ab.restoreTest].filter((i) => i && (i.next || i.details)).map((i) => `<div class="dk-msg dk-t-${i.tone}" role="${i.tone === 'error' ? 'alert' : 'status'}"><b>${ctx.esc(i.line)}</b>${i.next ? `<span>${ctx.esc(i.next)}</span>` : ''}${i.details ? `<details><summary>${t('set.details')}</summary><pre>${ctx.esc(i.details)}</pre></details>` : ''}</div>`).join('');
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
      refreshApps('settings');
    }, () => { /* ohne Angaben bleiben die Werte leer */ });
  }
}
/** Eigene Akzentfarbe: erst wenn die Auswahl geschlossen wird (change), nicht bei jedem Zug im Farbfeld */
function onMainChange(e) {
  const i = e.target.closest && e.target.closest('[data-pick-accent-own]'); if (i) setAppearance({ ...getAppearance(), accent: i.value });
  const d = e.target.closest && e.target.closest('[data-pick-dim]'); if (d) setAppearance({ ...getAppearance(), dim: Number(d.value) });
  const f = e.target.closest && e.target.closest('[data-wall-file]'); if (f && f.files && f.files[0]) { const file = f.files[0]; f.value = ''; setOwnWallpaper(file); }
}
/** Das gewaehlte Bild verkleinern, hochladen und als Hintergrund setzen (wallpaper.js); Fehler stehen als Meldung */
async function setOwnWallpaper(file) {
  try {
    const { blob } = await prepareWallpaper(file);
    const version = await uploadWallpaper(blob);
    setAppearance({ ...getAppearance(), bg: 'own', bgv: version });
    notify(t('set.bgOwnDone'));
  } catch (e) { notify(e.message === 'type' ? t('set.bgOwnType') : e.message === 'size' ? t('set.bgOwnSize') : t('set.bgOwnFail', { msg: e.message })); }
}
function chooseWallpaper() {
  const input = Object.assign(document.createElement('input'), { type: 'file', accept: 'image/png,image/jpeg,image/webp,image/gif,image/avif' });
  input.dataset.wallFile = '1'; input.style.cssText = 'position:fixed;left:-1000px;opacity:0';
  document.body.appendChild(input);
  input.addEventListener('change', () => { const f = input.files && input.files[0]; input.remove(); if (f) setOwnWallpaper(f); });
  input.addEventListener('cancel', () => input.remove());
  input.click();
}
async function dropWallpaper() {
  try { await removeWallpaper(); } catch (e) { notify(t('set.bgOwnFail', { msg: e.message })); return; }
  const a = getAppearance(); setAppearance({ ...a, bg: a.bg === 'own' ? 'scene' : a.bg, bgv: 0 });
}
/** Klicks im Inhalt einer App (w: ihr Fenster; was dort neu zu zeichnen ist, zeichnet renderApp an derselben Stelle neu) */
function onMainClick(e, w) {
  const again = () => renderApp(w.id);
  if (w.id === 'apps' && appsAppClick(e)) return;
  const t = e.target.closest('[data-conn],[data-edit],[data-extra],[data-act],[data-app],[data-dockmode],[data-ws],[data-scheme],[data-lang],[data-pick-accent],[data-pick-bg],[data-pick-docksize],[data-pick-dockside],[data-pick-dockremote],[data-pick-deskauto],[data-pick-tablet],[data-pick-iconsize],[data-pick-iconstyle],[data-reset-area],[data-hostfilter],[data-folderfilter],[data-groupby],[data-hostclose],[data-fav],[data-hostedit],[data-hostagent],[data-hostinfo],[data-hcact],[data-hterm],[data-hfiles]'); if (!t || t === document.documentElement) return;      // html selbst traegt data-scheme, data-bg ... und ist kein Knopf
  const find = (id) => ctx.state.connections.find((c) => c.id === id);
  const host = (id) => ctx.state.hosts.find((h) => h.id === id);
  if (t.dataset.hterm) { openHostTerminal(t.dataset.hterm); return; }
  if (t.dataset.hfiles) { openHostFiles(t.dataset.hfiles); return; }
  if (t.dataset.lang) { if (t.dataset.lang !== getPref()) setLanguage(t.dataset.lang); }
  else if (t.dataset.scheme) setTheme({ scheme: t.dataset.scheme });   // das Ereignis julos:scheme (app.js) zeichnet die Einstellungen neu
  else if (t.dataset.dockmode) setDockMode(t.dataset.dockmode);
  else if (t.dataset.pickAccent) setAppearance({ ...getAppearance(), accent: t.dataset.pickAccent });
  else if (t.dataset.pickBg) setAppearance({ ...getAppearance(), bg: t.dataset.pickBg });
  else if (t.dataset.pickDockside) { const a = getAppearance(); setAppearance({ ...a, dock: { ...a.dock, side: t.dataset.pickDockside } }); }
  else if (t.dataset.pickDocksize) { const a = getAppearance(); setAppearance({ ...a, dock: { ...a.dock, size: t.dataset.pickDocksize } }); }
  else if (t.dataset.pickDockremote) setDockRemote(t.dataset.pickDockremote === 'on');
  else if (t.dataset.pickDeskauto) setDeskAuto(t.dataset.pickDeskauto === 'on');
  else if (t.dataset.pickTablet) pickTablet(t.dataset.pickTablet);
  else if (t.dataset.pickIconsize) { const a = getAppearance(); setAppearance({ ...a, icons: { ...a.icons, size: t.dataset.pickIconsize } }); }
  else if (t.dataset.pickIconstyle) { const a = getAppearance(); setAppearance({ ...a, icons: { ...a.icons, style: t.dataset.pickIconstyle } }); }
  else if (t.dataset.resetArea) { if (t.dataset.resetArea === 'scheme') setTheme({ scheme: 'auto' }); else resetAppearance(t.dataset.resetArea); }
  else if (t.dataset.act === 'iconOver') resetAppearance('iconsOver');
  else if (t.dataset.act === 'wallChoose') chooseWallpaper();
  else if (t.dataset.act === 'wallRemove') dropWallpaper();
  else if (t.dataset.act === 'dimReset') setAppearance({ ...getAppearance(), dim: 0 });
  else if (t.dataset.act === 'appearanceReset') resetAllAppearance();
  else if (t.dataset.ws) { const [k, v] = t.dataset.ws.split(':'); ws.setOption(k, v); again(); }
  else if (t.dataset.act === 'wsForget') forgetDevice();
  else if (t.dataset.hostfilter !== undefined) { hostFilter.id = t.dataset.hostfilter; again(); }
  else if (t.dataset.folderfilter !== undefined) { folderFilter.id = t.dataset.folderfilter; again(); }
  else if (t.dataset.groupby) { folderFilter.by = t.dataset.groupby; again(); }
  else if (t.dataset.hostclose !== undefined) { writeClosed(localStorage, toggleClosed(readClosed(localStorage), t.dataset.hostclose)); again(); }
  else if (t.dataset.fav) { const c = find(t.dataset.fav); c && setFavorite(ctx.api, c, !c.favorite).then(() => refreshApps('connections'), (err) => notify(serverMsg(err.message), undefined, null, { error: true })); }
  else if (t.dataset.act === 'folders') ctx.folders();
  else if (t.dataset.hostedit || t.dataset.hostagent) { const h = host(t.dataset.hostedit || t.dataset.hostagent); h && ctx.editHost(h); }
  else if (t.dataset.hcact) { const h = host(t.dataset.host); h && ctx.hostAction(h, t.dataset.hcact, t.dataset.htarget || null, { onDone: () => { ctx.info.load(h, { fresh: true }); loadOverview(true); } }); }
  else if (t.dataset.hostinfo) { const h = host(t.dataset.hostinfo); h && ctx.hostInfo(h, t.dataset.hpage || null); }
  else if (t.dataset.act === 'addhost') ctx.addHost();
  else if (t.dataset.conn) { const c = find(t.dataset.conn); c && ctx.connect(c); }
  else if (t.dataset.extra) { const c = find(t.dataset.extra); c && ctx.connect(c, { extra: true }); }
  else if (t.dataset.edit) { const c = find(t.dataset.edit); c && ctx.edit(c); }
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
  else if (t.dataset.act === 'settings') openApp('settings');
  else if (t.dataset.act === 'claude' || t.dataset.act === 'codex') runApp(t.dataset.act, t);
}


/* =====================================================================
 *  Dateien-Fenster (gemeinsamer Ordner und Hosts per SFTP; der Inhalt steckt in desktop-files.js und files-app.js)
 * ===================================================================== */
async function openFiles(path, focusSearch) {
  const old = wins.get('files');
  if (old) { old.minimized ? restoreWin(old) : focusWin(old); if (path !== undefined && old.files) old.files.go(path); if (focusSearch) $('.f-search input', old.el)?.focus(); return old; }
  const w = createWindow({ id: 'files', title: t('desktop.files'), icon: titleIcon('files'),
    rect: (() => { const a = area(), sz = filesWindowSize({ w: a.w - 40, h: a.h }); return defaultRect('files', sz.w, sz.h, 20, 12); })(), minW: 560, minH: 340, cls: 'dk-files' });   // 70 % der Flaeche, mindestens 860 x 540; eine gemerkte Groesse (rect.files) gilt weiter
  w.body.innerHTML = `<div class="dk-fempty">${t('common.loading')}</div>`;
  openRemembered(w);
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
  const w = createWindow({ id, title: a.name, icon: titleIcon(id),
    rect: defaultRect(id, 680, 480, 30, 20), minW: 460, minH: 300, cls: 'dk-modwin' });
  w.body.innerHTML = `<div class="dk-fempty">${t('common.loading')}</div>`;
  openRemembered(w);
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
const sessionIcon = (c) => { const a = appOf(c); return tile(a.g, a.ic, 'dk-ti dk-tsm'); };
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
  // Geteilt mit einem KI-Agenten (docs/MCP-TERMINAL.md): deutliche Marke in der Titelleiste mit dem Namen des Zugangs und "Teilen beenden"
  session.addEventListener('sharechange', (e) => { syncShareMark(w, e.detail); });
  session.addEventListener('windowschange', () => syncRemoteApps());        // neue Fensterliste (alle 2 s) oder der Agent ist jetzt da
  let lastState = '';
  session.addEventListener('statechange', (e) => { dot.className = 'dk-sdot ' + stateClass(e.detail.state); dot.title = e.detail.text; noteConnection(session, e.detail, lastState); lastState = e.detail.state; });
  session.mount(w.body);
  // Eine Desktop-Sitzung oeffnet in full (Punkt 10), VNC und Terminal so, wie diese Verbindung zuletzt war (Punkt 12); nimmt sie den Platz eines Platzhalters ein, gilt dessen Zustand.
  if (!takePlaceholder(w, c.id)) openRemembered(w);
  renderBar(); refreshApps('connections');
}
/** Die Marke "liest mit und tippt" in der Titelleiste eines Sitzungsfensters (oder weg, wenn share null ist) */
function syncShareMark(w, share) {
  const box = w.head.querySelector('.dk-wx');
  let mark = box.querySelector('.dk-share');
  w.el.classList.toggle('dk-shared', !!share);
  if (!share) { mark?.remove(); return; }
  if (!mark) {
    mark = el('div', 'dk-share'); mark.setAttribute('role', 'status');
    mark.innerHTML = '<span class="dk-share-dot"></span><span class="dk-share-t"></span><button type="button"></button>';
    const end = mark.querySelector('button'); end.textContent = t('term.share.end');
    end.addEventListener('click', (ev) => { ev.stopPropagation(); w.session.endAiShare(); });
    end.addEventListener('dblclick', (ev) => ev.stopPropagation());
    box.prepend(mark);
  }
  mark.querySelector('.dk-share-t').textContent = shareBadgeText(share);
  mark.title = shareBadgeText(share);
}
/** Verbindungsereignisse in die Mitteilungen (notices.js connectionNotice, dieselbe Regel wie am Handy). Nur in die Liste, ohne Hinweis: das Sitzungsfenster zeigt den Zustand selbst. */
function noteConnection(session, detail, prev) { if (!connEventsOn()) return; const e = connectionNotice(session.title, detail, prev); if (e) notices.add(e); }      // je Geraet abschaltbar (Punkt 17)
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
  if (w) { w.opts.onClose = null; closeWin(w); }
  renderBar(); refreshApps('connections');
  const a = Sessions.active; const aw = a && sessWins.get(a.id);
  if (aw && !aw.minimized) { focusWin(aw); a.focus(); }
  notify(message, undefined, null, { group: 'connections' });
}
export function sessionsChanged() { renderBar(); refreshApps('connections'); }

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
  const a = area(), side = dockSide(), gap = 8, top = a.y + gap, bottom = a.y + a.h - (side === 'bottom' ? Math.max(0, dockTop() - dockReservePx()) : 0) - gap, left = a.x + gap, width = a.w - gap * 2;      // neben und ueber dem Dock
  const cols = list.length <= 3 ? list.length : Math.ceil(Math.sqrt(list.length)), rowsN = Math.ceil(list.length / cols);
  const cw = Math.floor((width - gap * (cols - 1)) / cols), ch = Math.floor((bottom - top - gap * (rowsN - 1)) / rowsN);
  placeWindows(list, list.map((_, i) => ({ x: left + (i % cols) * (cw + gap), y: top + Math.floor(i / cols) * (ch + gap), w: cw, h: ch })));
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
// Die Fenster der Apps stehen im Dokument unter ihrer Kennung (connections, hosts, system, settings, files, about, caddy, ddns). Ein altes Start-Fenster (home) stand dort
// als App seines Bereichs; restoreApp (desktop-apps.js, getestet) macht daraus die App von heute oder nichts.
const appToken = (w) => (APP_WINS[w.id] || ['files', 'about', 'caddy', 'ddns'].includes(w.id) ? w.id : null);
/** Die Kennung des Fensters, das zu einer App des Dokuments gehoert (null: gibt es hier nicht, zum Beispiel ein Modul, das der Server ausgeschaltet hat) */
const appKey = (token) => { const id = restoreApp(token); return (id === 'caddy' || id === 'ddns') && !modules[id] ? null : id; };
const styleRect = (w) => ({ x: parseFloat(w.el.style.left) || 0, y: parseFloat(w.el.style.top) || 0, w: parseFloat(w.el.style.width) || w.el.offsetWidth, h: parseFloat(w.el.style.height) || w.el.offsetHeight });

/** Die offenen Fenster fuers Dokument: Apps, Sitzungen und Platzhalter, in der Reihenfolge des Oeffnens (kein Dialog, keine Aufgaben-Panels) */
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
  const id = appKey(token);
  if (id === 'files') return openFiles();
  if (id === 'caddy' || id === 'ddns') return openModule(id);
  if (id === 'about') { await openAbout(); return wins.get('about') || null; }
  return APP_WINS[id] ? openApp(id) : null;
}

/** Ort, Groesse und Zustand aus dem Dokument auf ein Fenster legen; ausserhalb des sichtbaren Bereichs (kleinerer Bildschirm) wird es hineingeschoben, eingerastete Fenster folgen ihrer Zone */
function placeFromDoc(w, e, view) {
  restoringState = true;
  try { placeDoc(w, e, view); } finally { restoringState = false; }
}
function placeDoc(w, e, view) {
  if (w.maximized) setMax(w, false);          // das Fenster hat beim Oeffnen seinen letzten Zustand genommen (openRemembered); hier gilt der des Arbeitsplatzes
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

/** Nach dem Wiederherstellen: Reihenfolge der Fenster, Stapelfolge und Fokus wie gespeichert */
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
  const order = before.filter((o) => o !== w).map((o) => (o === ph ? w : o));       // die Sitzung steht in der Reihenfolge der Fenster dort, wo der Platzhalter stand
  wins.clear(); for (const o of order) wins.set(o.id, o);
  return true;
}

/** Einstellungen, "Dieses Geraet vergessen" */
async function forgetDevice() {
  const ok = await ws.forget();
  notify(ok ? t('ws.forgotten') : t('ws.forgetFailed'), 6000);
}
/** Nach der Anmeldung: der gemerkte Arbeitsplatz; ohne ihn bleibt der Desktop leer (nur Hintergrund und Dock, Punkt 11) */
async function startWorkspace() { await ws.start(); }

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
  wm = createWM({ root, wins, barH: BAR_H, view: viewport, area: () => area(), fit: fitRect,
    focusWin, minimizeWin, restoreWin, closeWin: (w) => closeWin(w), rootOf, setMax, saveRect, keysToRemote: () => keysToRemote(), notify: (m, ms) => notify(m, ms), ls, syncKeys: () => syncKeys(),
    inSpace: (w) => inSpace(w), menuExtras: (w) => windowMenuExtras(w),
    chooserExtras: (w) => [
      ...(canFull(w) ? [{ id: 'full', label: t('desktop.full'), icon: ic('square'), on: !!w.full, run: () => wm.apply(w, 'full') }] : []),
      ...(canImmersive(w) ? [{ id: 'immersive', label: t('desktop.immersive'), icon: ic('monitor'), on: !!w.immersive, run: () => setImmersive(w, true) }] : []),
    ],
    leaveImmersive: (w) => setImmersive(w, false), canFull, touch: TOUCH, snapEdge: TOUCH ? 20 : 8 });
  rapps = buildRemoteApps();
  ws = createWorkspace({ root, ls, storage: localStorage, channel: (id) => (typeof BroadcastChannel === 'function' ? new BroadcastChannel('julos-workspace-' + id) : null),
    collect: () => ({ list: workspaceList(), view: viewport(), collapsed: dockCollapsed, spaces }),
    spaces: (list, current) => { spaces = normalizeSpaces(list, current, defaultSpaceName()); applySpaces(); }, appKey, connectionIds: () => new Set(ctx.state.connections.map((c) => c.id.toLowerCase())),
    whenReady: () => modulesReady.catch(() => {}), openApp: openAppByToken, openConnection: openReconnect, reconnect: reconnectWin,
    canAutoConnect: (id) => { const c = ctx.state.connections.find((x) => x.id.toLowerCase() === id); return !!c && c.kind !== 'vnc' && loginSaved(c); },     // nur mit gespeichertem Passwort: sonst braucht es den Benutzer
    place: placeFromDoc, finish: finishRestore });
  const wp = el('div', 'dk-wp'); wp.innerHTML = scene(true);
  root.insertAdjacentHTML('afterbegin', DEFS);
  dockMode = getAppearance().dock.mode; dockCollapsed = ls.get('dockCollapsed', false); dockShown = dockMode !== 'auto';
  document.addEventListener('julos:appearance', onAppearance);
  const icons = el('div', 'dk-icons'); icons.setAttribute('role', 'group'); icons.setAttribute('aria-label', t('desk.label')); wireDesk(icons);
  root.append(wp, icons, buildBar(), buildDock(), taskbar.el, buildKnob());
  wireDrag();
  applyDock(); renderBar(); renderBell(); wireDockHover(); wireImmersivePeek();
  if (TOUCH) { wireLongPress(); wireDockTouch(); root.classList.toggle('dk-nokeybar', !keybarOn); }
  remoteApi.setKeyOwner((e) => keysToRemote() && !(e && wm.claims(e)), () => setTimeout(markKeys, 0));   // die Tasten zum Wechseln des Fensters gehen nie ins Fernfenster (kein Tastaturfang)
  document.addEventListener('focusin', () => setTimeout(markKeys, 0));
  document.addEventListener('focusout', () => setTimeout(markKeys, 0));
  document.addEventListener('close', () => syncKeys(), true);      // ein Dialog (zum Beispiel Text senden, Kombination bearbeiten) wurde geschlossen
  // Ein Klick auf einen Knopf, die Leiste, den Dock oder eine Titelleiste darf den Fokus nicht vom Tastaturfeld wegnehmen
  root.addEventListener('mousedown', (e) => { if (e.target.closest && e.target.closest('button, .dk-bar, .dk-dockrow, .dk-wh, .dk-menu') && !e.target.closest('input, textarea, select, [contenteditable="true"]')) e.preventDefault(); });
  setInterval(tickClock, 15000); tickClock();
  { let n = 0; setInterval(() => barStatusTick(n++), 1000); }
  // die Hosts-Uebersicht frisch halten, solange sie offen und sichtbar ist (der Server liest hoechstens alle 60 s neu)
  setInterval(() => { const w = wins.get('hosts'); if (w && !w.minimized && !w.off && !w.hostId && !document.hidden) loadOverview(); }, 60000);
  // Beim Wegklicken auf den Hintergrund: Menues zu (Fenster nehmen den Fokus selbst)
  wp.addEventListener('pointerdown', () => { for (const w of wins.values()) w.el.classList.remove('active'); for (const o of icons.querySelectorAll('.dk-dicon.sel')) o.classList.remove('sel'); renderBar(); });
}
/** Nach Anmeldung (oder wenn die Seite die Startansicht zeigt): Module, Pins und den gemerkten Arbeitsplatz laden */
export function userChanged(user, message) {
  modulesReady = import('./modules.js').then((m) => m.loadModules(ctx.api)).then((m) => { serverModules = m; modules = effectiveModules(); applyModules(); mountHeim(wins.get('system')?.main); });
  ctx.api('/api/apps/family').then((r) => { family = (r && r.apps) || []; renderDock(); renderDesk(); refreshApps('apps'); }, () => { /* ohne die Liste: keine Apps der Familie */ });
  migrateDockMode();
  loadPins();
  if (!wins.size) startWorkspace();
  if (dockMode === 'auto' && !dockHinted) { dockHinted = true; showDock(); hideTimer = setTimeout(hideDock, 3500); }
  startFeed();
  notify(message);
}
export function connectionsChanged() {
  if (!root) return;
  refreshApps('connections'); wins.get('files')?.files?.refreshPlaces();
  // Symbole (Punkt 13): die erste Liste nach der Anmeldung ist der Stand; was danach dazukommt, ist neu und kommt auf den Desktop, wenn die Einstellung an ist
  const ids = new Set(ctx.state.connections.map((c) => c.id)), fresh = knownConns ? [...ids].filter((id) => !knownConns.has(id)) : [];
  knownConns = ids;
  if (deskLoaded && desk.auto && fresh.length) { let items = desk.items; for (const id of fresh) items = addIcon(items, { k: 'c', id }, deskGrid()); desk = { ...desk, items }; saveDesk(); }
  pruneDesk(); renderDock();
}
/** Neue Zustaende der Hosts (kommen alle 30 s): die Ansichten, die sie zeigen, neu zeichnen, ohne dass das Fenster nach oben springt */
export function hostsChanged() {
  if (!root || menuOpen()) return;       // ein offenes Menue einer Host-Karte wuerde beim Neuzeichnen zuklappen
  refreshApps('connections');
  if (!wins.get('hosts')?.hostId) refreshApps('hosts');
  if (menuEl && menuOwner?.dataset.menu === 'Hosts') { const o = menuOwner; closeMenu(); o.click(); }
}
/** Neue Systemwerte oder Updates eines Hosts (hostinfo.js): die Host-Ansicht neu zeichnen, ohne dass das Fenster nach oben springt */
export function hostInfoChanged() {
  const w = wins.get('hosts');
  if (root && w && !w.hostId && !menuOpen()) renderApp('hosts');
}
/** Abgemeldet oder Anmeldung noetig: alle Fenster zu */
export function reset() {
  if (!root) return;
  ws.stop();           // die Fenster werden gleich abgeraeumt: das darf nicht als leerer Desktop gespeichert werden
  closeMenu(); closeLauncher(); wm.endMove();
  for (const w of [...wins.values()]) { if (!w.dialog) w.opts.onClose = null; closeWin(w, true); }     // ein Dialog-Fenster meldet beim Schliessen "abgebrochen" (sein Versprechen endet)
  sessWins.clear(); taskWins.clear(); renderTaskChip();
  raPins = {}; syncRemoteApps();
  if (feed) { feed.stop(); feed = null; }
  notices.clear(); proxyNoted = false;          // ein anderer Benutzer sieht die Mitteilungen des vorigen nicht
  serverModules = { caddy: false, ddns: false, services: false }; library = { family: [], modulesOff: [], open: {} }; modules = effectiveModules(); family = []; applyModules(); overview = { at: 0, rows: new Map(), loading: false, failed: false };
  desk = cleanIcons(null); deskLoaded = false; knownConns = null; renderDesk();
  heimCtl?.destroy(); heimCtl = null; import('./heimnetz.js').then((h) => h.resetHeimnetz());
  appPinList = appPins(undefined); dockKey = '';
  spaces = normalizeSpaces(null, null, defaultSpaceName());
}
