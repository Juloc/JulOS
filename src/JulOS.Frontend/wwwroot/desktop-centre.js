/* =====================================================================
 * Kontrollzentrum (docs/SHELL-UMBAU.md, Punkt 6): ein Panel unter einem Knopf der Menueleiste mit Ton und Mikrofon der Fern-Sitzung im Fokus
 * und den Schnellschaltern. Nur das Element: keine Globalen von JulOS, kein Import aus der App. Was die Zeilen zeigen (model) und was ein
 * Schalter tut (run), kommt vom Aufrufer; jeder Schalter ruft dort denselben Code wie an seinem alten Platz. So kann das Handy (Punkt 9)
 * dasselbe Element als Blatt von unten zeigen.
 *
 * model: {
 *   session: { title, detail } | null,                     Zeile ueber der Sitzung (Name und Host, Leitung)
 *   sound:  { on, volume (0..100), hint, reason },         reason: Text, warum es nicht geht (dann ausgegraut)
 *   mic:    { on, hint, reason },
 *   switches: [{ id, label, icon, on, run } | { id, label, icon, choices: [[wert, Text]], value, pick(wert) }],
 * }
 * actions: { sound(), volume(Prozent), mic() }   (duerfen ein Versprechen liefern; danach zeichnet der Aufrufer mit update neu)
 * ===================================================================== */

/** @param {{ text: (key: string) => string, glyph: (name: string) => string, actions: object }} deps */
export function createControlCentre({ text, glyph, actions }) {
  const el = document.createElement('div');
  el.className = 'dk-menu dk-cc'; el.setAttribute('role', 'dialog'); el.setAttribute('aria-label', text('title'));
  let model = null;

  const h = (tag, cls, txt) => { const e = document.createElement(tag); if (cls) e.className = cls; if (txt !== undefined) e.textContent = txt; return e; };
  /** Ein Schalter als Knopf mit role=switch: Symbol, Beschriftung, Zustand rechts */
  const toggle = (icon, label, on, hint, disabled, run) => {
    const b = h('button', 'dk-b dk-it dk-cc-sw'); b.type = 'button';
    b.setAttribute('role', 'switch'); b.setAttribute('aria-checked', String(!!on));
    b.innerHTML = glyph(icon); b.append(h('span', '', label));
    if (hint) b.append(h('span', 'dk-hint', hint));
    b.append(h('span', 'dk-cc-knob' + (on ? ' on' : '')));
    if (disabled) b.disabled = true; else b.addEventListener('click', run);
    return b;
  };

  function render() {
    const m = model; if (!m) return;
    el.replaceChildren();
    // Sitzung: Name, Host und Leitung (aus den Werten der Statusleiste)
    const head = h('div', 'dk-cc-sess');
    head.append(h('b', '', m.session ? m.session.title : text('noSession')));
    if (m.session && m.session.detail) head.append(h('span', '', m.session.detail));
    el.append(head);
    // Ton und Mikrofon: ohne Fern-Sitzung (oder bei VNC) ausgegraut mit dem Grund
    const s = m.sound, mic = m.mic;
    el.append(toggle('volume', text('sound'), s.on, s.reason ? '' : s.hint, !!s.reason, () => actions.sound()));
    const vol = h('label', 'dk-cc-vol');
    const range = h('input'); range.type = 'range'; range.min = '0'; range.max = '100'; range.step = '5'; range.value = String(s.volume);
    range.setAttribute('aria-label', text('volume')); range.disabled = !!s.reason;
    range.addEventListener('input', () => actions.volume(Number(range.value)));
    vol.append(h('span', '', text('volume')), range);
    el.append(vol);
    el.append(toggle('mic', text('mic'), mic.on, mic.reason ? '' : mic.hint, !!mic.reason, () => actions.mic()));
    const reason = s.reason || mic.reason;
    if (reason) el.append(h('p', 'dk-cc-why', reason));
    // Schnellschalter
    el.append(h('div', 'dk-sepl'), h('div', 'dk-cap', text('quick')));
    for (const x of m.switches) {
      if (!x.choices) { el.append(toggle(x.icon, x.label, x.on, '', false, () => x.run())); continue; }
      // Auswahl (Dock-Modus): eine Ueberschrift, darunter die Moeglichkeiten wie im Dock-Menue mit Haken
      const group = h('div', 'dk-cc-choice'); group.setAttribute('role', 'radiogroup'); group.setAttribute('aria-label', x.label);
      const cap = h('div', 'dk-cc-ch'); cap.innerHTML = glyph(x.icon); cap.append(h('span', '', x.label)); group.append(cap);
      for (const [v, label] of x.choices) {
        const b = h('button', 'dk-b dk-it dk-cc-opt'); b.type = 'button'; b.setAttribute('role', 'radio'); b.setAttribute('aria-checked', String(v === x.value));
        b.innerHTML = glyph(v === x.value ? 'check' : 'blank'); b.append(h('span', '', label));
        b.addEventListener('click', () => x.pick(v));
        group.append(b);
      }
      el.append(group);
    }
  }

  return {
    el,
    /** Neue Werte (nach einer Aktion oder einem Wechsel der Sitzung); der Fokus der Tastatur bleibt auf demselben Schalter */
    update(next) {
      model = next;
      const list = () => [...el.querySelectorAll('button, input')];
      const f = list().indexOf(document.activeElement);
      render();
      if (f >= 0) list()[f]?.focus();
    },
    /** Einmal je Sekunde: nur die Zeile der Leitung; hat sich mehr geaendert (Sitzung da oder weg, Ton an oder aus), alles neu. Ein gezogener Regler bleibt stehen. */
    detail(next) {
      const old = model, same = old && !!old.session === !!next.session && old.sound.reason === next.sound.reason && old.sound.on === next.sound.on && old.mic.on === next.mic.on;
      const dragging = document.activeElement && document.activeElement.type === 'range' && el.contains(document.activeElement);
      if (!same && !dragging) { this.update(next); return; }
      model = { ...old, session: next.session };
      const span = el.querySelector('.dk-cc-sess span'); if (span && next.session) span.textContent = next.session.detail || '';
    },
  };
}

