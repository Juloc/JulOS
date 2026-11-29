/* =====================================================================
 * Sitzungsart "terminal": das native SSH-Terminal (terminal.js) als Sitzung fuer den Verwalter (sessions.js, docs/SESSIONS.md).
 * Sie erweitert RemoteSession, damit Sondertasten-Leiste, Menue, Ueberlagerung und Tasten-Warteschlange dieselben bleiben; ersetzt wird nur,
 * wie verbunden, gezeichnet und gemessen wird. Die Leiste sendet X11-Keysyms an this.client; das ist hier die TerminalView, die sie in Bytes
 * fuer die Shell umsetzt.
 * ===================================================================== */
import { RemoteSession, softKeyboard } from './app.js';
import { Sessions, newSid } from './sessions.js';
import { TerminalView } from './terminal.js';
import { TerminalBar } from './terminal-input.js';
import { newTabs, leaf, leaves, isLeaf, split, remove, neighbor, resize, autoDir, canAddTab, canSplit, stepTab, MAX_TABS, MAX_PANES } from './term-layout.js';
import { programOf } from './terminal-programs.js';
import { t } from './i18n.js';
import { LinkStats } from './link-health.js';
import { dialogWindowsAvailable } from './desktop-window.js';
import { shareState, reasonText, badgeText, openShareDialog, endShare } from './terminal-share.js';

// Die Abfrage mit Freigabe durch den zweiten Faktor kommt von shell.js (setTerminalApi); ohne sie gibt es kein Einfuegen von Dateien
let filesApi = null;
export function setTerminalApi(api) { filesApi = api; }

// Maus und echte Tastatur: xterm nimmt die Tasten selbst an. ?softkb in der Adresse erzwingt zum Testen die Handy-Tastatur (Eingabefeld der Seite).
const HW_KB = matchMedia('(pointer: fine) and (hover: hover)').matches && !location.search.includes('softkb');
// Verbindungsabbrueche, nach denen eine tmux-Sitzung von selbst wieder angehaengt wird: kein Code (Leitung weg) oder ein Verbindungsfehler (Server ausgelastet, Zeit, Ziel nicht erreichbar)
const RETRY_CODES = new Set([513, 514, 515, 520]);
const KEEP_SECONDS = 600;           // so lange wird nach einem Abriss versucht, die tmux-Sitzung wieder zu nehmen (das Ziel haelt sie ohnehin weiter)

export class TerminalSession extends RemoteSession {
  constructor(conn, opts = {}) {
    super(conn, opts);
    this.view = null; this.bar = null;                    // view: der Bereich mit dem Fokus; main: der Bereich, an dem das Wiederverbinden und die Fristen der Sitzung haengen
    this.main = null;
    this.panes = new Map();                               // Bereichskennung -> { id, el, view, sid, tab, title }; jeder Bereich hat sein eigenes SSH (Punkt 20)
    this.tabs = newTabs('p0'); this.paneSeq = 1; this.mainId = 'p0';
    this.pendingPrefill = '';                             // Text fuer die Kommandozeile (Installationsbefehl des Host-Agenten), sobald verbunden
    this.keep = false;                                    // laeuft die Sitzung in tmux (Antwort des Servers)? Dann haengt sich ein Neuverbinden wieder an
    this.element.classList.add('sv-terminal');
    this.engine = 'ssh';
    // Geteilt mit einem KI-Agenten (docs/MCP-TERMINAL.md): die Marke ueber dem Terminal (Handy; auf dem PC steht sie in der Titelleiste des Fensters, desktop.js)
    this.share = null;
    this.shareEl = document.createElement('div');
    this.shareEl.className = 'sv-share'; this.shareEl.hidden = true; this.shareEl.setAttribute('role', 'status');
    this.shareEl.innerHTML = '<span class="txt"></span><button type="button"></button>';
    this.shareEl.querySelector('button').textContent = t('term.share.end');
    this.shareEl.querySelector('button').addEventListener('click', () => this.endAiShare());
    this.el.stage.before(this.shareEl);
  }

