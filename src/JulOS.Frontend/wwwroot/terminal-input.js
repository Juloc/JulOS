/* =====================================================================
 * Tastenzeile fuer das Terminal am Handy und Tablet (docs/SHELL-UMBAU.md Punkt 20, davor docs/CLI-SESSIONS.md): Esc, Tab, Strg und Alt (kleben, bis die naechste Taste kommt;
 * zweimal tippen rastet ein), die Pfeile und "Mehr" (alle Tasten des Programms, Kopieren, Einfuegen, Schrift). Es gibt kein Eingabefeld und keine Senden-Taste mehr:
 * getippt und diktiert wird direkt ins Terminal. Am PC mit Maus und Tastatur steht keine Zeile da; der Ersthinweis fuer Claude und Codex bleibt.
 * Der reine Teil (Tastenbytes, letzte Adresse) ist ohne DOM getestet (tests/frontend/terminal-input.test.mjs).
 * ===================================================================== */
import { t, tk } from './i18n.js';
import { keysymBytes } from './terminal.js';
import { quickKeys, primaryKeys, isAssistant } from './terminal-programs.js';
import { StickyMods } from './keys-sticky.js';

/**
 * Die letzte Adresse (https) im Terminal, zum Beispiel die Anmeldeseite, die Claude oder Codex ausgeben. lines: die Zeilen von oben nach unten als { text, wrapped };
 * eine umbrochene Zeile gehoert zur vorigen (lange Adressen laufen ueber mehrere Zeilen). Gibt null, wenn es keine gibt.
 */
