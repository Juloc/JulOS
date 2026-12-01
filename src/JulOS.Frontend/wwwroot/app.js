import { StreamClient } from './stream.js';
import { MouseInput, mouseState } from './mouse.js';
import { normalizeTb, vmSize, workRect, displayOffset } from './desktop-taskbar-geom.js';
import { Resume } from './resume.js';
import { reclaim, remember as rememberKept, forget as forgetKept } from './kept.js';
import { LinkStats, linkSummary } from './link-health.js';
import { isLoginError, loginStep, userOfTarget, readLogin } from './login.js';
import { StatusBar } from './statusbar.js';
import { openPopout } from './popout-main.js';
import { QUALITIES, normalizeQuality, qualityOf, nextQuality } from './perf.js';
import { StreamAudio } from './stream-audio.js';
import { audioLines, micPermission, micBeforeHint } from './audiodiag.js';
import { SizeGate, LayoutLog } from './layoutlog.js';
import { KB_SETTLE_MS, StageBase, effectiveStage, panOffset, panDrag, normalizeKbMode, nextKbMode, kbModeLabel } from './kbpan.js';
import { Session, Sessions } from './sessions.js';
import { createPrefs } from './prefs.js';
import { normalizeAppearance, compactAppearance, resetArea, applyAppearance } from './appearance.js';
import { isScheme, normalizeScheme, isDark } from './scheme.js';
import { t, tp, tk, applyDom, getPref, setPref, isPref, fmtTime } from './i18n.js';
import { serverMsg } from './i18n-errors.js';
import { showDialog, focusField, askWindow } from './desktop-window.js';
import { ClipDiag } from './clipdiag.js';
import { classifyPaste, vmHolds, sendPastesItself } from './paste-rules.js';
import { PasteGate, pendingStep, EchoFilter, Newest, WriteQueue, moved, fileSig, textSig } from './clip-sync.js';
import { queryState, browserKind, readDeviceText, copyToDevice } from './clipperm.js';
import { KS, MODSYM, MODNAME, charKeysym, parseChord, parseSequence, sequenceOps, heldAfter, textOps, chunk, TEMPLATES, LIMITS as KEY_LIMITS, validateKeyDef, keyApplies, looksLikeSecret } from './keys-shortcuts.js';
import { StickyMods } from './keys-sticky.js';
import { padStep } from './touch-pointer.js';
import { TouchGestures, normalizeTouch, compactTouch, scrollStep, WheelAccum, VIEW_ONE, clampView, zoomAbout, panView, toVm, LOG_MAX, parseResolution, letterbox } from './touch-gestures.js';
import { TouchUi, bindSurface } from './touch-ui.js';
import { bindTouchSettings, openTouchSettings } from './touch-settings.js';
import { KbSync } from './kb-input.js';
import { ClipPanel } from './clip-panel.js';
import { groupWindows, clickAction, validPins, togglePin, iconSrc, panelFromWorkarea } from './remote-apps.js';
import { glyph } from './icons.js';
import { startPwa, installNow, install } from './pwa.js';
import { LIMITS, fmtSize, bmpFromImage, pngFromImage, agentImageEligible, pngFromBytes, imageSig, deviceSig, filesFromTransfer, itemsFromFiles, planSend, topLevel, progressText, startDownload, saveBlob } from './clip.js';

/* =====================================================================
 * JulOS – Fernsteuerung
 *  - RemoteSession: eine Sitzung (eigene Verbindung, Anzeige, Eingabe, Tastenleiste, Fensterleiste), siehe docs/SESSIONS.md
 *  - Verbindung (Strom-Engine: RDP, H.264, WebCodecs, stream.js)
 *  - dynamische Aufloesung (Fenstergroesse, Tastatur, Drehen, Zoom)
 *  - Touch: Tippen, Langdruecken, Ziehen, Zwei-Finger-Scrollen, Pinch-Zoom
 *  - Android-Tastatur ohne Autokorrektur + eigene, anpassbare Sondertasten
 * Gemeinsam fuer alle Sitzungen (nur hier): Farben, Einstellungen, Tasten-Editor, Dialoge, das unsichtbare Eingabefeld. Was "die" Sitzung
 * ist, sagt Sessions.active.
 * ===================================================================== */
const $ = (s, r = document) => r.querySelector(s);
applyDom(document);     // statische Texte der Seite in der gewaehlten Sprache (der Text im HTML bleibt als deutscher Rueckfall)
$('#pasteBox').dataset.ph = t('app.pasteHere');
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const clamp = (n, lo, hi) => Math.min(hi, Math.max(lo, n));
/** Wohin das Ticket gilt: eine gespeicherte Verbindung oder (Quick Connect) die Angaben der Sitzung selbst. */
export const ticketTarget = (conn) => (conn.quick ? { quick: conn.quick } : { connection: conn.id });
const store = {
  get(k, d) { try { const v = localStorage.getItem('pd.' + k); return v === null ? d : JSON.parse(v); } catch { return d; } },
  set(k, v) { try { localStorage.setItem('pd.' + k, JSON.stringify(v)); } catch { /* ignorieren */ } },
};

/* ---------- Einstellungen auf dem Server (prefs.js): Tastenleiste und Themenfarbe; lokal bleibt die Kopie als Rueckfall ---------- */
const validSeed = (v) => v === 'system' || /^#[0-9a-f]{6}$/i.test(v);
export const prefs = createPrefs({
  storage: localStorage,
  local: () => ({
    keybar: normalizeRows(store.get('rows4', null)) ? { rows: store.get('rows4', null) } : null,       // null: nie veraendert, nichts hochzuladen
    touch: localStorage.getItem('pd.touch') !== null ? compactTouch(S.touch) : null,
    lang: localStorage.getItem('pd.lang') !== null ? { lang: getPref() } : null,
    theme: localStorage.getItem('pd.seed') !== null || localStorage.getItem('pd.scheme') !== null ? { seed: validSeed(S.seed) ? S.seed : 'system', scheme: S.scheme } : null,
    appearance: localStorage.getItem('pd.appearance') !== null ? compactAppearance(appearance) : null,
  }),
});
/* ---------- Aussehen (appearance.js, docs/APPEARANCE.md): Akzent, Hintergrund, Dock, Symbole; wirkt sofort ueber CSS-Variablen ---------- */
let appearance = normalizeAppearance(store.get('appearance', null));
export const getAppearance = () => appearance;
/** Neues Aussehen setzen: sofort anwenden, lokal merken, zum Server schicken (nur Abweichungen vom Standard; nichts mehr uebrig = zuruecksetzen) */
export function setAppearance(next) {
  appearance = normalizeAppearance(next);
  const c = compactAppearance(appearance);
  store.set('appearance', c || {});
  if (c) prefs.push('appearance', c); else prefs.reset('appearance');
  applyTheme();                                   // setzt auch die Variablen des Aussehens (der Akzent haengt von hell/dunkel ab)
  document.dispatchEvent(new CustomEvent('julos:appearance', { detail: appearance }));
}
/** Ein Bereich ('accent', 'bg', 'dock', 'icons', 'iconsOver') oder alles ('all') zurueck auf den Standard */
export const resetAppearance = (area) => setAppearance(resetArea(appearance, area));
/** Alles im Abschnitt Aussehen zurueck: Helligkeit, Themenfarbe des Handys und alles aus appearance.js */
export function resetAllAppearance() { S.scheme = 'auto'; S.seed = '#9a67ea'; saveTheme(); resetAppearance('all'); }
/** Farbe und Hell/Dunkel lokal merken und (wenn gueltig) zum Server schicken. */
function saveTheme() {
  store.set('seed', S.seed); store.set('scheme', S.scheme);
  if (validSeed(S.seed) && isScheme(S.scheme)) prefs.push('theme', { seed: S.seed, scheme: S.scheme });
}

/* ---------- Material-Icons (inline SVG, 24 px) ---------- */
const ICONS = {
  tune: 'M3 17v2h6v-2H3zM3 5v2h10V5H3zm10 14v-2h8v-2h-8v-2h-2v6h2zM7 9v2H3v2h4v2h2V9H7zm14 4v-2H11v2h10zm-6-4h2V7h4V5h-4V3h-2v6z',
  share: 'M18 16.08c-.76 0-1.44.3-1.96.77L8.91 12.7c.05-.23.09-.46.09-.7s-.04-.47-.09-.7l7.05-4.11c.54.5 1.25.81 2.04.81 1.66 0 3-1.34 3-3s-1.34-3-3-3-3 1.34-3 3c0 .24.04.47.09.7L8.04 9.81C7.5 9.31 6.79 9 6 9c-1.66 0-3 1.34-3 3s1.34 3 3 3c.79 0 1.5-.31 2.04-.81l7.12 4.16c-.05.21-.08.43-.08.65 0 1.61 1.31 2.92 2.92 2.92s2.92-1.31 2.92-2.92-1.31-2.92-2.92-2.92z',
  pin: 'M16 9V4h1c.55 0 1-.45 1-1s-.45-1-1-1H7c-.55 0-1 .45-1 1s.45 1 1 1h1v5c0 1.66-1.34 3-3 3v2h5.97v7l1 1 1-1v-7H19v-2c-1.66 0-3-1.34-3-3z',
  info: 'M12 2C6.48 2 2 6.48 2 12s4.48 10 10 10 10-4.48 10-10S17.52 2 12 2zm1 15h-2v-6h2v6zm0-8h-2V7h2v2z',
  volume: 'M3 9v6h4l5 5V4L7 9H3zm13.5 3c0-1.77-1.02-3.29-2.5-4.03v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 3.23v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77z',
  mic: 'M12 14c1.66 0 3-1.34 3-3V5c0-1.66-1.34-3-3-3S9 3.34 9 5v6c0 1.66 1.34 3 3 3zm5.3-3c0 3-2.54 5.1-5.3 5.1S6.7 14 6.7 11H5c0 3.41 2.72 6.23 6 6.72V21h2v-3.28c3.28-.48 6-3.3 6-6.72h-1.7z',
  keyboard: 'M20 5H4c-1.1 0-1.99.9-1.99 2L2 17c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V7c0-1.1-.9-2-2-2zm-9 3h2v2h-2V8zm0 3h2v2h-2v-2zM8 8h2v2H8V8zm0 3h2v2H8v-2zm-1 2H5v-2h2v2zm0-3H5V8h2v2zm9 7H8v-2h8v2zm0-4h-2v-2h2v2zm0-3h-2V8h2v2zm3 3h-2v-2h2v2zm0-3h-2V8h2v2z',
  zoom_in: 'M15.5 14h-.79l-.28-.27C15.41 12.59 16 11.11 16 9.5 16 5.91 13.09 3 9.5 3S3 5.91 3 9.5 5.91 16 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14zm2.5-4h-2v2H9v-2H7V9h2V7h1v2h2v1z',
  zoom_out: 'M15.5 14h-.79l-.28-.27C15.41 12.59 16 11.11 16 9.5 16 5.91 13.09 3 9.5 3S3 5.91 3 9.5 5.91 16 9.5 16c1.61 0 3.09-.59 4.23-1.57l.27.28v.79l5 4.99L20.49 19l-4.99-5zm-6 0C7.01 14 5 11.99 5 9.5S7.01 5 9.5 5 14 7.01 14 9.5 11.99 14 9.5 14zM7 9h5v1H7z',
  fullscreen: 'M7 14H5v5h5v-2H7v-3zm-2-4h2V7h3V5H5v5zm12 7h-3v2h5v-5h-2v3zM14 5v2h3v3h2V5h-5z',
  image: 'M21 19V5c0-1.1-.9-2-2-2H5c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2zM8.5 13.5l2.5 3.01L14.5 12l4.5 6H5l3.5-4.5z',
  paste: 'M19 2h-4.18C14.4.84 13.3 0 12 0c-1.3 0-2.4.84-2.82 2H5c-1.1 0-2 .9-2 2v16c0 1.1.9 2 2 2h14c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm-7 0c.55 0 1 .45 1 1s-.45 1-1 1-1-.45-1-1 .45-1 1-1zm7 18H5V4h2v3h10V4h2v16z',
  more: 'M12 8c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm0 2c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zm0 6c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2z',
  expand_more: 'M16.59 8.59L12 13.17 7.41 8.59 6 10l6 6 6-6z',
  expand_less: 'M12 8l-6 6 1.41 1.41L12 10.83l4.59 4.58L18 14z',
  key: 'M12.65 10C11.83 7.67 9.61 6 7 6c-3.31 0-6 2.69-6 6s2.69 6 6 6c2.61 0 4.83-1.67 5.65-4H17v4h4v-4h2v-4H12.65zM7 14c-1.1 0-2-.9-2-2s.9-2 2-2 2 .9 2 2-.9 2-2 2z',
  refresh: 'M17.65 6.35C16.2 4.9 14.21 4 12 4c-4.42 0-7.99 3.58-7.99 8s3.57 8 7.99 8c3.73 0 6.84-2.55 7.73-6h-2.08c-.82 2.33-3.04 4-5.65 4-3.31 0-6-2.69-6-6s2.69-6 6-6c1.66 0 3.14.69 4.22 1.78L13 11h7V4l-2.35 2.35z',
  edit: 'M3 17.25V21h3.75L17.81 9.94l-3.75-3.75L3 17.25zM20.71 7.04c.39-.39.39-1.02 0-1.41l-2.34-2.34c-.39-.39-1.02-.39-1.41 0l-1.83 1.83 3.75 3.75 1.83-1.83z',
  restart: 'M12 5V2L8 6l4 4V7c3.31 0 6 2.69 6 6 0 2.97-2.17 5.43-5 5.91v2.02c3.95-.49 7-3.85 7-7.93 0-4.42-3.58-8-8-8zm-6 8c0-1.65.67-3.15 1.76-4.24L6.34 7.34C4.9 8.79 4 10.79 4 13c0 4.08 3.05 7.44 7 7.93v-2.02c-2.83-.48-5-2.94-5-5.91z',
  touch: 'M9 11.24V7.5C9 6.12 10.12 5 11.5 5S14 6.12 14 7.5v3.74c1.21-.81 2-2.18 2-3.74C16 5.01 13.99 3 11.5 3S7 5.01 7 7.5c0 1.56.79 2.93 2 3.74zm9.84 4.63l-4.54-2.26c-.17-.07-.35-.11-.54-.11H13v-6c0-.83-.67-1.5-1.5-1.5S10 6.67 10 7.5v10.74l-3.43-.72c-.08-.01-.15-.03-.24-.03-.31 0-.59.13-.79.33l-.79.8 4.94 4.94c.27.27.65.44 1.06.44h6.79c.75 0 1.33-.55 1.44-1.28l.75-5.27c.01-.07.02-.14.02-.2 0-.62-.38-1.16-.91-1.38z',
  auto_kb: 'M2.5 4v3h5v12h3V7h5V4h-13zm19 5h-9v3h3v7h3v-7h3V9z',
  palette: 'M12 3c-4.97 0-9 4.03-9 9s4.03 9 9 9c.83 0 1.5-.67 1.5-1.5 0-.39-.15-.74-.39-1.01-.23-.26-.38-.61-.38-.99 0-.83.67-1.5 1.5-1.5H16c2.76 0 5-2.24 5-5 0-4.42-4.03-8-9-8zm-5.5 9c-.83 0-1.5-.67-1.5-1.5S5.67 9 6.5 9 8 9.67 8 10.5 7.33 12 6.5 12zm3-4C8.67 8 8 7.33 8 6.5S8.67 5 9.5 5s1.5.67 1.5 1.5S10.33 8 9.5 8zm5 0c-.83 0-1.5-.67-1.5-1.5S13.67 5 14.5 5s1.5.67 1.5 1.5S15.33 8 14.5 8zm3 4c-.83 0-1.5-.67-1.5-1.5S16.67 9 17.5 9s1.5.67 1.5 1.5-.67 1.5-1.5 1.5z',
  logout: 'M17 7l-1.41 1.41L18.17 11H8v2h10.17l-2.58 2.58L17 17l5-5zM4 5h8V3H4c-1.1 0-2 .9-2 2v14c0 1.1.9 2 2 2h8v-2H4V5z',
  ret: 'M19 7v4H5.83l3.58-3.59L8 6l-6 6 6 6 1.41-1.41L5.83 13H21V7z',
  download: 'M19 9h-4V3H9v6H5l7 7 7-7zM5 18v2h14v-2H5z',
  chevron_right: 'M10 6L8.59 7.41 13.17 12l-4.58 4.59L10 18l6-6z',
  apps: 'M4 8h4V4H4v4zm6 12h4v-4h-4v4zm-6 0h4v-4H4v4zm0-6h4v-4H4v4zm6 0h4v-4h-4v4zm6-10v4h4V4h-4zm-6 4h4V4h-4v4zm6 6h4v-4h-4v4zm0 6h4v-4h-4v4z',
  desktop: 'M21 2H3c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h7v2H8v2h8v-2h-2v-2h7c1.1 0 2-.9 2-2V4c0-1.1-.9-2-2-2zm0 14H3V4h18v12z',
  add: 'M19 13h-6v6h-2v-6H5v-2h6V5h2v6h6v2z',
  terminal: 'M20 4H4c-1.11 0-2 .9-2 2v12c0 1.1.89 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm0 14H4V8h16v10zm-2-1h-6v-2h6v2zM7.5 17l-1.41-1.41L8.67 13l-2.59-2.59L7.5 9l4 4-4 4z',
  add_photo: 'M19 7v2.99s-1.99.01-2 0V7h-3s.01-1.99 0-2h3V2h2v3h3v2h-3zm-3 4V8h-3V5H5c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h12c1.1 0 2-.9 2-2v-8h-3zM5 19l3-4 2 3 3-4 4 5H5z',
  close: 'M19 6.41L17.59 5 12 10.59 6.41 5 5 6.41 10.59 12 5 17.59 6.41 19 12 13.41 17.59 19 19 17.59 13.41 12z',
  minimize: 'M6 19h12v2H6z',
  window: 'M20 4H4c-1.1 0-2 .9-2 2v12c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2V6c0-1.1-.9-2-2-2zm0 14H4V8h16v10z',
  bolt: 'M11 21h-1l1-7H7.5c-.58 0-.57-.32-.38-.66.19-.34.05-.08.07-.12C8.48 10.94 10.42 7.54 13 3h1l-1 7h3.5c.49 0 .56.33.47.51l-.07.15C12.96 17.55 11 21 11 21z',
  layers: 'M11.99 18.54l-7.37-5.73L3 14.07l9 7 9-7-1.63-1.27-7.38 5.74zM12 16l7.36-5.73L21 9l-9-7-9 7 1.63 1.27L12 16z',
  home: 'M10 20v-6h4v6h5v-8h3L12 3 2 12h3v8z',
  speed: 'M20.38 8.57l-1.23 1.85a8 8 0 0 1-.22 7.58H5.07A8 8 0 0 1 15.58 6.85l1.85-1.23A10 10 0 0 0 3.35 19a2 2 0 0 0 1.72 1h13.85a2 2 0 0 0 1.74-1 10 10 0 0 0-.27-10.44zm-9.79 6.84a2 2 0 0 0 2.83 0l5.66-8.49-8.49 5.66a2 2 0 0 0 0 2.83z',
  backspace: 'M22 3H7c-.69 0-1.23.35-1.59.88L0 12l5.41 8.11c.36.53.9.89 1.59.89h15c1.1 0 2-.9 2-2V5c0-1.1-.9-2-2-2zm-3 12.59L17.59 17 14 13.41 10.41 17 9 15.59 12.59 12 9 8.41 10.41 7 14 10.59 17.59 7 19 8.41 15.41 12 19 15.59z',
};
export const ico = (name) => `<svg viewBox="0 0 24 24" aria-hidden="true"><path d="${ICONS[name] || ''}"/></svg>`;
function renderIcons(root = document) { root.querySelectorAll('[data-ic]').forEach((n) => { n.innerHTML = ico(n.dataset.ic); }); }

/* ---------- Gemeinsamer Zustand: Einstellungen, die fuer alle Sitzungen gelten (je Sitzung steht alles in RemoteSession) ---------- */
const el = {
  kb: $('#kb'), kbInput: $('#kb'), kbRich: $('#kbRich'),
  imgSeedBtn: $('#imgSeedBtn'), imgSeedInput: $('#imgSeedInput'),
  audioDlg: $('#audioDlg'), clipDlg: $('#clipDlg'), sendText: $('#sendText'), remoteClip: $('#remoteClip'), typeBtn: $('#typeBtn'), pasteBtn: $('#pasteBtn'), copyBtn: $('#copyBtn'),
  keyDlg: $('#keyDlg'), keyDlgTitle: $('#keyDlgTitle'), keyLabel: $('#keyLabel'), keyType: $('#keyType'), keyScope: $('#keyScope'), keyValue: $('#keyValue'),
  keyValueLabel: $('#keyValueLabel'), keyHint: $('#keyHint'), keyLeft: $('#keyLeft'), keyRight: $('#keyRight'),
  keySave: $('#keySave'), keyDelete: $('#keyDelete'),
  keyTplRow: $('#keyTplRow'), keyTpl: $('#keyTpl'), keyIconRow: $('#keyIconRow'), keyIcon: $('#keyIcon'), keyConnRow: $('#keyConnRow'), keyConn: $('#keyConn'), keySecretHint: $('#keySecretHint'),
  photoInput: $('#photoInput'),
  themeDlg: $('#themeDlg'), swatches: $('#swatches'), seedInput: $('#seedInput'), schemeSel: $('#schemeSel'),
  pwDlg: $('#pwDlg'), pwUser: $('#pwUser'), pwPass: $('#pwPass'), pwTypePass: $('#pwTypePass'), pwTypeBoth: $('#pwTypeBoth'),
};

/** Gespeicherte Touch-Einstellungen. Bis 0.26 war 'direct' die Vorgabe und wurde mitgespeichert: wer nie etwas anderes als 'direct' hatte, bekommt einmalig den Tablet-Modus (die Vorgabe jetzt);
 *  wer 'pad' gewaehlt hat, behaelt es. Danach wird eine bewusste Wahl von 'direct' (Maus) so gemerkt. */
function loadTouch() {
  const saved = store.get('touch', {}) || {};
  if (!store.get('tabMig1', false)) {
    store.set('tabMig1', true);
    if (saved.mode === 'direct') { delete saved.mode; store.set('touch', saved); }
  }
  return normalizeTouch({ mode: store.get('touchMode') === 'pad' ? 'pad' : undefined, ...saved });
}
const S = {
  kbMode: store.get('kbMode2', 'rich'),       // 'rich' (Bilder aus der Tastatur) | 'normal' (mit Vorschlaegen) | 'direct' (ohne Vorschlaege)
  kbResize: normalizeKbMode(store.get('kbResize', 'pan')),   // Bildschirmtastatur auf: 'pan' (Bild verschieben, Aufloesung bleibt) | 'follow' (Aufloesung folgt der Flaeche), siehe kbpan.js
  touch: loadTouch(),   // Touch-Bedienung (touch-gestures.js, docs/TOUCH.md): Modus 'tablet' (Vorgabe) | 'direct' (Maus) | 'pad', Haltedauer, Rechtsklick, Scrollen ...
  sizeHoldUntil: 0,                           // solange die Bildschirmtastatur faehrt, geht keine neue Groesse an die VMs (gilt fuer alle Sitzungen)
  expanded: store.get('expanded', false), group: store.get('group', 'keys'), editing: false,
  autoKb: store.get('autoKb', true),   // Tastatur oeffnet sich beim Tippen auf ein Textfeld (Erkennung am Mauszeiger)
  debug: store.get('debug', true),     // sendet nur Messwerte (Groessen, Ereignisarten), nie getippten Text
  perf: store.get('perf', false),             // Statusleiste (Leistungsanzeige) bei allen Stream-Sitzungen
  autoPaste: store.get('autoPaste', true),   // Foto nach dem Hochladen sofort mit Strg+V einfuegen
  seed: store.get('seed', '#9a67ea'),         // Grundfarbe fuer das Material-You-Design ('system' oder #rrggbb), Standard Violett wie die Handy-Oberflaeche
  scheme: normalizeScheme(store.get('scheme', 'auto')),       // 'auto' (System) | 'light' | 'dark', siehe scheme.js
};
// Am PC (grosser Schirm, Maus) steht die VM 1:1 auf dem Schirm: ein Bild, das auf 80 % verkleinert angefordert und dann hochgezogen wird, ist
// ueberall weich, besonders der Text. Auf dem Handy bleibt es bei 0,8 (Inhalt etwas groesser).
function pcDefaultK() {
  try { return matchMedia('(pointer: fine)').matches && matchMedia('(min-width: 1000px)').matches ? 1 : 0.8; } catch { return 0.8; }
}
let lastStageSize = { w: window.innerWidth, h: window.innerHeight };   // zuletzt gemessene sichtbare Bildflaeche (fuer Sitzungen im Hintergrund)

/** Statusleiste (Leistungsanzeige) ein- oder ausblenden: gilt fuer alle Stream-Sitzungen und wird gemerkt. */
function setPerf(on) {
  S.perf = !!on; store.set('perf', S.perf);
  for (const s of remotes()) { s.statusBar.show(S.perf); s.updateMenuLabels(); }
}

/** Alle Fernsteuer-Sitzungen und die aktive (andere Sitzungsarten, etwa das native Terminal, gehoeren nicht hierher). */
const remotes = () => Sessions.list().filter((s) => s instanceof RemoteSession);
const cur = () => (Sessions.active instanceof RemoteSession ? Sessions.active : null);

/* ---------- Toast / kleine Helfer ---------- */
let gToastEl = null, gToastTimer = 0;
function toast(msg, ms = 1400, onTap = null) {
  const s = cur();
  if (s) return s.toast(msg, ms, onTap);
  if (!gToastEl) { gToastEl = document.createElement('div'); gToastEl.className = 'sv-toast'; gToastEl.style.cssText = 'position:fixed;z-index:200;top:calc(12px + env(safe-area-inset-top))'; document.body.appendChild(gToastEl); }
  gToastEl.textContent = msg; gToastEl.classList.add('show');
  clearTimeout(gToastTimer); gToastTimer = setTimeout(() => gToastEl.classList.remove('show'), ms);
}