  /* ---------- Mit einem KI-Agenten teilen: eines je Bereich (docs/MCP-TERMINAL.md, Punkt 20) ---------- */
  // Das Teilen haengt am Relay-Eintrag eines Terminals (Benutzer, Verbindung, Kennung der Leitung): jeder Bereich und jeder Tab hat seine eigene Kennung und teilt darum fuer sich.
  // pane.share ist der Zustand dieses Bereichs; this.share ist, was das Fenster zeigt (Marke in der Titelleiste, Streifen am Handy): der Bereich mit dem Fokus, wenn er geteilt
  // ist, sonst irgendein geteilter. Menue und "Teilen beenden" gelten dem Bereich mit dem Fokus.
  /** Kann der Bereich mit dem Fokus geteilt werden? Nur eine gespeicherte Verbindung mit Host (Quick Connect hat keinen), solange der Bereich verbunden ist. */
  canAiShare() { return !!(this.view && this.view.connected && !this.conn.quick && this.conn.hostId && filesApi); }
  focusedPane() { return this.view ? this.paneOf(this.view) : null; }
  /** Der Bereich, dessen Teilen die Marke zeigt */
  shownShare() {
    const f = this.focusedPane();
    if (f && f.share) return { pane: f, share: f.share };
    if (this.panes) for (const p of this.panes.values()) if (p.share) return { pane: p, share: p.share };
    return null;
  }

  /** Zeigt das Fenster neu an, was geteilt ist (Marke, Streifen, Rahmen der Bereiche); meldet 'sharechange', wenn sich die angezeigte Freigabe aendert */
  refreshShare(endedReason, endedWas) {
    const was = this.share, shown = this.shownShare(), share = shown ? shown.share : null;
    this.share = share;
    this.shareEl.hidden = !share;
    this.shareEl.querySelector('.txt').textContent = share ? badgeText(share) + (this.panes.size > 1 && shown.pane !== this.focusedPane() ? ' · ' + t('term.share.otherPane') : '') : '';
    this.element.classList.toggle('sv-shared', !!share);
    for (const p of this.panes.values()) p.el.classList.toggle('shared', !!p.share);
    if (endedWas && endedReason !== undefined) this.toast(t('term.share.ended') + (reasonText(endedReason) ? ' · ' + reasonText(endedReason) : ''), 3200);
    if (!!share !== !!was || (share && was && share.id !== was.id)) this.dispatchEvent(new CustomEvent('sharechange', { detail: share }));
  }

  /** Den Zustand eines Bereichs setzen (vom Server: Nachricht 5 der Leitung; die Antwort auf das Teilen setzt ihn vorab, falls die Nachricht spaeter kommt) */
  setPaneShare(pane, share, reason) {
    if (!pane) return;
    const was = pane.share;
    pane.share = share || null;
    if (share && !was) this.toast(t('term.share.started', { client: share.client }), 2600);
    this.refreshShare(reason, !share && was ? was : null);
  }

  onShare(view, info) {
    const pane = this.paneOf(view);
    if (!pane || this.disposed) return;
    const s = shareState(info);
    if (s) this.setPaneShare(pane, s); else if (pane.share && (!info.id || info.id === pane.share.id)) this.setPaneShare(pane, null, info.reason || '');
  }

  /** Menue: teilen (Dialog mit Zugang und Zeit, zweiter Faktor) oder, wenn der Bereich schon geteilt ist, beenden. Gilt dem Bereich mit dem Fokus. */
  async aiShare() {
    const pane = this.focusedPane();
    if (!pane) return;
    if (pane.share) return this.endAiShare();
    if (!this.canAiShare()) return;
    const r = await openShareDialog({ api: filesApi, conn: this.conn, sid: pane.sid });
    if (r && r.id && !pane.share && pane.view && pane.view.connected) this.setPaneShare(pane, { id: r.id, client: r.client, until: r.until });
  }