/* =====================================================================
 * Mitteilungen (docs/SHELL-UMBAU.md, Punkt 7): das Panel unter der Glocke. Die Eintraege kommen aus notices.js (grouped), gezeichnet wird hier.
 * deps: { text(key), glyph(name), time(ms) -> Text, groupLabel(group), actions: { run(entry), remove(id), clearGroup(group), clearAll() } }
 * Texte der Eintraege werden nur als textContent gesetzt (sie koennen von einem Host oder Ziel stammen).
 * ===================================================================== */
export function createNoticeCentre({ text, glyph, time, groupLabel, actions }) {
  const el = document.createElement('div');
  el.className = 'dk-menu dk-nc'; el.setAttribute('role', 'dialog'); el.setAttribute('aria-label', text('title'));
  const h = (tag, cls, txt) => { const e = document.createElement(tag); if (cls) e.className = cls; if (txt !== undefined) e.textContent = txt; return e; };
  const small = (label, icon, run) => { const b = h('button', 'dk-b dk-nc-x'); b.type = 'button'; b.setAttribute('aria-label', label); b.title = label; b.innerHTML = glyph(icon); b.addEventListener('click', run); return b; };

  function render(groups) {
    el.replaceChildren();
    const head = h('div', 'dk-nc-head'); head.append(h('b', '', text('title')));
    if (groups.length) { const all = h('button', 'dk-b dk-nc-all', text('clearAll')); all.type = 'button'; all.addEventListener('click', () => actions.clearAll()); head.append(all); }
    el.append(head);
    if (!groups.length) { el.append(h('p', 'dk-nc-none', text('none'))); return; }
    const list = h('div', 'dk-nc-list');
    for (const g of groups) {
      // je Gruppe (Quelle): Name, Zahl, "Erledigt" fuer alle darin
      const gh = h('div', 'dk-nc-gh'); gh.append(h('span', '', groupLabel(g.group)), h('span', 'dk-nc-n', String(g.entries.length)), small(text('clearGroup') + ': ' + groupLabel(g.group), 'check', () => actions.clearGroup(g.group)));
      list.append(gh);
      // je Eintrag: Titel (Host oder Name), Text, Zeit, "Oeffnen" (seine Aktion); rechts "Erledigt" und, wo es geht, "Diese Art stummschalten"
      for (const e of g.entries) {
        const row = h('div', 'dk-nc-e' + (e.error ? ' err' : '') + (e.read ? '' : ' new'));
        const body = h('div', 'dk-nc-b');
        if (e.title) body.append(h('b', 'dk-nc-h', e.title));
        body.append(h('span', 'dk-nc-t', e.text), h('i', '', time(e.at)));
        if (e.action) { const b = h('button', 'dk-b dk-btn dk-nc-act', e.action.label); b.type = 'button'; b.addEventListener('click', () => actions.run(e)); body.append(b); }
        const side = h('div', 'dk-nc-side');
        side.append(small(text('clear'), 'check', () => actions.remove(e.id)));
        if (actions.muteable && actions.muteable(e)) side.append(small(text('mute'), 'bellOff', () => actions.mute(e)));
        row.append(body, side);
        list.append(row);
      }
    }
    el.append(list);
  }
  return { el, update: (groups) => { const top = el.querySelector('.dk-nc-list')?.scrollTop || 0; render(groups); const l = el.querySelector('.dk-nc-list'); if (l) l.scrollTop = top; } };
}
