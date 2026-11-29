// Die Bilder der README (docs/screenshots/README.md). Laeuft nur ueber deploy/dev/screenshots.sh, in zwei Schritten:
// "setup" richtet das Konto und die erfundenen Daten ein (danach meldet das Skript die Agenten an und setzt das Hintergrundbild im Ziel-Desktop),
// die Ablaeufe "shot ..." machen je ein Bild nach /out/screenshots. Alles mit Wegwerf-Werten des Test-Stacks; die Namen sind erfunden.
import { test, expect } from '@playwright/test';
import { mkdirSync, writeFileSync } from 'node:fs';
import { RDP, SSH, newPassword, nextCode, saveState, markStep, totp } from './helpers.mjs';

const SHOTS = '/out/screenshots';
const AUTH = '/out/auth.json';
const API = { 'X-JulOS': '1', Origin: 'http://127.0.0.1:8080' };
const WIDE = { viewport: { width: 1440, height: 900 } };
const PHONE = { viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true, deviceScaleFactor: 2 };

/** Eine Seite mit der Anmeldung aus "setup", englisch, hell oder dunkel (Vorgabe "System" folgt dem Browser). */
async function open(browser, options, scheme = 'light') {
  const context = await browser.newContext({ ...options, colorScheme: scheme, storageState: AUTH });
  await context.addInitScript(() => { localStorage.setItem('pd.lang', 'en'); localStorage.setItem('pd.dk.ws.remember', 'false'); });
  const page = await context.newPage();
  const errors = [];
  page.on('pageerror', (e) => errors.push(e.message));
  return { context, page, errors };
}

/** Das Bild erst, wenn nichts mehr laedt und keine Meldung (Toast) mehr steht. */
async function shot(page, name) {
  await page.waitForLoadState('networkidle', { timeout: 5000 }).catch(() => {});   // offene Sitzungen (WebSocket) halten das Netz nicht wach, Abfragen alle paar Sekunden schon
  await page.waitForTimeout(1200);                                       // Einblendungen und Schatten fertig
  await expect(page.locator('.dk-toast, .m3-snack.show, .sv-toast.show, #secHint:visible')).toHaveCount(0, { timeout: 15_000 });
  await page.screenshot({ path: `${SHOTS}/${name}.png` });
}

/** Wie viel Bild die Sitzung zeigt (wie in e2e.spec.mjs): Anzahl Farben und hellster Wert der groessten Zeichenflaeche. */
const picture = (page) => page.evaluate(() => {
  const probe = document.createElement('canvas'); probe.width = 48; probe.height = 27;
  const g = probe.getContext('2d', { willReadFrequently: true });
  let best = { colors: 0, max: 0 };
  for (const c of document.querySelectorAll('.sv-display canvas')) {
    if (c.width < 200 || c.height < 100) continue;
    g.clearRect(0, 0, 48, 27); g.drawImage(c, 0, 0, 48, 27);
    const d = g.getImageData(0, 0, 48, 27).data, seen = new Set(); let max = 0;
    for (let i = 0; i < d.length; i += 4) { seen.add(((d[i] >> 4) << 8) | ((d[i + 1] >> 4) << 4) | (d[i + 2] >> 4)); max = Math.max(max, d[i], d[i + 1], d[i + 2]); }
    if (seen.size > best.colors) best = { colors: seen.size, max };
  }
  return best;
});
const waitForPicture = (page) => expect.poll(async () => { const p = await picture(page); return p.max > 10 && p.colors >= 8; }, { timeout: 60_000, intervals: [500] }).toBe(true);

/** Knopf antippen; mit gespeichertem Passwort kommt meist kein Dialog, sonst "Verbinden". */
async function start(page, button) {
  await button.click();
  if (await page.locator('#startDlg').isVisible({ timeout: 2500 }).catch(() => false)) await page.click('#startGo');
}
/**
 * Die Oberflaeche seit Punkt 11 bis 22 (wie in e2e.spec.mjs): keine Startseite und keine Kacheln. Die Verbindungen stehen in der App "Connections" (Menue "Apps"),
 * die Hosts in der App "Hosts" (Menue "Hosts"), die Dateien in "Files" (Menue "Dateien"). Menue und Eintrag werden bei einem neu aufgebauten Menue noch einmal geoeffnet.
 */