  /** "Teilen beenden": beim Bereich mit dem Fokus, wenn er geteilt ist, sonst bei dem, den die Marke zeigt */
  async endAiShare() {
    const f = this.focusedPane(), shown = this.shownShare();
    const pane = f && f.share ? f : shown && shown.pane;
    if (!pane || !pane.share || !filesApi) return;
    const s = pane.share;
    try { await endShare(filesApi, s); if (pane.share === s) this.setPaneShare(pane, null, 'owner'); }
    catch (e) { this.toast((e && e.message) || t('term.share.endFailed'), 3200); }
  }

  /** Das Teilen eines Bereichs ist zu Ende, weil seine Leitung weg ist (der Server beendet es selbst) */
  dropPaneShare(pane, reason) { if (pane && pane.share) this.setPaneShare(pane, null, reason); }

  /** Eintrag fuer das Menue der Sitzung auf dem PC (desktop-remote.js): fuer den Bereich mit dem Fokus */
  aiShareItems() {
    const f = this.focusedPane();
    if (f && f.share) return [{ label: t('term.share.end'), icon: 'x', run: () => this.endAiShare() }];
    return this.canAiShare() ? [{ label: t('term.share.menu'), icon: 'blank', run: () => this.aiShare() }] : [];
  }

  onMenuClick(e) {
    const act = e.target.closest('[data-act]')?.dataset.act;
    if (act === 'aiShare') { this.closeMenu(); this.aiShare(); return; }
    super.onMenuClick(e);
  }

  updateMenuLabels() {
    super.updateMenuLabels();
    const row = this.el.menu.querySelector('[data-act="aiShare"]');
    if (!row) return;
    const f = this.focusedPane(), shared = !!(f && f.share);
    row.hidden = !shared && !this.canAiShare();
    row.querySelector('.mt').textContent = shared ? t('term.share.end') : t('term.share.menu');
  }

  /* ---------- Tabs und Bereiche (docs/SHELL-UMBAU.md Punkt 20) ---------- */
  /** Der Rahmen: eine Tableiste (erst ab zwei Tabs sichtbar) und die Flaeche, in der der Baum des aktuellen Tabs liegt */
  ensureLayout() {
    if (this.area) return;
    this.strip = document.createElement('div'); this.strip.className = 'term-tabs'; this.strip.hidden = true; this.strip.setAttribute('role', 'tablist');
    this.area = document.createElement('div'); this.area.className = 'term-area';
    this.el.stage.append(this.strip, this.area);
    this.addPane('p0', this.id, 0);
  }
  addPane(id, sid, tab) {
    const el = document.createElement('div'); el.className = 'term-pane';
    // Ein Klick oder Fokus in einem Bereich macht ihn zum aktiven
    el.addEventListener('mousedown', () => this.setFocus(id), true);
    el.addEventListener('focusin', () => this.setFocus(id));
    const pane = { id, el, view: null, sid, tab, title: '' };
    this.panes.set(id, pane);
    return pane;
  }
  /** Kleinste freie Nummer fuer die tmux-Sitzung eines weiteren Bereichs (der Server macht daraus einen eigenen Sitzungsnamen) */
  freeSlot() { const used = new Set([...this.panes.values()].map((p) => p.tab)); let n = 0; while (used.has(n)) n++; return n; }
  paneOf(view) { if (!this.panes) return null; return [...this.panes.values()].find((p) => p.view === view) || null; }
  tabOfPane(id) { return this.tabs.tabs.findIndex((tb) => leaves(tb.tree).includes(id)); }
  paneCount() { return this.panes.size; }

