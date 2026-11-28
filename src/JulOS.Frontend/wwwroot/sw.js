/* Service Worker: haelt die App-Huelle bereit (schneller Start) und holt Updates zuerst aus dem Netz. API-Aufrufe und WebSocket-Verbindungen
 * werden nie zwischengespeichert. Eine neue Version wartet, bis die Seite sie anbietet und die Person "Neu laden" drueckt (pwa.js, docs/SHELL-UMBAU.md Punkt 16):
 * kein stiller Wechsel mehr, waehrend die offene Seite noch den alten Code ausfuehrt. */
importScripts('/sw-push.js');   // push- und notificationclick-Handler (Push-Meldungen); ging beim Merge 442ca688 verloren
const VERSION = 'pd-v111';
const OFFLINE = '/offline.html';
const SHELL = ['/', '/i18n.js', '/i18n-errors.js', '/i18n/de.js', '/i18n/en.js', '/app.js', '/stream.js', '/mouse.js', '/stream-audio.js', '/audiodiag.js', '/stream-audio-worklet.js', '/codecs.js', '/sessions.js', '/resume.js', '/link-health.js', '/terminal.js', '/terminal-session.js', '/terminal-programs.js', '/terminal-input.js', '/terminal-share.js', '/dock-side.js', '/wallpaper.js', '/term-keys.js', '/term-layout.js', '/terminal.css', '/clip.js', '/clipdiag.js', '/clipperm.js', '/layoutlog.js', '/kbpan.js', '/shell.js', '/shell-pick.js', '/quick.js', '/folders.js', '/folder-dialog.js', '/prefs.js', '/scheme.js', '/account.js', '/security.js', '/stepup.js', '/passkeys.js', '/passkeys.css', '/qr.js', '/nettools.js', '/hosts.js', '/hostinfo.js', '/hostactions.js', '/hostactions-dialog.js', '/hosttasks.js', '/settings.js', '/desktop.js', '/desktop-files.js', '/files-app.js', '/files-core.js', '/files.css', '/desktop-modules.js', '/modules.js', '/mobile-modules.js', '/desktop-remote.js', '/desktop.css', '/mobile.js', '/mobile.css', '/m3.css', '/style.css', '/manifest.webmanifest', '/icon.svg', '/icon-32.png', '/icon-180.png', '/icon-192.png', '/icon-512.png', '/perf.js', '/statusbar.js', '/popout.html', '/popout.js', '/popout.css', '/popout-keys.js', '/popout-main.js', '/login.js', '/heimnetz.js', '/widgets.js', '/widgets.css', '/hostpage.js', '/hostui.css', '/hostagent.js', '/hostview.js', '/hostlist.js', '/hostui.js', '/hostlogin.js', '/alerts.js', '/alerts.css', '/sw-push.js', '/desktop-window.js', '/desktop-snap.js', '/desktop-keys.js', '/desktop-wm.js', '/desktop-workspace.js', '/dialogwin.css', '/files-ui.js', '/files-explorer.js', '/files-menu.js', '/files-editor.js', '/editor-logic.js', '/editor.css', '/vendor/codemirror/6.43.15/codemirror.mjs', '/vendor/codemirror/6.43.15/js-yaml.mjs', '/files-tree.js', '/confirm.js', '/files-viewer.js', '/viewer.css', '/desktop-taskbar.js', '/desktop-taskbar-geom.js', '/desktop-remote-apps.js', '/remote-apps.js', '/workspaces.js', '/search.js', '/desktop-centre.js', '/notices.js', '/icons.js', '/icons.css', '/app-icons.js', '/icons/conn/monitor.webp', '/icons/conn/vnc.webp', '/icons/conn/windows.webp', '/icons/conn/terminal.webp', '/icons/conn/linux.webp', '/icons/conn/spark.webp', '/icons/conn/code.webp', '/icons/conn/bolt.webp', '/icons/conn/server.webp', '/icons/conn/layers.webp', '/icons/conn/smarthome.webp', '/icons/conn/nas.webp', '/icons/conn/cpu.webp', '/icons/conn/laptop.webp', '/icons/conn/phone.webp', '/icons/conn/containers.webp', '/icons/conn/database.webp', '/icons/conn/cloud.webp', '/icons/conn/globe.webp', '/icons/conn/lock.webp', '/icons/conn/folder.webp', '/icons/conn/file.webp', '/icons/conn/activity.webp', '/icons/conn/grid.webp', '/icons/conn/shield.webp', '/icons/conn/key.webp', '/icons/conn/star.webp', '/icons/conn/home.webp', '/icons/app/launcher.webp', '/icons/app/connections.webp', '/icons/app/hosts.webp', '/icons/app/files.webp', '/icons/app/settings.webp', '/icons/app/apps.webp', '/icons/app/system.webp', '/icons/app/widgets.webp', '/icons/app/caddy.webp', '/icons/app/ddns.webp', '/icons/app/docker.webp', '/icons/app/claude.webp', '/icons/app/codex.webp', '/desktop-apps.js', '/desktop-icons.js', '/desktop-drag.js', '/appearance.js', '/icon-picker.js', '/ai.js', '/ai.css', '/oidc-apps.js', '/oidc.css', '/touch-gestures.js', '/touch-pointer.js', '/touch-ui.js', '/touch-settings.js', '/touch.css', '/clip-panel.js', '/keys-shortcuts.js', '/keys-sticky.js', '/kb-input.js', '/clip-sync.js', '/term-paste.js', '/term-upload.js', '/kept.js', '/mcp.js', '/mcp.css', '/navpill.js', '/pwa.js', '/offline.html', '/offline.css', '/offline.js', '/noticefeed.js'];

self.addEventListener('install', (e) => {
  e.waitUntil(caches.open(VERSION).then((c) => c.addAll(SHELL)));
});
// "Neu laden" auf der Seite (pwa.js): erst dann uebernimmt die wartende Version. Nachrichten an den Worker kommen nur von Seiten derselben Herkunft.
self.addEventListener('message', (e) => { if (e.data === 'skip-waiting') self.skipWaiting(); });
self.addEventListener('activate', (e) => {
  e.waitUntil(caches.keys().then((ks) => Promise.all(ks.filter((k) => k !== VERSION).map((k) => caches.delete(k)))).then(() => self.clients.claim()));
});
self.addEventListener('fetch', (e) => {
  const req = e.request, url = new URL(req.url);
  if (req.method !== 'GET' || url.origin !== self.location.origin || url.pathname.startsWith('/api/') || url.pathname.startsWith('/oidc/') || url.pathname.startsWith('/.well-known/')) return;     // die Anmelde-Zentrale nie aus dem Speicher
  // eigene Fassung, entfernen sobald base 0.4.7 das hat: ein Seitenaufruf ohne Netz (oder mit "Server nicht erreichbar" vom Proxy davor) bekommt die ruhige Seite
  // offline.html statt der gespeicherten Startseite: JulOS ohne Server kann nichts Wahres zeigen, die Startseite liefe nur in Fehler oder in die Anmeldung.
  const nav = req.mode === 'navigate', calm = () => caches.match(OFFLINE);
  e.respondWith(
    fetch(req).then((res) => {
      if (nav && res.status >= 502 && res.status <= 504) return calm().then((m) => m || res);
      if (res.ok) { const copy = res.clone(); caches.open(VERSION).then((c) => c.put(req, copy)); }
      return res;
    }).catch(() => (nav ? calm() : caches.match(req)).then((m) => m || Response.error()))
  );
});