async function openApp(page, menu, name) {
  await expect(async () => {
    await page.locator(`#desktop [data-menu="${menu}"]`).click();
    await page.locator('#desktop .dk-menu').getByRole('menuitem', { name }).first().click({ timeout: 3000 });
  }).toPass({ timeout: 20_000 });
}
/** Die App Connections nach vorn: ueber das Menue "Apps"; steht eine Sitzung vorn, zeigt die obere Leiste deren Menues, dann ueber die Kachel im Dock (Modus "immer", siehe dockAlways) */
async function openConnections(page) {
  if (await page.locator('#desktop [data-menu="Apps"]').count()) await openApp(page, 'Apps', /^(Connections|Verbindungen)/);
  else await page.locator('#desktop .dk-dock .dk-di').filter({ has: page.locator('.dk-tip', { hasText: /^(Connections|Verbindungen)$/ }) }).first().click();
  await expect(page.locator('#desktop .dk-win .dk-row').first()).toBeVisible();
}
/** Der Knopf "Connect" oder "Open" in der Zeile einer Verbindung (die App Connections muss offen sein) */
const rowGo = (page, name) => page.locator('#desktop .dk-win .dk-row', { hasText: name }).first().locator('[data-conn]');
/** Verbindung wie ein Benutzer starten: App Connections, Zeile, Knopf */
async function startConnection(page, name) { await openConnections(page); await start(page, rowGo(page, name)); }
/** Der Dock bleibt sichtbar (Modus "immer"): auf den Bildern steht die Insel, nicht ein versteckter Dock */
const dockAlways = (page) => page.request.put('/api/settings/appearance', { headers: API, data: { value: { dock: { mode: 'always' } } } });

/** Fenster am Titel an den linken oder rechten Rand ziehen (rastet als Haelfte ein). */
async function snap(page, win, side) {
  const bar = await win.locator('.dk-wt').first().boundingBox();
  await page.mouse.move(bar.x + bar.width / 2, bar.y + bar.height / 2);
  await page.mouse.down();
  await page.mouse.move(side === 'left' ? 200 : 1240, 400, { steps: 8 });
  await page.mouse.move(side === 'left' ? 1 : 1439, 450, { steps: 8 });
  await page.mouse.up();
}