  makeView(pane) {
    const view = new TerminalView({
      conn: this.conn, sid: pane.sid, tab: pane.tab, password: this.password, container: pane.el,
      externalKeyboard: !HW_KB,
      onState: (state, info) => this.onViewState(view, state, info),
      onKeyUsed: () => { this.consumeOnce(); this.bar?.consume(); },
      onTitle: (text) => { pane.title = String(text || '').slice(0, 40); this.renderStrip(); },
      onCommand: (cmd) => this.command(cmd),
      onTap: () => { if (!HW_KB && softKeyboard.auto() && !softKeyboard.isOpen()) softKeyboard.open(); else if (HW_KB) view.focusInput(); },
      onAuthExpired: () => this.requestClose(t('term.authExpired'), 'auth'),
      onShare: (info) => this.onShare(view, info),
      // Bild oder Datei eingefuegt oder abgelegt: auf den Host laden (term-upload.js, der SFTP-Weg der Dateien-App); die Pfade schreibt die Ansicht auf die Kommandozeile
      onFiles: async (files, { dir }) => { const m = await import('./term-upload.js'); return m.uploadToShell({ api: filesApi, conn: this.conn, dir, files, kit: !dialogWindowsAvailable(), say: (text) => this.toast(text, 4000) }); },
    });
    pane.view = view;
    return view;
  }

  /** Der Baum jedes Tabs wird neu in die Flaeche gelegt (die Elemente der Bereiche bleiben dieselben, xterm behaelt seinen Zustand) */
  render() {
    if (!this.area) return;
    const node = (n) => {
      if (isLeaf(n)) return this.panes.get(n.id).el;
      const box = document.createElement('div'); box.className = 'term-split ' + n.dir;
      const a = node(n.a), b = node(n.b);
      a.style.flex = `${n.ratio} 1 0`; b.style.flex = `${1 - n.ratio} 1 0`;
      box.append(a, b); return box;
    };
    this.tabs.tabs.forEach((tb, i) => {
      tb.el ??= Object.assign(document.createElement('div'), { className: 'term-tab' });
      tb.el.replaceChildren(node(tb.tree));
      tb.el.hidden = i !== this.tabs.current;
      if (!tb.el.parentNode) this.area.append(tb.el);
    });
    for (const p of this.panes.values()) p.el.classList.toggle('multi', leaves(this.tabs.tabs[this.tabOfPane(p.id)]?.tree || leaf(p.id)).length > 1);
    this.renderStrip(); this.syncShown();
  }
  renderStrip() {
    if (!this.strip) return;
    const many = this.tabs.tabs.length > 1;
    this.strip.hidden = !many;
    this.el.stage.style.setProperty('--term-tabs-h', many ? '34px' : '0px');
    if (!many) { this.strip.replaceChildren(); return; }
    this.strip.replaceChildren(...this.tabs.tabs.map((tb, i) => {
      const b = document.createElement('div'); b.className = 'term-tabbtn' + (i === this.tabs.current ? ' on' : ''); b.setAttribute('role', 'tab'); b.setAttribute('aria-selected', i === this.tabs.current ? 'true' : 'false');
      const label = document.createElement('span'); label.textContent = this.panes.get(tb.focus)?.title || t('term.tabN', { n: i + 1 });
      const x = document.createElement('button'); x.type = 'button'; x.textContent = '×'; x.title = x.ariaLabel = t('term.closeTab');
      b.append(label, x);
      b.addEventListener('mousedown', (e) => { if (e.target === x) return; e.preventDefault(); this.selectTab(i); });
      x.addEventListener('click', (e) => { e.stopPropagation(); this.closeTab(i); });
      return b;
    }));
  }
  /** Welche Bereiche sind zu sehen: die des aktuellen Tabs, solange die Sitzung vorn steht */
  syncShown() {
    const cur = new Set(leaves(this.tabs.tabs[this.tabs.current].tree));
    for (const p of this.panes.values()) p.view?.setShown(!!this.visible && cur.has(p.id));
    for (const p of this.panes.values()) p.el.classList.toggle('focus', p.view === this.view);
  }
  setFocus(id) {
    const pane = this.panes.get(id); if (!pane || !pane.view) return;
    const ti = this.tabOfPane(id); if (ti < 0) return;
    this.tabs.tabs[ti].focus = id;
    const changed = this.view !== pane.view;
    if (ti !== this.tabs.current) { this.tabs.current = ti; this.render(); }
    this.view = pane.view; this.client = pane.view;
    this.bar?.setView(pane.view);
    for (const p of this.panes.values()) p.el.classList.toggle('focus', p === pane);
    if (changed) { this.renderStrip(); this.refreshShare(); }
  }
  selectTab(i) { const tb = this.tabs.tabs[i]; if (!tb) return; this.tabs.current = i; this.render(); this.setFocus(tb.focus); this.view?.focus(); }

