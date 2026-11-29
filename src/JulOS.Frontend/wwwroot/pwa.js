/* Installierbar und frisch (docs/SHELL-UMBAU.md Punkt 16; das Muster von pwa() aus base 0.4, als eigener Code, weil JulOS das UI-Kit der Base nicht laedt).
 * - Der Service Worker wird registriert; eine neue Version wartet (sw.js wechselt nicht mehr still). Oben erscheint eine ruhige Zeile "Neue Version · Neu laden";
 *   erst der Druck darauf laesst den neuen Worker uebernehmen, dann laedt die Seite einmal neu. Nie ein Neuladen von selbst: eine laufende Sitzung wuerde abreissen.
 * - Meldet das Geraet "offline", steht oben eine zweite ruhige Zeile, bis es wieder "online" meldet. Sitzungen zeigen ihr Wiederverbinden selbst.
 * - "Als App installieren" (Profil): der Knopf nur, wenn der Browser es anbietet (beforeinstallprompt); auf iOS ein kurzer Hinweis, weil Safari keinen Knopf kennt.
 * Beim Laden der Datei passiert nichts (startPwa() startet es), damit installState in tests/frontend/pwa.test.mjs rein geprueft werden kann. */
import { t } from './i18n.js';

/** Wie die Zeile im Profil aussieht: 'prompt' (Knopf), 'ios' (Hinweis), 'none' (keine Zeile: installiert oder vom Browser nicht angeboten) */
export function installState({ prompt = false, standalone = false, ios = false } = {}) {
  if (standalone) return 'none';
  if (prompt) return 'prompt';
  return ios ? 'ios' : 'none';
}
/** iPhone und iPad (das iPad meldet sich als Mac mit Touch) */
export const isIos = (ua = '', platform = '', touchPoints = 0) => /iP(hone|ad|od)/.test(ua) || (platform === 'MacIntel' && touchPoints > 1);

let waiting = null, offline = false, wantReload = false, lines = null, installEvt = null;
const listeners = new Set();
const changed = () => listeners.forEach((fn) => { try { fn(); } catch { /* egal */ } });

function line(kind, text, button) {
  const el = document.createElement('div');
  el.className = 'pwa-line ' + kind; el.setAttribute('role', 'status');
  const s = document.createElement('span'); s.textContent = text; el.appendChild(s);
  if (button) { const b = document.createElement('button'); b.type = 'button'; b.textContent = button.label; b.addEventListener('click', button.run); el.appendChild(b); }
  return el;
}
/** Die beiden Zeilen haengen am Wurzelelement, damit kein Neuzeichnen des body sie entfernt (wie in der Base) */
function paint() {
  const list = [];
  if (offline) list.push(line('off', t('pwa.offline')));
  if (waiting) list.push(line('upd', t('pwa.update'), { label: t('pwa.reload'), run: () => { wantReload = true; waiting.postMessage('skip-waiting'); } }));
  if (!list.length) { if (lines) lines.remove(); lines = null; return; }
  if (!lines) { lines = document.createElement('div'); lines.className = 'pwa-lines'; }
  lines.replaceChildren(...list);
  if (!lines.isConnected) document.documentElement.appendChild(lines);
}
function setOffline(v) { if (v === offline) return; offline = v; paint(); }

export function startPwa() {
  addEventListener('offline', () => setOffline(true));
  addEventListener('online', () => setOffline(false));
  if (navigator.onLine === false) setOffline(true);
  addEventListener('beforeinstallprompt', (e) => { e.preventDefault(); installEvt = e; changed(); });
  addEventListener('appinstalled', () => { installEvt = null; changed(); });
  if (!('serviceWorker' in navigator) || !window.isSecureContext) return;
  // nur anbieten, wenn schon ein Worker die Seite fuehrt: beim allerersten Besuch gibt es nichts zu erneuern
  const offer = (w) => { if (navigator.serviceWorker.controller) { waiting = w; paint(); } };
  navigator.serviceWorker.register('/sw.js').then((reg) => {
    if (reg.waiting) offer(reg.waiting);
    reg.addEventListener('updatefound', () => {
      const w = reg.installing;
      if (w) w.addEventListener('statechange', () => { if (w.state === 'installed') offer(w); });
    });
    // wer zu einem offenen Tab zurueckkommt, bekommt die neue Version auch angeboten
    document.addEventListener('visibilitychange', () => { if (!document.hidden) reg.update().catch(() => {}); });
  }).catch(() => { /* JulOS laeuft auch ohne */ });
  navigator.serviceWorker.addEventListener('controllerchange', () => { if (wantReload) location.reload(); });
}

/** Der Zustand fuer die Zeile im Profil */
export const installNow = () => installState({
  prompt: !!installEvt,
  standalone: matchMedia('(display-mode: standalone)').matches || navigator.standalone === true,
  ios: isIos(navigator.userAgent, navigator.platform, navigator.maxTouchPoints || 0),
});
/** Zeigt den Dialog des Browsers; danach ist das Angebot verbraucht (der Browser macht ein neues, wenn es wieder geht) */
export async function install() {
  const e = installEvt; if (!e) return;
  installEvt = null;
  try { await e.prompt(); await e.userChoice; } catch { /* abgelehnt oder nicht mehr gueltig */ }
  changed();
}
/** Meldet, wenn sich das Angebot aendert (die Zeile im Profil zeichnet sich neu) */
export function onInstallChange(fn) { listeners.add(fn); return () => listeners.delete(fn); }
