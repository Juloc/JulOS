/* Push-Meldungen im Service Worker (docs/PUSH.md); sw.js laedt diese Datei mit importScripts. Die Nachricht vom Server enthaelt nur Namen und Codes
 * ({v, n, items: [{h: Hostname, r: Regel, k: alert|ok, id: Host, l: Nummer der Meldung}]}); der Text entsteht hier, in der Sprache des Geraets. Es wird nie mehr gezeigt als Hostname und Art
 * des Ereignisses: kein Pfad, keine Ausgabe, kein Geheimnis. Jede Push-Nachricht zeigt eine Benachrichtigung (der Browser verlangt das). */
const PUSH_TEXT = {
  de: {
    rule: { security: 'Neue Sicherheitsupdates', disk: 'Platte fast voll', service: 'Dienst oder Container ausgefallen', offline: 'Agent offline', reboot: 'Neustart nötig', test: 'Testmeldung: Meldungen funktionieren', passkey_added: 'Neuer Passkey eingerichtet', passkey_removed: 'Passkey entfernt' },
    ok: { offline: 'Agent wieder online', disk: 'Platte wieder in Ordnung', service: 'Dienst oder Container wieder in Ordnung' },
    many: (n) => `JulOS: ${n} Meldungen`, more: (n) => `und ${n} weitere`, plain: 'Neue Meldung', open: 'Öffnen', done: 'Erledigt',
    ask: { title: (c) => `${c} fragt`, line: (tool, app) => `${tool} in ${app}`, many: (n) => `${n} Anfragen warten`, check: 'Prüfen', deny: 'Ablehnen' },
  },
  en: {
    rule: { security: 'New security updates', disk: 'Disk almost full', service: 'Service or container failed', offline: 'Agent offline', reboot: 'Restart needed', test: 'Test message: notifications work', passkey_added: 'New passkey set up', passkey_removed: 'Passkey removed' },
    ok: { offline: 'Agent back online', disk: 'Disk back to normal', service: 'Service or container back to normal' },
    many: (n) => `JulOS: ${n} messages`, more: (n) => `and ${n} more`, plain: 'New message', open: 'Open', done: 'Done',
    ask: { title: (c) => `${c} asks`, line: (tool, app) => `${tool} in ${app}`, many: (n) => `${n} requests waiting`, check: 'Review', deny: 'Deny' },
  },
};

/** Text from outside shown in a notification: zero-width and bidi marks removed (they show nothing, so they could hide or reorder what a text says: soft hyphen, U+200B-200F, bidi embeddings and isolates, word joiner, BOM, Arabic letter mark), control characters and line separators made spaces, white space collapsed, cut at n. Same list as approvals-logic.js (the test holds them equal). */
const INVISIBLE = /[\u00ad\u061c\u200b-\u200f\u202a-\u202e\u2060\u2066-\u2069\ufeff]/g;
function stripText(x, n) { return String(x == null ? '' : x).replace(INVISIBLE, '').replace(/[\u0000-\u001f\u007f-\u009f]|\u202[89]/g, ' ').replace(/\s+/g, ' ').trim().slice(0, n); }

/** "save_item" -> "Save item": der Name des Werkzeugs in Worten (die Push-Nachricht traegt nur den Namen, nie einen Titel der KI-App; gleiche Regel wie humanTool in approvals-logic.js, der Test haelt beide gleich). */
function humanTool(name) {
  const s = stripText(name, 80).replace(/[_\-.]+/g, ' ').replace(/([a-z0-9])([A-Z])/g, '$1 $2').replace(/\s+/g, ' ').trim().toLowerCase();
  return s ? s[0].toUpperCase() + s.slice(1) : '';
}

/** Titel, Text, Tag und Ziel einer Benachrichtigung aus dem Inhalt der Push-Nachricht (rein, ohne Service-Worker-Umgebung). */
function describePush(payload, lang) {
  const tx = PUSH_TEXT[String(lang || '').toLowerCase().startsWith('de') ? 'de' : 'en'];
  // Anfrage eines KI-Agenten (docs/TOOL-STATEMENTS.md): {v, ask: {a: App, c: Client, t: Werkzeug, id, n: wie viele warten}}; "<Client> fragt", "<Werkzeug> in <App>", Knoepfe Pruefen und Ablehnen
  if (payload && payload.ask && typeof payload.ask === 'object') {
    const k = payload.ask, strip = stripText;
    const id = /^[0-9a-f-]{36}$/i.test(k.id || '') ? k.id.toLowerCase() : '', n = Number.isInteger(k.n) && k.n > 1 ? k.n : 1;
    const line = tx.ask.line(humanTool(k.t) || strip(k.t, 40), strip(k.a, 40));
    const one = n === 1 && id;
    return { title: one ? tx.ask.title(strip(k.c, 40) || 'JulOS') : tx.ask.many(n), body: one ? line : `${strip(k.c, 40)}: ${line}`, tag: one ? 'julos-ask:' + id : 'julos-ask', url: one ? '/approvals.html#' + id : '/approvals.html', ids: [], ask: one ? id : '',
      buttons: { open: tx.open, done: tx.done }, actions: one ? [{ action: 'check', title: tx.ask.check }, { action: 'deny', title: tx.ask.deny }] : [{ action: 'check', title: tx.ask.check }] };
  }
  // Meldung einer App (docs/SCOPE-HUB.md Teil d): Titel (mit dem Namen der App davor) und Text als reiner Text, die Adresse nur als https
  if (payload && payload.app && typeof payload.app.t === 'string') {
    const a = payload.app, strip = stripText;
    const url = typeof a.u === 'string' && /^https:\/\/[^\s]+$/.test(a.u) ? a.u : '/';
    return { title: strip(a.t, 110) || 'JulOS', body: strip(a.b, 200), tag: 'julos-app:' + strip(a.t, 40), url, ids: [], buttons: { open: tx.open, done: tx.done } };
  }
  const items = payload && Array.isArray(payload.items) ? payload.items.filter((i) => i && typeof i.r === 'string') : [];
  const clean = (s) => String(s == null ? '' : s).replace(INVISIBLE, '').replace(/[\u0000-\u001f\u007f]/g, '').slice(0, 40);
  const line = (i) => (i.k === 'ok' && tx.ok[i.r]) || tx.rule[i.r] || tx.plain;
  const link = (i) => (/^[0-9a-f-]{36}$/i.test(i.id || '') ? `/#host=${i.id.toLowerCase()}` : '/');
  // die Nummern der Meldungen (fuer "Erledigt" und "gesehen", docs/SHELL-UMBAU.md Punkt 17); die Testmeldung hat keine
  const ids = items.map((i) => i.l).filter((l) => Number.isSafeInteger(l) && l > 0);
  const buttons = { open: tx.open, done: tx.done };
  if (items.length === 0) return { title: 'JulOS', body: tx.plain, tag: 'julos-alerts', url: '/', ids, buttons };
  if (items.length === 1) { const i = items[0]; return { title: i.r === 'test' ? 'JulOS' : clean(i.h) || 'JulOS', body: line(i), tag: `${i.id || clean(i.h)}:${i.r}:${i.k}`, url: link(i), ids, buttons }; }
  const total = Number.isInteger(payload.n) && payload.n >= items.length ? payload.n : items.length;
  const hosts = new Set(items.map((i) => i.id || i.h));
  const lines = items.map((i) => `${clean(i.h)}: ${line(i)}`);
  if (total > items.length) lines.push(tx.more(total - items.length));
  return { title: tx.many(total), body: lines.join('\n'), tag: 'julos-alerts', url: hosts.size === 1 ? link(items[0]) : '/', ids, buttons };
}