  /** Befehle aus den Tasten und dem Menue (term-keys.js); true, wenn gehandelt */
  command(cmd) {
    switch (cmd.a) {
      case 'newTab': this.newTab(); return true;
      case 'nextTab': this.selectTab(stepTab(this.tabs, 1)); return true;
      case 'prevTab': this.selectTab(stepTab(this.tabs, -1)); return true;
      case 'tab': this.selectTab(Math.min(cmd.index, this.tabs.tabs.length - 1)); return true;
      case 'closePane': this.closePane(this.paneOf(this.view)?.id); return true;
      case 'split': this.splitPane(cmd.dir); return true;
      case 'focus': { const tb = this.tabs.tabs[this.tabs.current]; const to = neighbor(tb.tree, tb.focus, cmd.dir); if (to) { this.setFocus(to); this.view?.focus(); } return true; }
      case 'resize': { const tb = this.tabs.tabs[this.tabs.current]; tb.tree = resize(tb.tree, tb.focus, cmd.dir); this.render(); return true; }
      default: return false;
    }
  }
  limitNote() { this.view?.notify(t('term.limit', { tabs: MAX_TABS, panes: MAX_PANES })); }
  newTab() {
    if (!canAddTab(this.tabs)) return this.limitNote();
    const id = 'p' + this.paneSeq++, pane = this.addPane(id, newSid(), this.freeSlot());
    this.tabs.tabs.push({ tree: leaf(id), focus: id }); this.tabs.current = this.tabs.tabs.length - 1;
    this.startPane(pane);
  }
  splitPane(dir) {
    if (!canSplit(this.tabs)) return this.limitNote();
    const tb = this.tabs.tabs[this.tabs.current], from = this.panes.get(tb.focus);
    const d = dir === 'auto' ? autoDir(from.el.clientWidth, from.el.clientHeight) : dir;
    const id = 'p' + this.paneSeq++, pane = this.addPane(id, newSid(), this.freeSlot());
    tb.tree = split(tb.tree, tb.focus, d, id);
    this.startPane(pane);
  }
  /** Das neue Terminal eines Tabs oder Bereichs: eigenes SSH, eigene Kennung, bekommt den Fokus */
  startPane(pane) {
    this.render();
    const view = this.makeView(pane);
    this.setFocus(pane.id);
    this.syncShown();
    view.connect();
  }
  closeTab(i) { const tb = this.tabs.tabs[i]; if (tb) for (const id of leaves(tb.tree)) this.removePane(id, i === 0 && this.tabs.tabs.length === 1); }
  closePane(id) { if (id) this.removePane(id, true); }
  /** Einen Bereich schliessen. Der letzte des letzten Tabs beendet die Sitzung (wenn endIfLast). Hing das Wiederverbinden an ihm, uebernimmt ein anderer. */
  removePane(id, endIfLast) {
    const pane = this.panes.get(id); if (!pane) return;
    if (this.panes.size === 1) { if (endIfLast) this.requestClose(); return; }
    const ti = this.tabOfPane(id), tb = this.tabs.tabs[ti];
    const leafIds = leaves(tb.tree), at = leafIds.indexOf(id);
    const next = remove(tb.tree, id);
    this.panes.delete(id);
    const wasMain = pane.view === this.main, wasFocus = pane.view === this.view;
    pane.share = null;
    pane.view?.destroy(); pane.el.remove();
    if (!next) { this.tabs.tabs.splice(ti, 1); this.tabs.current = Math.min(this.tabs.current, this.tabs.tabs.length - 1); if (this.tabs.current < 0) this.tabs.current = 0; }
    else { tb.tree = next; if (tb.focus === id) tb.focus = leaves(next)[Math.min(at, leaves(next).length - 1)]; }
    if (wasMain) { const heir = [...this.panes.values()].find((p) => p.view); this.main = heir ? heir.view : null; this.mainId = heir ? heir.id : 'p0'; }
    this.render();
    if (wasFocus || this.tabs.tabs[this.tabs.current].focus) this.setFocus(this.tabs.tabs[this.tabs.current].focus);
    this.view?.focus();
  }