/* ---------- Diagnose: sendet nur Messwerte an das Server-Log (keine Eingaben) ---------- */
const dbgQueue = [];
let dbgTimer = null;
function dbg(evt, data = {}) {
  if (!S.debug || !Sessions.count) return;     // Messwerte nur waehrend einer Verbindung (davor gibt es noch keine Sitzung)
  if (dbgQueue.length >= 400) dbgQueue.shift();
  dbgQueue.push({ t: Math.round(performance.now()), evt, ...data });
  if (!dbgTimer) dbgTimer = setTimeout(function flush() {
    dbgTimer = null;
    const events = dbgQueue.splice(0, 40);
    fetch('/api/log', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-JulOS': '1' }, body: JSON.stringify({ events }), keepalive: true }).catch(() => {});
    if (dbgQueue.length) dbgTimer = setTimeout(flush, 2500);      // mehr als 40 aufgelaufen: der Rest geht im naechsten Paket mit
  }, 2500);
}

/* ---------- Sichtbarer Bereich (Tastatur, Vollbild) und Tastatur-Erkennung (gilt fuer das ganze Geraet) ---------- */
const vv = window.visualViewport;
let baseH = vv ? vv.height : window.innerHeight;
let lastW = vv ? vv.width : window.innerWidth;
let kbOpen = false;
// Messwerte und Schleifen-Erkennung (layoutlog.js, eine je Sitzung). Die Anzeige auf dem Bild und die dichten "lay"-Eintraege gibt es nur mit ?debug in der Adresse
// (der Wert bleibt fuer diesen Tab gemerkt, falls die Seite neu geladen wird); eine erkannte Schleife kommt immer ins Log.
const LAYDEBUG = (() => {
  try { if (/[?&]debug\b/.test(location.search)) sessionStorage.setItem('pd.laydebug', '1'); return sessionStorage.getItem('pd.laydebug') === '1'; } catch { return /[?&]debug\b/.test(location.search); }
})();
const kbFocused = () => document.activeElement === el.kbInput || document.activeElement === el.kbRich;
// Waehrend die Tastatur ein- oder ausfaehrt, wird keine neue Remote-Groesse gesendet (die Ansicht ruckelt sonst durch mehrere Zwischengroessen);
// dieselbe kurze Frist wie die Entprellung im SizeGate
const KB_HOLD_MS = KB_SETTLE_MS;
function holdSize(ms = KB_HOLD_MS) { S.sizeHoldUntil = Math.max(S.sizeHoldUntil || 0, Date.now() + ms); }
let vpFrame = 0;
function layoutViewport(why = 'vv') {
  // Android meldet eine Aenderung oft dreifach (visualViewport resize und scroll, Fenster resize): in einem Bild zusammenfassen
  if (vpFrame) return;
  vpFrame = requestAnimationFrame(() => { vpFrame = 0; applyViewport(why); });
}
function applyViewport(why) {
  const h = vv ? vv.height : window.innerHeight;
  const w = vv ? vv.width : window.innerWidth;
  const root = document.documentElement;
  if (Math.abs(w - lastW) > 40) { baseH = h; lastW = w; }       // Drehen: neue Basis
  if (h > baseH) baseH = h;
  root.style.setProperty('--vvh', h + 'px');
  root.style.setProperty('--vvt', (vv ? vv.offsetTop : 0) + 'px');
  const open = h < baseH - 140;
  if (open !== kbOpen) {
    kbOpen = open; root.classList.toggle('kb-open', open);
    holdSize();
    for (const s of remotes()) s.applyPan();     // Bild verschieben (Modus 'pan'): sofort die Stelle mit dem Fokus sichtbar halten
    // Tastatur per Zurueck-Geste geschlossen, Feld hat aber noch den Fokus: Fokus loesen, damit der Zustand stimmt
    if (!open && kbFocused()) el.kb.blur();
    setActOnAll('keyboard', open);
    dbg('kbvisible', { open, vvh: Math.round(h), base: Math.round(baseH), inner: window.innerHeight });
  }
  for (const s of remotes()) s.lay.layout(why);
}
if (vv) { vv.addEventListener('resize', () => layoutViewport('vv')); vv.addEventListener('scroll', () => layoutViewport('vvs')); }
window.addEventListener('resize', () => layoutViewport('win'));
window.addEventListener('orientationchange', () => setTimeout(() => layoutViewport('rot'), 300));
applyViewport('init');

/* =====================================================================
 *  Tasten: Namen -> X11-Keysyms, Umschalter (Strg/Alt/Shift/Win)
 * ===================================================================== */
/* Tastennamen, Keysyms und das Lesen von Kombinationen und Kuerzeln: keys-shortcuts.js; die Haltetasten: keys-sticky.js */
const ITEM = (label, type, value) => ({ label, type, value });
const ACT = (icon, action) => ITEM(':' + icon, 'action', action);
const DEFAULT_ROWS = [
  // drei Gruppen (Akkordeon): nur Symbol und Pfeil als Kopf, darunter die Tasten der geoeffneten Gruppe
  { id: 'keys', title: 'Tasten', icon: 'keyboard', items: [
    ITEM('Alt', 'mod', 'alt'), ITEM('Shift', 'mod', 'shift'), ITEM('Win', 'mod', 'super'),
    ITEM('←', 'chord', 'left'), ITEM('↑', 'chord', 'up'), ITEM('↓', 'chord', 'down'), ITEM('→', 'chord', 'right'),
    ITEM(':ret', 'chord', 'enter'), ITEM(':backspace', 'chord', 'backspace'), ITEM('Entf', 'chord', 'delete'),
    ITEM('Pos1', 'chord', 'home'), ITEM('Ende', 'chord', 'end'), ITEM('Bild↑', 'chord', 'pageup'), ITEM('Bild↓', 'chord', 'pagedown'), ITEM('⇧Tab', 'chord', 'shift+tab') ] },
  { id: 'combos', title: 'Combos', icon: 'bolt', items: [
    ITEM('Strg+C', 'chord', 'ctrl+c'), ITEM('Strg+V', 'chord', 'ctrl+v'), ITEM('Strg+X', 'chord', 'ctrl+x'), ITEM('Strg+A', 'chord', 'ctrl+a'),
    ITEM('Strg+Z', 'chord', 'ctrl+z'), { ...ITEM('Strg+D', 'chord', 'ctrl+d'), scope: 'terminal' }, ITEM('Strg+F', 'chord', 'ctrl+f'), ITEM('Alt+Tab', 'chord', 'alt+tab'), ITEM('Strg+⇧+T', 'chord', 'ctrl+shift+t') ] },
  { id: 'funcs', title: 'Funktionen', icon: 'apps', items: [
    ITEM('Bild einfügen', 'action', 'pasteimg'), ITEM('Text einfügen', 'action', 'pastetext'), ITEM('Foto wählen', 'action', 'photo'), ITEM('Datei senden', 'action', 'sendfile'), ITEM('Ordner senden', 'action', 'sendfolder'), ITEM('Text senden', 'action', 'clip'), ITEM('Passwort', 'action', 'password') ] },
  // die Leiste: immer sichtbar, eine Zeile, ganz unten
  { id: 'bar', title: 'Leiste', fixed: true, items: [
    ITEM('Esc', 'chord', 'esc'), ITEM('Strg', 'mod', 'ctrl'), ITEM('Tab', 'chord', 'tab'),
    ACT('zoom_out', 'zoomout'), ACT('zoom_in', 'zoomin'), ACT('fullscreen', 'fullscreen'), ACT('more', 'menu'),
    ACT('expand_less', 'expand'), ACT('keyboard', 'keyboard') ] },
];
// Namen der Symbol-Tasten der Leiste (Schluessel); "expand" waehlt je nach Zustand
const ACT_NAME = { zoomout: tk('app.actZoomOut'), zoomin: tk('app.actZoomIn'), fullscreen: tk('app.actFullscreen'), menu: tk('app.actMenu'), expand: 'expand', keyboard: tk('app.actKeyboard') };
const clone = (o) => JSON.parse(JSON.stringify(o));
/** Standardtitel der Gruppen und Standardbeschriftungen der Tasten: gespeichert (lokal und auf dem Server) steht der deutsche Text; angezeigt wird er in der Sprache der
    Oberflaeche, aber nur, wenn er genau dem Standard entspricht (eigene Beschriftungen bleiben, wie sie sind). */
const ROW_TITLES = { keys: ['Tasten', tk('app.keys')], combos: ['Combos', tk('app.rowCombos')], funcs: ['Funktionen', tk('app.rowFuncs')], bar: ['Leiste', tk('app.rowBar')] };
const KEY_LABELS = {
  Entf: tk('app.keyDel'), Pos1: tk('app.keyHome'), Ende: tk('app.keyEnd'), 'Bild↑': tk('app.keyPgUp'), 'Bild↓': tk('app.keyPgDn'), Strg: tk('app.keyCtrl'),
  'Strg+C': tk('app.keyCtrlC'), 'Strg+V': tk('app.keyCtrlV'), 'Strg+X': tk('app.keyCtrlX'), 'Strg+A': tk('app.keyCtrlA'), 'Strg+Z': tk('app.keyCtrlZ'), 'Strg+D': tk('app.keyCtrlD'),
  'Strg+F': tk('app.keyCtrlF'), 'Strg+⇧+T': tk('app.keyCtrlShiftT'), 'Bild einfügen': tk('app.photoTitle'), 'Text einfügen': tk('clipperm.keyPasteText'), 'Foto wählen': tk('app.keyChoosePhoto'),
  'Datei senden': tk('app.sendFile'), 'Ordner senden': tk('app.sendFolder'), 'Text senden': tk('app.sendText'), Passwort: tk('app.password'),
};
const rowTitle = (row) => { const d = ROW_TITLES[row.id]; return d && row.title === d[0] ? t(d[1]) : row.title; };
const keyLabel = (label) => (Object.hasOwn(KEY_LABELS, label) ? t(KEY_LABELS[label]) : label);
/** Prueft eine gespeicherte Tastenbelegung (lokal oder vom Server); ohne die festen Gruppen taugt sie nicht (null). */
function normalizeRows(saved) {
  if (!(Array.isArray(saved) && saved.some((r) => r.fixed) && ['keys', 'combos', 'funcs'].every((id) => saved.some((r) => r.id === id)))) return null;
  for (const r of saved) { const d = DEFAULT_ROWS.find((x) => x.id === r.id); if (d && !r.icon) r.icon = d.icon; }
  return saved;
}
function loadRows() {
  const saved = normalizeRows(store.get('rows4', null));
  if (saved) return saved;
  // Aus der alten Aufteilung (Mehr/Tasten) nur die eigene untere Leiste mitnehmen
  const fresh = clone(DEFAULT_ROWS);
  const old = store.get('rows3', null);
  const oldBar = Array.isArray(old) && old.find((r) => r.fixed);
  if (oldBar) fresh[fresh.findIndex((r) => r.fixed)] = oldBar;
  return fresh;
}
let rows = loadRows();
let suppressClick = false;
let editRow = 0, editIndex = -1, editConn = '';      // editIndex -1 = neue Taste; editConn: die Verbindung, an die "Nur fuer diese Verbindung" bindet
const saveRows = () => { store.set('rows4', rows); prefs.push('keybar', { rows }); };
// Einmalig je Geraet: die Windows-Taste als Haltetaste in die Gruppe "Tasten" (Strg+Klick, Win+D ... brauchen Haltetasten, docs/TOUCH.md); wer sie nicht will, loescht sie im Editor
if (!store.get('keysTouch1', false)) {
  store.set('keysTouch1', true);
  const g = rows.find((r) => r.id === 'keys');
  if (g && !g.items.some((k) => k.type === 'mod' && ['win', 'super', 'meta', 'windows'].includes(String(k.value).toLowerCase()))) {
    const i = g.items.findIndex((k) => k.type === 'mod' && String(k.value).toLowerCase() === 'shift');
    g.items.splice(i < 0 ? g.items.length : i + 1, 0, ITEM('Win', 'mod', 'super'));
    saveRows();
  }
}
/** Bereich einer Taste: 'both' (Standard), 'desktop' oder 'terminal'; eine Sitzung zeigt nur die Tasten ihrer Art. */
/** Bildschirm-Sitzungen: RDP (Art 'desktop') und VNC; beide laufen durch dieselbe Strom-Engine. */
const isScreen = (kind) => kind === 'desktop' || kind === 'vnc';

/* Tasten per langem Druecken ziehen: innerhalb der Zeile und in andere Zeilen */
function enableDrag(btn) {
  let timer = null, dragging = false, sx = 0, sy = 0;
  btn.addEventListener('pointerdown', (e) => {
    sx = e.clientX; sy = e.clientY;
    timer = setTimeout(() => {
      dragging = true; btn.classList.add('dragging');
      try { btn.setPointerCapture(e.pointerId); } catch { /* egal */ }
      btn.style.pointerEvents = 'none';
    }, 280);
  });
  btn.addEventListener('pointermove', (e) => {
    if (!dragging) { if (timer && Math.hypot(e.clientX - sx, e.clientY - sy) > 10) { clearTimeout(timer); timer = null; } return; }
    btn.style.transform = `translate(${e.clientX - sx}px, ${e.clientY - sy}px) scale(1.06)`;
  });
  const end = (e) => {
    clearTimeout(timer); timer = null;
    if (!dragging) return;
    dragging = false;
    const under = document.elementFromPoint(e.clientX, e.clientY);
    const target = under && under.closest('.k[data-i]');
    const rowEl = under && under.closest('.rk[data-r]');
    btn.style.pointerEvents = ''; btn.style.transform = ''; btn.classList.remove('dragging');
    suppressClick = true; setTimeout(() => { suppressClick = false; }, 350);
    const fr = Number(btn.dataset.r), fi = Number(btn.dataset.i);
    let tr = null, ti = null;
    if (target) { tr = Number(target.dataset.r); ti = Number(target.dataset.i); }
    else if (rowEl) { tr = Number(rowEl.dataset.r); ti = rows[tr].items.length; }
    if (tr !== null && !Number.isNaN(tr) && !(tr === fr && ti === fi)) {
      const [m] = rows[fr].items.splice(fi, 1);
      if (tr === fr && ti > fi) ti -= 0;           // gleiche Zeile: Ziel bleibt der angetippte Platz
      rows[tr].items.splice(Math.min(ti, rows[tr].items.length), 0, m);
      saveRows();
    }
    renderAllRows();
  };
  btn.addEventListener('pointerup', end);
  btn.addEventListener('pointercancel', end);
}
/* ----- Editor fuer eine Taste ----- */
function updateKeyEditorHints() {
  const type = el.keyType.value;
  if (type === 'chord') { el.keyValueLabel.textContent = t('app.keys'); el.keyHint.textContent = t('app.keyHintChord'); }
  else if (type === 'seq') { el.keyValueLabel.textContent = t('keys.sequence'); el.keyHint.textContent = t('keys.hintSeq'); }
  else if (type === 'mod') { el.keyValueLabel.textContent = t('app.keyValToggle'); el.keyHint.textContent = t('app.keyHintMod'); }
  else if (type === 'action') { el.keyValueLabel.textContent = t('app.keyValAction'); el.keyHint.textContent = t('app.keyHintAction', { actions: Object.keys(ACTIONS).join(', ') }); }
  else { el.keyValueLabel.textContent = t('app.keyValText'); el.keyHint.textContent = t('app.keyHintText'); }
  el.keyTplRow.hidden = type !== 'seq';
  el.keySecretHint.hidden = type !== 'text' && type !== 'seq';        // Textbausteine und Kuerzel sind kein Ort fuer Passwoerter: der Hinweis steht immer dabei
  el.keyIconRow.hidden = type === 'mod' || type === 'action';
}
/** Vorlagen (Windows und Linux) und Symbole fuer den Tasten-Editor einmal einfuellen. */
const KEY_ICONS = ['keyboard', 'bolt', 'apps', 'window', 'desktop', 'terminal', 'key', 'home', 'refresh', 'paste', 'image', 'speed', 'layers', 'palette', 'edit', 'info'];
function fillKeyEditorChoices() {
  if (el.keyIcon.options.length) return;
  el.keyIcon.add(new Option(t('keys.iconNone'), ''));
  for (const name of KEY_ICONS) el.keyIcon.add(new Option(name, name));
  el.keyTpl.add(new Option(t('keys.templatePick'), ''));
  for (const [os, title] of [['windows', 'Windows'], ['linux', 'Linux']]) {
    const g = document.createElement('optgroup'); g.label = title;
    for (const tpl of TEMPLATES[os]) g.appendChild(new Option(t(tpl.nameKey), os + ':' + tpl.value));
    el.keyTpl.add(g);
  }
}
el.keyTpl.addEventListener('change', () => {
  const v = el.keyTpl.value; if (!v) return;
  const value = v.slice(v.indexOf(':') + 1), name = el.keyTpl.selectedOptions[0].textContent;
  el.keyValue.value = value; if (!el.keyLabel.value.trim()) el.keyLabel.value = name.slice(0, 16);
  el.keyTpl.value = '';
});
/** Sondertasten auf Standard: die Rueckfrage ist auf dem Desktop ein Fenster (confirm() sperrt die ganze Seite), Schliessen heisst Nein */
async function resetKeys() {
  if (!(await askWindow({ title: t('app.menuResetKeys'), text: t('app.confirmResetKeys'), yes: t('common.reset'), no: t('common.cancel') }))) return;
  rows = clone(DEFAULT_ROWS); localStorage.removeItem('pd.rows4'); prefs.reset('keybar'); renderAllRows();
}
function openKeyEditor(r, i) {
  editRow = r; editIndex = i;
  const def = i >= 0 ? rows[r].items[i] : { label: '', type: 'chord', value: '' };
  fillKeyEditorChoices();
  el.keyDlgTitle.textContent = i >= 0 ? t('app.keyEditTitle') : t('app.keyNewIn', { group: rowTitle(rows[r]) });
  el.keyLabel.value = def.label; el.keyType.value = def.type; el.keyValue.value = def.value; el.keyScope.value = def.scope || 'both';
  el.keyIcon.value = def.icon || '';
  // an eine Verbindung gebunden: nur wenn gerade eine Sitzung da ist (ihre Kennung) oder die Taste schon an eine gebunden ist
  editConn = def.conn || (cur() && cur().conn.id) || '';
  el.keyConn.checked = !!def.conn; el.keyConnRow.hidden = !editConn;
  el.keyDelete.hidden = i < 0; el.keyLeft.hidden = i < 0; el.keyRight.hidden = i < 0;
  updateKeyEditorHints();
  showDialog(el.keyDlg);
}
el.keyType.addEventListener('change', updateKeyEditorHints);
el.keySave.addEventListener('click', async () => {
  const v = validateKeyDef({ label: el.keyLabel.value, type: el.keyType.value, value: el.keyValue.value, scope: el.keyScope.value, icon: el.keyIcon.value, conn: el.keyConn.checked ? editConn : '' }, { actions: Object.keys(ACTIONS) });
  if (!v.ok) { toast(v.error, 2600); return; }
  // Textbausteine liegen im Klartext auf dem Server: sieht es nach einem Passwort aus, erst fragen
  if (v.def.type === 'text' && looksLikeSecret(v.def.label, v.def.value) &&
      !(await askWindow({ title: t('keys.secretTitle'), text: t('keys.secretText'), yes: t('keys.secretSave'), no: t('common.cancel') }))) return;
  if (editIndex >= 0) rows[editRow].items[editIndex] = v.def; else rows[editRow].items.push(v.def);
  saveRows(); el.keyDlg.close(); renderAllRows();
});
el.keyDelete.addEventListener('click', () => { if (editIndex >= 0) { rows[editRow].items.splice(editIndex, 1); saveRows(); el.keyDlg.close(); renderAllRows(); } });
const moveKey = (d) => {
  const items = rows[editRow].items, j = editIndex + d;
  if (editIndex < 0 || j < 0 || j >= items.length) return;
  const [m] = items.splice(editIndex, 1); items.splice(j, 0, m); editIndex = j; saveRows(); renderAllRows(); toast(t('app.moved'));
};
el.keyLeft.addEventListener('click', () => moveKey(-1));
el.keyRight.addEventListener('click', () => moveKey(1));

/* ----- Gemeinsames fuer alle Tastenleisten ----- */
/** Tasten neu zeichnen, wenn sich etwas an der gemeinsamen Belegung aendert (jede Sitzung hat ihre eigene Leiste). */
function renderAllRows() { for (const s of remotes()) s.renderRows(); }
function setActOnAll(name, on) { for (const s of remotes()) s.setActOn(name, on); }
function toggleExpanded() {
  if (S.editing) return;
  S.expanded = !S.expanded; store.set('expanded', S.expanded); renderAllRows();
}
function toggleFullscreen() {
  if (document.fullscreenElement) document.exitFullscreen().catch(() => {});
  else document.documentElement.requestFullscreen({ navigationUI: 'hide' }).catch(() => toast(t('app.fullscreenFailed')));
}
// Im Vollbild die Systemtasten (Esc, Alt+Tab, Windows-Taste, Strg+W/T/N) an den fernen Rechner geben statt an den Browser (Tastatursperre: nur Chrome und
// Edge, nur im Vollbild und nur auf sicheren Seiten). Esc gedrueckt halten beendet das Vollbild weiterhin.
const LOCKED_KEYS = ['Escape', 'Tab', 'AltLeft', 'AltRight', 'MetaLeft', 'MetaRight', 'ControlLeft', 'ControlRight', 'KeyW', 'KeyT', 'KeyN', 'F4', 'F5'];
document.addEventListener('fullscreenchange', () => {
  const kb = navigator.keyboard;
  if (!kb || !kb.lock) return;
  if (document.fullscreenElement) kb.lock(LOCKED_KEYS).catch(() => { /* nicht erlaubt: die Tasten bleiben beim Browser */ });
  else if (kb.unlock) kb.unlock();
});
function openClipDlg() {
  const s = cur();
  el.remoteClip.value = (s && s.clipText) || '';
  renderRemoteItem();
  renderClipDiag();
  showDialog(el.clipDlg, { width: 500 });
}
/* Die Zwischenablage-Diagnose im Dialog (clipdiag.js): Zeilen der aktiven Sitzung, nur solange der Dialog offen ist */
let permAt = 0;
function renderClipDiag() {
  const s = cur(), list = $('#clipDiagList');
  if (!s || !list || !el.clipDlg.open) return;
  if (Date.now() - permAt > 5000) { permAt = Date.now(); queryState().then((st) => { s.clipDiag.perm = st; renderClipDiag(); }); }       // Berechtigungen alle paar Sekunden neu lesen
  list.replaceChildren(...s.clipDiag.lines({ perm: s.clipDiag.perm, kind: browserKind(), secure: window.isSecureContext !== false }).map((l) => {
    const li = document.createElement('li'); li.className = l.ok === true ? 'ok' : l.ok === false ? 'no' : 'note'; li.textContent = l.text; return li;
  }));
}
setInterval(renderClipDiag, 1000);       // die Zeiten ("vor 12 s") laufen mit
/* Die Diagnose von Ton und Mikrofon (audiodiag.js): Zeilen der aktiven Sitzung, nur solange der Dialog offen ist */
let micPermState = 'unknown', micPermAt = 0;
function renderAudioDiag() {
  const s = cur(), list = $('#audioDiagList');
  if (!s || !list || !el.audioDlg.open) return;
  if (Date.now() - micPermAt > 2000) { micPermAt = Date.now(); micPermission().then((st) => { micPermState = st; }); }
  const lines = audioLines({ audio: s.audioOf(), vnc: s.noAudio(), secure: window.isSecureContext !== false, micPerm: micPermState, kind: browserKind() });
  list.replaceChildren(...lines.map((l) => { const li = document.createElement('li'); li.className = l.ok === true ? 'ok' : l.ok === false ? 'no' : 'note'; li.textContent = l.text; return li; }));
}
function openAudioDlg() { micPermAt = 0; showDialog(el.audioDlg); renderAudioDiag(); }
setInterval(renderAudioDiag, 500);
// Durfte der Browser Text oder ein Bild aus der VM nicht gleich ablegen (Safari, Handy, kein Fokus), wird es beim naechsten Fokus, Zeigerdruck oder Tastendruck in der
// Sitzung noch einmal versucht: nur dort erlaubt der Browser das Schreiben. Verworfen wird es bei eigenem Kopieren, Neuerem aus der VM, Sitzungsende und nach einer Minute.
window.addEventListener('focus', () => { const s = cur(); if (s) s.retryDevice(); });
// Nach einem Fokusverlust kann auf dem Geraet etwas anderes kopiert worden sein: Strg+V nimmt dann das Geraet (paste-rules.js)
window.addEventListener('blur', () => { for (const s of Sessions.list()) if (s.vmCopy) s.vmCopy.left = true; });
for (const ev of ['pointerdown', 'keydown']) {
  document.addEventListener(ev, (e) => {
    const s = cur();
    if (!s || !s.devPending || !(s.element.contains(e.target) || e.target === el.kb || e.target === document.body)) return;
    if (ev === 'keydown' && (e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'v') return;   // der Mensch fuegt gerade ein: nichts ueberschreiben
    s.retryDevice();
  }, true);
}
// Ein Kopieren oder Ausschneiden in der Seite von JulOS (Terminal, Feld): das Geraet hat jetzt etwas Neues, Strg+V in der VM darf es nicht durch den alten Stand der VM ersetzen
for (const ev of ['copy', 'cut']) document.addEventListener(ev, () => { for (const s of Sessions.list()) { if (s.dropPending) s.dropPending('copy'); if (s.vmCopy) s.vmCopy.left = true; } }, true);
/* Aktionen, die eine Taste in der Leiste ausloesen kann (frei zuordenbar im Tasten-Editor); sie bekommen die Sitzung, in deren Leiste getippt wurde */
const ACTIONS = {
  keyboard: () => { if (kbOpen) el.kb.blur(); else { el.kb.blur(); el.kb.focus(); } },
  zoomin: (s) => { s.setK(s.k / 1.12); s.rememberProfile(); },
  zoomout: (s) => { s.setK(s.k * 1.12); s.rememberProfile(); },
  fullscreen: toggleFullscreen,
  menu: (s) => s.toggleMenu(),
  expand: toggleExpanded,
  photo: () => openPhotoDlg(),
  pasteimg: () => pasteImageFromClipboard(),
  pastetext: () => readDeviceClipboard(true),
  sendfile: () => pickFile(),
  sendfolder: () => pickFolder(),
  clip: () => openClipDlg(),
  clippanel: (s) => s.clipPanel.openSheet(),
  password: () => openPwDialog(),
  sessions: () => Sessions.requestSwitcher(),
  home: () => Sessions.requestHome(),
};

/* =====================================================================
 *  Angeheftete Linux-Programme (Einstellung dock.pins, je Benutzer auf dem Server; dieselbe wie der Dock am Desktop, docs/DOCK.md).
 *  Die Fensterleiste des Handys zeigt sie vorn (docs/SHELL-UMBAU.md Punkt 9); am Desktop gehoeren sie dem Dock (desktop.js).
 * ===================================================================== */
let dockPins = {};
const phoneStrip = () => !document.documentElement.classList.contains('desktop');
async function loadDockPins() {
  try {
    const r = await fetch('/api/settings'); if (!r.ok) return;
    const d = await r.json(), p = d && d.settings && d.settings['dock.pins'];
    dockPins = validPins(p) ? p : {};
  } catch { /* ohne Server bleiben sie, wie sie sind */ }
}
async function saveDockPins(next) {
  dockPins = next;
  const has = Object.keys(next).length;
  const r = await fetch('/api/settings/dock.pins', { method: has ? 'PUT' : 'DELETE', headers: { 'Content-Type': 'application/json', 'X-JulOS': '1' }, body: has ? JSON.stringify({ value: next }) : undefined });
  if (!r.ok) throw new Error('pins ' + r.status);
}

/* =====================================================================
 *  Programm starten (Fensterleiste): ein Dialog fuer alle Sitzungen, er gehoert der Sitzung, die ihn geoeffnet hat
 * ===================================================================== */
let appsTarget = null;
async function openApps(session) {
  appsTarget = session;
  showDialog($('#appsDlg')); $('#appsSearch').value = '';
  if (!session.W.apps) { try { session.W.apps = (await agent(session.conn.id, '/apps')).apps || []; } catch (e) { session.toast(t('app.errApps', { msg: e.message })); session.W.apps = []; } }
  renderApps('');
}
/** Symbol vom Agenten (Base64 eines PNG) als Bild. Nie in HTML-Text einsetzen: der Wert kommt aus der Sitzung der Ziel-Maschine. */
function iconImg(b64) {
  if (typeof b64 !== 'string' || !b64 || b64.length > 200000 || !/^[A-Za-z0-9+/]+={0,2}$/.test(b64)) return null;
  const img = document.createElement('img'); img.alt = ''; img.src = 'data:image/png;base64,' + b64;
  return img;
}
function renderApps(q) {
  const s = appsTarget; if (!s) return;
  const list = $('#appsList'); list.replaceChildren();
  const f = (s.W.apps || []).filter((a) => a.name.toLowerCase().includes(q.toLowerCase())).slice(0, 80);
  for (const a of f) {
    const d = document.createElement('div'); d.className = 'appitem'; d.setAttribute('role', 'button');
    const name = document.createElement('span'); name.textContent = a.name;
    d.append(iconImg(a.icon) || Object.assign(document.createElement('span'), { style: 'width:32px' }), name);
    d.addEventListener('click', async () => {
      $('#appsDlg').close();
      s.launchApp(a);
    });
    list.appendChild(d);
  }
  if (!f.length) list.textContent = t('app.nothingFound');
}
$('#appsSearch').addEventListener('input', (e) => renderApps(e.target.value));

/* Mauszeiger der VM auswerten: ist es der Text-Zeiger (I-Balken)? Zeigerbilder sind oft 32x32 mit viel Rand,
   deshalb zaehlt nur das Rechteck um die sichtbaren Pixel. I-Balken: schmal und hoch, Hotspot in der Mitte. Pfeil/Hand: Hotspot an der Ecke. */
let cursorLogN = 0;
function cursorInfo(canvas, hx, hy) {
  const w = canvas.width, h = canvas.height;
  let x0 = 0, y0 = 0, bw = w, bh = h;
  try {
    const d = canvas.getContext('2d', { willReadFrequently: true }).getImageData(0, 0, w, h).data;
    let minX = w, minY = h, maxX = -1, maxY = -1;
    for (let y = 0; y < h; y++) for (let x = 0; x < w; x++) if (d[(y * w + x) * 4 + 3] > 40) { if (x < minX) minX = x; if (x > maxX) maxX = x; if (y < minY) minY = y; if (y > maxY) maxY = y; }
    if (maxX >= 0) { x0 = minX; y0 = minY; bw = maxX - minX + 1; bh = maxY - minY + 1; }
  } catch { /* Pixel nicht lesbar: ganzes Bild nehmen */ }
  const rx = (hx - x0) / Math.max(1, bw), ry = (hy - y0) / Math.max(1, bh);
  const ibeam = bw >= 2 && bh >= 10 && bw / bh <= 0.65 && rx >= 0.2 && rx <= 0.8 && ry >= 0.2 && ry <= 0.8;
  return { w, h, bw, bh, hx, hy, ibeam, sig: `${w}x${h}:${bw}x${bh}@${hx},${hy}` };
}
let tapLogN = 0;

/* =====================================================================
 *  RemoteSession: eine Fernsteuer-Sitzung (Vertrag: docs/SESSIONS.md, Basisklasse in sessions.js)
 * ===================================================================== */
const profiles = store.get('profiles', {});                   // Anzeigegroesse je Programm (Klasse), nur im Programm-Modus
const defaultProfile = (cls) => (/claude/i.test(cls || '') ? 0.56 : null);   // Claude schmal: dann zeigt die App Burger-Menue statt Seitenleiste
const PROFILE = { stablePolls: 2, minGap: 8000 };
/** Verstaendliche Texte (Woerterbuchschluessel, mit t() aufgeloest) zu den Statuscodes, die der Server mit einem Fehler schickt (siehe ScreenProtocol.cs). */
const ERROR_TEXT = {
  513: tk('app.err513'), 514: tk('app.err514'), 515: tk('app.err515'),
  519: tk('app.err519'), 520: tk('app.err520'), 769: tk('app.err769'), 770: tk('app.err770'),
  777: tk('app.err777'), 778: tk('app.err778'), 779: tk('app.err779'),
  797: null,        // zu viele Sitzungen: der Server schickt den Text selbst ("Es sind schon 8 Sitzungen offen ...")
};

/** Anfrage an den Agenten der Verbindung `connId` (die Verbindung ist bei jedem Aufruf dabei: ein Agent gehoert zu genau einer Verbindung, docs/AGENT_API.md). */
async function agent(connId, path, method = 'GET', body = null) {
  if (!/^\/[A-Za-z0-9_\/-]*$/.test(path)) throw new Error('Agent path');      // nie ein Pfad mit ../ oder ?: er kaeme sonst aus Agentendaten
  const r = await fetch('/api/agent' + path + '?c=' + encodeURIComponent(connId), { method, headers: { 'Content-Type': 'application/json', 'X-JulOS': '1' }, body: body ? JSON.stringify(body) : undefined });
  if (!r.ok) throw new Error('Agent ' + r.status);
  return r.json();
}

/** Die erhaltenen Sitzungen dieser Person zu einer Verbindung (kept.js ruft das auf). */
async function keptList(connId) {
  const r = await fetch('/api/remote/kept?conn=' + encodeURIComponent(connId), { headers: { 'X-JulOS': '1' }, cache: 'no-store', signal: AbortSignal.timeout(8000) });
  if (!r.ok) throw new Error('kept ' + r.status);
  return (await r.json()).sessions || [];
}
/** Ein Einmal-Ticket zum Nehmen einer erhaltenen Sitzung; confirm: die Person hat "Hierher holen" gewaehlt (noetig, wenn ein anderes Geraet sie gerade zeigt). */
async function keptTake(id, confirm = false) {
  const r = await fetch('/api/remote/kept/take', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-JulOS': '1' }, signal: AbortSignal.timeout(8000), body: JSON.stringify({ id, confirm }) });
  if (!r.ok) throw new Error('kept ' + r.status);
  return r.json();
}
/** Eine erhaltene Sitzung beenden (vor "Neue Sitzung"). */
async function keptEnd(id) {
  await fetch('/api/remote/kept/end', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-JulOS': '1' }, signal: AbortSignal.timeout(8000), body: JSON.stringify({ id }) });
}

export class RemoteSession extends Session {
  constructor(conn, opts = {}) {
    super({ id: opts.sid, conn, title: opts.title });
    this.password = opts.password || null;         // nur im Arbeitsspeicher dieser Seite
    this.client = null; this.display = null; this.mouse = null;
    this.connected = false; this.everConnected = false; this.intentional = false; this.fatal = false; this.disposed = false;
    this.firstLogin = true; this.streamWorked = false;   // streamWorked: auf dieser Verbindung kam schon einmal ein Bild
    this.popped = null;                            // laeuft die Sitzung in einem eigenen Fenster (popout-main.js)? Dann steht hier dessen Griff
    this.stats = new LinkStats();                  // Neuverbindungen dieser Sitzung: Zaehler, letzter Grund, still oder laut (link-health.js)
    this.resume = new Resume();                    // Sitzungserhalt des Streams: Token, Zeitfenster, Versuche (siehe resume.js)
    this.gen = 0;                                  // zaehlt jeden Verbindungsversuch: spaete Antworten eines alten Versuchs werden verworfen
    this.k = clamp(store.get('k.' + conn.id, store.get('k', pcDefaultK())), 0.35, 1.8);   // Remote-Pixel pro Handy-Pixel (kleiner = Inhalt groesser), je Verbindung gemerkt
    this.lastSent = { w: 0, h: 0 }; this.gate = new SizeGate({ settleMs: KB_SETTLE_MS });
    this.tb = conn.quick ? null : normalizeTb(store.get('tb.' + conn.id, null));   // Taskleiste der VM im Dock (docs/DOCK-REMOTE-TASKBAR.md), je Verbindung in diesem Browser gemerkt
    this.quality = normalizeQuality(store.get('q.' + conn.id, 'auto'));   // Bildrate dieser Sitzung (Nachricht 31), je Verbindung gemerkt
    this.retry = 0; this.retryTimer = null; this.resizeTimer = null; this.connectTimer = null; this.toastTimer = null; this.zoomTimer = null;
    this.connectedAt = 0; this.connectStarted = 0; this.frameSeen = false;
    this.cursor = { ibeam: false };
    this.sticky = new StickyMods({ down: (sym) => this.kdown(sym), up: (sym) => this.kup(sym), changed: () => this.refreshModButtons() });   // Haltetasten (keys-sticky.js)
    this.keyChain = Promise.resolve();
    this.actOn = {};
    this.clipText = ''; this.clipDiag = new ClipDiag(); this.devPending = null; this.devBusy = false; this.pasteGate = new PasteGate(); this.vmCopy = null;
    // Das Neueste gewinnt (Punkt 22): was wir an die VM gaben (Echo), die Nummer der neuesten Kopie aus der VM, geordnetes Schreiben, der zuletzt bekannte Stand des Geraets
    this.echo = new EchoFilter(); this.newest = new Newest(); this.devWrites = new WriteQueue(() => this.newest.n); this.devKnown = null;
    this.xferAbort = null; this.xferCancelExtra = null; this.remoteItem = { image: null, imageUrl: null, files: null };
    this.stageW = 0; this.stageH = 0; this.lastStage = null;
    this.stageBase = new StageBase();              // Bildflaeche ohne Tastatur (Modus 'pan')
    this.panY = 0; this.focusY = null;             // Verschiebung des Bildes nach oben und Stelle mit dem Fokus (Pixel der VM), nur mit offener Tastatur im Modus 'pan'
    this.W = { available: false, list: [], mode: 'desktop', timer: null, lastCls: null, candCls: null, candN: 0, profileAt: 0, apps: null };
    this.winSig = '';
    this.gest = new TouchGestures(S.touch);        // Gesten (touch-gestures.js); die Aktionen fuehrt runGesture aus
    this.pad = null;                               // Zeigerstelle im Touchpad-Modus (Pixel der VM); null = noch nicht gesetzt, dann Mitte (0/0 ist eine echte Stelle)
    this.pinch = { k0: 0, newK: 0 };               // Zoom zu Beginn eines Pinch und der neue Wert waehrenddessen
    this.dragging = false;                         // linke Taste durch eine Geste gehalten (Ziehen)
    this.wheel = new WheelAccum(scrollStep(S.touch.scrollSpeed));
    this.view = { ...VIEW_ONE };                   // optischer Zoom des Bildes im Tablet-Modus (touch-gestures.js: clampView/zoomAbout), die Aufloesung der VM bleibt
    this.viewBase = { x: 0, y: 0 };                // Grundverschiebung des Bildes (Taskleiste), siehe applyPan
    this.lb = { x: 0, y: 0 };                      // Rand links und oben bei fester Aufloesung (Bildschirmpixel), siehe fitDisplay
    this.zoomFrom = null;                          // Ansicht zu Beginn eines Pinch
    this.gestLogN = 0; this.gestSteps = 0;         // Eintraege der Gesten im Protokoll (hoechstens LOG_MAX) und Rad-Schritte seit dem letzten Eintrag
    this.typing = null;                            // laufendes "Als Text tippen": { abort } (docs/TOUCH.md)
    this.buildDom();
    this.wireTouch();
    this.wireUi();
    this.wireDrop();
    // Anzeige und Blatt der Zwischenablage dieses Geraets (clip-panel.js); nur bei Bildschirm-Sitzungen
    this.clipPanel = new ClipPanel(this, { host: this.el.stage, enabled: () => S.touch.clipChip && isScreen(this.kind), onMore: () => openClipDlg() });
    this.addEventListener('statechange', () => this.clipPanel.render());
    // Seite im Hintergrund oder ohne Fokus: das Loslassen kommt dann nie bei uns an (stream.js laesst im Ziel schon alles los), also auch hier alles loslassen
    this.onAway = () => { if (document.hidden || !document.hasFocus()) { this.releaseMods(); this.gestSurface.cancel(); this.dropPending('away'); } };       // der Mensch ist woanders und kopiert dort vielleicht: ein wartender Inhalt aus der VM verfaellt
    window.addEventListener('blur', this.onAway); document.addEventListener('visibilitychange', this.onAway);
    this.setState('disconnected', t('app.stateNotConnected'));
  }

  /* ---------- Aufbau der Ansicht aus der Vorlage ---------- */
  buildDom() {
    const root = $('#svTemplate').content.firstElementChild.cloneNode(true);
    const q = (c) => root.querySelector('.' + c);
    applyDom(root);                                  // Texte der Vorlage in der gewaehlten Sprache
    this.element = root;
    this.el = {
      topbar: q('sv-topbar'), rowWin: q('sv-rowWin'), winSheet: q('sv-winSheet'), stage: q('sv-stage'), display: q('sv-display'), touch: q('sv-touch'),
      toast: q('sv-toast'), zoomPop: q('sv-zoom'), overlay: q('sv-overlay'), overlayMsg: q('sv-overlayMsg'), spinner: q('sv-spinner'),
      reconnectBtn: q('sv-reconnect'), closeBtn: q('sv-close'), scrim: q('sv-scrim'), dock: q('sv-dock'), menu: q('sv-menu'),
      rowsTop: q('sv-rowsTop'), rowsBottom: q('sv-rowsBottom'), xfer: q('sv-xfer'), xferText: q('sv-xferText'), xferCancel: q('sv-xferCancel'),
    };
    renderIcons(root);
    this.perfEl = document.createElement('div'); this.perfEl.className = 'sv-perf'; this.el.stage.appendChild(this.perfEl);
    this.statusBar = new StatusBar(this.perfEl); this.statusBar.setQuality(this.quality); this.statusBar.show(S.perf);
    this.lay = new LayoutLog({ emit: (evt, d) => this.dbg(evt, d), parts: { app: $('#app'), stage: this.el.stage, topbar: this.el.topbar, dock: this.el.dock }, state: () => ({ kbOpen }), visible: LAYDEBUG });
    this.ro = new ResizeObserver(() => this.onStageResize());
    this.ro.observe(this.el.stage);
    this.onFullscreen = () => { if (this.tb || this.cutTb) { this.fitDisplay(); this.scheduleSize(); this.dispatchEvent(new CustomEvent('taskbarchange')); } };       // im Vollbild steht keine Leiste im Dock: sie bleibt im Bild der VM
    document.addEventListener('fullscreenchange', this.onFullscreen);
    this.updateMenuLabels();
    this.renderRows();
  }

  wireUi() {
    const e = this.el;
    // Tippen auf Dock-Knoepfe darf den Fokus (und damit die Tastatur) nicht wegnehmen
    e.dock.addEventListener('mousedown', (ev) => { if (ev.target.closest('.hb, .k, .acch, .chip, button')) ev.preventDefault(); });
    e.winSheet.addEventListener('mousedown', (ev) => ev.preventDefault());
    // weder Fenster noch Hintergrund duerfen den Fokus nehmen: die Tastatur bleibt offen
    e.menu.addEventListener('mousedown', (ev) => ev.preventDefault());
    e.scrim.addEventListener('mousedown', (ev) => ev.preventDefault());
    e.scrim.addEventListener('click', () => { this.closeMenu(); this.closeWinSheet(); });
    e.menu.addEventListener('click', (ev) => this.onMenuClick(ev));
    e.reconnectBtn.addEventListener('click', () => { this.retry = 0; if (this.takeBackId) this.takeBack(); else if (this.hasCredentials() || this.resume.usable()) this.start(); else this.requestClose(); });
    e.closeBtn.addEventListener('click', () => this.requestClose());
    // Desktop-Browser (Maus, echte Tastatur): ein Klick ins Bild holt die Sitzung nach vorn und gibt ihr die Tasten
    e.touch.addEventListener('mousedown', () => { if (cur() !== this) Sessions.activate(this.id); focusKbForHardware(); });
  }

  dbg(evt, data = {}) { dbg(evt, data); }
  q(sel) { return this.element.querySelector(sel); }
  toast(msg, ms = 1400, onTap = null) {
    const t = this.el.toast;
    t.textContent = msg; t.classList.add('show');
    t.classList.toggle('tap', !!onTap); t.onclick = onTap ? () => { t.classList.remove('show'); onTap(); } : null;
    clearTimeout(this.toastTimer); this.toastTimer = setTimeout(() => this.el.toast.classList.remove('show'), ms);
  }
  hasCredentials() { return !!(this.password || this.conn.stored); }   // Passwort im Speicher des Browsers oder auf dem Server gespeichert
  /** Gibt es eine andere offene Sitzung zum selben Desktop-Ziel (Adresse, Port, Benutzer)? Ein RDP-Ziel gibt je Benutzer nur einen Desktop her:
      die zweite Verbindung uebernimmt ihn, die erste reisst ab. Ein Abriss mit so einer Schwestersitzung ist daher meist eine Uebernahme, kein Fehler. */
  hasSibling() { return isScreen(this.kind) && !!this.conn.target && Sessions.list().some((s) => s !== this && isScreen(s.kind) && s.conn.target === this.conn.target); }
  takenBySibling() {
    this.fatal = true; this.connected = false; clearTimeout(this.retryTimer); clearTimeout(this.connectTimer);
    this.setState('taken', t('app.stateTaken'));
    this.showOverlay(t('app.takenBySibling'));
  }

  /* ---------- Vertrag: einhaengen, sichtbar, Fokus, aufraeumen ---------- */
  mount(container) { container.appendChild(this.element); }
  unmount() { this.element.remove(); }
  resize() { this.scheduleSize(60); this.fitDisplay(); }
  focus() { focusKbForHardware(); }
  blur() { if (cur() === this && kbFocused()) el.kb.blur(); }
  /** Im Hintergrund (nicht sichtbar): Ansicht aus, keine Groessenmeldungen, Fensterleiste ruht, der Stream pausiert (Server kodiert nicht, Browser dekodiert nicht). */
  setVisible(on) {
    on = !!on;
    this.visible = on; this.element.hidden = !on; this.statusBar.setActive(on); this.clipPanel.render();
    this.applyPause(); this.applyAudio();
    if (on) {
      this.fitDisplay(); this.scheduleSize(80); if (this.W.available) this.pollWindows(); this.refreshAll();
      if (cur() === this && kbSync.prev) { setKbVal(''); kbSync.clear(); }       // Text, der fuer die vorige Sitzung im Eingabefeld stand, nicht in diese uebertragen
    }
    else { this.closeMenu(); this.closeWinSheet(); this.releaseMods(); this.gestSurface.cancel(); }       // im Hintergrund haelt die Sitzung keine Taste und keine Geste
  }
  /* ---------- Ton (nur beim Stream; jede Sitzung hat ihr eigenes Audio, siehe stream-audio.js) ---------- */
  audioOf() { return this.client instanceof StreamClient ? this.client.audio : null; }
  /** VNC kennt weder Ton noch Mikrofon: dort bietet das Menue nichts davon an und sagt es. */
  noAudio() { return this.conn.kind === 'vnc'; }
  wireAudio(client) {
    const a = client.audio;
    a.label = this.title;
    a.onchange = () => {
      if (this.client !== client) return;
      this.updateAudioMenu();
      // Der Browser gibt Ton erst nach einer Eingabe frei: sagen, was zu tun ist, einmal je Verbindung und nur, wenn der Desktop Ton hat
      if (a.wanted && a.remote.output && a.state !== 'running' && !a.tapNoted && cur() === this) { a.tapNoted = true; this.toast(t('audio.soundTapToast'), 5200); }
    };
    a.onmicwait = (offered) => this.toast(offered ? t('app.micWaitOffered') : t('app.micWaitChannel'), 5200);
    a.setActive(this.visible && Sessions.active === this);
  }
  startAudio(client) {
    // Wie zuletzt: Ton an, wenn der Benutzer ihn nicht ausgeschaltet hat. Ohne Eingabe seit dem Laden der Seite bleibt der Browser stumm,
    // bis die erste Eingabe kommt (stream-audio.js wartet darauf).
    if (this.noAudio()) { this.updateAudioMenu(); return; }
    const a = client.audio;
    a.setVolume(store.get('volume', 1));
    this.applyAudio();
    if (store.get('audio', true)) a.enable().then(() => a.connected(), (e) => this.toast(e.message, 3600));
    this.updateAudioMenu();
  }
  /** Ton nur fuer die sichtbare und aktive Sitzung; die anderen bekommen vom Server nichts geschickt. */
  applyAudio() { const a = this.audioOf(); if (a) a.setActive(this.visible && Sessions.active === this); }
  /** Die Werte der drei Zeilen "Ton vom Rechner", "Lautstaerke" und "Mikrofon" als Text (Menue der Sitzung auf dem Handy und Menue "Ton" der oberen Leiste am PC); null ohne Ton (kein Stream). */
  audioValues() {
    const a = this.audioOf(); if (!a) return null;
    if (this.noAudio()) return { sound: t('app.soundVnc'), volume: '', mic: '' };
    return {
      sound: !a.remote.output ? t('app.soundNone') : !a.wanted ? t('app.off') : a.state === 'running' ? t('app.on') : t('app.soundTap'),
      volume: t('app.percent', { n: Math.round(a.volume * 100) }),
      mic: !a.micOn ? (StreamAudio.micOwner && StreamAudio.micOwner !== a ? t('app.micRunningIn', { name: StreamAudio.micOwner.label || t('app.otherSession') }) : t('app.off'))
        : a.remote.recording ? t('app.micRecording') : t('app.micWaiting'),
    };
  }
  /** Fuer das Menue "Ton" der oberen Leiste (desktop-remote.js): Werte und Schalter. */
  audioSummary() {
    const a = this.audioOf(); if (!a) return null;
    return { vnc: this.noAudio(), on: a.wanted && a.state === 'running', volume: a.volume, micOn: a.micOn, values: this.audioValues() };
  }
  setVolumeValue(v) { const a = this.audioOf(); if (!a) return; a.setVolume(v); store.set('volume', a.volume); this.updateAudioMenu(); }
  updateAudioMenu() {
    const a = this.audioOf(), vnc = this.noAudio();
    for (const act of ['sound', 'volume', 'mic', 'audioDiag']) { const row = this.el.menu.querySelector(`[data-act="${act}"]`); if (row) row.hidden = !a || (vnc && act !== 'sound' && act !== 'audioDiag'); }
    const v = this.audioValues(); if (!v) return;
    const set = (c, txt) => { const n = this.el.menu.querySelector(c); if (n) n.textContent = txt; };
    set('.mv-sound', v.sound); set('.mv-volume', v.volume); set('.mv-mic', v.mic);
  }
  async audioAction(act) {
    const a = this.audioOf(); if (!a) return;
    a.label = this.title;
    if (this.noAudio() && act !== 'audioDiag') { this.toast(t('audio.vnc'), 4200); return; }
    try {
      if (act === 'sound') {
        if (a.wanted && a.state === 'running') { a.disable(); store.set('audio', false); }
        else { store.set('audio', true); await a.enable(); a.connected(); }
      } else if (act === 'volume') {
        const next = a.volume > 0.8 ? 0.6 : a.volume > 0.5 ? 0.3 : a.volume > 0.2 ? 0 : 1;
        a.setVolume(next); store.set('volume', next);
      } else if (act === 'mic') {
        if (a.micOn) a.stopMic();
        else {
          // Fragt der Browser gleich nach dem Mikrofon, steht der Hinweis schon da, wenn die Abfrage erscheint (die Antwort kommt nach der Eingabe zurueck, daher nicht abwarten)
          micPermission().then((state) => { const hint = micBeforeHint(state); if (hint && !a.micOn) this.toast(hint, 4200); });
          await a.startMic();
        }
      } else if (act === 'audioDiag') {
        this.closeMenu(); openAudioDlg();
        return;
      }
    } catch (e) { this.toast(e.message, 6400); }
    this.updateAudioMenu();
  }
  /* ---------- Eigenes Fenster (Pop-out): dieselbe Strom-Sitzung in einem Browserfenster, ohne zweiten Login (popout-main.js, popout.js) ---------- */
  popOut() {
    if (this.popped) { try { this.popped.win.focus(); } catch { /* egal */ } return; }
    const r = openPopout(this, () => this.popBack(), { perf: S.perf });
    if (!r.ok) { this.toast(r.reason, 4200); return; }
    this.popped = r;
    this.resume.confirm();                               // ein Bild kam schon (Voraussetzung fuer das Fenster): das Token darf die Sitzung wieder aufnehmen
    this.intentional = true; this.teardown(true);        // nur die Leitung kappen: der Server haelt die Sitzung, das Fenster nimmt sie mit dem Token auf
    this.setState('connected', t('app.stateOwnWindow'));
    this.el.reconnectBtn.textContent = t('app.reattach');
    this.showOverlay(t('app.sessionInOwnWindow'));
    this.dispatchEvent(new CustomEvent('taskbarchange'));        // im eigenen Fenster gibt es kein Dock
  }
  /** Das Fenster ist zu oder will zurueck (oder der Benutzer tippt "Wieder anheften"): die Sitzung hier wieder aufnehmen. */
  popBack() {
    const p = this.popped; if (!p) return;
    const token = p.token && p.token();                 // das Fenster hat beim Uebernehmen ein neues Token bekommen; das alte hier ist abgeloest
    if (token) this.resume.offered(token, Math.round(this.resume.keepMs / 1000));
    this.popped = null; p.stop();
    this.el.reconnectBtn.textContent = t('app.reconnect');
    this.quality = normalizeQuality(store.get('q.' + this.conn.id, this.quality)); this.statusBar.setQuality(this.quality);
    setPerf(store.get('perf', S.perf));                  // was im Fenster geschaltet wurde, gilt auch hier
    if (this.disposed) return;
    this.intentional = false; this.retry = 0; this.resume.lost();     // das Token gilt ab jetzt (die Zeit ohne Browser zaehlt erst ab hier)
    this.start();
    this.dispatchEvent(new CustomEvent('taskbarchange'));
  }

  /** Bildrate dieser Sitzung waehlen ('auto' | '60' | '30' | 'eco'): merken, an den Server schicken, anzeigen. */
  setQualityMode(id) {
    id = normalizeQuality(id);
    this.quality = id; store.set('q.' + this.conn.id, id);
    if (this.client instanceof StreamClient) this.client.setQuality(id);
    this.statusBar.setQuality(id); this.updateMenuLabels();
    this.toast(t('app.toastFrameRate', { label: qualityOf(id).label }), 1800);
  }
  applyPause() { if (this.client instanceof StreamClient) this.client.setPaused(!this.visible || document.hidden); }
  refreshAll() { this.updateMenuLabels(); this.renderRows(); }
  dispose() {
    this.disposed = true; this.intentional = true; this.dropPending('end');
    if (this.popped) { const p = this.popped; this.popped = null; p.end(); }      // die Sitzung endet: das Fenster beendet sie am Server und geht zu
    this.teardown();
    this.ro.disconnect(); this.lay.dispose(); document.removeEventListener('fullscreenchange', this.onFullscreen);
    clearTimeout(this.toastTimer); clearTimeout(this.zoomTimer); clearTimeout(this.loudTimer); this.statusBar.dispose();
    this.gestSurface.dispose(); this.touchUi.dispose(); this.clipPanel.dispose();
    window.removeEventListener('blur', this.onAway); document.removeEventListener('visibilitychange', this.onAway);
    this.password = null;
    this.unmount();
  }
  disconnect() { this.intentional = true; forgetKept(sessionStorage, this.conn.id); this.teardown(); this.setState('disconnected', t('app.stateDisconnected')); }
  /** Die Seite wird verlassen oder neu geladen: nur die Leitung kappen, die Sitzung bleibt auf dem Server erhalten (ohne die Nachricht "beenden") und wird nach dem Laden zurueckgeholt (kept.js). */
  leave() { this.intentional = true; this.teardown(true); }
  /** Seite war im Hintergrund oder gesperrt (Handy): die Verbindung ist danach meist tot, das Bild aber noch da. Beim Zurueckkommen neu verbinden. */
  onPageVisible(away) {
    this.applyPause();
    if (!this.hasCredentials() || this.intentional || !this.everConnected || this.fatal) return;
    if (this.client && !this.connected && Date.now() - this.connectStarted < 10000) return;   // es wird gerade verbunden: nicht noch einmal von vorn
    if (!this.connected) { this.retry = 0; this.stats.lost('hidden'); this.start(); return; }
    // Lebt die Leitung noch? Ein Probe-Ping beantwortet der Server binnen Sekundenbruchteilen; kommt nichts, schliesst der Client die Leitung (Zustand "getrennt"),
    // und scheduleReconnect nimmt die Sitzung still wieder auf. Ein Server ohne Lebenszeichen: wie bisher nach mehr als 4 s neu verbinden.
    const verdict = this.client && this.client.probe ? this.client.probe(away) : (away > 4000 ? 'reconnect' : null);
    if (verdict === 'reconnect') { this.retry = 0; this.stats.lost('hidden'); this.start(); }
  }

  /** Verbinden ohne Ueberlagerung, wenn es still gehen darf und noch nicht lange dauert; sonst die Ladeanzeige (nach der stillen Frist auch dann). */
  busyOrQuiet(text, quietOk) {
    clearTimeout(this.loudTimer);
    this.statusBar.setLink(this.stats, true);
    if (!quietOk || this.stats.loud()) return this.showBusy(text);
    this.loudTimer = setTimeout(() => { if (!this.connected && !this.intentional && !this.disposed && !this.fatal && this.stats.busy) this.showBusy(text); }, this.stats.untilLoud() + 20);
  }

  /* ---------- Ueberlagerung (Verbinden, Fehler) ---------- */
  showOverlay(msg, canRetry = true) {
    const e = this.el; e.overlayMsg.textContent = msg; e.spinner.hidden = true; e.overlay.hidden = false; e.reconnectBtn.hidden = !canRetry; e.closeBtn.hidden = false;
  }
  /** Warnung, wenn das TLS-Zertifikat des Desktops nicht mehr das gemerkte ist (Vertrauen bei erster Nutzung, wie beim SSH-Schluessel). Nichts wurde gesendet,
      auch das Passwort nicht. Nur der Knopf "Neuem Zertifikat vertrauen" wiederholt die Verbindung, und nur mit genau dem gezeigten Fingerabdruck. */
  certDialog(err) {
    const wrap = document.createElement('div'); wrap.className = 'term-dialog';
    const box = document.createElement('div'); box.className = 'box'; box.setAttribute('role', 'alertdialog');
    const add = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; n.textContent = text; box.appendChild(n); return n; };
    add('h2', '', t('app.certTitle'));
    add('p', '', t('app.certText'));
    for (const [label, value] of [[t('app.certBefore'), err.previous], [t('app.certNow'), err.fingerprint]]) { const r = add('p', 'fp', ''); r.appendChild(Object.assign(document.createElement('span'), { textContent: label })); r.appendChild(Object.assign(document.createElement('code'), { textContent: value || '–' })); }
    add('p', 'hint', t('app.certHint'));
    const cancel = document.createElement('button'); cancel.type = 'button'; cancel.className = 'primary'; cancel.textContent = t('common.cancel');
    const trust = document.createElement('button'); trust.type = 'button'; trust.className = 'danger'; trust.textContent = t('app.certTrust');
    cancel.addEventListener('click', () => { wrap.remove(); this.requestClose(t('app.certCancelled')); });
    trust.addEventListener('click', () => { wrap.remove(); this.fatal = false; this.acceptCert = err.fingerprint; this.retry = 0; this.start(); });
    const actions = document.createElement('div'); actions.className = 'actions'; actions.append(cancel, trust); box.appendChild(actions);
    wrap.appendChild(box); this.el.stage.appendChild(wrap);
    this.el.overlay.hidden = true; this.setState('error', t('app.stateCertChanged'));
    cancel.focus();
  }
  /** "Zurueckholen" nach 777: die Sitzung ueber ihre Kennung nehmen (der Klick ist die Bestaetigung); das andere Geraet hoert dann 777. */
  async takeBack() {
    const id = this.takeBackId; this.takeBackId = null;
    this.showBusy(t('app.connecting'));
    try {
      const got = await keptTake(id, true);
      if (this.disposed) return;
      this.pendingTake = got; this.resume.reset(); this.start();
    } catch {
      if (this.disposed) return;
      this.el.reconnectBtn.textContent = t('app.reconnect'); this.showOverlay(t('err.keptGone'));     // inzwischen beendet: "Neu verbinden" baut eine neue auf
    }
  }
  /** Uebergabe (docs/SESSION-KEEP.md, Schritt 3): auf diesem Ziel ist schon eine Sitzung dieser Person erhalten, die nicht die dieses Tabs ist. Fragen statt einfach
      eine neue aufzubauen (sonst nimmt das Ziel sie der anderen weg, und die beiden Geraete streiten sich). Antwort: 'take', 'new' oder 'cancel'. */
  keptDialog(item) {
    return new Promise((resolve) => {
      const wrap = document.createElement('div'); wrap.className = 'term-dialog';
      const box = document.createElement('div'); box.className = 'box'; box.setAttribute('role', 'alertdialog');
      const add = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; n.textContent = text; box.appendChild(n); return n; };
      const device = item.device || t('app.keptSomeDevice'), overlayWasHidden = this.el.overlay.hidden;
      const say = { device, time: fmtTime(item.since) };
      add('h2', '', item.unwatchedSince ? t('app.keptTitleWaiting') : t('app.keptTitleWatched'));
      add('p', '', item.unwatchedSince ? t('app.keptTextWaiting', say) : t('app.keptTextWatched', say));
      add('p', 'hint', t('app.keptHint'));
      const button = (cls, text, answer) => { const b = document.createElement('button'); b.type = 'button'; b.className = cls; b.textContent = text; b.addEventListener('click', () => { wrap.remove(); this.el.overlay.hidden = overlayWasHidden; resolve(answer); }); return b; };
      const take = button('primary', t('app.keptTake'), 'take');
      const actions = document.createElement('div'); actions.className = 'actions';
      actions.append(button('', t('common.cancel'), 'cancel'), button('', t('app.keptNew'), 'new'), take); box.appendChild(actions);
      wrap.appendChild(box); this.el.stage.appendChild(wrap);
      this.el.overlay.hidden = true;
      take.focus();
    });
  }
  /** Anmeldung am Ziel abgelehnt (769) oder Anmeldedaten verlangt (770): Dialog mit Benutzer, Passwort und Domaene, bis zu drei neue Versuche. Jeder Versuch
      holt ein neues Ticket mit den neuen Daten; das Passwort bleibt im Speicher dieser Sitzung und wird nirgends gespeichert. Die Sitzung (Fenster) bleibt. */
  loginDialog(code) {
    if (this.loginBox || this.disposed) return;
    this.fatal = true; this.connected = false; clearTimeout(this.retryTimer); clearTimeout(this.connectTimer);
    this.teardown();
    const vnc = this.conn.kind === 'vnc';
    const step = loginStep(code, this.loginTries || 0, this.conn.kind);
    if (!step.ask) return this.requestClose(step.text);
    const wrap = document.createElement('div'); wrap.className = 'term-dialog'; this.loginBox = wrap;
    const form = document.createElement('form'); form.className = 'box'; form.setAttribute('role', 'dialog'); form.autocomplete = 'off';
    const add = (tag, cls, text) => { const n = document.createElement(tag); if (cls) n.className = cls; n.textContent = text; form.appendChild(n); return n; };
    add('h2', '', t('app.loginTitle'));
    add('p', '', step.text);
    add('p', 'hint', t('app.loginAttempt', { attempt: step.attempt, of: step.of }));
    const field = (label, type, value, name) => {
      const l = document.createElement('label'); l.className = 'login-field'; l.append(Object.assign(document.createElement('span'), { textContent: label }));
      const i = document.createElement('input'); i.type = type; i.value = value || ''; i.name = name; i.autocomplete = type === 'password' ? 'off' : 'off'; i.spellcheck = false; i.autocapitalize = 'off'; i.maxLength = 256;
      l.appendChild(i); form.appendChild(l); return i;
    };
    // Ein VNC-Server fragt nur nach einem Passwort: weder Benutzer noch Domaene
    const user = vnc ? { value: '' } : field(t('app.user'), 'text', this.loginUser ?? userOfTarget(this.conn.target), 'user');
    const pw = field(t('app.password'), 'password', '', 'pw');
    const domain = vnc ? { value: '' } : field(t('app.domainOptional'), 'text', this.loginDomain ?? this.conn.domain ?? '', 'domain');
    const msg = add('p', 'hint login-msg', ''); msg.setAttribute('role', 'alert');
    const cancel = document.createElement('button'); cancel.type = 'button'; cancel.className = 'danger'; cancel.textContent = t('common.cancel');
    const ok = document.createElement('button'); ok.type = 'submit'; ok.className = 'primary'; ok.textContent = t('app.signIn');
    const actions = document.createElement('div'); actions.className = 'actions'; actions.append(cancel, ok); form.appendChild(actions);
    const done = () => { this.loginBox = null; wrap.remove(); };
    cancel.addEventListener('click', () => { done(); this.password = null; this.requestClose(t('app.loginCancelled')); });
    form.addEventListener('submit', (ev) => {
      ev.preventDefault();
      const r = readLogin({ user: user.value, password: pw.value, domain: domain.value }, { user: !vnc });
      if (r.error) { msg.textContent = r.error; return; }
      pw.value = '';
      done();
      this.password = r.password; this.loginUser = r.user; this.loginDomain = r.domain; this.loginTries = (this.loginTries || 0) + 1;
      this.retry = 0; this.firstLogin = true; this.streamWorked = false; this.everConnected = false; this.resume.reset();
      this.start();
    });
    wrap.appendChild(form); this.el.stage.appendChild(wrap);
    this.el.overlay.hidden = true; this.setState('error', t('app.stateLoginNeeded'));
    (vnc || user.value ? pw : user).focus();
  }
  showBusy(msg) { // Fortschritt mit Animation, ohne Knoepfe
    const e = this.el; e.overlayMsg.textContent = msg; e.spinner.hidden = false; e.overlay.hidden = false; e.reconnectBtn.hidden = true; e.closeBtn.hidden = true;
  }

  /* =====================================================================
   *  Verbindung
   * ===================================================================== */
  /** Vertrag: startet die Verbindung (ein neues Passwort ersetzt das alte). Fehler zeigt die Sitzung selbst, hier gibt es keine Ausnahme. */
  async connect(password) {
    if (password) this.password = password;
    this.retry = 0; this.everConnected = false; this.firstLogin = true; this.streamWorked = false; this.resume.reset();
    this.loginTries = 0; this.loginUser = undefined; this.loginDomain = undefined;
    return this.start();
  }

  /** keep: der Server soll die Sitzung behalten (nur die Leitung kappen), weil gleich eine neue Verbindung sie wieder aufnimmt (siehe start). */
  teardown(keep = false, keepPicture = false) {
    // Erst den alten Client abkoppeln, dann trennen: sein "getrennt"-Ereignis kommt sofort und wuerde sonst (this.client waere noch er selbst)
    // einen neuen Wiederholungs-Timer setzen, der die frische Verbindung nach 1,5/3/4,5 s wieder abschiesst.
    this.gen++;
    this.stopTyping(); this.gestSurface && this.gestSurface.cancel();
    this.releaseMods(true);                        // nichts gedrueckt lassen: im Ziel (das bei keep die Sitzung behaelt) darf keine Taste haengen bleiben
    const old = this.client;
    this.client = null; this.display = null; this.mouse = null; this.connected = false;
    try { old && old.disconnect(keep); } catch { /* egal */ }
    clearTimeout(this.retryTimer); clearTimeout(this.connectTimer); clearTimeout(this.resizeTimer);
    this.stopWindowBar(); this.el.topbar.hidden = true;
    if (!keepPicture) this.el.display.replaceChildren();      // stilles Wiederaufnehmen: das letzte Bild bleibt stehen, bis das neue kommt (keepPicture, siehe start)
    this.updateAudioMenu();
  }

  /** Der Stream kam nicht zustande (Verbindung nie aufgebaut, kein Bild, Dekodierer geht nicht): eine klare Meldung mit "Neu verbinden", kein Ausweichen auf etwas anderes. */
  streamFailed(message) {
    this.fatal = true; clearTimeout(this.retryTimer); clearTimeout(this.connectTimer);
    this.connected = false;
    this.setState('error', t('app.stateNoConnection'));
    this.showOverlay(message);
  }

  async start() {
    if (this.popped) { const p = this.popped, token = p.token && p.token(); if (token) this.resume.offered(token, Math.round(this.resume.keepMs / 1000)); this.popped = null; p.stop(); this.el.reconnectBtn.textContent = t('app.reconnect'); }   // zurueck ins Hauptfenster: das Fenster gibt die Leitung ab (mit seinem neuen Token)
    this.intentional = false; this.fatal = false; this.connectStarted = Date.now();
    if (!this.popped) this.el.reconnectBtn.textContent = t('app.reconnect');      // nach "Zurueckholen" wieder der gewohnte Knopf
    if (this.loginBox) { this.loginBox.remove(); this.loginBox = null; }
    if (this.client && this.client.drawn) this.resume.confirm();      // ein Bild kam schon (zum Beispiel Seite wieder sichtbar, bevor der tote Socket gemeldet wurde): das Token darf die Sitzung aufnehmen
    const resuming = this.everConnected && this.resume.usable();
    // Still wiederaufnehmen: es gibt ein Bild und der Server haelt die Sitzung. Dann bleibt die Ansicht (Bild, Zoom, Lage) stehen, es gibt keine Ueberlagerung,
    // solange es kuerzer als die stille Frist dauert; nur ein kleines Zeichen in der Statusleiste sagt "verbinde neu".
    const keepPicture = resuming && !!(this.display && this.display.drawnOnce);
    const prevDisplay = keepPicture ? this.display : null;
    if (this.everConnected) this.stats.lost('restart');
    this.teardown(true, keepPicture);      // der Server haelt eine Stream-Sitzung weiter, die nehmen wir gleich wieder auf (sonst endet sie dort nach Ablauf)
    const gen = this.gen;
    const stale = () => gen !== this.gen || this.disposed;
    const busyText = resuming ? t('app.busyResuming') : this.everConnected ? t('app.busyReconnecting') : t('app.connecting');
    this.setState(this.everConnected ? 'reconnecting' : 'connecting', busyText);
    this.busyOrQuiet(busyText, keepPicture);
    // Hatte der letzte Desktop dieser Verbindung eine Fensterleiste, den Platz dafuer schon jetzt freihalten: sonst schrumpft die Stage kurz nach dem Verbinden
    // und die VM bekommt gleich nach dem Start eine zweite Groesse.
    this.el.topbar.hidden = !(this.conn.kind === 'desktop' && store.get('winbar.' + this.conn.id, store.get('winbar', false)));
    await sleep(30); // Layout setzen, damit die Stage-Groesse stimmt
    if (stale()) return;
    // Eine noch offene Tastatur (Fokus aus der vorigen Sitzung) darf die Groesse nicht bestimmen: sonst bekommt die VM ein flaches Bild
    const mine = cur() === this;
    if (mine && kbFocused()) el.kb.blur();
    for (let i = 0; i < 12 && kbOpen && mine; i++) await sleep(50);
    if (stale()) return;
    const { w, h } = this.computeRemote();
    // Ohne H.264-Dekodierer im Browser (WebCodecs, braucht HTTPS oder localhost) gibt es keine Bildschirmverbindung: das sagt die Sitzung klar, statt etwas anderes zu versuchen
    if (!(await StreamClient.supported())) {
      if (stale()) return;
      return this.streamFailed(t('app.errNoDecoder'));
    }
    if (stale()) return;
    let ticket, driveMode = null, keyLayout = 'de', tookKept = false;
    if (this.pendingTake) { const got = this.pendingTake; this.pendingTake = null; ticket = got.ticket; driveMode = got.drive || null; keyLayout = got.layout || 'de'; tookKept = true; }   // "Zurueckholen"
    // Eine erhaltene Sitzung des Servers wieder aufnehmen: kein Ticket, kein Passwort, kein neuer Login am Ziel (der Server nimmt das Token, siehe resume.js)
    const resumeToken = this.everConnected && this.resume.usable() ? this.resume.token : null;
    // Neuladen: die eigene, gerade unbeobachtete Sitzung dieser Verbindung zurueckholen (Einmal-Ticket, kein Passwort, kein neuer Login am Ziel; siehe kept.js).
    // Nur beim ersten Aufbau dieser Sitzung, nicht bei Verbindungen mit Schwestersitzung (die gemerkte Kennung gehoert der ersten) und nicht bei Quick Connect.
    if (!resumeToken && !this.everConnected && !this.keptTried && isScreen(this.kind) && !this.conn.quick && !this.hasSibling()) {
      this.keptTried = true;
      const got = await reclaim(this.conn.id, { storage: sessionStorage, sleep, list: keptList, take: keptTake, end: keptEnd, ask: (item) => this.keptDialog(item) });
      if (stale()) return;
      if (got && got.cancelled) return this.requestClose(t('app.keptCancelled'));
      if (got) { ticket = got.ticket; driveMode = got.drive || null; keyLayout = got.layout || 'de'; tookKept = true; this.dbg('kept-taken', {}); }
    }
    if (!resumeToken && !tookKept) try {
      const acceptCert = this.acceptCert; this.acceptCert = null;      // gilt nur fuer diesen einen Versuch (siehe certDialog)
      const resp = await fetch('/api/remote/ticket', { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-JulOS': '1' }, signal: AbortSignal.timeout(10000),
        body: JSON.stringify({ ...ticketTarget(this.conn), sid: this.id, password: this.password || undefined, username: this.loginUser, domain: this.loginDomain, width: w, height: h, acceptCert: acceptCert || undefined }) });
      const data = await resp.json().catch(() => ({}));
      if (stale()) return;
      if (resp.status === 401) return this.requestClose(t('app.sessionExpired'), 'auth');
      if (!resp.ok) throw new Error(data.error ? serverMsg(data.error) : t('app.errStatus', { status: resp.status }));
      ticket = data.ticket; driveMode = data.drive || null; keyLayout = data.layout || 'de';
    } catch (e) {
      if (stale()) return;
      const msg = e.name === 'TimeoutError' || e.name === 'TypeError' ? t('app.errNoServer') : e.message;
      if (!this.everConnected) return this.requestClose(msg);
      this.setState('error', t('app.stateError'));
      return this.showOverlay(msg);
    }

    const wsBase = (location.protocol === 'https:' ? 'wss://' : 'ws://') + location.host;
    const client = new StreamClient(wsBase + '/api/remote/screen', keyLayout, { keysyms: this.conn.kind === 'vnc', display: prevDisplay || undefined, resumed: !!resumeToken || tookKept });
    this.clipDiag.connected(); this.pasteGate.connected();
    this.wireAudio(client);
    client.onsession = (o) => { if (this.client === client) { this.resume.offered(o.token, o.keep); this.keptHandle = o.handle; if (!this.hasSibling()) rememberKept(sessionStorage, this.conn.id, o.handle); } };
    // Der Server kennt das Token nicht mehr (abgelaufen, Neustart, Sitzung dort beendet): ganz normal neu aufbauen, mit Ticket und neuem Login
    client.onresumefailed = () => {
      if (this.client !== client) return;
      this.dbg('resume-failed', {});
      this.resume.refused();
      this.teardown();
      if (this.hasSibling()) return this.takenBySibling();      // eine andere Sitzung hat den Desktop uebernommen: nicht zurueckholen
      setTimeout(() => { if (!this.disposed && !this.intentional) this.start(); }, 0);
    };
    const display = client.getDisplay();
    client.quality = this.quality; this.statusBar.attach(client);
    this.client = client; this.display = display; this.lastSent = { w, h }; this.gate = new SizeGate({ settleMs: KB_SETTLE_MS });
    this.lay.note('conn', { engine: 'stream' });
    if (display.getElement().parentNode !== this.el.display) this.el.display.appendChild(display.getElement());
    display.onresize = () => { this.fitDisplay(); const dw = display.getWidth(), dh = display.getHeight(); this.lay.note('remote', { w: dw, h: dh }); this.dbg('remote-size', { w: dw, h: dh }); };
    // Textfeld-Erkennung: Der Mauszeiger der VM wird zum "I-Balken" (schmal, hoch, Hotspot mittig)
    display.oncursor = (canvas, hx, hy) => {
      const c = cursorInfo(canvas, hx, hy);
      if (c.sig !== this.cursor.sig && cursorLogN++ < 40) this.dbg('cursor', { w: c.w, h: c.h, bw: c.bw, bh: c.bh, hx: c.hx, hy: c.hy, ibeam: c.ibeam });
      this.cursor = c;
    };

    client.onstatechange = (st) => {
      if (this.client !== client) return;
      if (st === 3) { // verbunden
        clearTimeout(this.connectTimer);
        this.connected = true; this.everConnected = true; this.connectedAt = Date.now(); this.frameSeen = false; this.fixedAsked = false; this.resume.connected();
        clearTimeout(this.loudTimer); if (this.stats.restored()) this.statusBar.setLink(this.stats, false);
        this.setState('connected', t('app.stateConnected'));
        this.releaseMods(true);                    // nach einem Abriss koennte das Ziel noch eine Taste halten (die Sitzung bleibt dort erhalten): alle loslassen
        if (driveMode && !this.driveNoted) { this.driveNoted = true; this.toast(driveMode === 'rw' ? t('app.driveSharedRw') : t('app.driveSharedRo'), 4000); }
        if (this.hasSibling()) this.toast(t('app.siblingNote'), 6000);
        this.startWindowBar(); this.fitDisplay(); this.pushSize(); this.applyPause();
        if (keepPicture) { this.frameSeen = true; this.el.overlay.hidden = true; this.el.spinner.hidden = true; } else this.waitForFrame(client);      // das alte Bild steht noch: kein Warten auf das erste
        if (cur() === this) focusKbForHardware();
        this.startAudio(client);
        setTimeout(() => { if (this.client === client && !client.drawn && !this.streamWorked) this.streamFailed(t('app.errNoPicture')); }, 10000);   // Groesse gemeldet, aber nie ein Bild: der Dekodierer geht nicht
        // Die Zaehler der Wiederholung gelten erst als zurueckgesetzt, wenn die Verbindung wirklich haelt (sonst endlos: verbunden, sofort getrennt, neu ...)
        setTimeout(() => { if (this.client === client && this.connected) { this.firstLogin = false; this.retry = 0; this.loginTries = 0; } }, 12000);
      } else if (st === 5) { // getrennt
        this.connected = false; this.releaseMods(); this.gestSurface.cancel();
        // Diagnose (?debug): wie lange die Leitung hielt, wie sie endete (Code, sauber geschlossen oder abgerissen) und was die Seite gerade tat; so sieht man, ob das Neuverbinden vom Netz oder von der Seite selbst kommt
        if (client.lastClose) this.dbg('ws-close', { code: client.lastClose.code, clean: client.lastClose.clean, reason: client.lastClose.reason, up: Math.round((client.lastClose.at - this.connectStarted) / 1000), hidden: document.hidden, online: navigator.onLine, resume: this.resume.usable() });
        if (!this.intentional && !this.fatal && this.everConnected) {
          const why = client.lastClose ? client.lastClose.reason : 'dropped';
          this.stats.lost(document.hidden && why !== 'silence' ? 'hidden' : why); this.statusBar.setLink(this.stats, true);
        }
        if (client.drawn) { this.streamWorked = true; this.resume.confirm(); }      // die Sitzung am Ziel gibt es wirklich: ein Token darf sie wieder aufnehmen
        if (!client.closing && !this.streamWorked && !this.intentional && !this.fatal) return this.streamFailed(t('app.errLostBeforePicture'));   // ohne Fehlermeldung getrennt
        if (this.intentional || this.fatal) return;
        if (!this.everConnected) return; // Fehler wird von onerror gemeldet
        if (this.hasSibling() && !this.resume.usable()) return this.takenBySibling();
        // sofort nach dem Anmelden getrennt = xrdp hat das Passwort abgelehnt: nicht wiederholen (aber nicht, wenn schon ein Bild da war und der Server die Sitzung erhaelt)
        if (!this.resume.usable() && this.firstLogin && Date.now() - this.connectedAt < 12000) return this.loginDialog(769);
        this.scheduleReconnect();
      }
    };
    client.onerror = (err) => {
      if (this.client !== client) return;
      if (err && err.code === 520 && this.everConnected && this.resume.usable()) return;   // Leitung weg (Netzwechsel): das Schliessen des Sockets plant den naechsten Versuch (scheduleReconnect)
      if (err && err.code === 800) { this.fatal = true; clearTimeout(this.retryTimer); clearTimeout(this.connectTimer); return this.certDialog(err); }   // Zertifikat des Ziels geaendert: der Benutzer entscheidet
      const code = err && err.code;
      if (isLoginError(code)) { this.connected = false; return this.loginDialog(code); }   // Anmeldung abgelehnt oder Anmeldedaten verlangt: neu fragen, die Sitzung bleibt
      const known = ERROR_TEXT[code] ? t(ERROR_TEXT[code]) : null;
      const msg = known || ((err && err.message) ? serverMsg(err.message) : t('app.errConnection'));
      this.connected = false;
      if (code === 777) {   // anderswo uebernommen: nicht von selbst zurueckholen (sonst streiten sich zwei Geraete), nur auf "Zurueckholen" (das Token nimmt sie, das andere Geraet hoert 777)
        forgetKept(sessionStorage, this.conn.id); this.fatal = true; clearTimeout(this.retryTimer); clearTimeout(this.connectTimer);
        this.takeBackId = this.keptHandle || null;          // das Token ist jetzt abgeloest; zurueck geht es ueber die Kennung mit Bestaetigung (steht im Verlauf)
        if (!this.takeBackId) this.resume.reset();           // ohne Kennung (Quick Connect): "Neu verbinden" baut neu auf, das abgeloeste Token braechte nur wieder 777
        this.setState('taken', t('app.stateTaken')); this.showOverlay(msg); if (this.takeBackId) this.el.reconnectBtn.textContent = t('app.takeBack'); return;
      }
      if (code === 778 || code === 779) {   // das Ziel hat die Sitzung beendet oder einer anderen Verbindung gegeben (778), oder die Person auf einem anderen Geraet (779): nicht von selbst neu verbinden, sonst Ping-Pong
        this.fatal = true; clearTimeout(this.retryTimer); clearTimeout(this.connectTimer);
        if (code === 778 && !this.resume.usable() && this.firstLogin && Date.now() - this.connectedAt < 12000) return this.loginDialog(769);     // xrdp: gleich nach dem Anmelden getrennt = Passwort abgelehnt (wie bisher)
        if (!this.everConnected) return this.streamFailed(t('app.errLostBeforePicture'));
        if (this.hasSibling()) return this.takenBySibling();
        this.setState('taken', t('app.stateTaken')); return this.showOverlay(msg);
      }
      if (code === 797) { this.fatal = true; clearTimeout(this.retryTimer); clearTimeout(this.connectTimer); return this.requestClose(msg); }   // Obergrenze der Sitzungen: Meldung des Servers, Sitzung zu
      if (!this.everConnected) this.requestClose(known || t('app.errCannotConnect', { msg }));
      else if (this.hasSibling()) this.takenBySibling();
      else if (this.firstLogin && Date.now() - this.connectedAt < 12000) this.loginDialog(769);
      else { this.setState('error', t('app.stateError')); this.showOverlay(msg); }
    };
    client.onclipboard = (data) => {
      this.clipText = data; this.dropPending('newer'); this.newest.next(); this.vmCopy = { kind: 'text', text: data, written: false, left: !document.hasFocus() };
      if (cur() === this) el.remoteClip.value = data;
      // Strg+C / Strg+X in der VM: Text gleich in die Zwischenablage dieses Browsers legen (braucht HTTPS oder localhost, den Fokus der Seite und je nach Browser eine
      // eben erfolgte Eingabe). Nur fuer die aktive Sitzung: eine im Hintergrund darf die Zwischenablage nicht ueberschreiben.
      if (cur() !== this) { this.clipDiag.vmText(data.length, 'background'); return; }
      this.storeVmText(data);
    };
    client.onclipnote = (n) => { if (this.client === client) { this.pasteGate.note(n); this.clipDiag.serverNote(n); if (cur() === this) renderClipDiag(); } };

    // Bilder und Dateien der VM meldet der Stream selbst
    client.onclipimage = (format, bytes) => this.onRemoteImage(format, bytes);
    client.onclipfiles = (batch, files) => this.onRemoteFiles(batch, files);
    client.onclipresult = (r) => { if (r.text) this.toast(r.text, 3600); };
    this.dl = null; client.onfilestate = (st) => { if (this.client === client) this.onFileState(st); };

    this.setupMouse(client, display);
    client.connect(resumeToken ? 'resume=' + encodeURIComponent(resumeToken) : 'ticket=' + encodeURIComponent(ticket));
    // kommt innerhalb von 20 s keine Verbindung zustande: nicht ewig "Verbinde ..." zeigen (beim Wiederaufnehmen schon nach 8 s ein neuer Versuch)
    clearTimeout(this.connectTimer);
    this.connectTimer = setTimeout(() => {
      if (this.client !== client || this.connected) return;
      if (resumeToken && this.resume.usable()) { try { client.disconnect(true); } catch { /* egal */ } this.client = null; this.scheduleReconnect(); return; }
      try { client.disconnect(); } catch { /* egal */ }
      this.streamFailed(t('app.errNoConnect'));
    }, resumeToken ? 8000 : 20000);
  }

  /* Nach dem Verbinden bleibt die Ladeanzeige stehen, bis die VM eine Bildgroesse gemeldet hat (hoechstens 4 s); danach prueft die Schleife, ob wirklich Inhalt da ist. */
  waitForFrame(client) {
    const started = Date.now();
    let probes = 0, sizedAt = 0, released = false;
    this.showBusy(t('app.loadingPicture'));
    const probe = document.createElement('canvas'); probe.width = probe.height = 8;
    const pc = probe.getContext('2d', { willReadFrequently: true });
    let seen = { w: 0, h: 0, max: 0 };
    const hasContent = () => {
      try {
        const cv = this.display.flatten();                       // alle Ebenen zusammengesetzt (die Standardebene allein kann leer sein)
        seen = { w: cv.width, h: cv.height, max: 0 };
        if (!cv.width || !cv.height) return false;
        pc.clearRect(0, 0, 8, 8); pc.drawImage(cv, 0, 0, 8, 8);
        const d = pc.getImageData(0, 0, 8, 8).data;
        for (let i = 0; i < d.length; i += 4) seen.max = Math.max(seen.max, d[i], d[i + 1], d[i + 2]);
        return seen.max > 10;
      } catch { return true; }                                // Pruefung nicht moeglich: nicht blockieren
    };
    // Die Ladeanzeige geht weg, sobald die VM eine Bildgroesse gemeldet hat (oder nach 4 s): Bedienung und Tastenleiste sollen
    // nicht auf ein "nicht schwarzes" Bild warten. Die Pruefung laeuft danach unsichtbar weiter, bis Inhalt da ist.
    const release = (why) => { if (released) return; released = true; this.dbg('overlay-weg', { ms: Date.now() - started, why }); this.el.overlay.hidden = true; this.el.spinner.hidden = true; };
    const tick = () => {
      if (this.client !== client || !this.connected) return;
      const age = Date.now() - started;
      const ok = hasContent();
      if (seen.w > 0 && !sizedAt) sizedAt = Date.now();
      if (probes++ % 4 === 0 && probes < 120) this.dbg('frameprobe', { ms: age, ...seen });
      if (sizedAt || age > 4000) release(sizedAt ? 'groesse' : 'zeit');
      if (ok) this.frameSeen = true;
      if (ok || age > 25000) { this.frameSeen = true; this.dbg('firstframe', { ms: age, ok, ...seen }); release('bild'); if (ok) this.tabletHint(); return; }
      setTimeout(tick, 250);
    };
    tick();
  }

  scheduleReconnect() {
    // Der Server haelt die Sitzung (JULOS_STREAM_KEEP_SECONDS): so lange wiederholen, wie sie wartet, ohne die drei Versuche zu verbrauchen.
    // Netzwechsel am Handy dauern oft laenger; nichts geht verloren, das Fenster und alles darin bleiben.
    this.resume.lost();
    if (this.resume.usable()) {
      const wait = this.resume.nextDelay();
      this.setState('reconnecting', t('app.busyResuming'));
      this.busyOrQuiet(t('app.busyResuming'), !!(this.display && this.display.drawnOnce));
      clearTimeout(this.retryTimer);
      this.retryTimer = setTimeout(() => { if (!this.intentional && !this.disposed) this.start(); }, wait);
      return;
    }
    if (this.retry >= 3) { this.setState('disconnected', t('app.stateDisconnected')); this.showOverlay(t('app.errLostOtherWindow')); return; }
    this.retry += 1;
    const wait = 1500 * this.retry;
    this.setState('reconnecting', t('app.stateLostRetry'));
    this.showBusy(t('app.busyLostRetry', { n: Math.round(wait / 1000) }));
    clearTimeout(this.retryTimer);
    this.retryTimer = setTimeout(() => { if (!this.intentional && !this.disposed && this.hasCredentials()) this.start(); }, wait);
  }

  /* =====================================================================
   *  Groesse: Remote-Aufloesung folgt dem Fenster (Tastatur, Drehen, Zoom)
   * ===================================================================== */
  /** Die Bildflaeche; ist die Sitzung gerade versteckt (Groesse 0), die zuletzt gemessene, damit eine Sitzung im Hintergrund nicht winzig verbindet. */
  stageSize() {
    const r = this.el.stage.getBoundingClientRect();
    if (r.width >= 50 && r.height >= 50) return { w: r.width, h: r.height };
    return this.lastStage || lastStageSize;
  }
  /** Feste Aufloesung der Verbindung (docs/SHELL-UMBAU.md, Punkt 4) oder null (folgt dem Fenster) */
  fixed() { return parseResolution((this.conn && this.conn.resolution) || ''); }
  computeRemote() {
    const f = this.fixed();
    if (f) return { w: f.w, h: f.h };              // genau diese Groesse, auch nach jeder Fensteraenderung: dann gibt es nie eine neue (SizeGate sieht keinen Unterschied)
    const r = effectiveStage(S.kbResize, kbOpen, this.stageSize(), this.stageBase.size());
    const dpr = window.devicePixelRatio || 1;
    const w = Math.max(400, Math.floor((r.w * dpr * this.k) / 4) * 4);
    const h = Math.max(300, Math.floor((r.h * dpr * this.k) / 2) * 2);
    return vmSize({ w, h }, this.strip());       // mit Taskleiste fragt die VM nach Fenster plus Leiste: ihr Panel bleibt, wie es ist, und liegt ausserhalb des Fensters
  }
  /** Die Taskleiste, die gerade im Dock steht: nur im Desktop-Layout, nicht im Vollbild oder immersiv (das Dock liegt ausserhalb oder ist weg) und nicht im eigenen Fenster; sonst null und die VM zeigt ihre Leiste im Bild. */
  taskbar() { return this.tb && !this.cutting() && this.stripPlace() ? this.tb : null; }      // immersiv (desktop.js): kein Dock, die VM zeigt ihre Leiste
  /** Wo ein Streifen ueberhaupt geht: Desktop-Layout, nicht im Vollbild, nicht immersiv, nicht im eigenen Fenster, ohne feste Aufloesung */
  stripPlace() { return document.documentElement.classList.contains('desktop') && !this.popped && !document.fullscreenElement && !this.el.stage.closest('.dk-imm') && !this.fixed(); }
  /** Punkt 18: die Leiste der VM, aus dem Bild geschnitten statt im Dock gezeigt (die Insel zeigt die Fenster). Nur solange der Dock die Fenster dieser Sitzung zeigt. */
  cutting() { return !!(this.panelCut && this.cutTb && this.stripPlace()); }
  /** Der Streifen, der vom Bild abgeht: die geschnittene Leiste oder die markierte (im Dock gezeigte), sonst null */
  strip() { return this.cutting() ? this.cutTb : this.taskbar(); }
  /** desktop.js: zeigt der Dock die Fenster dieser Sitzung? Dann wird geschnitten (sobald der Agent einen Arbeitsbereich meldet). */
  setPanelCut(on) {
    on = !!on;
    if (on === !!this.panelCut) return;
    const before = this.strip(); this.panelCut = on;
    if (JSON.stringify(before) !== JSON.stringify(this.strip())) this.applyStrip();
  }
  /** Arbeitsbereich vom Agenten (0.12.0, /v1/windows): daraus Seite und Tiefe der Leiste; aendert sich der Schnitt, bekommt die VM die neue Groesse */
  syncPanelCut(workarea) {
    const next = normalizeTb(panelFromWorkarea(workarea));
    const before = this.strip();
    if (next && this.cutTb && next.side === this.cutTb.side && Math.abs(next.p - this.cutTb.p) <= 1) return;      // ein Pixel Rundung ist kein neuer Schnitt
    if (!next && !this.cutTb) return;
    this.cutTb = next;
    if (JSON.stringify(before) !== JSON.stringify(this.strip())) this.applyStrip();
  }
  applyStrip() { this.fitDisplay(); this.pushSize(true); this.dispatchEvent(new CustomEvent('taskbarchange')); }
  /** Markierung setzen (null = aus), merken und der VM die neue Groesse schicken. */
  setTaskbar(tb) {
    this.tb = normalizeTb(tb);
    if (!this.conn.quick) store.set('tb.' + this.conn.id, this.tb);
    this.fitDisplay(); this.pushSize(true);
    this.dispatchEvent(new CustomEvent('taskbarchange'));
  }
  fitDisplay() {
    if (!this.display) return;
    const rw = this.display.getWidth();
    if (!rw) return;
    // Layoutgroesse, nicht getBoundingClientRect: das Oeffnen eines Fensters ist eine kurze Skalier-Animation, und eine Transformation meldet kein Groessenereignis.
    // Mit der skalierten Groesse bliebe das Bild zu klein (fiel erst bei fester Aufloesung auf, die nie neu einpasst).
    const r = { width: this.el.stage.offsetWidth, height: this.el.stage.offsetHeight };
    if (r.width < 50) return;                       // versteckt: nichts zu skalieren
    const vis = workRect({ w: rw, h: this.display.getHeight() }, this.strip());       // nur die Fensterflaeche des Bildes, ohne den Streifen im Dock
    // Das Bild der VM hat nach dem Abrunden auf Vielfache von 4 ein paar Pixel weniger als das Fenster; wuerde es darauf gestreckt, laege es um
    // Bruchteile eines Pixels daneben und waere ueberall weich. Wo es 1:1 auf den Schirm passt (Faktor 1 / devicePixelRatio), bleibt es genau dort.
    const dpr = window.devicePixelRatio || 1;
    // Feste Aufloesung: das ganze Bild mit Raendern einpassen (letterbox), sonst wie bisher auf die Breite
    const fixed = this.fixed(), pic = { w: vis.w, h: this.display.getHeight() };
    let scale = fixed ? letterbox({ w: r.width, h: r.height }, pic).scale : r.width / vis.w;
    if (Math.abs(scale * dpr - 1) < 0.02) scale = 1 / dpr;
    this.lb = fixed ? letterbox({ w: r.width, h: r.height }, pic, scale) : { x: 0, y: 0 };
    this.display.scale(scale);
    this.applyPan();
  }
  /** Modus 'pan': die Tastatur verkleinert nur die Flaeche, das Bild behaelt seine Groesse und wird verschoben (Stelle des letzten Tippens bleibt sichtbar). */
  panMax() {
    if (S.kbResize !== 'pan' || !kbOpen || !this.display) return 0;
    const r = this.el.stage.getBoundingClientRect();
    return Math.max(0, this.display.getHeight() * this.display.getScale() - r.height);
  }
  applyPan() {
    if (!this.display) return;
    const max = this.panMax();
    if (max <= 0) this.panY = 0;
    else {
      const s = this.display.getScale();
      this.panY = panOffset({ contentH: this.display.getHeight() * s, viewH: this.el.stage.getBoundingClientRect().height, focusY: this.focusY === null ? null : this.focusY * s, current: this.panY });
    }
    // Taskleiste oben oder links: der Streifen rutscht aus dem Bild (Verschiebung in Pixeln der VM mal Massstab)
    const o = displayOffset({ w: this.display.getWidth(), h: this.display.getHeight() }, this.strip()), sc = this.display.getScale();
    const dx = o.x * sc + this.lb.x, dy = o.y * sc - this.panY + this.lb.y;
    this.viewBase = { x: dx, y: dy };
    if (this.view.z > 1) this.view = clampView(this.view, this.viewBounds());
    const v = this.view, z = v.z > 1 ? ` scale(${v.z})` : '';
    this.el.display.style.transform = dx || dy || v.z > 1 ? `translate(${dx + v.x}px, ${dy + v.y}px)${z}` : '';
  }
  /** Bildflaeche, Bild (bei Zoom 1, in Pixeln des Schirms) und Grundverschiebung fuer die Zoom-Rechnung. */
  viewBounds() {
    const r = this.el.stage.getBoundingClientRect(), s = this.display ? this.display.getScale() : 1;
    return { stage: { w: r.width, h: r.height }, content: { w: this.display ? this.display.getWidth() * s : 0, h: this.display ? this.display.getHeight() * s : 0 }, base: this.viewBase };
  }
  /** Optischen Zoom zuruecknehmen (Tablet): das Bild steht wieder, wie die Aufloesung es vorgibt. */
  resetView() { if (this.view.z === 1 && !this.view.x && !this.view.y) return; this.view = { ...VIEW_ONE }; this.applyPan(); this.applyZoomState(); }
  // Wann die Groesse wirklich an die VM geht, entscheidet SizeGate (layoutlog.js): nur bei echtem Unterschied (8 x 16 Geraetepixel Toleranz),
  // nicht waehrend die Tastatur faehrt, hoechstens einmal pro Sekunde und mit Notbremse (4 Aenderungen in 20 s, dann 5 s Pause).
  // Jede Aenderung baut das Bild der VM neu auf; so landet das Handy auch dann nicht in einer Dauerschleife, wenn ein Geraet Groessen
  // in schneller Folge meldet (Adressleiste, Tastatur-Animation, Systemleisten). Eine versteckte Sitzung meldet gar keine Groesse.
  sendRemoteSize(w, h, why) {
    this.lastSent = { w, h };
    this.lay.note('send', { w, h });
    this.dbg('sendSize', { w, h, k: this.k, dpr: window.devicePixelRatio, why });
    this.client.sendSize(w, h);
  }
  pushSize(force = false) {
    if (!this.client || !this.connected || !this.visible) return;
    // Waehrend der VM ihr erstes Bild aufbaut, keine Groessenaenderungen schicken: jede startet beim Ziel das Anzeigen neu und verzoegert das erste Bild
    // (die Groesse steht schon im Verbindungsaufbau). Spaetestens nach 6 s geht es normal weiter.
    if (!this.frameSeen && Date.now() - this.connectedAt < 6000) { this.scheduleSize(); return; }
    const want = this.computeRemote();
    const now = Date.now();
    // Feste Aufloesung: eine wieder aufgenommene Sitzung (oder ein Ziel, das die Groesse beim Verbinden nicht nahm) hat noch die alte Groesse. Einmal je Verbindung
    // nachfragen, dann nie wieder (VNC kann es meist nicht: dann bleibt das Bild, wie es ist, und wird nur eingepasst).
    if (this.fixed() && !this.fixedAsked && this.display && this.display.getWidth() && (this.display.getWidth() !== want.w || this.display.getHeight() !== want.h)) {
      this.fixedAsked = true; this.gate.sent(now); this.sendRemoteSize(want.w, want.h, 'fixed');
      return;
    }
    const d = this.gate.decide(now, want, this.lastSent, { force, holdUntil: S.sizeHoldUntil || 0 });
    if (d.action === 'skip') return;
    if (d.action === 'wait') {
      if (d.why === 'storm') this.dbg('size-storm', { w: want.w, h: want.h, n: d.n });
      this.scheduleSize(d.delay);
      return;
    }
    this.gate.sent(now);
    this.sendRemoteSize(want.w, want.h, force ? 'force' : 'fit');
  }
  scheduleSize(delay = KB_SETTLE_MS) {
    if (this.client) this.gate.observe(Date.now(), this.computeRemote());      // die Entprellung laeuft ab der letzten Aenderung der gewuenschten Groesse
    clearTimeout(this.resizeTimer); this.resizeTimer = setTimeout(() => { this.pushSize(); this.fitDisplay(); }, delay); }
  onStageResize() {
    this.fitDisplay();
    const r = this.el.stage.getBoundingClientRect();
    if (r.width < 50 || r.height < 50) return;                                      // versteckt (display: none) oder noch nicht eingehaengt: keine neue Groesse
    this.lastStage = { w: r.width, h: r.height }; lastStageSize = this.lastStage;
    this.stageBase.note(r.width, r.height, { kbOpen, holding: (S.sizeHoldUntil || 0) > Date.now() });
    this.applyPan();
    if (Math.abs(r.width - this.stageW) < 1 && Math.abs(r.height - this.stageH) < 1) return;    // nur ein Rundungs- oder Startsignal: keine neue Groesse
    this.stageW = r.width; this.stageH = r.height;
    this.lay.note('stage', { w: Math.round(r.width), h: Math.round(r.height) });
    this.lay.layout('stage');
    this.scheduleSize();
  }

  zoomPercent() { return Math.round(100 / this.k); }
  showZoomPop() {                                   // Zoomstufe nur kurz einblenden
    this.el.zoomPop.textContent = t('app.percent', { n: this.zoomPercent() }); this.el.zoomPop.classList.add('show');
    clearTimeout(this.zoomTimer); this.zoomTimer = setTimeout(() => this.el.zoomPop.classList.remove('show'), 900);
  }
  setK(k, announce = true) {
    if (this.fixed()) { this.toast(t('app.fixedRes', { res: this.conn.resolution.replace('x', '×') }), 3000); return; }       // die Anzeigegroesse ist die feste Aufloesung
    this.k = clamp(k, 0.35, 1.8); if (!this.conn.quick) store.set('k.' + this.conn.id, this.k);          // je Verbindung gemerkt
    if (announce) this.showZoomPop();
    this.applyZoomState();
    this.scheduleSize();
  }

  /* =====================================================================
   *  Fensterleiste und Programm-Modus (braucht den Agenten auf dem Zielrechner)
   * ===================================================================== */
  async startWindowBar(tries = 0) {
    this.stopWindowBar();
    const gen = this.gen, W = this.W;
    W.available = false;
    // Der Agent gehoert zur Maschine, neben der der Server laeuft: nur fuer Desktop-Verbindungen anbieten
    if (this.conn.kind === 'desktop' && !this.conn.quick) { try { const h = await (await fetch('/api/agent/health?c=' + encodeURIComponent(this.conn.id))).json(); W.available = !!h.available; } catch { W.available = false; } }
    if (gen !== this.gen || this.disposed) return;
    this.dbg('agent', { available: W.available });
    if (this.conn.kind === 'desktop' && !this.conn.quick) store.set('winbar.' + this.conn.id, W.available);
    this.renderWindows();
    // Ein frisch angemeldeter Fern-Desktop startet seinen Agenten erst nach dem ersten Bild: die eine Frage beim Verbinden kam dann zu frueh. Eine Minute lang alle 5 s noch einmal.
    if (!W.available && this.conn.kind === 'desktop' && !this.conn.quick && tries < 12) W.probeTimer = setTimeout(() => { if (gen === this.gen && !this.disposed && this.connected) this.startWindowBar(tries + 1); }, 5000);
    if (!W.available) return;
    this.pollWindows(); W.timer = setInterval(() => this.pollWindows(), 2000);
    // Handy: die Leiste gruppiert nach Programm wie der Dock (remote-apps.js); dafuer die Programmliste und die angehefteten
    if (phoneStrip()) Promise.all([loadDockPins(), this.loadApps()]).then(() => { if (gen === this.gen && !this.disposed) { this.winSig = ''; this.renderWindows(); } });
  }
  stopWindowBar() { const W = this.W; clearInterval(W.timer); W.timer = null; clearTimeout(W.probeTimer); W.probeTimer = null; W.list = []; W.lastCls = null; W.candCls = null; this.winSig = ''; }
  async pollWindows() {
    const W = this.W;
    // im Hintergrund wird nicht abgefragt; zeigt der Dock die Programme dieser Sitzung (dockWatch, docs/DOCK.md), fragt sie auch mit verstecktem Fenster
    if (!this.connected || !W.available || document.hidden || !(this.visible || this.dockWatch)) return;
    const gen = this.gen;
    try {
      const d = await agent(this.conn.id, '/windows');
      if (gen !== this.gen) return;
      W.list = (d.windows || []).filter((w) => w && Number.isSafeInteger(w.id) && w.id >= 0); W.mode = d.mode || 'desktop';
      this.syncPanelCut(d.workarea);
      this.renderWindows(); this.applyProfile();
      this.dispatchEvent(new CustomEvent('windowschange'));        // der Dock (desktop.js) zeichnet mit, ohne eigenen Zeitgeber
    } catch { /* naechster Versuch */ }
  }
  // Ein Programm wird erst nach zwei Abfragen (4 s) in Folge als aktiv gewertet und der Wechsel der Anzeigegroesse haelt mindestens 8 s Abstand.
  // Springt der Fokus der VM sonst zwischen zwei Programmen hin und her (Meldungsfenster, Menues, Tooltips), bekaeme die VM jedes Mal eine
  // neue Aufloesung: der Bildschirm "zappelt".
  applyProfile() {
    const W = this.W;
    if (W.mode !== 'apps') { W.lastCls = null; W.candCls = null; return; }
    const act = W.list.find((w) => w.active); const cls = act ? act.class : null;
    if (!cls || cls === W.lastCls) { W.candCls = null; return; }
    if (W.candCls !== cls) { W.candCls = cls; W.candN = 1; } else W.candN += 1;
    if (W.candN < PROFILE.stablePolls || Date.now() - (W.profileAt || 0) < PROFILE.minGap) return;
    W.candCls = null; W.profileAt = Date.now();
    W.lastCls = cls;
    const k = profiles[cls] ?? defaultProfile(cls);
    if (k && Math.abs(k - this.k) > 0.02) { this.setK(k, false); this.toast(t('app.profileApplied', { name: act.app || cls }), 1800); }
  }
  rememberProfile() {                               // Zoom von Hand: fuer das aktive Programm merken (nur im Programm-Modus)
    if (this.W.mode !== 'apps' || !this.W.lastCls) return;
    profiles[this.W.lastCls] = this.k; store.set('profiles', profiles);
  }
  /* Die Leiste oben (Handy): Modus, je Programm ein Chip wie im Dock des Desktops (remote-apps.js: gruppiert, angeheftete vorn, docs/SHELL-UMBAU.md Punkt 9),
     Programm starten, Kontrollzentrum. Ein Tipp tut, was ein Klick im Dock tut (starten, nach vorn, minimieren, Liste); langes Druecken zeigt die Titel und Anheften. */
  renderWindows() {
    const W = this.W, row = this.el.rowWin, topbar = this.el.topbar;
    if (!W.available) { topbar.hidden = true; this.winSig = ''; return; }
    const pins = dockPins[this.conn.id] || [];
    // Die Leiste wird alle 2 s abgefragt. Nur neu aufbauen, wenn sich etwas geaendert hat: sonst springt sie waehrenddessen an den Anfang
    // (Scrollstand weg), Symbole flackern und ein gerade begonnener Fingertipp trifft ein schon ersetztes Element.
    const sig = W.mode + '|' + pins.join(',') + '|' + (W.apps ? W.apps.length : -1) + '|' + W.list.map((w) => [w.id, w.active ? 1 : 0, w.minimized ? 1 : 0, w.title, w.app, w.class, (w.icon || '').length].join(':')).join('|');
    if (!topbar.hidden && sig === this.winSig) return;
    this.winSig = sig;
    const keepScroll = row.scrollLeft;
    topbar.hidden = false; row.replaceChildren();
    const mode = document.createElement('div'); mode.className = 'chip mode'; mode.setAttribute('role', 'button');
    mode.innerHTML = ico(W.mode === 'apps' ? 'apps' : 'desktop') + `<span>${W.mode === 'apps' ? 'Apps' : 'Desktop'}</span>`;
    mode.addEventListener('click', () => this.toggleMode()); row.appendChild(mode);
    const groups = groupWindows(W.list, W.apps, pins, this.winPrev || []);
    this.winPrev = groups.map((g) => g.key);
    for (const g of groups) {
      const n = g.windows.length;
      const c = document.createElement('div'); c.setAttribute('role', 'button'); c.tabIndex = 0;
      c.className = 'chip' + (g.active ? ' active' : '') + (!g.running ? ' pin' : '') + (n && g.windows.every((w) => w.minimized) ? ' min' : '');
      c.setAttribute('aria-label', g.running ? tp('dock.raEntry', n, { name: g.name }) : t('dock.raEntryPinned', { name: g.name }));
      const src = iconSrc(g.icon);
      if (src) { const img = document.createElement('img'); img.alt = ''; img.src = src; c.appendChild(img); }
      const name = document.createElement('span'); name.textContent = String(g.name).slice(0, 40); c.appendChild(name);
      if (n > 1) { const cnt = document.createElement('b'); cnt.className = 'cnt'; cnt.textContent = String(n); c.appendChild(cnt); }
      if (g.pinned) c.insertAdjacentHTML('beforeend', `<i class="pinm">${ico('pin')}</i>`);
      let timer = null, longDone = false;
      c.addEventListener('pointerdown', () => { longDone = false; timer = setTimeout(() => { longDone = true; this.openWinSheet(g); }, 480); });
      const cancel = () => clearTimeout(timer);
      c.addEventListener('pointerup', cancel); c.addEventListener('pointercancel', cancel); c.addEventListener('pointerleave', cancel);
      c.addEventListener('contextmenu', (e) => { e.preventDefault(); if (!longDone) { cancel(); longDone = true; this.openWinSheet(g); } });
      c.addEventListener('click', () => { if (longDone) { longDone = false; return; } this.groupClick(g); });
      row.appendChild(c);
    }
    const add = document.createElement('div'); add.className = 'chip add'; add.setAttribute('role', 'button'); add.setAttribute('aria-label', t('app.appsTitle')); add.innerHTML = ico('add');
    add.addEventListener('click', () => openApps(this)); row.appendChild(add);
    if (phoneStrip()) {      // das Kontrollzentrum (mobile.js, Blatt von unten): Ton, Mikrofon, Schnellschalter
      const cc = document.createElement('div'); cc.className = 'chip add cc'; cc.setAttribute('role', 'button'); cc.setAttribute('aria-label', t('centre.title')); cc.title = t('centre.title'); cc.innerHTML = glyph('toggles');
      cc.addEventListener('click', () => Sessions.requestCentre()); row.appendChild(cc);
    }
    row.scrollLeft = keepScroll;
  }
  /** Ein Tipp auf einen Chip: wie ein Klick im Dock (remote-apps.js clickAction) */
  groupClick(g) {
    const w = g.windows[0];
    switch (clickAction(g)) {
      case 'launch': if (g.appId) this.launchApp({ id: g.appId, name: g.name }); break;
      case 'activate': this.activateWindow(w.id, this.W.mode === 'apps'); break;
      case 'minimize': this.windowAction(w.id, 'minimize'); break;
      default: this.openWinSheet(g);
    }
  }
  /** Angeheftet oder geloest (je Verbindung, Einstellung dock.pins): sofort in der Leiste, gespeichert beim Server */
  togglePinned(g) {
    const id = this.conn.id, old = dockPins[id] || [], list = togglePin(old, g.appId);
    if (list.length === old.length) { this.toast(t('dock.raPinsFull')); return; }       // schon 24
    const next = { ...dockPins }; if (list.length) next[id] = list; else delete next[id];
    if (!validPins(next)) { this.toast(t('dock.raPinsFull')); return; }
    const before = dockPins;
    saveDockPins(next).catch(() => { dockPins = before; this.winSig = ''; this.renderWindows(); this.toast(t('dock.raPinsFail')); });
    this.winSig = ''; this.renderWindows();
  }
  /* ---------- fuer den Dock (Linux-Programme, docs/DOCK.md): dieselben Agent-Aufrufe wie die Fensterleiste ---------- */
  /** Programmliste des Agenten (einmal je Sitzung; ein Fehler wird nicht gemerkt, der naechste Aufruf versucht es nach 30 s wieder) */
  async loadApps() {
    const W = this.W;
    if (W.apps) return W.apps;
    if (W.appsLoading) return W.appsLoading;
    if (Date.now() - (W.appsFailedAt || 0) < 30000) return null;
    W.appsLoading = agent(this.conn.id, '/apps').then((d) => (W.apps = Array.isArray(d.apps) ? d.apps : []), () => { W.appsFailedAt = Date.now(); return null; }).finally(() => { W.appsLoading = null; });
    return W.appsLoading;
  }
  async launchApp(a) {
    try { await agent(this.conn.id, '/apps/launch', 'POST', { id: a.id }); this.toast(t('app.starting', { name: a.name }), 2200); setTimeout(() => this.pollWindows(), 1500); } catch (e) { this.toast(t('app.errStart', { msg: e.message })); }
  }
  /** Fenster minimieren oder schliessen ('minimize' | 'close'), ohne Rueckfrage wie im Fenstermenue */
  async windowAction(id, act) {
    if (!Number.isSafeInteger(id) || !['minimize', 'close'].includes(act)) return;
    try { await agent(this.conn.id, `/windows/${id}/${act}`, 'POST', {}); setTimeout(() => this.pollWindows(), act === 'close' ? 500 : 300); } catch (e) { this.toast(e.message); }
  }
  /** Der Dock zeigt die Programme dieser Sitzung: dann fragt sie die Fenster auch ab, wenn ihr Fenster nicht sichtbar ist */
  setDockWatch(on) { this.dockWatch = !!on; if (on) this.pollWindows(); }

  async activateWindow(id, maximize) {
    try { await agent(this.conn.id, `/windows/${id}/activate`, 'POST', { maximize }); setTimeout(() => this.pollWindows(), 350); } catch (e) { this.toast(t('app.errWindow', { msg: e.message })); }
  }
  async toggleMode() {
    const W = this.W;
    try { const d = await agent(this.conn.id, '/mode', 'POST', { mode: W.mode === 'apps' ? 'desktop' : 'apps' }); W.mode = d.mode; W.lastCls = null; this.renderWindows(); this.toast(W.mode === 'apps' ? t('app.modeAppsToast') : t('app.modeDesktopToast'), 2200); setTimeout(() => this.pollWindows(), 500); }
    catch (e) { this.toast(t('app.errMode', { msg: e.message })); }
  }
  /** Langes Druecken auf einen Chip: die Fenster des Programms (Tipp holt nach vorn, x schliesst ohne Rueckfrage wie im Dock), Neues Fenster, Anheften, Zoom merken */
  openWinSheet(g) {
    const sh = this.el.winSheet; sh.replaceChildren();
    const cap = document.createElement('div'); cap.className = 'wcap'; cap.textContent = g.name; sh.appendChild(cap);
    const item = (ic, text, fn) => { const d = document.createElement('div'); d.className = 'mi'; d.setAttribute('role', 'menuitem'); d.innerHTML = `<span class="mic">${ico(ic)}</span><span class="mt"></span>`; d.querySelector('.mt').textContent = text; d.addEventListener('click', () => { this.closeWinSheet(); fn(); }); sh.appendChild(d); return d; };
    for (const w of g.windows) {
      const title = w.title || t('dock.raUntitled');
      const d = item('window', title, () => this.activateWindow(w.id, this.W.mode === 'apps'));
      if (w.active) d.classList.add('on');
      const x = document.createElement('button'); x.type = 'button'; x.className = 'mx'; x.innerHTML = ico('close'); x.setAttribute('aria-label', t('dock.raCloseWindow', { title }));
      x.addEventListener('click', (e) => { e.stopPropagation(); this.closeWinSheet(); this.windowAction(w.id, 'close'); });
      d.appendChild(x);
    }
    if (g.appId) item('add', t('dock.raNewWindow'), () => this.launchApp({ id: g.appId, name: g.name }));
    if (g.appId) item('pin', g.pinned ? t('dock.raUnpin') : t('dock.raPin'), () => this.togglePinned(g));
    const first = g.windows.length && this.W.list.find((x) => x.id === g.windows[0].id);
    if (first && first.class) item('palette', t('app.winRemember'), () => { profiles[first.class] = this.k; store.set('profiles', profiles); this.toast(t('app.rememberedFor', { pct: this.zoomPercent(), name: first.app || first.class })); });
    sh.hidden = false; this.el.scrim.hidden = false;
  }
  closeWinSheet() { this.el.winSheet.hidden = true; if (this.el.menu.hidden) this.el.scrim.hidden = true; }

  /* =====================================================================
   *  Tasten dieser Sitzung: Umschalter, Warteschlange, Leiste
   * ===================================================================== */
  kdown(s) { return this.client && this.client.sendKeyEvent(1, s); }
  kup(s) { return this.client && this.client.sendKeyEvent(0, s); }
  get mods() { return this.sticky.state; }
  /** Ein Tipp auf eine Haltetaste der Leiste: einmal = naechste Taste, zweimal schnell = eingerastet, spaeter noch einmal = aus (keys-sticky.js). */
  tapMod(name) { this.sticky.tap(name, performance.now()); }
  /** Weiterschalten ohne Zeitregel (Menue der Desktop-Oberflaeche: dort liegen die Tipps weit auseinander): aus, einmal, eingerastet, aus. */
  cycleMod(name) { const m = this.sticky.get(name); this.sticky.set(name, m === 'off' ? 'once' : m === 'once' ? 'lock' : 'off'); }
  consumeOnce() { this.sticky.consume(); }
  /** Alle Haltetasten loslassen (Sitzung verlassen, Seite im Hintergrund, Abriss); force: auch an das Ziel, wenn wir nur meinen, es sei nichts gedrueckt (nach dem Wiederverbinden). */
  releaseMods(force = false) { this.sticky.releaseAll(force && !!this.client); }
  // Alle Tasten laufen strikt nacheinander durch eine Warteschlange (sonst vertauscht sich die Reihenfolge,
  // zum Beispiel bei "Backspace x3, dann neues Wort" nach einer Autokorrektur). Jede Sitzung hat ihre eigene.
  enqueue(fn) { this.keyChain = this.keyChain.then(fn).catch(() => {}); return this.keyChain; }
  sendChord(syms, gap = 12) {
    return this.enqueue(async () => {
      for (const s of syms) { this.kdown(s); await sleep(gap); }
      for (const s of [...syms].reverse()) { this.kup(s); await sleep(gap); }
      this.consumeOnce();
    });
  }
  tapKey(sym) { return this.enqueue(async () => { this.kdown(sym); await sleep(8); this.kup(sym); this.consumeOnce(); }); }
  typeText(str) {
    return this.enqueue(async () => {
      for (const ch of str) {
        const sym = charKeysym(ch);
        this.kdown(sym); await sleep(6); this.kup(sym); await sleep(4);
        this.consumeOnce();
      }
    });
  }
  /**
   * "Als Text tippen" (Zwischenablage-Blatt, Textbausteine mit Abbruch): die Zeichen gehen als Tastendruecke hinaus, in Stuecken, damit abgebrochen werden kann. Hoechstens
   * KEY_LIMITS.typeChars Zeichen (der Rest wird nicht getippt, das meldet der Aufrufer vorher). Zeigt den Fortschritt in der Leiste der Uebertragungen mit "Abbrechen".
   * Gibt { typed, aborted } zurueck.
   */
  async typeTextSafely(text) {
    const { keys } = textOps(text);
    if (!keys.length || !this.client) return { typed: 0, aborted: false };
    const job = this.typing = { abort: false };
    let typed = 0;
    this.showXfer(t('clipp.typing', { done: 0, total: keys.length }), () => { job.abort = true; });
    this.xferAbort = new AbortController();
    try {
      for (const part of chunk(keys, 20)) {
        if (job.abort || !this.client) break;
        await this.enqueue(async () => {
          for (const k of part) { this.kdown(k.sym); await sleep(6); this.kup(k.sym); await sleep(4); this.consumeOnce(); }
        });
        typed += part.length;
        this.showXfer(t('clipp.typing', { done: typed, total: keys.length }), () => { job.abort = true; });
      }
    } finally { if (this.typing === job) this.typing = null; this.hideXfer(); }
    return { typed, aborted: job.abort };
  }
  stopTyping() { if (this.typing) this.typing.abort = true; }
  /** Ein Kuerzel (Folge von Kombinationen, keys-shortcuts.js) abspielen: jede Taste wird wieder losgelassen, auch wenn die Verbindung mittendrin abreisst. */
  playSequence(value) {
    const ops = sequenceOps(parseSequence(value));
    return this.enqueue(async () => {
      let done = 0;
      try {
        for (const o of ops) {
          if (!this.client) break;
          if (o.op === 'wait') await sleep(o.ms); else if (o.op === 'down') this.kdown(o.sym); else this.kup(o.sym);
          done++;
        }
      } finally { for (const sym of heldAfter(ops, done).reverse()) this.kup(sym); this.consumeOnce(); }
    });
  }
  // Text aus der VM in die Zwischenablage dieses Browsers; scheitert das, steht der Text im Dialog (die Meldung fuehrt dorthin) und die Diagnose nennt den Grund
  async storeVmText(data) {
    const diag = this.clipDiag, n = data.length, seq = this.newest.n, fallback = (why, detail) => {
      this.devPending = { kind: 'text', data, at: Date.now() };
      diag.vmText(n, why, detail);
      this.toast(t('app.textCopiedFromVm'), 3200, () => openClipDlg());
      if (cur() === this) renderClipDiag();
    };
    // ohne Fokus oder HTTPS wird nichts versucht oder der Rueckfall ueber ein verstecktes Textfeld genommen (clipperm.js); der Rest steht in der Diagnose
    // Geschrieben wird der Reihe nach und nur, wenn es noch die neueste Kopie aus der VM ist (Punkt 22)
    const r = await this.devWrites.add(seq, () => copyToDevice(data));
    if (r === false) return;
    if (r.ok) { if (this.devPending && this.devPending.kind === 'text') this.devPending = null; this.devKnown = textSig(data); if (this.vmCopy && this.vmCopy.kind === 'text') this.vmCopy.written = true; diag.vmText(n, 'stored'); this.toast(t('app.copied'), 1200); if (cur() === this) renderClipDiag(); }
    else fallback(r.reason === 'error' ? 'denied' : r.reason, r.detail || '');
  }
  dropPending(event) { this.devPending = pendingStep(this.devPending, event, Date.now()).pending; }
  // Wartenden Inhalt aus der VM noch einmal in die Zwischenablage dieses Geraets schreiben (Aufruf aus einer Eingabe der Person, siehe oben); Meldung und Dialog bleiben der Rueckfall
  async retryDevice() {
    const step = pendingStep(this.devPending, 'gesture', Date.now());
    this.devPending = step.pending;
    const item = step.write;
    if (!item || this.devBusy || cur() !== this) return;
    this.devBusy = true;
    try {
      // Hat der Mensch seit dem letzten bekannten Stand etwas anderes kopiert (anderswo, ausserhalb der Seite), gewinnt das: nichts ueberschreiben.
      // Das geht nur, wo der Browser das Lesen erlaubt hat; sonst gilt nur "Fokus weg verwirft" (dropPending('away')).
      if (await this.deviceMoved()) { if (this.devPending === item) this.devPending = null; this.dbg('pending-dropped', { why: 'device-moved' }); return; }
      let ok = false;
      if (item.kind === 'text') ok = (await copyToDevice(item.data)).ok;
      else { try { await copyImageToLocal(item.data); ok = true; } catch { /* bleibt wartend */ } }
      // inzwischen verworfen oder ersetzt: nichts mehr anfassen
      if (ok && this.devPending === item) {
        this.devPending = null;
        this.devKnown = item.kind === 'text' ? textSig(item.data) : (await imageSig(item.data)) || null;
        if (this.vmCopy && this.vmCopy.kind === item.kind) { this.vmCopy.written = true; if (item.kind === 'image') this.vmCopy.sig = this.devKnown; }
        this.toast(t(item.kind === 'text' ? 'app.copied' : 'app.imageCopiedFromVm'), 1600);
        if (item.kind === 'text') { this.clipDiag.vmText(item.data.length, 'stored'); if (cur() === this) renderClipDiag(); }
      }
    } finally { this.devBusy = false; }
  }
  /** Liegt jetzt etwas anderes in der Zwischenablage des Geraets als zuletzt bekannt (von uns geschrieben)? Nur mit erlaubtem Lesen und Fokus; sonst false. */
  async deviceMoved() {
    if (!this.devKnown || !document.hasFocus()) return false;
    try { const st = await queryState(); if (st.read !== 'granted') return false; } catch { return false; }
    return moved(this.devKnown, await deviceSig());
  }
  // Text in die Zwischenablage der VM legen; die Rueckgabe sagt, ob er hinausging, und jedes Scheitern wird gemeldet statt verschluckt
  sendClipboard(txt) {
    const r = this.client ? this.client.sendClipboardText(txt) : 'offline';
    this.clipDiag.sentText(txt.length, r);
    if (r === 'sent') this.vmCopy = null;       // jetzt hat die VM, was das Geraet hat
    const problem = ClipDiag.sendProblem(r);
    if (problem) this.toast(problem, 3600, () => openClipDlg());
    if (cur() === this) renderClipDiag();
    return r;
  }
  // Text in die Zwischenablage der VM legen und danach die Einfuege-Taste druecken (die Pause laesst die Zwischenablage-Meldung ankommen)
  pasteToRemote(txt, keys) {
    if (this.sendClipboard(txt) !== 'sent') return;
    // Die Taste erst, wenn die VM die neue Format-Liste angenommen hat (sonst fuegt sie den alten Text ein); der Server meldet es (Nachricht 15, Art 8),
    // sonst (VNC, alter Server, ausbleibende Meldung) gilt eine Frist. Abgelehnt: nichts senden, die Meldung kommt aus der Diagnose.
    const answer = this.pasteGate.wait();
    this.enqueue(async () => {
      if ((await answer) === 'refused') { this.toast(t('clipdiag.errListRefused'), 3600, () => openClipDlg()); return; }
      await this.pressKeys(keys);
    });
  }
  // wie sendChord, aber ohne neuen Eintrag in der Kette (er wuerde auf diesen warten). Die Umschalter gehen mit jeder Kombination neu hinaus und
  // zurueck: eine Strg-Taste, die der Mensch weiter haelt, bleibt in der VM nicht haengen und gilt beim naechsten Strg+V wieder.
  async pressKeys(keys) {
    for (const k of keys) { this.kdown(k); await sleep(8); }
    for (const k of [...keys].reverse()) { this.kup(k); await sleep(8); }
    this.consumeOnce();
  }
  // Strg+V, obwohl die VM schon hat, was eingefuegt werden soll (dort kopiert, oder Dateien, Bild, Formatierung): nur die Taste, nichts ueberschreiben
  pasteKeysOnly(keys) { return this.enqueue(() => this.pressKeys(keys)); }
  // Dateien oder ein Bild vom Geraet: in die Zwischenablage der VM, danach die Taste (wie beim Windows-Client)
  async pasteFilesToRemote(files, keys) {
    const ok = await this.sendToRemote(files);
    if (!ok || !keys) return ok;
    this.vmCopy = null;
    if (sendPastesItself(files, S.autoPaste)) return ok;       // ein einzelnes Bild fuegt sendImage selbst ein: die Taste nur einmal
    const answer = this.pasteGate.wait();       // der Server meldet die neue Liste der VM (sonst Frist), erst dann die Taste
    this.enqueue(async () => { await answer; await this.pressKeys(keys); });
    return ok;
  }
  refreshModButtons() {
    this.element.querySelectorAll('.sv-rowsTop .k[data-mod], .sv-rowsBottom .k[data-mod]').forEach((b) => {
      const m = this.mods[b.dataset.mod];
      b.classList.toggle('mod-once', m === 'once');
      b.classList.toggle('mod-lock', m === 'lock');
    });
  }
  async activateKey(def) {
    try {
      if (def.type === 'mod') {
        const name = MODNAME[String(def.value).toLowerCase()];
        if (!name) throw new Error(t('app.errUnknownMod'));
        this.tapMod(name);
      } else if (def.type === 'seq') {
        await this.playSequence(def.value || '');
      } else if (def.type === 'text') {
        await this.typeText(def.value || '');
      } else if (def.type === 'action') {
        const f = ACTIONS[String(def.value).toLowerCase()];
        if (!f) throw new Error(t('app.errUnknownAction'));
        f(this);
      } else {
        await this.sendChord(parseChord(def.value));
      }
    } catch (e) { this.toast(e.message); }
  }

  keyEl(def, r, i) {
    const b = document.createElement('div');
    b.setAttribute('role', 'button'); b.className = 'k' + (S.editing ? ' edit' : '');
    const isIcon = String(def.label).startsWith(':');
    let icon = isIcon ? def.label.slice(1) : '';
    if (def.type === 'action') {
      const act = String(def.value).toLowerCase();
      b.dataset.act = act;
      if (act === 'expand') icon = S.expanded ? 'expand_more' : 'expand_less';   // Pfeil zeigt, was der naechste Tipp tut
      if (this.actOn[act]) b.classList.add('on');
      if (act === 'sessions' && Sessions.count > 1) b.dataset.badge = String(Sessions.count);
    }
    if (isIcon && ICONS[icon]) {
      b.innerHTML = ico(icon); b.classList.add('ic');
      const name = def.type === 'action' ? ACT_NAME[String(def.value).toLowerCase()] : null;          // Symbole brauchen einen Namen (Vorlesen, Tooltip)
      if (name) { const text = t(name === 'expand' ? (S.expanded ? tk('app.actCollapse') : tk('app.actExpand')) : name); b.setAttribute('aria-label', text); b.title = text; }
    } else if (def.icon && ICONS[def.icon]) {        // eigene Taste mit Name und Symbol
      b.innerHTML = ico(def.icon) + '<span class="klab"></span>'; b.classList.add('ic', 'has-label'); b.querySelector('.klab').textContent = keyLabel(def.label);
    } else b.textContent = keyLabel(def.label);
    b.dataset.r = String(r); b.dataset.i = String(i);
    if (def.type === 'mod') b.dataset.mod = MODNAME[String(def.value).toLowerCase()] || '';
    b.addEventListener('click', () => {
      if (suppressClick) { suppressClick = false; return; }
      if (S.editing) openKeyEditor(r, i); else this.activateKey(def);
    });
    if (S.editing) enableDrag(b);
    return b;
  }
  addRow(row, r, label, bar) {
    const wrap = document.createElement('div');
    wrap.className = 'row ' + (bar ? 'bar' : 'grp') + (S.editing ? ' editing' : '');
    const rk = document.createElement('div'); rk.className = 'rk'; rk.dataset.r = String(r);
    if (label && !bar) { const t = document.createElement('div'); t.className = 'gt'; t.textContent = rowTitle(row); rk.appendChild(t); }
    // Im Terminal hat die Tastenzeile (terminal-input.js) Esc, Tab und Strg+C selbst: die Leiste der Fernsteuerung zeigt dort nur ihre Symbol-Tasten
    row.items.forEach((def, i) => { if (S.editing || (keyApplies(def, { kind: this.kind === 'vnc' ? 'desktop' : this.kind, connId: this.conn.id }) && !(bar && this.kind === 'terminal' && def.type !== 'action'))) rk.appendChild(this.keyEl(def, r, i)); });
    if (S.editing) {
      const add = document.createElement('div'); add.setAttribute('role', 'button'); add.className = 'k add'; add.innerHTML = ico('add') + `<span>${t('app.key')}</span>`;
      add.addEventListener('click', () => openKeyEditor(r, -1)); rk.appendChild(add);
      if (bar || r === rows.length - 1) {
        const done = document.createElement('div'); done.setAttribute('role', 'button'); done.className = 'k'; done.textContent = t('app.done');
        done.addEventListener('click', () => { S.editing = false; renderAllRows(); toast(t('app.keysSaved')); }); rk.appendChild(done);
      }
    }
    wrap.append(rk);
    return wrap;
  }
  /* Oben: Akkordeon aus drei schmalen Koepfen (nur Symbol und Pfeil) und darunter die Tasten der geoeffneten Gruppe. Beim Bearbeiten sind alle Gruppen offen. */
  renderRows() {
    const top = this.el.rowsTop, bottom = this.el.rowsBottom;
    top.replaceChildren(); bottom.replaceChildren();
    const groups = rows.map((row, r) => ({ row, r })).filter((g) => !g.row.fixed);
    if (S.group && !groups.some((g) => g.row.id === S.group)) S.group = groups[0].row.id;
    if (!S.editing) {
      const heads = document.createElement('div'); heads.className = 'acc'; heads.setAttribute('role', 'tablist');
      for (const { row } of groups) {
        const open = row.id === S.group;
        const h = document.createElement('div'); h.setAttribute('role', 'tab'); h.className = 'acch' + (open ? ' sel' : ''); h.setAttribute('aria-label', rowTitle(row)); h.setAttribute('aria-expanded', open ? 'true' : 'false');
        h.innerHTML = ico(row.icon || 'apps') + ico(open ? 'expand_less' : 'expand_more');
        h.addEventListener('click', () => { S.group = open ? '' : row.id; store.set('group', S.group); renderAllRows(); });
        heads.appendChild(h);
      }
      top.appendChild(heads);
    }
    for (const { row, r } of groups) if (S.editing || row.id === S.group) top.appendChild(this.addRow(row, r, S.editing, false));
    rows.forEach((row, r) => { if (row.fixed) bottom.appendChild(this.addRow(row, r, false, true)); });
    this.applyKeysOpen(); this.refreshModButtons();
  }
  /* Aufklappen: die Leiste bleibt, darueber erscheinen die weiteren Zeilen */
  applyKeysOpen() { this.el.rowsTop.hidden = !(S.expanded || S.editing); }
  setActOn(name, on) {
    this.actOn[name] = on;
    this.el.dock.querySelectorAll(`.k[data-act="${name}"]`).forEach((b) => b.classList.toggle('on', on));
  }

  /* =====================================================================
   *  Menue dieser Sitzung (kein Dialog, damit die Tastatur offen bleibt)
   * ===================================================================== */
  updateMenuLabels() {
    const set = (c, txt) => { const n = this.el.menu.querySelector(c); if (n) n.textContent = txt; };
    set('.mv-kb', S.kbMode === 'rich' ? t('app.kbWithImages') : S.kbMode === 'normal' ? t('app.kbWithSuggestions') : t('app.kbWithoutSuggestions'));
    set('.mv-kbresize', kbModeLabel(S.kbResize));
    set('.mv-touch', S.touch.mode === 'tablet' ? t('tab.menuMode') : S.touch.mode === 'direct' ? t('app.touchTap') : t('app.touchPad'));
    set('.mv-dsize', t('app.percent', { n: this.zoomPercent() }));
    set('.mv-autokb', S.autoKb ? t('app.on') : t('app.off'));
    set('.mv-autopaste', S.autoPaste ? t('app.on') : t('app.off'));
    set('.mv-count', String(Sessions.count));
    set('.mv-perf', S.perf ? t('app.on') : t('app.off'));
    set('.mv-quality', qualityOf(this.quality).label);
    this.updateAudioMenu();
  }
  openMenu() { applyKbMode(); this.updateMenuLabels(); this.el.menu.hidden = false; this.el.scrim.hidden = false; this.setActOn('menu', true); }
  closeMenu() { this.el.menu.hidden = true; if (this.el.winSheet.hidden) this.el.scrim.hidden = true; this.setActOn('menu', false); }
  toggleMenu() { if (this.el.menu.hidden) this.openMenu(); else this.closeMenu(); }
  onMenuClick(e) {
    const act = e.target.closest('[data-act]')?.dataset.act;
    if (!act) return;
    if (['sound', 'volume', 'mic', 'audioDiag'].includes(act)) { this.audioAction(act); return; }
    if (act === 'kbResize') {
      S.kbResize = nextKbMode(S.kbResize); store.set('kbResize', S.kbResize);
      for (const s of remotes()) { s.updateMenuLabels(); s.applyPan(); s.scheduleSize(); }
      toast(S.kbResize === 'pan' ? t('app.kbResizePan') : t('app.kbResizeFollow'), 2200);
      return;
    }
    if (act === 'perf') { setPerf(!S.perf); return; }
    if (act === 'quality') { this.setQualityMode(nextQuality(this.quality)); return; }
    if (act === 'touchSettings') { this.closeMenu(); openTouchSettings(); return; }
    if (act === 'dispSize') { const steps = [60, 80, 100, 130, 160], now = this.zoomPercent(); this.setK(100 / (steps.find((p) => p > now + 2) || steps[0]), false); this.rememberProfile(); this.updateMenuLabels(); return; }       // Anzeigegroesse: aendert die Aufloesung der VM (nicht der optische Zoom)
    if (act === 'clipPanel') { this.closeMenu(); this.clipPanel.openSheet(); return; }
    if (['kbMode', 'autoKb', 'touchMode', 'autoPaste'].includes(act)) {
      if (act === 'kbMode') S.kbMode = S.kbMode === 'rich' ? 'normal' : S.kbMode === 'normal' ? 'direct' : 'rich';
      if (act === 'autoKb') S.autoKb = !S.autoKb;
      if (act === 'autoPaste') S.autoPaste = !S.autoPaste;
      if (act === 'touchMode') { const next = { tablet: 'direct', direct: 'pad', pad: 'tablet' }[S.touch.mode] || 'tablet'; setTouch({ mode: next }); toast(next === 'tablet' ? t('tab.toastTablet') : next === 'direct' ? t('tab.toastMouse') : t('tab.toastPad'), 2600); }
      applyKbMode(); return;
    }
    this.closeMenu();
    if (act === 'reconnect') { this.retry = 0; if (this.hasCredentials()) this.start(); }
    else if (act === 'switcher') Sessions.requestSwitcher();
    else if (act === 'centre') Sessions.requestCentre();
    else if (act === 'home') Sessions.requestHome();
    else if (act === 'extra') Sessions.open(this.conn, { password: this.password, extra: true });
    else if (act === 'editKeys') { S.editing = true; renderAllRows(); toast(t('app.editKeysToast'), 3600); }
    else if (act === 'resetKeys') resetKeys();
    else if (act === 'password') openPwDialog();
    else if (act === 'theme') openThemeDialog();
    else if (act === 'install') installApp();
    else if (act === 'logout') this.requestClose();
  }

  /* =====================================================================
   *  Maus (Desktop-Browser) und Touch (Handy)
   * ===================================================================== */
  remoteXY(cx, cy) {
    const r = this.el.display.getBoundingClientRect();      // enthaelt Verschiebung und optischen Zoom schon
    return toVm(cx, cy, r, this.display ? this.display.getScale() : 1, this.view.z);
  }
  mouseSend(x, y, l = false, m = false, r = false, up = false, down = false) {
    if (this.client) this.client.sendMouseState(mouseState(x, y, l, m, r, up, down));
  }
  setupMouse(client, display) {
    // echte Maus (nur Desktop-Browser); Touch laeuft ueber die eigene Gestenlogik
    const mouse = new MouseInput(this.el.touch);
    this.mouse = mouse;
    const fwd = (state) => {
      if (this.client !== client) return;
      const s = display.getScale() || 1, o = displayOffset({ w: display.getWidth(), h: display.getHeight() }, this.strip()), lb = this.lb;
      // bei fester Aufloesung liegt das Bild mit Raendern in der Flaeche: Rand abziehen, und ein Punkt im Rand zaehlt als Bildrand
      const x = (state.x - lb.x) / s - o.x, y = (state.y - lb.y) / s - o.y;
      client.sendMouseState({ ...state, x: lb.x || lb.y ? clamp(x, 0, display.getWidth() - 1) : x, y: lb.x || lb.y ? clamp(y, 0, display.getHeight() - 1) : y });
    };
    mouse.onmousedown = mouse.onmouseup = mouse.onmousemove = fwd;
    mouse.onmouseout = () => {};
    display.showCursor(true);
  }
  async clickAt(x, y, button = 'left') {
    this.focusY = y; this.applyPan();                // hier wird gleich getippt: im Modus 'pan' soll diese Stelle sichtbar bleiben
    this.mouseSend(x, y);
    await sleep(10);
    this.mouseSend(x, y, button === 'left', false, button === 'right');
    await sleep(35);
    this.mouseSend(x, y, false, false, false);
    this.consumeOnce();
  }
  padPoint() {
    if (!this.pad && this.display) this.pad = padStep(null, 0, 0, 1, this.display.getWidth(), this.display.getHeight());
    return this.pad ? { ...this.pad } : { x: 0, y: 0 };
  }


  /* =====================================================================
   *  Bilder und Dateien in der Zwischenablage (Entwurf: docs/CLIPBOARD.md), je Sitzung
   *  Bild (BMP) und Dateien gehen ueber den Stream, die VM meldet Bilder und Dateien selbst.
   * ===================================================================== */
  showXfer(text, cancel) {
    this.el.xferText.textContent = text; this.el.xfer.hidden = false;
    if (cancel !== undefined) this.xferCancelExtra = cancel;
  }
  hideXfer() { this.el.xfer.hidden = true; this.xferAbort = null; this.xferCancelExtra = null; }

  /* Vom Browser an die VM. Ein einzelnes Bild wird wie ein kopiertes Bild behandelt (und mit Strg+V eingefuegt, wenn das eingeschaltet ist), alles
     andere sind Dateien. Gibt true zurueck, wenn etwas angekommen ist. */
  async sendToRemote(list) {
    if (!this.connected || !this.client) { this.toast(t('app.notConnected')); return false; }
    if (this.xferAbort) { this.toast(t('app.transferRunning'), 2400); return false; }
    // Entweder Dateien (File) oder Eintraege { path, file | dir } aus einem Ordner (clip.js)
    const items = (list || []).map((f) => (f && (f.file || f.dir) ? f : f && f.size !== undefined ? { path: f.webkitRelativePath || f.name, file: f } : null)).filter(Boolean);
    if (!items.length) return false;
    if (items.length === 1 && items[0].file && /^image\//.test(items[0].file.type) && !items[0].path.includes('/')) return this.sendImage(items[0].file);
    const plan = planSend(items, this.client.limits || LIMITS);
    if (!plan.ok) { if (plan.error) this.toast(plan.error, 3600); return false; }

    this.echo.sent(fileSig(plan.list.map((i) => ({ name: i.path, size: i.file ? i.file.size : 0, dir: !i.file }))), Date.now());
    const ctl = this.xferAbort = new AbortController();
    const many = plan.list.length > 1, folder = plan.list.some((i) => i.path.includes('/') || i.kind === 3);
    let before = 0;
    try {
      for (let i = 0; i < plan.list.length; i++) {
        const it = plan.list[i], size = it.file ? it.file.size : 0, label = many ? ` (${i + 1}/${plan.list.length})` : '';
        const progress = (done) => this.showXfer(t('app.sendingProgress', { path: it.path, label, progress: progressText(before + done, plan.total) }), null);
        this.showXfer(t('app.sending', { path: it.path, label }), null);
        const r = await this.client.sendTransfer(it.kind, it.file, it.path, i, plan.list.length, progress, ctl.signal);
        if (ctl.signal.aborted) return false;
        if (r.code !== 0) { this.toast(r.text || t('app.sendFailed'), 4200); this.dbg('file-error', { c: r.code }); return false; }
        before += size;
      }
    } catch (e) { if (!ctl.signal.aborted) this.toast(t('app.errSend', { msg: e.message }), 4200); return false; }
    finally { this.hideXfer(); }
    this.dbg('file-sent', { n: plan.list.length, kb: Math.round(plan.total / 1024), folder });
    this.toast(folder ? t('app.sentFolder') : many ? t('app.sentFiles') : t('app.sentFile'), 4200);
    return true;
  }

  async sendImage(file) {
    if (file.size > LIMITS.imageBytes) { this.toast(t('app.imageTooBig', { mb: LIMITS.imageBytes / 1048576 }), 3600); return false; }
    const ctl = this.xferAbort = new AbortController();
    try {
      this.showXfer(t('app.imageConverting'), null);
      this.echo.sent(await imageSig(file), Date.now());      // was wir senden, kann als Echo zurueckkommen (Punkt 22)
      const { blob } = await bmpFromImage(file);
      this.showXfer(t('app.imageSending'), null);
      const r = await this.client.sendTransfer(1, blob, '', 0, 1, (d, tot) => this.showXfer(t('app.imageSendingPct', { p: Math.round(100 * d / tot) }), null), ctl.signal);
      if (ctl.signal.aborted) return false;
      if (r.code !== 0) { this.toast(r.text || t('app.sendFailed'), 4200); return false; }
    } catch (e) { if (!ctl.signal.aborted) this.toast(t('app.errImage', { msg: e.message }), 4200); return false; }
    finally { this.hideXfer(); }
    this.dbg('image-sent', { kb: Math.round(file.size / 1024), auto: S.autoPaste });
    await this.pushImageViaAgent(file);
    if (S.autoPaste) { await sleep(250); await this.sendChord([KS.ctrl, charKeysym('v')]); this.toast(t('app.imagePasted')); }
    else this.toast(t('app.imageInClipboard'), 3500);
    return true;
  }

  /* Zusaetzlich ueber den Agenten (POST /api/upload): xrdp reicht Bilder nur als image/bmp weiter, Chromium, Electron und GTK fragen nach image/png (im Log des
     Kanaldienstes steht dann "unknown target image/png") und bekommen nichts. Der Helfer des Agenten setzt PNG und BMP; er kommt NACH dem RDP-Weg und
     bleibt damit der Besitzer der Zwischenablage. Ohne verbundenen Agenten antwortet der Server 502: dann bleibt es beim RDP-Weg. */
  async pushImageViaAgent(file) {
    if (!agentImageEligible(this.conn)) return;
    try {
      const png = await pngFromImage(file);
      if (!png) { this.dbg('image-agent', { skipped: 'too-big' }); return; }
      const r = await fetch('/api/upload?c=' + encodeURIComponent(this.conn.id), { method: 'POST', headers: { 'Content-Type': 'image/png', 'X-JulOS': '1' }, body: png });
      this.dbg('image-agent', { status: r.status, kb: Math.round(png.size / 1024) });
    } catch (e) { this.dbg('image-agent', { error: e.message }); }
  }

  /* Von der VM an den Browser: das Neueste dieser Sitzung steht im Dialog "Text senden" (renderRemoteItem) */
  async showRemoteImage(png, how, seq = this.newest.n) {
    this.remoteItem.image = png; this.remoteItem.files = null; if (cur() === this) renderRemoteItem();
    // Ohne Fokus oder ohne frische Eingabe verweigert der Browser das Schreiben: dann wartet das Bild im Dialog
    if (cur() === this && document.hasFocus()) {
      try {
        // der Reihe nach und nur, wenn es noch die neueste Kopie aus der VM ist (ein noch ladendes aelteres Bild darf ein neueres nicht ueberschreiben)
        const wrote = await this.devWrites.add(seq, async () => { await copyImageToLocal(png); return true; });
        if (wrote === false) { this.dbg('remote-image', { kb: Math.round(png.size / 1024), how, copied: false, dropped: 'older' }); return; }
        this.devKnown = (await imageSig(png)) || null; if (this.vmCopy && this.vmCopy.kind === 'image') { this.vmCopy.written = true; this.vmCopy.sig = this.devKnown; }
        this.toast(t('app.imageCopiedFromVm'), 2200); this.dbg('remote-image', { kb: Math.round(png.size / 1024), how, copied: true }); return;
      } catch { /* Dialog */ }
    }
    if (!this.newest.isLatest(seq)) return;
    this.devPending = { kind: 'image', data: png, at: Date.now() };   // beim naechsten Fokus oder bei der naechsten Eingabe noch einmal (retryDevice)
    this.dbg('remote-image', { kb: Math.round(png.size / 1024), how, copied: false });
    this.toast(t('app.imageFromVmTap'), 6000, () => { Sessions.activate(this.id); openClipDlg(); });
  }
  async onRemoteImage(format, bytes) {
    const seq = this.newest.next();            // jede Kopie aus der VM bekommt beim Eintreffen eine Nummer: die neueste gewinnt
    try {
      const png = await pngFromBytes(bytes, format);
      if (!this.newest.isLatest(seq)) { this.dbg('remote-image', { dropped: 'newer-arrived' }); return; }
      // Kommt ein Bild zurueck, das JulOS eben selbst an die VM gegeben hat (spaetes Echo, auch ueber den Agenten), ist es keine neue Kopie: Geraet und Dialog bleiben unberuehrt
      if (this.echo.isEcho(await imageSig(png), Date.now())) { this.dbg('remote-image', { dropped: 'echo' }); return; }
      if (!this.newest.isLatest(seq)) return;
      this.dropPending('newer'); this.vmCopy = { kind: 'image', left: !document.hasFocus() };
      await this.showRemoteImage(png, 'push', seq);
    } catch (e) { this.toast(t('app.errImageUnreadable', { msg: e.message }), 3600); }
  }
  onRemoteFiles(batch, list) {
    this.newest.next();
    // Dateien, die JulOS eben selbst an die VM gesendet hat, kommen als neue Kopie zurueck: nicht anzeigen
    if (list.length && this.echo.isEcho(fileSig(list), Date.now())) { this.dbg('remote-files', { dropped: 'echo' }); return; }
    this.dropPending('newer'); this.vmCopy = list.length ? { kind: 'files', left: !document.hasFocus() } : null;
    if (!list.length) { this.remoteItem.files = null; if (cur() === this) renderRemoteItem(); return; }
    this.remoteItem.files = { batch, list }; this.remoteItem.image = null; if (cur() === this) renderRemoteItem();
    const rows = topLevel(list), n = list.filter((f) => !f.dir).length;
    this.toast(t('app.tapToLoad', { what: rows.length === 1 && !rows[0].dir ? t('app.fileFromVm', { name: rows[0].name }) : rows.length === 1 ? t('app.folderFromVm', { name: rows[0].name }) : t('app.filesFromVm', { n }) }), 6000, () => { Sessions.activate(this.id); openClipDlg(); });
  }
  /* Download aus der VM: path ist eine Datei oder ein Ordner der Liste (leer: alles). Der Server schickt "bereit" mit einem Ticket, der Browser holt es selbst
     (Download-Verwaltung des Browsers, ZIP bei Ordnern); hier laeuft nur die Anzeige des Fortschritts, den der Server meldet. */
  downloadRemote(batch, path, label) {
    if (!this.client || !this.client.requestDownload) return;
    if (this.dl) { this.toast(t('app.downloadRunning'), 2400); return; }
    this.dl = { batch, label };
    this.showXfer(t('app.downloading', { label }), () => { if (this.client && this.client.cancelDownload) this.client.cancelDownload(batch); this.dl = null; });
    this.xferAbort = new AbortController();
    this.client.requestDownload(batch, path);
  }
  onFileState(st) {
    const dl = this.dl;
    if (!dl || st.batch !== dl.batch) return;
    if (st.state === 'ready') { startDownload(st.text, dl.label); this.showXfer(t('app.downloading', { label: dl.label })); }
    else if (st.state === 'running') this.showXfer(t('app.downloadingProgress', { label: dl.label, progress: progressText(st.done, st.total) }));
    else if (st.state === 'done') { this.dl = null; this.hideXfer(); this.toast(t('app.downloaded', { label: dl.label, size: fmtSize(st.done) }), 4200); }
    else { this.dl = null; this.hideXfer(); this.toast(st.text || t('app.downloadFailed'), 4200); }
  }
  /* Ablegen von Dateien auf das Bild dieser Sitzung */
  wireDrop() {
    const st = this.el.stage; let depth = 0;
    const hasFiles = (e) => e.dataTransfer && [...(e.dataTransfer.types || [])].includes('Files');
    st.addEventListener('dragenter', (e) => { if (!hasFiles(e)) return; e.preventDefault(); depth++; st.classList.add('dropping'); });
    st.addEventListener('dragover', (e) => { if (hasFiles(e)) { e.preventDefault(); e.dataTransfer.dropEffect = 'copy'; } });
    st.addEventListener('dragleave', () => { if (--depth <= 0) { depth = 0; st.classList.remove('dropping'); } });
    st.addEventListener('drop', async (e) => {
      if (!hasFiles(e)) return;
      e.preventDefault(); depth = 0; st.classList.remove('dropping');
      const { items, skipped } = await filesFromTransfer(e.dataTransfer);
      if (skipped.length) this.toast(t('app.unreadable', { list: skipped.slice(0, 2).join(', ') }), 3200);
      if (items.length) { try { await this.sendToRemote(items); } catch (err) { this.toast(t('app.errSend', { msg: err.message }), 4200); } }
    });
    this.el.xferCancel.addEventListener('click', () => { if (this.xferAbort) this.xferAbort.abort(); if (this.xferCancelExtra) this.xferCancelExtra(); this.hideXfer(); this.toast(t('app.cancelled')); });
  }

  /* ---------- Touch-Gesten (je Sitzung, auf deren Touch-Ebene) ----------
     touch-gestures.js entscheidet (reine Zustandsmaschine, mit Tests), touch-ui.js zeigt Ring und Markierung, hier wird ausgefuehrt. docs/TOUCH.md */
  wireTouch() {
    this.touchUi = new TouchUi(this.el.stage, () => S.touch.vibrate);
    this.gestChain = Promise.resolve();
    this.gestSurface = bindSurface(this.el.touch, this.gest, (acts) => { for (const a of acts) this.runGesture(a); });
    try { this.gest.setOptions({ reducedMotion: matchMedia('(prefers-reduced-motion: reduce)').matches }); } catch { /* egal */ }
    this.applyZoomState();
  }
  /** Neue Touch-Einstellungen (S.touch) in die Maschine und die Scrollschritte uebernehmen. */
  applyTouchConfig() { this.gest.setConfig(S.touch); this.wheel.step = scrollStep(S.touch.scrollSpeed); if (S.touch.mode !== 'tablet' || S.touch.pinch !== 'view') this.resetView(); }
  /** Ein Zwei-Finger-Doppeltipp setzt den Zoom nur zurueck, wenn gezoomt ist (sonst bleibt der Rechtsklick sofort). */
  applyZoomState() { this.gest.setOptions({ zoomed: this.view.z > 1 || Math.abs(this.k - pcDefaultK()) > 0.02, viewZoomed: this.view.z > 1 }); }
  /** Stelle einer Aktion in Pixeln der VM: direkt an der Stelle des Fingers, im Touchpad-Modus am Zeiger. */
  gestPoint(a) { return a.where === 'pointer' ? this.padPoint() : this.remoteXY(a.x, a.y); }
  runGesture(a) {
    this.touchUi.show(a);
    // Die Tastatur muss in der Geste aufgehen, in der getippt wurde: darum vor der Warteschlange (Zeiger steht schon, die Form kam beim Aufsetzen an)
    if (a.type === 'click' && a.how === 'tap') {
      if (tapLogN++ < 40) this.dbg('tap', { ibeam: this.cursor.ibeam, kb: kbOpen, auto: S.autoKb, cur: this.cursor.sig || '' });
      if (S.autoKb && this.cursor.ibeam && !kbOpen) { this.dbg('autokb', { when: 'tap' }); el.kb.blur(); el.kb.focus(); }
    }
    // optischer Zoom und Verschieben des Bildes sind reine Anzeige: sofort, nicht hinter einem Klick in der Warteschlange
    if (a.type === 'zoom' || a.type === 'zoomEnd' || a.type === 'pan') { this.viewGesture(a); return; }
    // alles andere der Reihe nach (ein Klick dauert 45 ms, ein Zug darf nicht davor losgehen)
    this.gestChain = this.gestChain.then(() => this.execGesture(a)).catch(() => {});
  }
  async execGesture(a) {
    if (!this.client) return;
    switch (a.type) {
      case 'hover': { const q = this.remoteXY(a.x, a.y); this.mouseSend(q.x, q.y); break; }          // Zeiger vorab hinbewegen: Cursorform (Textfeld?) aktualisiert sich
      case 'click': {
        const q = this.gestPoint(a);
        await this.clickAt(q.x, q.y, a.button);
        if (a.how === 'tap') this.watchForTextField();
        break;
      }
      case 'press': { const q = this.gestPoint(a); this.mouseSend(q.x, q.y); this.mouseSend(q.x, q.y, true); this.dragging = true; break; }
      case 'move': {
        if (a.where === 'pointer') {
          const d = this.display, w = d ? d.getWidth() : 0, h = d ? d.getHeight() : 0;
          this.padPoint();
          this.pad = padStep(this.pad, a.dx, a.dy, d ? d.getScale() : 1, w, h);
          this.mouseSend(this.pad.x, this.pad.y, !!this.dragging);
        } else { const q = this.remoteXY(a.x, a.y); this.mouseSend(q.x, q.y, true); }
        break;
      }
      case 'release': { const q = this.gestPoint(a); this.mouseSend(q.x, q.y, false); this.dragging = false; this.consumeOnce(); break; }
      case 'scroll': this.gestScroll(a); break;
      case 'pinch': {
        if (a.start || !this.pinch.k0) this.pinch.k0 = this.k;
        this.pinch.newK = clamp(this.pinch.k0 / a.ratio, 0.35, 1.8);
        this.toast(t('app.displayPct', { p: Math.round(100 / this.pinch.newK) }), 600);
        break;
      }
      case 'pinchEnd': {
        const { k0, newK } = this.pinch; this.pinch = { k0: 0 };
        if (k0 && newK && Math.abs(newK - k0) > 0.01) { this.setK(newK, false); this.showZoomPop(); this.rememberProfile(); }
        break;
      }
      case 'zoomReset':
        if (this.view.z > 1) this.resetView();
        else { this.setK(pcDefaultK(), false); this.showZoomPop(); this.rememberProfile(); }
        this.toast(t('touch.zoomReset'), 1200); break;
      case 'log':        // was die Geste war (keine Inhalte): im Server-Protokoll steht dann, was das Handy wirklich getan hat; hoechstens LOG_MAX je Sitzung
        if (this.gestLogN++ < LOG_MAX) this.dbg('gest', { kind: a.kind, fingers: a.fingers, ms: a.ms, px: a.px, steps: this.gestSteps, ...(a.was ? { was: a.was } : {}), z: this.view.z > 1 ? Math.round(this.view.z * 100) / 100 : 1 });
        this.gestSteps = 0; break;
    }
  }
  /** Einmaliger Hinweis auf den neuen Standard am Handy (grober Zeiger), sobald das erste Bild da ist. */
  tabletHint() {
    let coarse = false; try { coarse = matchMedia('(pointer: coarse)').matches; } catch { /* egal */ }
    if (!coarse || S.touch.mode !== 'tablet' || store.get('tabHint1', false)) return;
    store.set('tabHint1', true);
    this.toast(t('tab.hint'), 6000);
  }
  /** Tablet: Pinch zoomt das Bild im Browser (um die Mitte der Finger), zwei Finger verschieben das vergroesserte Bild. Fingerstellen kommen im Fenster, gerechnet wird in der Bildflaeche. */
  viewGesture(a) {
    const r = this.el.stage.getBoundingClientRect(), b = this.viewBounds();
    if (a.type === 'zoom') {
      if (a.start || !this.zoomFrom) this.zoomFrom = { view: { ...this.view } };
      this.view = zoomAbout(this.zoomFrom.view, a.ratio, { x: a.from.x - r.left, y: a.from.y - r.top }, { x: a.x - r.left, y: a.y - r.top }, b);
      this.toast(t('app.percent', { n: Math.round(this.view.z * 100) }), 600);
    } else if (a.type === 'zoomEnd') {
      this.zoomFrom = null;
      if (this.view.z < 1.05) this.view = { ...VIEW_ONE };
    } else this.view = panView(this.view, a.dx, a.dy, b);
    this.applyPan(); this.applyZoomState();
  }
  /** Zeigerform kommt erst nach der Mausbewegung an. Electron-Programme wie Claude liefern den I-Balken erst nach rund einer Sekunde, deshalb ein Zeitfenster statt einer Pruefung. */
  watchForTextField() {
    const t0 = Date.now();
    const poll = () => {
      if (!S.autoKb || !this.connected || kbOpen || Date.now() - t0 > 1600) return;
      if (this.cursor.ibeam) { this.dbg('autokb', { when: 'late', ms: Date.now() - t0 }); el.kb.focus(); return; }
      setTimeout(poll, 100);
    };
    setTimeout(poll, 120);
  }
  /** Zwei Finger schieben: bei offener Tastatur (Modus 'pan') erst das Bild verschieben, der Rest scrollt die VM; waagerecht und senkrecht als Rastschritte des Rads. */
  gestScroll(a) {
    let dy = a.dy;
    const max = this.panMax();
    if (max > 0 && a.fdy) {
      const p = panDrag(this.panY, max, a.fdy);
      this.panY = p.offset; dy = a.dy * (p.rest / a.fdy);
      this.el.display.style.transform = this.panY ? `translateY(${-this.panY}px)` : '';
    }
    // Tablet: eine Raste entspricht etwa dem gleichen Stueck Bild, egal wie gross es gezeigt wird (Massstab der Anzeige mal optischer Zoom)
    if (S.touch.mode === 'tablet' && this.display) this.wheel.step = scrollStep(S.touch.scrollSpeed, this.display.getScale() * this.view.z);
    const n = this.wheel.add(a.dx, dy);
    if (!n.v && !n.h) return;
    const q = this.remoteXY(a.x, a.y);
    // Jede Raste als eigene Nachricht: xrdp wertet je Nachricht genau eine Raste, gleich wie gross der Wert ist (gemessen, docs/TOUCH.md); mehrere in einem Wert gingen verloren
    const send = (wheel, hwheel) => this.client.sendMouseState(mouseState(q.x, q.y, false, false, false, false, false, false, false, wheel, hwheel));
    for (let i = 0; i < Math.min(Math.abs(n.v), 8); i++) send(n.v > 0 ? -120 : 120, 0);
    for (let i = 0; i < Math.min(Math.abs(n.h), 8); i++) send(0, n.h > 0 ? 120 : -120);
    this.gestSteps += Math.abs(n.v) + Math.abs(n.h);
  }
}

/** Fabrik fuer Desktops. Terminals sind eine eigene Sitzungsart (terminal-session.js, natives SSH-Terminal). */
Sessions.registerFactory('desktop', (conn, o) => new RemoteSession(conn, o));
Sessions.registerFactory('vnc', (conn, o) => new RemoteSession(conn, o));

/** Die Bildschirmtastatur der Seite (ein einziges Eingabefeld) fuer andere Sitzungsarten, zum Beispiel das Terminal. */
export const softKeyboard = {
  auto: () => S.autoKb,
  isOpen: () => kbOpen,
  open() { el.kb.blur(); el.kb.focus(); },
};

/* =====================================================================
 *  Tastatur (Android): ohne Autokorrektur, mit Sondertasten-Unterstuetzung.
 *  Das unsichtbare Eingabefeld gibt es nur einmal; was darin passiert, geht an die aktive Sitzung (Sessions.active).
 * ===================================================================== */
let lastNamedAt = 0;
const kbSync = new KbSync();       // Abgleich des Eingabefelds mit der VM (kb-input.js): ganze Woerter, Korrekturen und Diktat
let kbComposing = false;           // die Tastatur bearbeitet gerade einen Zwischenstand (Composition)
const kbVal = () => (el.kb.isContentEditable ? el.kb.textContent : el.kb.value);
const setKbVal = (v) => { if (el.kb.isContentEditable) el.kb.textContent = v; else el.kb.value = v; };

function applyKbMode() {
  // rich: Feld nimmt Bilder aus der Tastatur an (Sticker, GIFs, kopierte Bilder), Vorschlaege der Tastatur moeglich
  // normal: Textfeld mit Vorschlaegen. direct: Passwortfeld ohne Vorschlaege (keine Bilder).
  // In allen Modi haelt das Feld den Text, jede Aenderung (auch Autokorrektur) wird als Rueckschritte + neuer Text gesendet.
  if (kbFocused()) { el.kbInput.blur(); el.kbRich.blur(); }
  el.kb = S.kbMode === 'rich' ? el.kbRich : el.kbInput;
  if (S.kbMode !== 'rich') { const t = S.kbMode === 'direct' ? 'password' : 'text'; if (el.kbInput.type !== t) el.kbInput.type = t; }
  setKbVal(''); kbSync.clear();
  for (const s of remotes()) s.updateMenuLabels();
  store.set('autoPaste', S.autoPaste); store.set('autoKb', S.autoKb);
  store.set('kbMode2', S.kbMode); store.set('touchMode', S.touch.mode);
}
const NAMED = { Enter: KS.enter, Backspace: KS.backspace, Tab: KS.tab, Escape: KS.esc, ArrowLeft: KS.left, ArrowRight: KS.right,
  ArrowUp: KS.up, ArrowDown: KS.down, Delete: KS.delete, Home: KS.home, End: KS.end, PageUp: KS.pageup, PageDown: KS.pagedown, Insert: KS.insert };
for (let i = 1; i <= 12; i++) NAMED['F' + i] = KS['f' + i];   // F-Tasten gehen an die VM (F5/F11/F12 wirken dann nicht im Browser)

// Bilder und Dateien aus der Tastatur (Sticker, GIFs), per Einfuegen oder Ablegen: an die Zwischenablage der VM senden (sendToRemote)
async function handleKbFiles(files) {
  const list = [...files];
  if (!list.length) return false;
  dbg('kbfiles', { n: list.length, t: String(list[0].type).slice(0, 20), kb: Math.round(list[0].size / 1024) });
  try { await sendToRemote(list); } catch (e) { toast(t('app.errSend', { msg: e.message }), 4200); }
  return true;
}
function onKbPaste(e) {
  const dt = e.clipboardData, s = cur();
  const viaKey = !!s && s.client && Date.now() - pasteKeyAt < 800;       // Strg+V (oder Umschalt+Einfg), nicht das Menue
  const files = dt && dt.files ? [...dt.files] : [];
  const txt = (dt && dt.getData('text/plain')) || '';
  const kind = classifyPaste({ types: dt ? [...dt.types] : [], files, plain: txt });
  // Ein Bild aus der VM, das JulOS auf das Geraet geschrieben hat: liegt dort noch genau dieses Bild (gleiche Signatur), geht nur die Taste, sonst wird hochgeladen
  if (viaKey && kind === 'files' && s.vmCopy && s.vmCopy.kind === 'image' && s.vmCopy.written && !s.vmCopy.left && files.length === 1) {
    e.preventDefault();
    const keys = pasteKeys;
    imageSig(files[0]).then((sig) => {
      if (vmHolds(s.vmCopy, { kind, plain: txt, sig })) s.pasteKeysOnly(keys); else s.pasteFilesToRemote(files, keys);
    }, () => s.pasteFilesToRemote(files, keys));
    return;
  }
  if (viaKey && vmHolds(s.vmCopy, { kind, plain: txt })) { e.preventDefault(); s.pasteKeysOnly(pasteKeys); return; }
  if (kind === 'files') { e.preventDefault(); if (viaKey) s.pasteFilesToRemote(files, pasteKeys); else handleKbFiles(files); return; }
  if (!s) return;
  if (kind === 'none') { if (viaKey) { e.preventDefault(); toast(t('clipdiag.noText'), 2600); } return; }    // Strg+V ohne Text (zum Beispiel nur Formatierung): sagen, statt nichts zu tun
  e.preventDefault();
  if (viaKey) { s.pasteToRemote(txt, pasteKeys); return; }   // Strg+V: wie am echten Rechner einfuegen
  s.typeText(txt);                                         // Einfuegen ueber das Menue der Bildschirmtastatur: Text direkt eintippen
}
function onKbBeforeInput(e) {
  if (kbEvCount++ < 60) dbg('beforeinput', { it: e.inputType, comp: e.isComposing, len: (e.data || '').length, files: (e.dataTransfer && e.dataTransfer.files ? e.dataTransfer.files.length : 0), mode: S.kbMode });
  const files = e.dataTransfer && e.dataTransfer.files;
  if (files && files.length) { e.preventDefault(); handleKbFiles(files); return; }
  // Zeilenumbruch aus dem Diktat ("neue Zeile") oder von der Tastatur ohne Enter-Ereignis: als Enter senden, im Feld entsteht nichts (ein bearbeitbares Feld bekaeme sonst
  // einen Absatz, der in textContent nicht auftaucht und so verloren ginge)
  if ((e.inputType === 'insertParagraph' || e.inputType === 'insertLineBreak') && !e.isComposing) {
    const s = cur();
    if (s && s.connected && keyOwner()) { e.preventDefault(); syncDiff(); s.tapKey(KS.enter); lastNamedAt = Date.now(); }
  }
}
function syncDiff() {
  const s = cur();
  if (!s || !s.connected) return;
  if (!keyOwner()) { setKbVal(''); kbSync.clear(); return; }   // Desktop-Layout: ein anderes Fenster hat die Tasten, nichts an die VM senden
  const d = kbSync.feed(kbVal(), { composing: kbComposing });
  for (let n = 0; n < d.back; n++) s.tapKey(KS.backspace);
  if (d.add) s.typeText(d.add);
  if (d.reset) setKbVal('');        // zu lang geworden und die Tastatur bearbeitet nichts mehr: von vorn (mitten in einem Zwischenstand wuerde sie ihn sonst wieder einsetzen)
}
let kbEvCount = 0;
// Umschalter, die an der echten Tastatur gerade gehalten werden (ohne die, die schon ueber die Leiste gedrueckt sind)
function heldModifiers(e, mods) {
  const m = [];
  if (e.ctrlKey && mods.ctrl === 'off') m.push(KS.ctrl);
  if (e.altKey && mods.alt === 'off') m.push(KS.alt);
  if (e.shiftKey && mods.shift === 'off') m.push(KS.shift);
  if (e.metaKey && mods.super === 'off') m.push(KS.win);
  return m;
}
let pasteKeyAt = 0, pasteKeys = [];   // Einfuegen per Tastatur: Zeitpunkt und die danach an die VM zu sendende Kombination
function onKbKeydown(e) {
  if (kbEvCount++ < 60) dbg('keydown', { key: e.key.length === 1 ? 'char' : e.key, code: e.keyCode, comp: e.isComposing });
  const s = cur();
  if (!s || !s.connected || !keyOwner()) return;
  // AltGr (auf Windows als Strg+Alt gemeldet) erzeugt Zeichen wie @ und {: die kommen ueber das Eingabefeld, nicht als Kombination
  const altGr = e.getModifierState && e.getModifierState('AltGraph');
  const held = altGr ? [] : heldModifiers(e, s.mods);
  // Einfuegen (Strg+V, Strg+Umschalt+V, Umschalt+Einfg): die Tastenkombination nicht abfangen, der Browser meldet dann das paste-Ereignis
  // mit dem Text der lokalen Zwischenablage; onKbPaste legt ihn in die Zwischenablage der VM und sendet danach die Kombination
  if (!altGr && ((e.ctrlKey && !e.altKey && !e.metaKey && (e.key.toLowerCase() === 'v' || e.code === 'KeyV')) || (e.shiftKey && !e.ctrlKey && !e.altKey && e.key === 'Insert'))) {
    pasteKeyAt = Date.now(); pasteKeys = [...held, e.key === 'Insert' ? KS.insert : charKeysym('v')]; return;
  }
  if (e.key in NAMED) {
    // Backspace mit Text im Feld kommt ueber das input-Ereignis (Abgleich), nur bei leerem Feld oder mit Umschaltern direkt senden
    if (e.key === 'Backspace' && kbVal().length > 0 && !held.length) return;
    e.preventDefault(); lastNamedAt = Date.now();
    if (e.key === 'Enter' || e.key === 'Tab' || (e.key === 'Backspace' && held.length)) { setKbVal(''); kbSync.clear(); }
    // mit gehaltenem Shift/Strg/Alt als Kombination, sonst geht Umschalt+Pfeil (Markieren), Strg+Pfeil (Wortsprung) usw. verloren
    if (held.length) s.sendChord([...held, NAMED[e.key]], 3); else s.tapKey(NAMED[e.key]);
    return;
  }
  // Hardware-Tastatur mit Strg/Alt: als Kombination weitergeben (Umschalt bleibt erhalten, Strg+Umschalt+C)
  if ((e.ctrlKey || e.altKey || e.metaKey) && !altGr && e.key.length === 1) {
    e.preventDefault();
    s.sendChord([...held, charKeysym(e.key.toLowerCase())], 3);
  }
}
function wireKb(node) {
  node.addEventListener('keydown', onKbKeydown);
  node.addEventListener('beforeinput', onKbBeforeInput);
  node.addEventListener('paste', onKbPaste);
  node.addEventListener('drop', (e) => { if (e.dataTransfer && e.dataTransfer.files && e.dataTransfer.files.length) { e.preventDefault(); handleKbFiles(e.dataTransfer.files); } });
  node.addEventListener('compositionstart', () => { kbComposing = true; });
  node.addEventListener('compositionend', () => { kbComposing = false; syncDiff(); });
  node.addEventListener('input', (e) => { if (e.isComposing) kbComposing = true; syncDiff(); });
  node.addEventListener('blur', () => { if (!HW_KB) holdSize(); setActOnAll('keyboard', kbOpen); if (node === el.kb) { setKbVal(''); kbSync.clear(); } dbg('kbblur', {}); keyFocusHook(); });
  node.addEventListener('focus', () => { if (!HW_KB) holdSize(); setActOnAll('keyboard', true); dbg('kbfocus', { mode: S.kbMode }); keyFocusHook(); });
}
wireKb(el.kbInput); wireKb(el.kbRich);

// Desktop-Browser (Maus, echte Tastatur): Tasten gehen ohne Umweg ueber den Tastatur-Knopf an die Fernsteuerung.
// Das versteckte Eingabefeld bekommt den Fokus beim Verbinden, bei jedem Klick ins Bild und bei der ersten Taste, die sonst ins Leere ginge.
// Es gehoert immer der aktiven Sitzung: am Desktop ist das das Fenster, das den Fokus hat.
const HW_KB = matchMedia('(pointer: fine) and (hover: hover)').matches || location.search.includes('hwkb');   // ?hwkb: nur zum Testen
// Wer bekommt die Tasten? Auf dem Handy immer die Fernsteuerung. Im Desktop-Layout nur, solange ein Fernfenster das aktive Fenster ist:
// desktop.js meldet das ueber remoteApi.setKeyOwner (Menue oder Launcher offen, anderes Fenster vorn: nein; mit der Taste als Argument: die Tasten zum Fensterwechsel gehoeren dem Fenstermanager).
let keyOwner = () => true, keyFocusHook = () => {};
function focusKbForHardware() {
  const s = cur();
  if (!HW_KB || !s || !s.connected || !s.visible || !keyOwner() || kbFocused()) return;
  if (document.querySelector('dialog[open]') || !s.el.menu.hidden) return;
  try { el.kb.focus({ preventScroll: true }); } catch { el.kb.focus(); }
}
/** Ein echtes Texteingabefeld (Eingabe, Auswahl, Textbereich, bearbeitbarer Inhalt)? Knoepfe und Haken zaehlen nicht. */
function isTextField(a) {
  if (!a || a === document.body || a === document.documentElement) return false;
  if (a.isContentEditable) return true;
  if (a.tagName === 'TEXTAREA' || a.tagName === 'SELECT') return true;
  if (a.tagName === 'INPUT') return !['button', 'checkbox', 'radio', 'range', 'color', 'file', 'submit', 'reset', 'image'].includes((a.type || '').toLowerCase());
  return false;
}
if (HW_KB) {
  window.addEventListener('keydown', (e) => {
    const s = cur();
    if (!s || !s.connected || !keyOwner(e)) return;
    if (e.key === 'Shift' || e.key === 'Control' || e.key === 'Alt' || e.key === 'Meta' || e.key === 'AltGraph') return;
    if (document.querySelector('dialog[open]')) return;
    const a = document.activeElement;
    if (a === el.kbInput || a === el.kbRich) return;       // das Tastaturfeld verarbeitet die Taste selbst
    if (isTextField(a)) return;                            // ein anderes Feld hat den Fokus: in Ruhe lassen
    // Fokus steht auf einem Knopf oder auf nichts: das Tastaturfeld nehmen und diese Taste gleich selbst verarbeiten (sonst ginge sie verloren).
    // Zeichen kommen danach als input-Ereignis im Tastaturfeld an, benannte Tasten und Kombinationen laufen ueber onKbKeydown.
    focusKbForHardware();
    if (kbFocused()) onKbKeydown(e);
  }, true);
}
// Falls die Tastatur ein Bild als <img> in das Feld legt: Bild holen, hochladen, Element entfernen
new MutationObserver((list) => {
  for (const m of list) for (const n of m.addedNodes) {
    const imgs = n.nodeType === 1 ? (n.tagName === 'IMG' ? [n] : [...n.querySelectorAll('img')]) : [];
    for (const im of imgs) {
      const src = im.currentSrc || im.src; im.remove();
      if (src) fetch(src).then((r) => r.blob()).then((b) => handleKbFiles([new File([b], 'tastatur-bild', { type: b.type || 'image/png' })])).catch(() => {});
    }
    if (n.nodeType === 1 && el.kbRich.children.length) el.kbRich.textContent = kbSync.prev;
  }
}).observe(el.kbRich, { childList: true, subtree: true });

/* =====================================================================
 *  Dialoge: Text senden / Zwischenablage (gelten fuer die aktive Sitzung)
 * ===================================================================== */
document.querySelectorAll('dialog [data-act="close"]').forEach((b) => b.addEventListener('click', () => b.closest('dialog').close()));

el.typeBtn.addEventListener('click', async () => { const txt = el.sendText.value; el.clipDlg.close(); const s = cur(); if (txt && s) { await sleep(150); await s.typeText(txt); toast(t('app.typed')); } });
el.pasteBtn.addEventListener('click', () => {
  const s = cur();
  if (!s || !s.client || !el.sendText.value) return;
  if (s.pasteText) { s.pasteText(el.sendText.value); toast(t('app.pasted'), 1400); return; }        // Terminal: als Einfuegen in die Shell
  if (s.sendClipboard(el.sendText.value) === 'sent') toast(t('app.putInVmClipboard'), 2200);
});
el.copyBtn.addEventListener('click', async () => {
  const txt = el.remoteClip.value;
  if ((await copyToDevice(txt)).ok) { toast(t('app.copied')); return; }
  el.remoteClip.focus(); el.remoteClip.select();                         // letzter Rueckfall: Text markiert, der Anwender kopiert von Hand
  toast(t('app.selectAndCopy'), 3200);
});
/* Text aus der Zwischenablage des Geraets holen (nur aus dieser Geste): der Browser fragt ggf. nach (Hinweis vorher), bei Nein oder ohne HTTPS bleibt Strg+V im Feld */
async function readDeviceClipboard(toVm) {
  const s = cur();
  const r = await readDeviceText({ onHint: (key) => toast(t(key), 5000) });
  if (s) s.clipDiag.perm = r.state || null;
  if (!r.text) {
    if (r.problem) toast(t(r.problem), 6500);
    if (r.fallback && !toVm) { el.sendText.focus(); }
    renderClipDiag();
    return false;
  }
  if (toVm) { if (s && s.client) s.pasteToRemote(r.text, [KS.ctrl, charKeysym('v')]); }
  else { el.sendText.value = r.text; toast(t('clipperm.pasted'), 1400); }
  renderClipDiag();
  return true;
}
$('#pasteDevBtn').addEventListener('click', () => readDeviceClipboard(false));

/* ----- Datei senden und Bilder/Dateien aus der VM: der Dialog gehoert der aktiven Sitzung ----- */
const fileInput = $('#fileInput');
const sendToRemote = (list) => { const s = cur(); if (!s) { toast(t('app.notConnected')); return Promise.resolve(false); } return s.sendToRemote(list); };
function pickFile() { fileInput.value = ''; fileInput.click(); }
fileInput.addEventListener('change', async () => {
  const files = [...(fileInput.files || [])];
  if (files.length) try { await sendToRemote(files); } catch (e) { toast(t('app.errSend', { msg: e.message }), 4200); }
});
$('#sendFileBtn').addEventListener('click', () => { el.clipDlg.close(); pickFile(); });
// Ordner senden: der Auswahldialog des Browsers (webkitdirectory) liefert alle Dateien mit ihrem Pfad (leere Ordner nennt er nicht)
const folderInput = $('#folderInput');
function pickFolder() { folderInput.value = ''; folderInput.click(); }
folderInput.addEventListener('change', async () => {
  const items = itemsFromFiles(folderInput.files || []);
  if (items.length) try { await sendToRemote(items); } catch (e) { toast(t('app.errSend', { msg: e.message }), 4200); }
});
$('#sendFolderBtn').addEventListener('click', () => { el.clipDlg.close(); pickFolder(); });

const itemBox = $('#remoteItem'), itemImg = $('#remoteImg'), itemFiles = $('#remoteFiles'), itemImgRow = $('#remoteImgRow'), itemAllRow = $('#remoteAllRow');
$('#filesAllBtn').addEventListener('click', () => { const s = cur(); if (s && s.remoteItem.files) s.downloadRemote(s.remoteItem.files.batch, '', t('app.zipName')); });
function renderRemoteItem() {
  const s = cur(), item = s ? s.remoteItem : { image: null, files: null };
  itemBox.hidden = !(item.image || item.files);
  itemImg.hidden = itemImgRow.hidden = !item.image;
  if (item.image) { if (item.imageUrl) URL.revokeObjectURL(item.imageUrl); item.imageUrl = URL.createObjectURL(item.image); itemImg.src = item.imageUrl; }
  itemFiles.hidden = !item.files; itemFiles.textContent = ''; itemAllRow.hidden = true;
  if (item.files) {
    const rows = topLevel(item.files.list);
    for (const row of rows) {
      const li = document.createElement('li'), nm = document.createElement('span'), sz = document.createElement('span'), b = document.createElement('button');
      nm.className = 'nm'; nm.textContent = row.dir ? row.name + '/' : row.name;
      sz.className = 'sz'; sz.textContent = row.dir ? `${tp('app.fileCount', row.count)}${row.size >= 0 ? ', ' + fmtSize(row.size) : ''}` : fmtSize(row.size);
      b.type = 'button'; b.textContent = row.dir ? t('app.asZip') : t('app.download'); b.className = 'ghost';
      b.addEventListener('click', () => s.downloadRemote(item.files.batch, row.path, row.dir ? row.name + '.zip' : row.name));
      li.append(nm, sz, b); itemFiles.append(li);
    }
    itemAllRow.hidden = rows.length < 2;
  }
}
async function copyImageToLocal(blob) {
  if (!(navigator.clipboard && navigator.clipboard.write && window.ClipboardItem)) throw new Error(t('app.copyNotPossible'));
  await navigator.clipboard.write([new ClipboardItem({ 'image/png': blob })]);
}
$('#imgCopyBtn').addEventListener('click', async () => {
  const s = cur(); if (!s || !s.remoteItem.image) return;
  try { await copyImageToLocal(s.remoteItem.image); toast(t('app.imageCopied')); } catch (e) { toast(e.message || t('app.copyNotAllowed'), 3600); }
});
$('#imgSaveBtn').addEventListener('click', () => { const s = cur(); if (s && s.remoteItem.image) saveBlob(s.remoteItem.image, t('app.imageFileBase') + '-' + new Date().toISOString().slice(0, 19).replace(/[:T]/g, '') + '.png'); });

/* =====================================================================
 *  Material-You-Design: Palette aus einer Grundfarbe
 * ===================================================================== */
const SWATCHES = [['#4f86f7', tk('app.swBlue')], ['#00a67e', tk('app.swGreen')], ['#e5484d', tk('app.swRed')], ['#9a67ea', tk('app.swViolet')], ['#f5a524', tk('app.swOrange')], ['#e5599a', tk('app.swPink')], ['#0aa5b8', tk('app.swTurquoise')], ['#8a8f98', tk('app.swGrey')]];
function hexToHsl(hex) {
  const m = /^#?([0-9a-f]{6})$/i.exec(hex || ''); if (!m) return null;
  const n = parseInt(m[1], 16); const r = ((n >> 16) & 255) / 255, g = ((n >> 8) & 255) / 255, b = (n & 255) / 255;
  const mx = Math.max(r, g, b), mn = Math.min(r, g, b), l = (mx + mn) / 2, d = mx - mn; let h = 0, s = 0;
  if (d) { s = d / (1 - Math.abs(2 * l - 1)); if (mx === r) h = ((g - b) / d) % 6; else if (mx === g) h = (b - r) / d + 2; else h = (r - g) / d + 4; h *= 60; if (h < 0) h += 360; }
  return { h, s, l };
}
function systemAccent() { // Akzentfarbe des Browsers/Systems, falls verfuegbar (CSS AccentColor)
  try {
    const d = document.createElement('div'); d.style.cssText = 'position:fixed;left:-9999px;color:AccentColor'; document.body.appendChild(d);
    const c = getComputedStyle(d).color; d.remove();
    const m = c.match(/rgba?\((\d+),\s*(\d+),\s*(\d+)/); if (!m) return null;
    const hex = '#' + [m[1], m[2], m[3]].map((x) => (+x).toString(16).padStart(2, '0')).join('');
    const hsl = hexToHsl(hex); return hsl && hsl.s >= 0.2 ? hex : null;
  } catch { return null; }
}
const hsl = (h, s, l) => `hsl(${Math.round(h)} ${Math.round(s * 100)}% ${Math.round(l * 100)}%)`;
function applyTheme() {
  const dark = isDark(S.scheme, matchMedia('(prefers-color-scheme: dark)').matches);
  const sys = S.seed === 'system' ? systemAccent() : null;
  const c = hexToHsl(S.seed === 'system' ? (sys || '#4f86f7') : S.seed) || hexToHsl('#4f86f7');
  const h = c.h, sp = clamp(c.s, 0.45, 0.85), st = document.documentElement.style, set = (k, v) => st.setProperty(k, v);
  if (dark) {
    set('--md-surface', hsl(h, 0.14, 0.08)); set('--md-surface-container', hsl(h, 0.14, 0.12)); set('--md-surface-high', hsl(h, 0.14, 0.17));
    set('--md-on-surface', hsl(h, 0.15, 0.9)); set('--md-on-variant', hsl(h, 0.1, 0.72)); set('--md-outline', hsl(h, 0.08, 0.32));
    set('--md-primary', hsl(h, sp, 0.78)); set('--md-on-primary', hsl(h, sp, 0.18)); set('--md-primary-container', hsl(h, sp * 0.9, 0.3)); set('--md-on-primary-container', hsl(h, sp, 0.9));
    set('--md-secondary-container', hsl(h, 0.2, 0.25)); set('--md-on-secondary-container', hsl(h, 0.3, 0.9));
    set('--md-error', '#ffb4ab'); set('--md-error-container', '#93000a');
  } else {
    set('--md-surface', hsl(h, 0.25, 0.98)); set('--md-surface-container', hsl(h, 0.22, 0.94)); set('--md-surface-high', hsl(h, 0.22, 0.9));
    set('--md-on-surface', hsl(h, 0.15, 0.11)); set('--md-on-variant', hsl(h, 0.1, 0.35)); set('--md-outline', hsl(h, 0.1, 0.7));
    set('--md-primary', hsl(h, sp, 0.4)); set('--md-on-primary', '#ffffff'); set('--md-primary-container', hsl(h, clamp(sp + 0.2, 0, 1), 0.9)); set('--md-on-primary-container', hsl(h, sp, 0.15));
    set('--md-secondary-container', hsl(h, 0.3, 0.88)); set('--md-on-secondary-container', hsl(h, 0.3, 0.15));
    set('--md-error', '#ba1a1a'); set('--md-error-container', '#ffdad6');
  }
  st.colorScheme = dark ? 'dark' : 'light';
  applyAppearance(appearance, dark);
  document.documentElement.dataset.scheme = dark ? 'dark' : 'light';      // die Desktop-Oberflaeche (desktop.css) haengt ihren dunklen Farbsatz daran
  document.dispatchEvent(new CustomEvent('julos:scheme', { detail: { scheme: S.scheme, dark } }));
  const meta = document.querySelector('meta[name=theme-color]');
  if (meta) meta.setAttribute('content', getComputedStyle(document.documentElement).getPropertyValue('--md-surface').trim());
  dbg('theme', { seed: S.seed === 'system' ? 'system' : S.seed, sys: sys || 'none', dark });
}
matchMedia('(prefers-color-scheme: dark)').addEventListener('change', () => { if (S.scheme === 'auto') applyTheme(); });

function openThemeDialog() {
  el.swatches.replaceChildren();
  const sys = document.createElement('div'); sys.className = 'sw sys' + (S.seed === 'system' ? ' sel' : ''); sys.textContent = t('app.system');
  sys.addEventListener('click', () => { S.seed = 'system'; saveTheme(); applyTheme(); openThemeDialog(); });
  el.swatches.appendChild(sys);
  for (const [hex, name] of SWATCHES) {
    const s = document.createElement('div'); s.className = 'sw' + (S.seed.toLowerCase() === hex ? ' sel' : ''); s.style.background = hex; s.title = t(name);
    s.addEventListener('click', () => { S.seed = hex; saveTheme(); applyTheme(); openThemeDialog(); });
    el.swatches.appendChild(s);
  }
  el.schemeSel.value = S.scheme;
  if (/^#/.test(S.seed)) el.seedInput.value = S.seed;
  showDialog(el.themeDlg, { system: true });
}
async function seedFromImage(file) {
  // wie Material You: aus dem Bild die haeufigste, kraeftige Farbe waehlen
  const bmp = await createImageBitmap(file);
  const sc = Math.min(1, 96 / Math.max(bmp.width, bmp.height));
  const c = document.createElement('canvas'); c.width = Math.max(1, Math.round(bmp.width * sc)); c.height = Math.max(1, Math.round(bmp.height * sc));
  const ctx = c.getContext('2d', { willReadFrequently: true }); ctx.drawImage(bmp, 0, 0, c.width, c.height);
  const d = ctx.getImageData(0, 0, c.width, c.height).data;
  const B = Array.from({ length: 36 }, () => ({ w: 0, r: 0, g: 0, b: 0 }));
  for (let i = 0; i < d.length; i += 4) {
    const hx = '#' + [d[i], d[i + 1], d[i + 2]].map((x) => x.toString(16).padStart(2, '0')).join('');
    const o = hexToHsl(hx); if (!o || o.s < 0.2 || o.l < 0.15 || o.l > 0.9) continue;
    const w = o.s * (0.4 + (1 - Math.abs(2 * o.l - 1)));
    const k = Math.min(35, Math.floor(o.h / 10)); B[k].w += w; B[k].r += d[i] * w; B[k].g += d[i + 1] * w; B[k].b += d[i + 2] * w;
  }
  let best = -1, bw = 0;
  for (let k = 0; k < 36; k++) { const w = B[k].w + 0.5 * (B[(k + 35) % 36].w + B[(k + 1) % 36].w); if (w > bw) { bw = w; best = k; } }
  if (best < 0 || B[best].w <= 0) return null;
  const q = B[best];
  return '#' + [q.r, q.g, q.b].map((x) => Math.round(x / q.w).toString(16).padStart(2, '0')).join('');
}
el.imgSeedBtn.addEventListener('click', () => { el.imgSeedInput.value = ''; el.imgSeedInput.click(); });
el.imgSeedInput.addEventListener('change', async () => {
  const f = el.imgSeedInput.files && el.imgSeedInput.files[0]; if (!f) return;
  try {
    const hex = await seedFromImage(f);
    if (!hex) { toast(t('app.noStrongColour'), 3000); return; }
    S.seed = hex; saveTheme(); applyTheme(); openThemeDialog(); toast(t('app.colourTaken'), 2000); dbg('seedimg', { c: hex });
  } catch (e) { toast(t('app.imageUnreadable'), 3000); }
});
el.seedInput.addEventListener('input', () => { S.seed = el.seedInput.value; saveTheme(); applyTheme(); });
el.schemeSel.addEventListener('change', () => { S.scheme = el.schemeSel.value; saveTheme(); applyTheme(); });
/** Die gewaehlte Helligkeit: 'auto' (wie das System), 'light' oder 'dark'. Handy und Desktop teilen sie (Server-Einstellung "theme"). */
export const getScheme = () => S.scheme;
/** Fuer die Handy- und die Desktop-Oberflaeche: Farbe und Hell/Dunkel setzen, speichern und anwenden. */
/** Sprache der Oberflaeche waehlen (de, en, system): lokal und auf dem Server merken, dann die Seite neu laden (die Oberflaeche liest die Sprache beim Start). */
export function setLanguage(choice) {
  if (!isPref(choice)) return;
  setPref(choice);
  prefs.push('lang', { lang: choice });          // geht nach dem Neuladen hinaus, falls es vorher nicht mehr klappt (prefs.js merkt es als offen)
  setTimeout(() => location.reload(), 150);
}
/** Touch-Einstellungen aendern (touch-settings.js, Menue): pruefen, lokal je Geraet merken, zum Server schicken, in alle Sitzungen uebernehmen. */
export function setTouch(patch) {
  S.touch = normalizeTouch({ ...S.touch, ...patch });
  store.set('touch', S.touch); store.set('touchMode', S.touch.mode);
  prefs.push('touch', compactTouch(S.touch));
  for (const s of remotes()) { s.applyTouchConfig(); s.updateMenuLabels(); s.clipPanel.render(); }
}
bindTouchSettings({ get: () => S.touch, set: (patch) => setTouch(patch) });
export function setTheme({ seed, scheme }) { if (seed) S.seed = seed; if (scheme) S.scheme = scheme; saveTheme(); applyTheme(); }
/** Was der Server fuer diesen Benutzer hat (prefs.sync): Tastenleiste, Theme und Sprache uebernehmen, lokale Kopie auffrischen, neu zeichnen. */
export function applyServerPrefs({ keybar, theme, lang, appearance: ap, touch } = {}) {
  if (touch && typeof touch === 'object') {
    S.touch = normalizeTouch(touch); store.set('touch', S.touch); store.set('touchMode', S.touch.mode);
    for (const s of remotes()) { s.applyTouchConfig(); s.updateMenuLabels(); s.clipPanel.render(); }
  }
  if (lang && isPref(lang.lang) && lang.lang !== getPref()) setPref(lang.lang);   // gilt ab dem naechsten Laden der Seite (shell.js laedt beim Anmelden neu)
  const r = keybar && normalizeRows(keybar.rows);
  if (r) { rows = r; store.set('rows4', rows); renderAllRows(); }
  if (theme && validSeed(theme.seed) && isScheme(theme.scheme)) { S.seed = theme.seed; S.scheme = theme.scheme; store.set('seed', S.seed); store.set('scheme', S.scheme); applyTheme(); }
  if (ap) { appearance = normalizeAppearance(ap); store.set('appearance', compactAppearance(appearance) || {}); applyTheme(); document.dispatchEvent(new CustomEvent('julos:appearance', { detail: appearance })); }
}
/* =====================================================================
 *  Foto einfuegen: hochladen, Helfer legt es in die Zwischenablage der VM-Sitzung, dann Strg+V
 * ===================================================================== */
function pickPhoto() { el.photoInput.value = ''; el.photoInput.click(); }

/* Bild-Dialog: Galerie/Kamera, echte Zwischenablage (nur mit HTTPS), oder Einfuegen ins Feld (Gboard, langes Tippen) */
const photoDlg = $('#photoDlg'), pasteBox = $('#pasteBox');
function openPhotoDlg() {
  pasteBox.textContent = '';
  $('#photoClip').hidden = !(window.isSecureContext && navigator.clipboard && navigator.clipboard.read);
  showDialog(photoDlg);
}
/* Eine Taste: Bild aus der Zwischenablage senden (Bild kopieren, dann tippen). Ohne HTTPS oder ohne Erlaubnis: Dialog. */
async function pasteImageFromClipboard() {
  if (!(window.isSecureContext && navigator.clipboard && navigator.clipboard.read)) { openPhotoDlg(); toast(t('app.noHttpsPasteField'), 3200); return; }
  try {
    const items = await navigator.clipboard.read();
    dbg('clipread', { n: items.length, types: items.map((i) => i.types.join('+')).join(',').slice(0, 80) });
    for (const item of items) {
      const type = item.types.find((t) => t.startsWith('image/'));
      if (type) { const b = await item.getType(type); await handleKbFiles([new File([b], 'zwischenablage', { type })]); return; }
    }
    // Die Google-Tastatur legt kopierte Bilder so ab, dass Chrome nur Text sieht: dann gleich die Galerie anbieten, statt nichts zu tun
    toast(t('app.noImageInClipboardGallery'), 3200);
    pickPhoto();
  } catch (e) { dbg('clipread-error', { n: e.name }); openPhotoDlg(); toast(t('app.clipNotAllowed'), 3200); }
}
async function sendPhotoFiles(files) {
  const ok = await handleKbFiles(files);
  if (ok && photoDlg.open) photoDlg.close();
  return ok;
}
$('#photoPick').addEventListener('click', () => { photoDlg.close(); pickPhoto(); });
$('#photoClip').addEventListener('click', async () => {
  try {
    for (const item of await navigator.clipboard.read()) {
      const type = item.types.find((t) => t.startsWith('image/'));
      if (type) { const b = await item.getType(type); await sendPhotoFiles([new File([b], 'zwischenablage', { type })]); return; }
    }
    toast(t('app.noImageInClipboard'), 2600);
  } catch (e) { toast(t('app.errClipUnreadable', { msg: e.message || e.name }), 3600); }
});
pasteBox.addEventListener('paste', (e) => {
  const dt = e.clipboardData; dbg('pastebox', { files: dt && dt.files ? dt.files.length : 0, types: dt ? [...dt.types].join(',').slice(0, 60) : '' });
  if (dt && dt.files && dt.files.length) { e.preventDefault(); sendPhotoFiles(dt.files); }
});
pasteBox.addEventListener('beforeinput', (e) => {
  const f = e.dataTransfer && e.dataTransfer.files;
  dbg('pastebox-input', { it: e.inputType, files: f ? f.length : 0 });
  if (f && f.length) { e.preventDefault(); sendPhotoFiles(f); }
});
pasteBox.addEventListener('drop', (e) => { const f = e.dataTransfer && e.dataTransfer.files; if (f && f.length) { e.preventDefault(); sendPhotoFiles(f); } });
// Tastaturen, die ein Bild als <img> in das Feld legen
new MutationObserver((list) => {
  for (const m of list) for (const n of m.addedNodes) {
    const imgs = n.nodeType === 1 ? (n.tagName === 'IMG' ? [n] : [...n.querySelectorAll('img')]) : [];
    for (const im of imgs) {
      const src = im.currentSrc || im.src;
      if (src) fetch(src).then((r) => r.blob()).then((b) => sendPhotoFiles([new File([b], 'tastatur-bild', { type: b.type || 'image/png' })])).catch(() => toast(t('app.imageUnreadable'), 3000));
    }
  }
}).observe(pasteBox, { childList: true, subtree: true });
el.photoInput.addEventListener('change', async () => {
  const f = el.photoInput.files && el.photoInput.files[0];
  if (!f) return;
  try { const s = cur(); if (!s) throw new Error(t('app.notConnectedLc')); await s.sendToRemote([f]); } catch (e) { toast(t('app.errPhoto', { msg: e.message }), 4200); dbg('photo-error', { m: String(e.message).slice(0, 20) }); }
});
/* =====================================================================
 *  Passwort per Passwortmanager (Bitwarden) holen und in die VM tippen
 * ===================================================================== */
function openPwDialog() {
  el.pwUser.value = ''; el.pwPass.value = '';
  showDialog(el.pwDlg); setTimeout(() => focusField(el.pwDlg, el.pwPass), 200);
}
async function typePw(both) {
  const u = el.pwUser.value, p = el.pwPass.value;
  if (!p) { toast(t('app.noPasswordInField')); return; }
  el.pwUser.value = ''; el.pwPass.value = ''; el.pwDlg.close();
  await sleep(250);
  const s = cur(); if (!s) return;
  if (both) { if (u) { await s.typeText(u); await s.tapKey(KS.tab); } await s.typeText(p); await s.tapKey(KS.enter); }
  else await s.typeText(p);
  toast(t('app.typed'));
}
el.pwTypePass.addEventListener('click', () => typePw(false));
el.pwTypeBoth.addEventListener('click', () => typePw(true));
el.pwDlg.addEventListener('close', () => { el.pwUser.value = ''; el.pwPass.value = ''; });

/* =====================================================================
 *  Start
 * ===================================================================== */
window.addEventListener('beforeunload', () => { for (const s of Sessions.list()) { try { if (s.leave) s.leave(); else s.disconnect(); } catch { /* egal */ } } });
// Handy gesperrt oder App im Hintergrund: die Verbindung ist danach meist tot, das Bild aber noch da. Beim Zurueckkommen sofort neu verbinden
// (nach laengerer Pause) oder, wenn schon getrennt, ebenfalls. Kurzes Wegwischen (unter 4 s) laesst die Verbindung in Ruhe. Gilt je Sitzung.
let hiddenAt = 0;
document.addEventListener('visibilitychange', () => {
  if (document.hidden) { hiddenAt = Date.now(); for (const s of remotes()) s.applyPause(); return; }
  const away = hiddenAt ? Date.now() - hiddenAt : 0;
  hiddenAt = 0;
  for (const s of remotes()) s.onPageVisible(away);
});
// Das Netz ist wieder da (Handy wechselt von WLAN auf Mobilfunk): wartende Sitzungen nehmen sofort die erhaltene Sitzung wieder auf, statt den naechsten Versuch abzuwarten
window.addEventListener('online', () => { for (const s of remotes()) if (!s.connected && s.resume.usable()) s.onPageVisible(0); });

(async function init() {
  renderIcons(); applyTheme(); applyKbMode();
})();


/* Ripple-Effekt (Material) fuer alle antippbaren Elemente */
document.addEventListener('pointerdown', (e) => {
  const t = e.target.closest ? e.target.closest('.hb, .k, .mi, button') : null;
  if (!t) return;
  const r = t.getBoundingClientRect(); const s = Math.max(r.width, r.height) * 2;
  const d = document.createElement('span'); d.className = 'rip';
  d.style.width = d.style.height = s + 'px'; d.style.left = (e.clientX - r.left - s / 2) + 'px'; d.style.top = (e.clientY - r.top - s / 2) + 'px';
  t.appendChild(d); setTimeout(() => d.remove(), 600);
}, { passive: true });

// nur mit ?debug in der Adresse: Zugriff fuer Tests
if (location.search.includes('debug')) window.__pd = { Sessions, S, rows: () => rows, remotes, cur, cursorInfo, openPhotoDlg, ico, sendToRemote, handleKbFiles };

/* ---------- PWA: Service Worker, neue Version, Offline-Zeile und Installation (pwa.js, docs/SHELL-UMBAU.md Punkt 16) ---------- */
startPwa();
window.addEventListener('appinstalled', () => toast(t('app.installed')));
async function installApp() {
  if (installNow() === 'prompt') { await install(); return; }
  if (window.matchMedia('(display-mode: standalone)').matches || window.matchMedia('(display-mode: fullscreen)').matches) { toast(t('app.alreadyApp')); return; }
  if (!window.isSecureContext) toast(t('app.installNeedsHttps'), 4200);
  else toast(t('app.installViaMenu'), 4200);
}

/* =====================================================================
 *  Haken fuer die Desktop-Oberflaeche (desktop.js): dieselben Aktionen wie die Tastenleiste, nur ohne die Leiste.
 *  Auf dem PC steht die Leiste nicht unten; ihre Funktionen kommen als Menues in die obere Leiste. Alles wirkt auf die aktive Sitzung.
 * ===================================================================== */
const none = { off: 'off' };
const LINK_REASON = { silence: tk('link.reason.silence'), closed: tk('link.reason.closed'), dropped: tk('link.reason.dropped'), hidden: tk('link.reason.hidden'), restart: tk('link.reason.restart') };
/** Eine Zeile aus den Werten der Statusleiste (remoteApi.status): Zustand, Bilder/s, Reaktion, Leitung. Kontrollzentrum am Desktop und am Handy. */
export function statusLine(st) {
  if (!st) return '';
  const parts = [st.state];
  if (st.sample) { parts.push(`${Math.round(st.sample.fps)} ${t('statusbar.perfFps')}`); if (st.sample.reaction !== null) parts.push(`${t('statusbar.perfReaction')} ${st.sample.reaction} ms`); }
  if (st.link) parts.push(`${t('link.label')}: ${linkSummary(st.link, (r) => (LINK_REASON[r] ? t(LINK_REASON[r]) : '')) || t('link.none')}`);
  return parts.filter(Boolean).join(' · ');
}
export const remoteApi = {
  /** Tasten senden, zum Beispiel 'esc', 'ctrl+alt+delete', 'f5' (die Schreibweise der Tasten-Editoren) */
  keys: (chord) => cur() && cur().activateKey({ type: 'chord', value: chord }),
  /** Umschalter Strg/Alt/Shift/Super: Zustand 'off' | 'once' | 'lock' und Weiterschalten wie die Taste in der Leiste */
  mod: (name) => (cur() ? cur().mods[name] : none.off),
  cycleMod: (name) => cur() && cur().cycleMod(name),
  /** Eine der frei belegbaren Gruppen ('keys', 'combos', 'funcs') samt Index fuer den Editor */
  group: (id) => { const r = rows.findIndex((x) => x.id === id); return r < 0 ? null : { index: r, title: rowTitle(rows[r]), items: rows[r].items }; },
  press: (def) => cur() && cur().activateKey(def),
  editKey: (r, i) => openKeyEditor(r, i),
  resetKeys: () => resetKeys(),
  /** Ansicht */
  zoomPercent: () => (cur() ? cur().zoomPercent() : 100),
  fixedRes: () => (cur() && cur().fixed() ? cur().conn.resolution.replace('x', '×') : ''),
  setZoomPercent: (p) => { const s = cur(); if (s) { s.setK(100 / p); s.rememberProfile(); } },
  zoomIn: () => ACTIONS.zoomin(cur()), zoomOut: () => ACTIONS.zoomout(cur()),
  fit: () => { const s = cur(); if (s) { s.pushSize(true); s.fitDisplay(); } },
  /** Fenster der VM (Agent): Zustand, aktualisieren, Fenster nach vorn, Modus wechseln, Programm starten */
  windows: () => { const s = cur(); return s ? { available: s.W.available, mode: s.W.mode, list: s.W.list } : { available: false, mode: 'desktop', list: [] }; },
  refreshWindows: () => cur() && cur().pollWindows(),
  activateWindow: (id) => { const s = cur(); return s && s.activateWindow(id, s.W.mode === 'apps'); },
  toggleMode: () => cur() && cur().toggleMode(),
  openApps: () => cur() && openApps(cur()),
  /** Eigenes Fenster (nur Desktop-Oberflaeche): oeffnen oder wieder anheften; popped sagt, ob die Sitzung gerade dort ist */
  popOut: () => { const s = cur(); if (s) { if (s.popped) s.popBack(); else s.popOut(); } },
  popped: () => !!(cur() && cur().popped), canPopOut: () => !!cur(),
  /** Ton und Mikrofon der aktiven Sitzung (Menue "Ton" der oberen Leiste; auf dem Handy steht dasselbe im Menue der Sitzung): Zustand, Aktion ('sound' | 'volume' | 'mic' | 'audioDiag'), Lautstaerke 0 bis 1 */
  audio: () => (cur() && cur().audioSummary ? cur().audioSummary() : null), audioAct: (act) => cur() && cur().audioAction && cur().audioAction(act), setVolume: (v) => cur() && cur().setVolumeValue && cur().setVolumeValue(v),
  /** Zweite Reihe der Tastenleiste (Handy, Schalter im Kontrollzentrum): derselbe Schalter wie die Taste "Weitere Tasten" */
  expanded: () => S.expanded, toggleExpanded: () => toggleExpanded(),
  /** Statusleiste und Bildrate */
  perfShown: () => S.perf, setPerf: (on) => setPerf(on),
  quality: () => (cur() ? cur().quality : 'auto'), setQuality: (id) => cur() && cur().setQualityMode(id), qualities: QUALITIES,
  /** Die Werte der Statusleiste fuer eine kurze Zeile (Kontrollzentrum): Name, Zustand, Bilder/s und Reaktion (perf.js, nur Stream), Neuverbindungen (link-health.js) */
  status: () => { const s = cur(); if (!s) return null; const c = s.client; return { title: s.title, conn: s.conn, connected: !!s.connected, state: s.stateText, sample: c && c.perf ? c.perf.sample(performance.now()) : null, link: s.stats || null }; },
  /** Sonstiges */
  reconnect: () => { const s = cur(); if (s) { s.retry = 0; if (s.hasCredentials()) s.start(); } },
  action: (name) => ACTIONS[name] && ACTIONS[name](cur()),
  focus: () => focusKbForHardware(),
  /** Desktop-Layout: wer die Tasten bekommt (Funktion liefert true/false), den Fokus vom Tastaturfeld nehmen, hat das Tastaturfeld den Fokus */
  setKeyOwner: (fn, onFocusChange) => { keyOwner = fn; if (onFocusChange) keyFocusHook = onFocusChange; },
  blurKeys: () => { if (kbFocused()) el.kb.blur(); },
  hasKeys: () => kbFocused(),
};

/* ---------- Ton mehrerer Sitzungen: nur die aktive spielt, das Mikrofon hat eine, eine Anzeige fuer alle ---------- */
const applyAllAudio = () => { for (const x of Sessions.list()) if (x instanceof RemoteSession) x.applyAudio(); };
Sessions.addEventListener('activated', applyAllAudio);
Sessions.addEventListener('closed', applyAllAudio);
const micPill = document.getElementById('micLive');
if (micPill) {
  const showMic = () => {
    const owner = StreamAudio.micOwner;
    micPill.hidden = !(owner && owner.micOn);
    if (!micPill.hidden) micPill.lastChild.textContent = owner.label ? t('app.micOnNamed', { name: owner.label }) : t('app.micOn');
    for (const x of Sessions.list()) if (x instanceof RemoteSession) x.updateAudioMenu();
  };
  StreamAudio.watchMic(showMic);
  micPill.addEventListener('click', () => StreamAudio.stopMic());
}