/* Die Wege zum Server aus dem Worker: mit dem Cookie der Sitzung und der Sonderkopfzeile wie jede Aenderung der Seite (ApiGuard prueft auch den Origin) */
function notePost(path, body) {
  return fetch(path, { method: 'POST', credentials: 'same-origin', headers: { 'Content-Type': 'application/json', 'X-JulOS': '1' }, body: body ? JSON.stringify(body) : undefined }).catch(() => null);
}

if (typeof self !== 'undefined' && self.registration && typeof self.addEventListener === 'function') {
  self.addEventListener('push', (e) => {
    let payload = null;
    try { payload = e.data ? e.data.json() : null; } catch { payload = null; }
    const m = describePush(payload, self.navigator && self.navigator.language);
    // Android zeigt zwei Knoepfe (Oeffnen, Erledigt); iOS zeigt keine, dort oeffnet das Tippen
    const actions = m.actions ? m.actions : m.ids.length ? [{ action: 'open', title: m.buttons.open }, { action: 'done', title: m.buttons.done }] : [];
    e.waitUntil(Promise.all([
      self.registration.showNotification(m.title, { body: m.body, tag: m.tag, renotify: true, icon: '/icon-192.png', badge: '/icon-32.png', data: { url: m.url, ids: m.ids, ask: m.ask || '' }, actions }),
      // offene Seiten holen die Glocke sofort neu (noticefeed.js)
      self.clients.matchAll({ type: 'window' }).then((list) => list.forEach((c) => c.postMessage({ julos: 'notices' }))),
    ]));
  });

  /** Opens a page of this site (an open window with it is brought forward and told the new #hash). */
  const openUrl = (url) => self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((list) => {
    const path = url.split('#')[0], hash = url.includes('#') ? '#' + url.split('#')[1] : '';
    const have = list.find((c) => new URL(c.url).origin === self.location.origin && new URL(c.url).pathname === path);
    if (have) { have.postMessage({ julos: 'open', hash }); return have.focus(); }
    return self.clients.openWindow(url);
  });

  self.addEventListener('notificationclick', (e) => {
    e.notification.close();
    const data = e.notification.data || {}, ids = Array.isArray(data.ids) ? data.ids : [];
    const tellPages = () => self.clients.matchAll({ type: 'window' }).then((list) => list.forEach((c) => c.postMessage({ julos: 'notices' })));
    if (e.action === 'deny' && /^[0-9a-f-]{36}$/i.test(data.ask || '')) {       // "Ablehnen" on the notification: the safe direction, no second factor; if it does not go through the page opens instead
      e.waitUntil(notePost(`/api/mcp/approvals/${data.ask}/deny`, {}).then((r) => (r && r.ok ? tellPages() : openUrl(data.url || '/approvals.html'))));
      return;
    }
    if (e.action === 'done') {         // "Erledigt": die Meldungen gehen aus der Glocke, ohne JulOS zu oeffnen
      e.waitUntil(Promise.all(ids.map((id) => notePost(`/api/notices/${id}/done`))).then(tellPages));
      return;
    }
    const url = data.url || '/';
    if (url.startsWith('/approvals.html')) { e.waitUntil(openUrl(url)); return; }      // the page of the requests is not the main window: find it by its address
    const seen = ids.length ? notePost('/api/notices/seen', { upTo: Math.max(...ids) }) : Promise.resolve();      // geoeffnet = gesehen
    e.waitUntil(Promise.all([seen, self.clients.matchAll({ type: 'window', includeUncontrolled: true }).then((list) => {
      const open = list.find((c) => new URL(c.url).origin === self.location.origin);
      if (open) { open.postMessage({ julos: 'open', hash: url.startsWith('/#') ? url.slice(1) : '' }); open.postMessage({ julos: 'notices' }); return open.focus(); }
      return self.clients.openWindow(url);
    })]));
  });
}