  /* ---------- Verbindung ---------- */
  async start() {
    this.intentional = false; this.fatal = false; this.connectStarted = Date.now();
    this.restartMain = true; this.teardown(); this.restartMain = false;
    this.ensureLayout();
    const reconnecting = this.everConnected;
    this.setState(reconnecting ? 'reconnecting' : 'connecting', reconnecting ? t('term.reconnecting') : t('term.connecting'));
    if (reconnecting && this.keep) { this.stats.lost('restart'); this.busyOrQuiet(t('term.reconnecting'), true); } else this.showBusy(reconnecting ? t('term.reconnecting') : t('term.connecting'));
    let pane = this.panes.get(this.mainId);
    if (!pane) { pane = this.addPane('p0', this.id, 0); this.mainId = 'p0'; this.tabs = newTabs('p0'); }
    const view = this.makeView(pane);
    this.main = view;
    this.render();
    this.setFocus(pane.id);
    this.syncShown();
    if (!this.bar) this.bar = new TerminalBar({ view, container: this.el.stage, program: programOf(this.conn), touch: !HW_KB });      // Tastenzeile am Handy und Tablet (terminal-input.js)
    this.bar.setView(this.view);
    await view.connect();
  }
  /** Ein weiterer Bereich (nicht der, an dem das Wiederverbinden der Sitzung haengt): endet seine Shell, schliesst er sich; ein tmux-Bereich haengt sich nach einem Abriss selbst wieder an */
  onSideState(view, state, info) {
    const pane = this.paneOf(view);
    if (!pane || this.disposed || state === 'connecting') return;
    if (state === 'connected') { pane.tries = 0; if (this.pendingPrefill && view === this.view) this.flushPrefill(); return; }
    this.dropPaneShare(pane, 'closed');
    if (info.dialog) return;                                       // die Warnung wegen des Host-Schluessels steht in der Ansicht selbst
    const lost = state === 'closed' ? (!info.code || RETRY_CODES.has(info.code)) : state === 'error' && !info.fatal;
    if (this.keep && lost && (pane.tries = (pane.tries || 0) + 1) <= 3 && !this.intentional) { setTimeout(() => { if (this.panes.get(pane.id)?.view === view && !view.destroyed) view.connect(); }, 1500 * pane.tries); return; }
    this.removePane(pane.id, false);
  }

