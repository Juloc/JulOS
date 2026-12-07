/* =====================================================================
 * Aufbau der Einstellungen: Handy (Profil) und Desktop (Einstellungsfenster) zeigen dieselben Gruppen in derselben Reihenfolge.
 * Eine Gruppe hat einen Titel und eine Zeile Hilfe; jede Zeile hat eine Beschriftung, eine kurze Erklaerung und genau ein Bedienelement
 * (Taste, Auswahl, Wert, Status) oder, bei "note", keins. Gefaehrliches steht am Ende in einer eigenen Gruppe.
 * Hier steht nur die Beschreibung und die reine Aufbereitung der Werte (Backup als Satz mit naechstem Schritt, Angaben des Servers); gezeichnet
 * wird in mobile.js und desktop.js. Kein DOM, damit es sich mit node pruefen laesst (tests/frontend/settings.test.mjs).
 * ===================================================================== */
import { t, tk, fmtDate, fmtNumber } from './i18n.js';

/** kw: Stichworte fuer die Suche des Launchers (search.js), deutsch und englisch, ohne Umlaute. ctl: button | choice | swatches | value | status | link | note. only: 'phone' | 'desktop' (sonst beide); alsoTouch: eine Handy-Zeile gilt auch am Desktop in der Touch-Variante (Tablet); device: 'tablet' = nur auf einem Geraet, das ein Tablet sein kann. Eine Gruppe nur mit solchen Zeilen erscheint nur dort (die Fenster dieses Geraets gibt es nur am Desktop). */
export const GROUPS = [
  { id: 'account', title: tk('set.account'), help: tk('set.accountHelp'), rows: [
    { id: 'user', kw: 'konto benutzer name account user', ctl: 'value', label: tk('set.user'), help: tk('set.userHelp') },
    { id: 'password', kw: 'passwort kennwort authenticator code password login', ctl: 'button', label: tk('set.password'), help: tk('set.passwordHelp'), action: tk('set.change') },
    { id: 'devices', kw: 'geraete sitzungen abmelden devices sessions sign out', ctl: 'button', label: tk('set.devices'), help: tk('set.devicesHelp'), action: tk('set.show') },
  ] },
  { id: 'security', title: tk('set.security'), help: tk('set.securityHelp'), rows: [
    { id: 'security', kw: 'sicherheit proxy proxies zielhosts zweiter faktor security trusted hosts second factor', ctl: 'button', label: tk('set.securityPage'), help: tk('set.securityPageHelp'), action: tk('set.open') },
    { id: 'oidcApps', kw: 'anmelden apps oidc sso login single sign-on', ctl: 'button', label: tk('oidc.settingsLabel'), help: tk('oidc.settingsHelp'), action: tk('oidc.settingsOpen') },
  ] },
  { id: 'appearance', title: tk('set.appearance'), help: tk('set.appearanceHelp'), rows: [
    { id: 'scheme', kw: 'hell dunkel modus thema light dark mode theme', ctl: 'choice', label: tk('set.scheme'), help: tk('set.schemeHelp') },
    { id: 'accent', kw: 'farbe akzent accent colour color', ctl: 'swatches', only: 'desktop', label: tk('set.accent'), help: tk('set.accentHelp') },
    { id: 'color', kw: 'farbe color colour', ctl: 'swatches', only: 'phone', label: tk('set.color'), help: tk('set.colorHelp') },
    { id: 'bg', kw: 'hintergrund bild wallpaper background', ctl: 'choice', only: 'desktop', label: tk('set.bg'), help: tk('set.bgHelp') },
    { id: 'bgOwn', kw: 'hintergrund eigenes bild hochladen wallpaper own picture upload', ctl: 'button', only: 'desktop', label: tk('set.bgOwn'), help: tk('set.bgOwnHelp'), action: tk('set.bgOwnChoose') },
    { id: 'bgDim', kw: 'hintergrund abdunkeln heller dunkler dim darker background', ctl: 'range', only: 'desktop', label: tk('set.bgDim'), help: tk('set.bgDimHelp') },
    { id: 'dock', kw: 'dock leiste automatisch immer einklappen taskbar auto always collapse', ctl: 'choice', only: 'desktop', label: tk('set.dock'), help: tk('set.dockHelp') },
    { id: 'dockSize', kw: 'dock groesse size', ctl: 'choice', only: 'desktop', label: tk('set.dockSize'), help: tk('set.dockSizeHelp') },
    { id: 'dockSide', kw: 'dock seite links rechts unten side left right bottom position', ctl: 'choice', only: 'desktop', label: tk('set.dockSide'), help: tk('set.dockSideHelp') },
    { id: 'desktopIcons', kw: 'desktop symbole neue verbindungen hintergrund icons new connections', ctl: 'choice', only: 'desktop', label: tk('set.desktopIcons'), help: tk('set.desktopIconsHelp') },
    { id: 'dockRemote', kw: 'linux programme dock fenster agent linux programs windows', ctl: 'choice', only: 'desktop', label: tk('set.dockRemote'), help: tk('set.dockRemoteHelp') },
    { id: 'iconSize', kw: 'symbole groesse icons size', ctl: 'choice', label: tk('set.iconSize'), help: tk('set.iconSizeHelp') },
    { id: 'iconStyle', kw: 'symbole stil icons style', ctl: 'choice', label: tk('set.iconStyle'), help: tk('set.iconStyleHelp') },
    { id: 'iconOver', kw: 'symbole eigene icons custom', ctl: 'button', label: tk('set.iconOver'), help: tk('set.iconOverHelp'), action: tk('set.iconOverAction') },
    { id: 'tablet', kw: 'tablet desktop handy ansicht oberflaeche phone view shell', ctl: 'choice', device: 'tablet', label: tk('set.tablet'), help: tk('set.tabletHelp') },
    { id: 'lang', kw: 'sprache deutsch englisch language german english', ctl: 'choice', label: tk('set.lang'), help: tk('set.langHelp') },
    // nur wenn der Browser es anbietet (Knopf) oder auf iOS (Hinweis), sonst keine Zeile (pwa.js installNow)
    { id: 'install', kw: 'app installieren startbildschirm pwa install home screen', ctl: 'button', only: 'phone', optional: true, label: tk('set.install'), help: tk('set.installHelp'), action: tk('set.installAction') },
    { id: 'appearanceReset', kw: 'zuruecksetzen standard reset default', ctl: 'button', label: tk('set.appearanceReset'), help: tk('set.appearanceResetHelp'), action: tk('set.resetAll') },
  ] },
  { id: 'workspace', title: tk('set.workspace'), help: tk('set.workspaceHelp'), rows: [
    { id: 'wsRemember', kw: 'arbeitsflaeche fenster merken workspace windows remember', ctl: 'choice', only: 'desktop', label: tk('set.wsRemember'), help: tk('set.wsRememberHelp') },
    { id: 'wsReconnect', kw: 'wieder verbinden automatisch reconnect auto', ctl: 'choice', only: 'desktop', label: tk('set.wsReconnect'), help: tk('set.wsReconnectHelp') },
    { id: 'wsForget', kw: 'geraet vergessen forget device', ctl: 'button', only: 'desktop', label: tk('set.wsForget'), help: tk('set.wsForgetHelp'), action: tk('set.wsForgetAction') },
  ] },
  { id: 'connections', title: tk('set.connections'), help: tk('set.connectionsHelp'), rows: [
    { id: 'folders', kw: 'ordner favoriten folders favourites favorites', ctl: 'button', label: tk('set.folders'), help: tk('set.foldersHelp'), action: tk('set.manage') },
    { id: 'remote', kw: 'fernsteuerung tastatur remote control keyboard', ctl: 'note', only: 'desktop', label: tk('desktop.remoteControl'), help: tk('desktop.remoteControlText') },
  ] },
  { id: 'touch', title: tk('touch.setGroup'), help: tk('touch.setGroupHelp'), rows: [
    { id: 'touch', kw: 'touch tablet gesten gestures', ctl: 'button', only: 'phone', alsoTouch: true, label: tk('touch.setRow'), help: tk('touch.setRowHelp'), action: tk('touch.open') },
  ] },
  { id: 'programs', title: tk('set.programs'), help: tk('set.programsHelp'), rows: [
    { id: 'claude', kw: 'claude ki ai', ctl: 'button', label: tk('set.claude'), help: tk('set.claudeHelp'), action: tk('set.start') },
    { id: 'codex', kw: 'codex ki ai', ctl: 'button', label: tk('set.codex'), help: tk('set.codexHelp'), action: tk('set.start') },
  ] },
  { id: 'alerts', title: tk('set.alertsGroup'), help: tk('set.alertsGroupHelp'), rows: [
    { id: 'alerts', kw: 'warnungen benachrichtigungen push alerts notifications', ctl: 'button', label: tk('set.alerts'), help: tk('set.alertsHelp'), action: tk('set.manage') },
  ] },
  { id: 'ai', title: tk('ai.setTitle'), help: tk('ai.setHelp'), rows: [
    { id: 'ai', kw: 'ki schluessel modell ai key model', ctl: 'button', label: tk('ai.setPage'), help: tk('ai.setPageHelp'), action: tk('set.open') },
    { id: 'mcp', kw: 'mcp agent claude codex zugang access', ctl: 'button', label: tk('mcp.setPage'), help: tk('mcp.setPageHelp'), action: tk('set.open') },
  ] },
  { id: 'sync', title: tk('set.sync'), help: tk('set.syncHelp'), rows: [
    { id: 'clipboard', kw: 'zwischenablage kopieren clipboard copy paste', ctl: 'note', label: tk('set.clipboard'), help: tk('set.clipboardHelp') },
    { id: 'sound', kw: 'ton mikrofon audio sound microphone', ctl: 'note', label: tk('set.sound'), help: tk('set.soundHelp') },
  ] },
  { id: 'backup', title: tk('set.backup'), help: tk('set.backupHelp'), rows: [
    { id: 'backup', kw: 'sicherung backup', ctl: 'status', label: tk('set.lastBackup'), help: tk('set.lastBackupHelp') },
    { id: 'backupCopy', kw: 'sicherung kopie backup copy', ctl: 'status', label: tk('set.backupCopy'), help: tk('set.backupCopyHelp'), optional: true },
    { id: 'restoreTest', kw: 'sicherung wiederherstellung test backup restore', ctl: 'status', label: tk('set.restoreTest'), help: tk('set.restoreTestHelp'), optional: true },
  ] },
  { id: 'about', title: tk('set.about'), help: tk('set.aboutHelp'), rows: [
    { id: 'version', kw: 'version', ctl: 'value', label: tk('set.version'), help: tk('set.versionHelp') },
    { id: 'build', kw: 'build commit', ctl: 'value', label: tk('set.build'), help: tk('set.buildHelp'), optional: true },
    { id: 'transfer', kw: 'uebertragung video h264 transfer stream', ctl: 'value', label: tk('set.transfer'), help: tk('set.transferHelp') },
    { id: 'nettools', kw: 'netzwerk ping dns network tools', ctl: 'button', label: tk('set.nettools'), help: tk('set.nettoolsHelp'), action: tk('set.open') },
    { id: 'licenses', kw: 'lizenzen licenses', ctl: 'link', label: tk('set.licenses'), help: tk('set.licensesHelp'), action: tk('set.open') },
    { id: 'source', kw: 'quelltext github source code', ctl: 'link', label: tk('set.source'), help: tk('set.sourceHelp'), action: tk('set.open') },
  ] },
  { id: 'danger', danger: true, title: tk('set.signOutTitle'), help: tk('set.signOutHelp'), rows: [
    { id: 'signout', kw: 'abmelden sign out logout', ctl: 'button', danger: true, label: tk('set.signOutHere'), help: tk('set.signOutHereHelp'), action: tk('set.signOut') },
  ] },
];