test('setup', async ({ page, context }) => {
  test.setTimeout(240_000);
  mkdirSync(SHOTS, { recursive: true });
  page.on('pageerror', (e) => console.log('pageerror: ' + e.message));      // ein Fehler der Seite soll im Lauf zu sehen sein, nicht nur ein Zeitablauf
  const user = 'alex', password = newPassword();
  await page.goto('/');
  await page.fill('#setupCode', process.env.E2E_SETUP_CODE || '');
  await page.fill('#setupUser', user);
  await page.fill('#setupPw', password);
  await page.fill('#setupPw2', password);
  await page.click('#setupForm button[type=submit]');
  await expect(page.locator('#setupSecretForm')).toBeVisible();
  const secret = (await page.locator('#setupSecret').textContent()).trim();
  await page.fill('#setupTotp', totp(secret));
  await page.click('#setupSecretForm button[type=submit]');
  await expect(page.locator('#desktop')).toBeVisible();
  markStep(Math.floor(Date.now() / 30000));
  await context.storageState({ path: AUTH });
  saveState({ user, password, secret });

  const ok = async (res, what) => { expect(res.status(), what + ': ' + (await res.text())).toBeLessThan(300); return res.json().catch(() => ({})); };
  await ok(await page.request.post('/api/auth/step-up', { headers: API, data: { code: await nextCode(secret) } }), 'step-up');
  await ok(await page.request.put('/api/settings/lang', { headers: API, data: { value: { lang: 'en' } } }), 'lang');
  await ok(await page.request.put('/api/security/proxies', { headers: API, data: { entries: ['127.0.0.1'] } }), 'proxies');   // der Browser ist hier der einzige "Proxy"

  // Hosts und Verbindungen: "workstation" und "nas" sind die Wegwerf-Ziele des Stacks unter erfundenen Namen (screenshots.override.yaml), der Medienserver ist eine Dokumentationsadresse ohne Ziel
  const ws = (await (await page.request.get('/api/hosts')).json()).hosts[0];
  await ok(await page.request.put('/api/hosts/' + ws.id, { headers: API, data: { name: 'Workstation' } }), 'rename');
  const nas = await ok(await page.request.post('/api/hosts', { headers: API, data: { name: 'nas' } }), 'host nas');
  const media = await ok(await page.request.post('/api/hosts', { headers: API, data: { name: 'Media server' } }), 'host media');
  const add = async (data) => ok(await page.request.post('/api/connections', { headers: API, data }), data.name);
  await add({ name: 'Workstation', kind: 'desktop', host: 'workstation', username: RDP.user, password: RDP.password, hostId: ws.id });
  await add({ name: 'nas', kind: 'terminal', host: 'nas', port: Number(SSH.port), username: SSH.user, password: SSH.password, hostId: nas.id });
  await add({ name: 'Media server', kind: 'desktop', host: '192.0.2.30', username: 'media', hostId: media.id });
  await ok(await page.request.put(`/api/hosts/${nas.id}/login`, { headers: API, data: { user: SSH.user, password: SSH.password } }), 'nas login');

  // Einrichtungscodes der Agenten: screenshots.sh meldet damit je einen Host-Agenten im Ziel an
  const code = async (id) => (await ok(await page.request.post(`/api/hosts/${id}/agent/code`, { headers: API }), 'agent code')).code;
  writeFileSync('/out/agent-codes', `workstation=${await code(ws.id)}\nnas=${await code(nas.id)}\n`);

  // Einmal verbinden: startet die Sitzung im Ziel-Desktop (das Skript setzt danach ihr Hintergrundbild) und fuellt "zuletzt benutzt"
  // Text im DOM statt auf der WebGL-Flaeche (Eingabeaufforderung lesbar); Fenster nicht wiederherstellen, sonst liegt das Terminal ueber den Kacheln
  await context.addInitScript(() => { localStorage.setItem('pd.termGl', 'false'); localStorage.setItem('pd.dk.ws.remember', 'false'); });
  await page.goto('/?desktop');
  await startConnection(page, 'nas');
  await expect(page.locator('.sv-terminal .xterm-rows')).toContainText(/[$#] *$/m, { timeout: 30_000 });
  await page.goto('/?desktop');
  await startConnection(page, 'Workstation');
  await waitForPicture(page);
});

test('shot shell-wide-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, WIDE);
  await dockAlways(page);
  await page.goto('/?desktop');
  await openConnections(page);
  await expect(page.locator('#desktop .dk-win .dk-row', { hasText: 'Workstation' })).toBeVisible();
  await page.waitForTimeout(1500);
  await shot(page, 'shell-wide-light');
  expect(errors).toEqual([]);
  await context.close();
});

test('shot desktop-wide-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, WIDE);
  await dockAlways(page);
  await page.goto('/?desktop');
  await startConnection(page, 'Workstation');
  await waitForPicture(page);
  // im Ziel-Desktop ein Terminal oeffnen (Strg+Alt+T, Einstellung des Test-Desktops), damit das Bild nicht leer ist
  const canvas = await page.locator('.sv-display canvas').first().boundingBox();
  await page.mouse.click(canvas.x + canvas.width * 0.7, canvas.y + canvas.height * 0.6);
  await page.keyboard.press('Control+Alt+t');
  await page.waitForTimeout(3000);
  await page.keyboard.type('ls /usr/share/backgrounds/xfce');
  await page.keyboard.press('Enter');
  await page.mouse.move(canvas.x + canvas.width * 0.85, canvas.y + canvas.height * 0.3);
  await page.waitForTimeout(2500);
  await shot(page, 'desktop-wide-light');
  // das Terminal wieder schliessen: es ist so breit wie dieses Bild und ragte am Handy ueber den Rand
  await page.keyboard.type('exit');
  await page.keyboard.press('Enter');
  await page.waitForTimeout(1500);
  expect(errors).toEqual([]);
  await context.close();
});

test('shot hosts-wide-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, WIDE);
  await page.goto('/?desktop');
  await openApp(page, 'Hosts', /^(Manage hosts|Hosts verwalten)/);
  await expect(page.locator('#desktop .dk-win .hl-row', { hasText: 'nas' }).first()).toBeVisible();
  await page.waitForTimeout(3000);
  await shot(page, 'hosts-wide-light');
  expect(errors).toEqual([]);
  await context.close();
});

test('shot files-wide-dark', async ({ browser }) => {
  const { context, page, errors } = await open(browser, WIDE, 'dark');
  await page.request.put('/api/settings/files', { headers: API, data: { value: { view: { mode: 'list' } } } });   // Liste (Vorgabe), falls ein frueherer Lauf etwas anderes gemerkt hat
  await page.goto('/?desktop');
  await openApp(page, 'Dateien', /^(Open Files|Dateien öffnen)/);
  await page.locator('.f-tn[role=treeitem]', { hasText: 'Home' }).first().click();
  await page.locator('.f-row', { hasText: 'Photos' }).first().dblclick();
  await page.locator('.f-row', { hasText: '2026 Summer' }).first().dblclick();
  await page.locator('.f-row', { hasText: 'IMG_20260703' }).dblclick();    // Vorschau des Fotos
  await page.waitForTimeout(2500);
  await shot(page, 'files-wide-dark');
  expect(errors).toEqual([]);
  await context.close();
});