  onViewState(view, state, info) {
    if (this.disposed) return;
    if (view !== this.main) return this.onSideState(view, state, info);
    if (state === 'connecting') return;
    if (state === 'connected') {
      this.connected = true; this.everConnected = true; this.connectedAt = Date.now();
      this.bar?.setProgram(info.program || programOf(this.conn));
      // Laeuft die Sitzung in tmux, bleibt die Arbeit auf dem Ziel erhalten: nach einem Abriss wird sie wieder angehaengt (Fristen: resume.js, wie beim Stream)
      this.keep = info.keep === 'tmux';
      if (this.keep) { this.resume.offered('tmux', KEEP_SECONDS); this.resume.confirm(); } else this.resume.reset();
      this.resume.connected();
      clearTimeout(this.loudTimer); if (this.stats.restored()) this.statusBar.setLink(this.stats, false);
      this.el.overlay.hidden = true; this.el.spinner.hidden = true;
      this.setState('connected', t('term.connected'));
      if (this.pendingPrefill && view === this.view) this.flushPrefill();
      if (Sessions.active === this && HW_KB && view === this.view) view.focusInput();
      return;
    }
    this.connected = false;
    this.dropPaneShare(this.paneOf(view), 'closed');               // die Leitung ist weg, mit ihr das Teilen (der Server beendet es selbst)
    if (this.everConnected && !this.intentional) { const lc = this.main?.lastClose; this.stats.lost(document.hidden && lc?.reason !== 'silence' ? 'hidden' : lc?.reason || 'dropped'); this.statusBar.setLink(this.stats, true); }
    if (info.dialog) { this.el.overlay.hidden = true; this.setState('error', t('term.keyChangedState')); return; }   // die Warnung steht in der Ansicht selbst
    if (info.code === 777) { this.fatal = true; this.setState('taken', t('term.taken')); return this.showOverlay(info.message); }
    if (info.code === 797) { this.fatal = true; return this.requestClose(info.message); }                      // Obergrenze: Meldung des Servers
    if (state === 'error' && (info.fatal || !this.everConnected)) { this.fatal = !!info.fatal; return this.requestClose(info.message); }
    // tmux: die Arbeit lebt auf dem Ziel weiter, also wieder anhaengen (der Browser versucht es mit wachsenden Pausen, bis die Frist ablaeuft)
    const lost = state === 'closed' ? (!info.code || RETRY_CODES.has(info.code)) : state === 'error' && !info.fatal;
    if (this.keep && lost && this.scheduleKeepReconnect()) return;
    // Gibt es weitere Bereiche, schliesst sich dieser; der letzte zeigt wie bisher die Ueberlagerung
    if (this.panes.size > 1 && !info.dialog) { this.removePane(this.mainId, false); return; }
    // Verbindung stand, ist aber weg: die Shell auf dem Ziel endet mit der Verbindung, darum kein stilles Neuverbinden (das ergaebe eine leere neue Shell)
    this.setState('disconnected', state === 'closed' && info.code ? t('term.ended') : t('term.disconnected'));
    this.showOverlay(info.message || t('term.connectionClosed'));
  }

  /** Eine getrennte tmux-Sitzung wieder anhaengen: true, wenn ein Versuch geplant ist (false: die Frist ist um, die Ueberlagerung zeigt es). */
  scheduleKeepReconnect() {
    this.resume.lost();
    if (!this.resume.usable() || this.intentional || this.disposed) return false;
    this.setState('reconnecting', t('term.reconnecting'));
    this.busyOrQuiet(t('term.reconnecting'), true);        // kurze Unterbrechung: nur das kleine Zeichen, keine Ueberlagerung (die Ansicht wird neu aufgebaut, tmux zeichnet sie sofort wieder)
    clearTimeout(this.retryTimer);
    this.retryTimer = setTimeout(() => { if (!this.intentional && !this.disposed) this.start(); }, this.resume.nextDelay());
    return true;
  }

  teardown() {
    const main = this.main;
    this.main = null;
    for (const p of this.panes.values()) if (p.share && (!this.restartMain || p.view === main)) { p.share = null; }      // die Leitung endet, der Server beendet das Teilen
    this.refreshShare();
    if (!this.restartMain) {
      // Fenster zu, getrennt oder Seite verlassen: alle Bereiche enden. Beim Neustart (start) bleibt es bei dem einen Bereich.
      for (const p of this.panes.values()) if (p.view && p.view !== main) { p.view.destroy(); p.view = null; }
    }
    if (this.view === main) this.view = null;
    this.client = main;                       // super.teardown trennt this.client (= die Ansicht)
    super.teardown();
    main?.destroy();
    const mp = this.panes.get(this.mainId); if (mp) mp.view = null;
    if (!this.restartMain) { this.bar?.destroy(); this.bar = null; }
  }