/** Die Zeilen einer Gruppe fuer eine Oberflaeche ('phone' oder 'desktop'). opts.touch: Desktop in der Touch-Variante; opts.tablet: das Geraet kann ein Tablet sein (shell-pick.js). */
export const rowsFor = (group, platform, opts = {}) => group.rows.filter((r) => (!r.only || r.only === platform || (r.alsoTouch && opts.touch && platform === 'desktop')) && (r.device !== 'tablet' || !!opts.tablet));

const sizeText = (bytes) => (bytes < 1048576 ? t('set.kb', { n: Math.max(1, Math.round(bytes / 1024)) }) : t('set.mb', { n: fmtNumber(bytes / 1048576, 1) }));

/** Das Backup als Satz mit naechstem Schritt: { tone: ok|info|warn|error, chip, line, next, details }. Rohtext des Servers nur in details. */
export function backupInfo(b) {
  if (!b) return { tone: 'info', chip: t('set.unknown'), line: t('set.backupUnknown'), next: '', details: '' };
  const message = b.message || '';
  switch (b.state) {
    case 'ok': return { tone: 'ok', chip: t('set.ok'), line: `${fmtDate(b.lastAt)}${b.bytes ? ', ' + sizeText(b.bytes) : ''}`, next: '', details: '' };
    case 'off': return { tone: 'info', chip: t('set.off'), line: t('set.backupOff'), next: t('set.backupOffNext'), details: '' };
    case 'pending': return { tone: 'info', chip: t('set.planned'), line: t('set.backupPending', { time: b.time || '' }), next: '', details: '' };
    case 'failed': return { tone: 'error', chip: t('set.error'), line: t('set.backupFailed'), next: /schreiben|writ/i.test(message) ? t('set.backupFailedRights') : t('set.backupFailedGeneric'), details: message };
    default: return { tone: 'warn', chip: t('set.notSetUp'), line: t('set.backupNoDir'), next: t('set.backupNoDirNext'), details: message };
  }
}