export function findLastUrl(lines) {
  const paras = [];
  for (const l of lines) { if (l.wrapped && paras.length) paras[paras.length - 1] += l.text; else paras.push(l.text); }
  for (let i = paras.length - 1; i >= 0; i--) {
    const m = paras[i].trimEnd().match(/https:\/\/[^\s"'<>`)\]]+/g);
    if (m) return m[m.length - 1].replace(/[.,;:]+$/, '');
  }
  return null;
}

/** Bytes (als Text) einer Schnelltaste; Pfeile im Anwendungsmodus bekommen ihr ESC O. */
export function keyBytes(spec, appCursor = false) {
  if (spec.text !== undefined) return spec.text;
  return keysymBytes(spec.sym, spec.mods || {}, appCursor);
}


const el = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; if (text) n.textContent = text; return n; };
const ICON_UP = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M7.41 15.41 12 10.83l4.59 4.58L18 14l-6-6-6 6z" fill="currentColor"/></svg>';

/**
 * Die Tastenzeile am unteren Rand der Terminal-Buehne. opts: { view: TerminalView (die mit dem Fokus, wechselt mit setView), container: Buehne, program, touch }.
 * Ohne touch (PC mit Maus und Tastatur) bleibt die Zeile weg; der Ersthinweis und das Blatt "Mehr" gibt es trotzdem nur, wo sie gebraucht werden.
 * Die Hoehe steht als --term-bar-h an der Buehne, das Terminal ueber ihr folgt ihr (terminal.css).
 */
export class TerminalBar {
  constructor(opts) {
    this.view = opts.view;
    this.container = opts.container;
    this.program = opts.program;
    this.touch = !!opts.touch;
    this.destroyed = false;
    this.sticky = new StickyMods({ down: (sym) => this.view?.sendKeyEvent(true, sym), up: (sym) => this.view?.sendKeyEvent(false, sym), changed: () => this.paintMods() });
    this.build();
  }

  build() {
    this.root = el('div', 'term-bar');
    this.root.setAttribute('role', 'region');
    this.root.setAttribute('aria-label', t('term.barLabel'));
    this.keys = el('div', 'term-keys');
    this.keys.setAttribute('role', 'toolbar');
    this.keys.setAttribute('aria-label', t('term.quickKeys'));
    this.renderKeys();
    this.moreBtn = this.button('term-more-btn', `<span>${t('term.more')}</span>${ICON_UP}`, t('term.moreKeys'));
    this.moreBtn.setAttribute('aria-haspopup', 'dialog');
    this.moreBtn.addEventListener('click', () => (this.more ? this.closeMore() : this.openMore()));
    this.root.append(this.keys, this.moreBtn);
    this.root.hidden = !this.touch;
    this.container.append(this.root);
    this.buildTip();
    if (typeof ResizeObserver === 'function') { this.ro = new ResizeObserver(() => this.measure()); this.ro.observe(this.root); }
    this.measure();
  }

  /** Knoepfe nehmen dem Terminal nie den Fokus (die Bildschirmtastatur bleibt offen). */
  button(cls, html, label, text = false) {
    const b = el('button', cls);
    b.type = 'button';
    if (text) b.textContent = html; else b.innerHTML = html;
    b.setAttribute('aria-label', label);
    b.title = label;
    b.addEventListener('pointerdown', (e) => e.preventDefault());
    b.addEventListener('mousedown', (e) => e.preventDefault());
    return b;
  }

  renderKeys() {
    this.keys.replaceChildren();
    for (const spec of primaryKeys(this.program)) {
      if (spec.mod) {
        const b = this.button('term-key term-mod', spec.label, t(spec.aria), true);
        b.dataset.mod = spec.mod; b.setAttribute('aria-pressed', 'false');
        b.addEventListener('click', () => this.sticky.tap(spec.mod, Date.now()));
        this.keys.appendChild(b);
      } else this.keys.appendChild(this.keyButton(spec, 'term-key'));
    }
    if (this.more) this.closeMore();
    this.paintMods();
  }
  keyButton(spec, cls) {
    const b = this.button(cls, spec.label, t(spec.aria), true);
    b.dataset.key = spec.id;
    b.addEventListener('click', () => this.pressKey(spec));
    return b;
  }
  /** Strg und Alt zeigen ihren Zustand: einmal (gilt fuer die naechste Taste) oder eingerastet */
  paintMods() {
    for (const b of this.keys.querySelectorAll('[data-mod]')) {
      const st = this.sticky.get(b.dataset.mod);
      b.classList.toggle('on', st !== 'off'); b.classList.toggle('lock', st === 'lock');
      b.setAttribute('aria-pressed', st === 'off' ? 'false' : 'true');
    }
  }
  /** Eine Taste ist angekommen: was nur fuer eine Taste galt, loslassen */
  consume() { this.sticky.consume(); }
  /** Der Fokus wechselt in einen anderen Bereich: gedrueckte Haltetasten loslassen, damit sie nicht im alten haengen bleiben */
  setView(view) { if (view === this.view) return; this.sticky.releaseAll(); this.view = view; }

  /** Das Blatt "Mehr Tasten": alle Tasten mit Namen, Kopieren, Einfuegen, Schrift, Adresse oeffnen, Hilfe */
  openMore() {
    const panel = el('div', 'term-more');
    panel.setAttribute('role', 'dialog');
    panel.setAttribute('aria-label', t('term.moreKeys'));
    const head = el('div', 'term-more-h');
    head.append(el('b', '', t('term.moreKeys')));
    const done = this.button('term-more-done', t('common.done'), t('common.done'), true);
    done.addEventListener('click', () => this.closeMore());
    head.append(done);
    const grid = el('div', 'term-more-keys');
    for (const spec of quickKeys(this.program)) {
      const b = this.keyButton(spec, 'term-key big');
      b.replaceChildren(el('b', '', spec.label), el('small', '', t(spec.aria)));
      grid.append(b);
    }
    const acts = el('div', 'term-more-acts');
    const act = (label, fn) => { const b = this.button('term-act', label, label, true); b.addEventListener('click', fn); acts.append(b); return b; };
    act(t('term.copy'), () => this.copySelection());
    act(t('term.paste'), () => { this.closeMore(); this.view.pasteFromClipboard(); });
    act(t('term.fontSmaller'), () => this.view.zoom(-1));
    act(t('term.fontLarger'), () => this.view.zoom(1));
    if (isAssistant({ kind: 'terminal', program: this.program })) {
      act(t('term.openUrl'), () => this.openUrl());
      act(t('term.tipShow'), () => { this.closeMore(); this.showTip(true); });
    }
    panel.append(head, grid, acts);
    this.container.append(panel);
    this.more = panel;
    this.moreBtn.setAttribute('aria-expanded', 'true');
  }
  closeMore() {
    if (this.more) { this.more.remove(); this.more = null; }
    this.moreBtn.removeAttribute('aria-expanded');
  }

  /** Ersthinweis fuer Claude und Codex: so klappt die Anmeldung. Er erscheint einmal je Programm, bis er mit "Verstanden" geschlossen wird. */
  buildTip() {
    this.tip = null;
    if (!isAssistant({ kind: 'terminal', program: this.program })) return;
    let seen = false; try { seen = localStorage.getItem('pd.termTip.' + this.program) === '1'; } catch { /* egal */ }
    if (!seen) this.showTip(false);
  }
  showTip(force) {
    if (this.tip) return;
    const name = this.program === 'codex' ? 'Codex' : 'Claude';
    const tip = el('div', 'term-tip');
    tip.setAttribute('role', 'region');
    tip.setAttribute('aria-label', t('term.tipTitle', { name }));
    tip.append(el('b', '', t('term.tipTitle', { name })));
    const steps = el('ol', ''); for (const k of [tk('term.tipStep1'), tk('term.tipStep2'), tk('term.tipStep3')]) steps.append(el('li', '', t(k)));
    tip.append(steps);
    const row = el('div', 'term-tip-act');
    const open = this.button('term-act', t('term.openUrl'), t('term.openUrl'), true); open.addEventListener('click', () => this.openUrl());
    const ok = this.button('term-act primary', t('term.tipOk'), t('term.tipOk'), true);
    ok.addEventListener('click', () => { try { localStorage.setItem('pd.termTip.' + this.program, '1'); } catch { /* egal */ } tip.remove(); this.tip = null; });
    row.append(open, ok); tip.append(row);
    this.container.append(tip);
    this.tip = tip;
  }
  /** Die letzte Adresse im Terminal oeffnen (nur https, nur auf Tipp): die Anmeldeseite von Claude oder Codex */
  openUrl() {
    const buf = this.view.term && this.view.term.buffer && this.view.term.buffer.active;
    const lines = [];
    if (buf) for (let i = Math.max(0, buf.length - 400); i < buf.length; i++) { const ln = buf.getLine(i); if (ln) lines.push({ text: ln.translateToString(false), wrapped: ln.isWrapped }); }
    const url = findLastUrl(lines);
    if (!url) { this.view.notify(t('term.noUrl')); return; }
    let host = ''; try { host = new URL(url).host; } catch { this.view.notify(t('term.noUrl')); return; }
    this.view.notify(t('term.openingUrl', { host }));
    window.open(url, '_blank', 'noopener,noreferrer');
  }

  /** Programm geaendert (der Server hat zum Beispiel auf die Shell zurueckgegriffen): andere Schnelltasten. */
  setProgram(program) {
    if (!program || program === this.program) return;
    this.program = program;
    this.renderKeys();
  }

  pressKey(spec) {
    if (!this.view.connected) return;
    const bytes = keyBytes(spec, !!this.view.term?.modes.applicationCursorKeysMode);
    if (bytes) this.view.sendText(bytes);
  }

  copySelection() {
    if (!this.view.getSelection()) { this.view.notify(t('term.nothingSelected')); return; }
    this.view.copy();
  }

  measure() {
    if (this.destroyed) return;
    const h = this.touch ? Math.ceil(this.root.getBoundingClientRect().height) : 0;
    this.container.style.setProperty('--term-bar-h', h + 'px');
  }

  destroy() {
    this.destroyed = true;
    this.sticky.releaseAll();
    this.ro?.disconnect();
    this.root.remove(); if (this.tip) this.tip.remove(); if (this.more) this.more.remove();
    this.container.style.removeProperty('--term-bar-h');
  }
}