  /**
   * Zurueck aus dem Hintergrund (Handy gesperrt): eine bestehende Verbindung bleibt, eine getrennte zeigt ihre Ueberlagerung; kein Neustart von selbst.
   * Ausnahme tmux: die Arbeit lebt auf dem Ziel, also wird nach laengerer Pause oder bei getrennter Leitung wieder angehaengt (auch beim Signal "Netz wieder da").
   */
  onPageVisible(away) {
    if (!this.keep || this.intentional || this.fatal || this.disposed || !this.everConnected) return;
    if (this.main && !this.connected && Date.now() - this.connectStarted < 10000) return;      // es wird gerade verbunden
    if (!this.connected) { this.stats.lost('hidden'); clearTimeout(this.retryTimer); this.start(); return; }
    // Lebt die Leitung noch? Probe-Ping; bei Stille schliesst die Ansicht die Leitung und onViewState haengt die tmux-Sitzung still wieder an.
    // Ein Server ohne Lebenszeichen: wie bisher nach mehr als 15 s neu anhaengen.
    const verdict = this.main ? this.main.probe(away) : 'reconnect';
    if (verdict === 'reconnect' && away > 15000) { this.stats.lost('hidden'); clearTimeout(this.retryTimer); this.start(); }
  }

  /* ---------- Groesse, Zoom, Sichtbarkeit: Zeichen statt Pixel, die Ansicht misst selbst ---------- */
  resize() { if (!this.panes) return; for (const p of this.panes.values()) p.view?.fitSoon(); }      // kann schon im Konstruktor der Huelle laufen, bevor die Bereiche da sind
  onStageResize() { this.resize(); }
  scheduleSize() { this.resize(); }
  pushSize() {}
  fitDisplay() {}
  /** Zoom der Leiste: Schriftgroesse (ein kleineres k heisst bei der Fernsteuerung "Inhalt groesser"). */
  setK(k) { this.view?.zoom(k < this.k ? 1 : -1); }
  rememberProfile() {}
  setVisible(on) { super.setVisible(on); if (this.area) { this.syncShown(); if (on) this.view?.focus(); } }
  focus() { if (HW_KB) this.view?.focusInput(); }
  blur() { this.view?.blur(); super.blur(); }

  /**
   * Text auf die Kommandozeile legen, ohne ihn zu senden (docs/HOST-AGENT.md: der Installationsbefehl mit frischem Einrichtungscode; der Benutzer sieht ihn, startet ihn mit Enter
   * und tippt sein sudo-Passwort selbst im Terminal). Es gibt keine Eingabeleiste mehr: der Text wird eingefuegt, sobald die Verbindung steht.
   */
  prefill(text) {
    this.pendingPrefill = String(text ?? '');
    if (this.connected) this.flushPrefill();
  }
  flushPrefill() { const text = this.pendingPrefill; this.pendingPrefill = ''; if (text) this.view?.paste(text); }

  /* ---------- Menue "Terminal" (desktop-remote.js) ---------- */
  menuState() {
    const v = this.view;
    return { hasSelection: !!(v && v.getSelection()), canTab: canAddTab(this.tabs), canSplit: canSplit(this.tabs), tabs: this.tabs.tabs.length, panes: this.panes.size, size: v ? v.fontSize : 14 };
  }
  menuAction(a, arg) {
    const v = this.view; if (!v) return;
    switch (a) {
      case 'copy': v.copy(); v.focus(); break;
      case 'paste': v.pasteFromClipboard(); break;
      case 'search': v.openSearch(); break;
      case 'zoom': if (arg) v.zoom(arg); else v.setFontSize(14); v.focus(); break;
      case 'newTab': this.newTab(); break;
      case 'split': this.splitPane(arg); break;
      case 'closePane': this.closePane(this.paneOf(v)?.id); break;
      case 'reconnect': if (v === this.main) this.start(); else v.connect(); break;
      default: break;
    }
  }

  /* ---------- Einfuegen: Text geht als Einfuegen ins Terminal (mit Klammer-Modus, wenn die Shell ihn kann) ---------- */
  pasteToRemote(text) { this.view?.paste(text); }
  pasteText(text) { this.view?.paste(text); }

  dispose() { this.intentional = true; super.dispose(); }
}

// Fuer 'terminal' gilt nur noch diese Sitzungsart (die Fernsteuerung in app.js kennt nur Desktops)
Sessions.registerFactory('terminal', (conn, o) => new TerminalSession(conn, o));