/** Das zweite Ziel des Backups (nur wenn es eingerichtet ist), sonst null. */
export function copyInfo(b) {
  const c = b && b.copy;
  if (!c || c.state === 'off') return null;
  const at = c.lastAt ? fmtDate(c.lastAt) : '';
  if (c.state === 'ok') return { tone: 'ok', chip: t('set.ok'), line: t('set.copyOk', { at }), next: '', details: '' };
  if (c.state === 'failed') return { tone: 'error', chip: t('set.error'), line: t('set.copyFailed') + (at ? ' ' + t('set.copyLastOk', { at }) : ''), next: t('set.copyFailedNext'), details: c.message || '' };
  return { tone: 'info', chip: t('set.planned'), line: t('set.copyNone'), next: '', details: '' };
}

/** Der woechentliche Wiederherstellungstest des Backups (nur wenn der Server ihn meldet), sonst null. */
export function restoreInfo(b) {
  const r = b && b.restoreTest;
  if (!r) return null;
  const at = r.lastAt ? fmtDate(r.lastAt) : '';
  if (r.state === 'ok') return { tone: 'ok', chip: t('set.ok'), line: t('set.restoreOk', { at }), next: '', details: '' };
  if (r.state === 'failed') return { tone: 'error', chip: t('set.error'), line: t('set.restoreFailed', { at }), next: t('set.restoreFailedNext'), details: r.message || '' };
  return { tone: 'info', chip: t('set.planned'), line: t('set.restoreNone'), next: '', details: '' };
}

/** Die technischen Werte aus /api/about als fertige Texte. */
export function aboutValues(a) {
  const built = a && a.built ? fmtDate(a.built) : '';
  return {
    version: a ? `JulOS ${a.version}` : '',
    build: a ? [a.commit, built].filter(Boolean).join(' · ') : '',
    transfer: a && a.engines ? (a.engines.stream ? t('set.transferVideo', { encoder: a.engines.encoder || 'H.264' }) : t('set.transferNone')) : '',
    backup: backupInfo(a && a.backup),
    copy: copyInfo(a && a.backup),
    restoreTest: restoreInfo(a && a.backup),
    repository: a ? a.repository : '',
  };
}