test('shot phone-home-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE);
  await page.goto('/?phone');
  await expect(page.locator('#mobile').getByText('Continue', { exact: false }).first()).toBeVisible();
  await shot(page, 'phone-home-light');
  expect(errors).toEqual([]);
  await context.close();
});

test('shot phone-desktop-light', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE);
  await page.goto('/?phone');
  await page.locator('#mobile').getByText('Connections', { exact: true }).last().click();
  await page.waitForTimeout(1500);                                       // Seitenwechsel fertig (sonst faengt die Buehne den Tipp ab)
  await start(page, page.locator('#mobile [data-conn]:visible').filter({ hasText: 'Workstation' }).first());
  await waitForPicture(page);
  // Das Handy zeigt den Desktop in Handy-Groesse: warten, bis der ferne Desktop hochkant ist (die Sitzung lief vorher breit im Desktop-Bild);
  // bleibt er breit, schlaegt der Lauf fehl, statt ein falsches Bild zu machen
  await expect.poll(() => page.evaluate(() => {
    const c = [...document.querySelectorAll('.sv-display canvas')].find((x) => x.width > 200 && x.height > 100);
    return c ? c.height / c.width : 0;
  }), { timeout: 30_000, message: 'the remote desktop did not take the size of the phone' }).toBeGreaterThan(1);
  await page.waitForTimeout(3000);
  await shot(page, 'phone-desktop-light');
  expect(errors).toEqual([]);
  await context.close();
});

/** Tippt in ein SSH-Terminal, sobald die Eingabeaufforderung steht. */
async function typeInTerminal(page, lines) {
  const rows = page.locator('.sv-terminal .xterm-rows').last();
  await expect(rows).toContainText(/[$#] *$/m, { timeout: 30_000 });
  await page.locator('.sv-terminal .xterm-screen').last().click();      // Fokus ins Terminal (am Handy oeffnet das die Eingabe)
  for (const line of lines) { await page.keyboard.type(line); await page.keyboard.press('Enter'); await page.waitForTimeout(400); }
}

test('shot terminal-wide-dark', async ({ browser }) => {
  const { context, page, errors } = await open(browser, WIDE, 'dark');
  await context.addInitScript(() => localStorage.setItem('pd.termGl', 'false'));
  await dockAlways(page);
  await page.goto('/?desktop');
  await startConnection(page, 'nas');
  await typeInTerminal(page, ['cd Photos && ls -lh *', 'df -h /config | tail -1']);
  await snap(page, page.locator('.dk-win[aria-label="nas"]'), 'right');
  await page.waitForTimeout(1500);
  await startConnection(page, 'Workstation');                            // ein Desktop oeffnet in ganzer Flaeche: die Fenstertaste "Restore" macht ihn zum Fenster, das dann einrastet
  await waitForPicture(page);
  await page.locator('#dkWinCtl').getByRole('button', { name: /^(Restore|Wiederherstellen)/ }).click();
  await snap(page, page.locator('.dk-win[aria-label="Workstation"]'), 'left');
  await page.locator('.dk-win[aria-label="nas"] .dk-wt').click();          // das Terminal wieder nach vorn holen
  await page.waitForTimeout(2500);
  await shot(page, 'terminal-wide-dark');
  expect(errors).toEqual([]);
  await context.close();
});

test('shot phone-terminal-dark', async ({ browser }) => {
  const { context, page, errors } = await open(browser, PHONE, 'dark');
  await context.addInitScript(() => localStorage.setItem('pd.termGl', 'false'));
  await page.goto('/?phone');
  await page.locator('#mobile').getByText('Connections', { exact: true }).last().click();
  await page.waitForTimeout(1500);
  await start(page, page.locator('#mobile [data-conn]:visible').filter({ hasText: 'nas' }).first());
  await typeInTerminal(page, ['ls Photos Documents Backups', 'cat Documents/Notes.md']);
  await shot(page, 'phone-terminal-dark');
  expect(errors).toEqual([]);
  await context.close();
});
