# Development

## Test instance (use it for every change)

```bash
deploy/dev/up.sh        # builds the server, starts PostgreSQL, the server and two throwaway targets (SSH, RDP desktop)
deploy/dev/test.sh      # runs all tests against the test instance (PostgreSQL, the throwaway targets)
deploy/dev/smoke.sh     # walk-through on the running instance: setup, login, windows, launch, photo upload, log (resets the database)
```

- The server is on `http://127.0.0.1:18080`, PostgreSQL on `127.0.0.1:45432` (both only local).
- `up.sh` generates random throwaway credentials in `deploy/dev/.env` on first run. The file is not in the repository.
- The SSH target is reachable from the server container as `test-ssh:2222` with user `tester` and the password `DEV_TARGET_PASSWORD` from `deploy/dev/.env`, and for the tests on `127.0.0.1:42222` (local only; `JULOS_TEST_SSH`, set by `test.sh`). The SSH tests (`RealSshTests`, `RemoteHttpTests` terminal tests) run the real SSH client against it; without `JULOS_TEST_SSH` they are skipped.
- The RDP target is an xrdp + XFCE desktop (`rdp-target:3389`, throwaway login `ubuntu` / `ubuntu`, no published port). It behaves like the Linux VM, including reusing a disconnected session when you connect again.
- The test desktop has sound and a microphone: PipeWire is started in the session by `deploy/dev/rdp-target/julos-audio.sh` (autostart; a real VM has systemd for that) and `pipewire-module-xrdp` adds the devices `xrdp-sink` and `xrdp-source`. It takes a few seconds after the first login of a fresh container before audio works. `deploy/dev/play-tone.sh` plays a 440 Hz tone in the session and `deploy/dev/record-mic.sh` records the microphone to stdout (both are run with `docker exec -i -u ubuntu <rdp-target> bash -s < script`).
- The test desktop also runs the real agent and clipboard helper from `tools/` (autostart when a session logs in), and shares a folder with the server (`/uploads` there, `~/julos-uploads` in the desktop), like the live setup. The server runs as the desktop user (`user: "1020:1020"`).
- The RDP target gets `/dev/fuse` and `SYS_ADMIN` (throwaway container, local only) and has `fuse3`: xrdp mounts the files of a client's clipboard through FUSE, which the clipboard tests for files need. xrdp's `chansrv` keeps the capabilities of the last connected client, so after a client that did not ask for files it offers no file streaming until it restarts (`docker restart` of the target, or a new session); see [CLIPBOARD.md](CLIPBOARD.md).
- Codex runs in its own container (`codex`, built from `deploy/codex/Dockerfile`, as live; [CODEX-SIDECAR.md](CODEX-SIDECAR.md)): the server talks to it only through the socket volume (`JULOS_CODEX_SOCKET`, `group_add: ["10002"]`), its `/data` is a throwaway `tmpfs`. To see the separation: Settings, *KI*, turn AI and the ChatGPT account on; the card says *Läuft im eigenen Container* and the self-test runs by itself (button *Selbsttest jetzt*). For a red result, copy the canary word into the container by hand: `docker compose -f deploy/dev/compose.yaml exec julos cat /data/ai/canary`, then write it into a file under `/home/codex` with `docker compose -f deploy/dev/compose.yaml exec codex sh -c 'echo WORD > /home/codex/planted.txt'`; remove the file afterwards. No ChatGPT sign-in is needed for the self-test.
- Stop with `docker compose -f deploy/dev/compose.yaml --env-file deploy/dev/.env down` (add `-v` to also drop the database).

## Testing the agent link (agent on another machine)

The default test instance shares a folder between server and desktop, so it uses the Unix socket. To check the outbound link, run a **second compose project** (own name and ports; do not touch
`julos-dev`) whose server does **not** share the folder (`JULOS_AGENT_SOCKET` pointing nowhere, no shared volume) and whose `rdp-target` has none either:

1. start it, set up a throwaway account, add a desktop connection to `rdp-target` (it lands on your default host), connect once (this starts the agent in socket mode);
2. in the host dialog (Hosts view, edit the host) choose **Agent einrichten**; in the desktop container, as the desktop user and with `DISPLAY=:10`, download the files from `http://<server>:8080/agent-files/` and run
   `bash install-linux-agent.sh --server http://<server>:8080 --code CODE --allow-http` (it forwards to `install-agent.sh --desktop`; as the desktop user, no root needed without `--allow`) (`--allow-http` is only for this plain-HTTP test network);
3. reconnect in the browser: the window bar, the launcher, the photo button and "Bild aus der VM holen" now work over the link; the host dialog shows **Agent verbunden**.

`AgentLinkTests` (enrolment, tokens, routing, transfers with a fake agent in memory) run with `deploy/dev/test.sh`.

## First start and accounts on the test instance

On a fresh database the server logs a one-time **setup code**:

```bash
docker compose -f deploy/dev/compose.yaml --env-file deploy/dev/.env logs julos | grep "Setup-Code"
```

The setup screen (and `POST /api/setup/begin` + `/api/setup/finish`) creates the first account. After that setup is closed.
Recovery on the server console (passwords are typed in the terminal, never passed as arguments):

```bash
docker compose -f deploy/dev/compose.yaml --env-file deploy/dev/.env exec -it julos dotnet JulOS.dll user list
docker compose -f deploy/dev/compose.yaml --env-file deploy/dev/.env exec -it julos dotnet JulOS.dll user passwd NAME
```

`add`, `passwd`, `totp` (new authenticator and recovery codes), `logout` and `remove` are available too. While signed in, the password and the authenticator can also be changed in the app (phone: Profil, desktop: Einstellungen), see [ARCHITECTURE.md](ARCHITECTURE.md).

The QR code of the authenticator secret comes from `wwwroot/qr.js` (byte mode, error correction M, versions 1 to 10). It is checked by `tests/frontend/qr.test.mjs` (Reed-Solomon vector, structure, format bits) and was additionally decoded with OpenCV's QR reader for every version 1 to 10 and for a screenshot of the real dialog (a throwaway venv, not part of the repo).
To start over: `docker compose -f deploy/dev/compose.yaml --env-file deploy/dev/.env down -v`.

## The browser client

`src/JulOS.Frontend/wwwroot` holds the client (plain ES modules, no build step): `shell.js` is the account and home part (setup, login,
connection list, devices), `app.js` is the remote view (one `RemoteSession` per open session: display, touch, keyboard routing, key bar, window bar; the shared dialogs, colours and the hidden input field live there too), `sessions.js` is the session contract and manager (see [SESSIONS.md](SESSIONS.md)), `terminal.js` / `terminal-session.js` the native SSH terminal (see ARCHITECTURE.md), `stream.js` the desktop picture client (WebCodecs), `mouse.js` the mouse input, `lib/xterm` the unmodified xterm.js. After changing it, `deploy/dev/up.sh` rebuilds the image; then open `http://127.0.0.1:18080` in a browser (phone
size in the browser's device mode). A fresh database starts at the setup screen; the setup code is in the server log (see above).
On a wide screen (at least 1000 px at load) `shell.js` loads `desktop.js` and `desktop.css` and shows the desktop; with a mouse (`pointer: fine`) as is, on a touch tablet (`pointer: coarse` without `fine`) in its touch variant `html.dk-touch` ([SHELL-UMBAU.md](SHELL-UMBAU.md) item 8, rule in `shell-pick.js`). It shows the desktop
interface instead of the phone home: menu bar, dock, launcher, one window per JulOS app (Connections, Hosts, Files, System, Settings) and one window per open session (each `RemoteSession` of `app.js` mounts its own view into its window; the Desktop menu tiles or cascades the session windows; the engines are untouched). The key bar and the window bar of the phone layout are not shown there (CSS only, nothing removed; on the tablet the key bar stays at the bottom of each session window): while the session window is in front, the top bar shows its menus instead of the normal ones (`desktop-remote.js`): the connection name (reconnect, send text, end), **Tasten** (Esc, Tab, Windows key, Ctrl+Alt+Del, hold Ctrl/Alt/Shift/Win for the next key, F1 to F12), **Kombinationen** (the editable "Combos" row, same storage `pd.rows4` as the phone key bar, with add/edit/reset), **Ansicht** (zoom, fit to window, maximise, full screen) and, for desktops with an agent, **Fenster** (program mode, start program, the VM's window list). They only call hooks that `app.js` exports as `remoteApi`, so the actions are the key bar's own. **Keyboard:** in the desktop layout every key goes to the remote window while it is the active window, with no keyboard button or mode: `app.js` takes the focus for its hidden input field on the first key (also when a button, menu bar, dock or title bar had the focus) and handles that key itself, so it is not lost; Tab, Esc, arrows, F keys and Ctrl/Alt combinations go to the target (browser shortcuts that cannot be intercepted stay with the browser, Ctrl+Shift+V pastes the local clipboard). Keys are left alone when the focus is in a real text field (launcher search, a dialog field, a menu) or when a menu, the launcher or a dialog is open; with a shell window in front they go nowhere. `desktop.js` gives the focus back after clicks on the remote window, window changes, and when a menu, launcher or dialog closes (`syncKeys`), and mouse presses on buttons, bar, dock and title bars do not take it away. The title bar of the window shows a "Tastatur" tag and a frame while it has the keys; the chip in the top bar says "Tastatur → <name>" or "Tastatur → keins". To test in a browser pane that reports no fine pointer, add `&hwkb` to the address.
The desktop remembers its windows per device (`localStorage`: `pd.deviceId`, `pd.dk.ws.remember`, `pd.dk.ws.reconnect`; the server side is `/api/workspaces`, see [MULTI-SCREEN.md](MULTI-SCREEN.md#workspace-in-the-interface)); to start from scratch use Settings, Windows of this device, Forget this device, or delete `pd.deviceId`.
The dock has three modes (setting `appearance`, field `dock.mode`, per user on the server; an old `localStorage` `pd.dockMode` moves there once, see [APPEARANCE.md](APPEARANCE.md)) and three sizes: `auto` (default: hidden, appears when the mouse rests 0.3 s in the bottom 6 px of the screen, hides 0.7 s after it leaves, windows use the full height), `always` and `toggle` (a small knob collapses it); chosen in Einstellungen or with a right click on the dock. Folded (mode `auto` or collapsed) the dock is a row of thin pills, one per window (`desktop-pills.js`); window snapping, keyboard and the mouse buttons 4 and 5 are in `desktop-wm.js` (pure parts `desktop-snap.js`, `desktop-keys.js`, see [MULTI-SCREEN.md](MULTI-SCREEN.md)). The phone never loads these two files. `?desktop` forces the desktop view, `?phone` the phone view and `?tablet` acts as a touch tablet (touch variant, the *Tablet* setting applies)
(useful in a browser whose pointer is not reported as "fine"). The Files window (`desktop-files.js`, read-only: browse, search by name, download; one root folder, see ARCHITECTURE.md) and the system overview (CPU, RAM, disk, network tiles in the System app, `GET /api/system/overview`, see ARCHITECTURE.md for what it measures) is real. Docker has no backend yet and is only
shown as "bald verfügbar" (design notes in `IDEAS.md`). Services, Caddy and DDNS are real but **off by default** ([MODULES.md](MODULES.md)): `modules.js` (data, templates and texts, tested in `tests/frontend`), `widgets.js` and `widgets.css` (service tiles and their form, shared by desktop and phone), `heimnetz.js` (the "Heimnetz" card with its traffic light), `desktop-modules.js` (the windows, loaded on first open; dock, launcher and menu entries appear only when `GET /api/modules` says the module is on) and `mobile-modules.js` (cards on Dienste, details in a bottom sheet).
The desktop has a light and a dark colour scheme (Hell / Dunkel / System, the same choice as on the phone, kept in the server setting `theme.scheme`): all colours in `desktop.css` are variables, the dark scheme only overrides the values that differ. Add a colour to both blocks, never as a literal in a rule; `tests/frontend/theme-css.test.mjs` enforces this and checks WCAG AA contrast. Details in [THEME.md](THEME.md).
On every other screen (phone, tablet, narrow window) `shell.js` loads `mobile.js`, `m3.css` and `mobile.css`: the phone shell in Material 3 style with a bottom
navigation bar (Home, Verbindungen, Hosts, Profil), bottom sheets for add, edit and start (the existing dialogs, restyled and with segmented buttons for
kind and engine) and a snackbar. `m3.css` holds the design tokens (colour roles computed from one seed colour with `oklch(from ...)` and `light-dark()`, shape,
type, motion, density) and the components, `mobile.css` the screens. The seed colour and Hell/Dunkel are the same settings `app.js` uses (`pd.seed`, `pd.scheme`),
so the remote view's own colours follow. `?classic` shows the old plain list instead (fallback for testing). The remote view is not touched: connecting hides
the shell, leaving shows it again. Real data: user name, saved connections, devices and sessions, and the server card only if `GET /api/system/overview`
answers (an adapter in `mobile.js` reads `cpuPercent`, `memoryUsed/Total`, `diskUsed/Total`, ...; a 404 hides the card for five minutes). Kept on the device only
(localStorage `pd.m.*`): favourites, how often and when a connection was started (for "Meine Favoriten" and "Aktivitäten"), the default engine for new desktops.
Pages without content are not shown (no Monitoring; Server only with load data or hosts). Profil is the settings page: groups from `settings.js` (title, one line of help, rows with label, explanation and one control; the same groups in the desktop settings window, see [MOBILE-UX.md](archive/MOBILE-UX.md)). The building blocks of every page are in `m3.css` and shown on the living page `docs/ui-kit.html` (open it through `python3 -m http.server 8123 --bind 127.0.0.1` in the repo root). Test it at 375x812 and 412x915, light and dark.
(useful in a browser whose pointer is not reported as "fine"). Docker has no backend yet and is only
shown as "bald verfügbar" (see `IDEAS.md`); Caddy and DDNS see the line above.
On a wide screen with a mouse the remote picture is requested 1:1 in device pixels (zoom 1, shown at exactly 1 / `devicePixelRatio`); the phone keeps 0.8. A browser that does not report a fine pointer (some test panes) gets 0.8: set `localStorage` `pd.k` to `1` to see the PC rendering.
The display tests run against your own compose project with `JULOS_DEV_NETWORK=my-ui_default deploy/dev/test-display.sh`.
`deploy/dev/test-display.sh` runs the display tests (RDP client, H.264, the clipboard bridge against xrdp) in a container on the network of the test instance; with `JULOS_DEV_PROJECT=<project>` it uses another compose project's network.
The encoder selection, the libva structure layouts (`Vaapi/LayoutTests`, numbers from `layout.c` against the real libva headers: `gcc -I<libva-dev include> layout.c`), the headers of the GPU encoder and the codec strings need neither a GPU nor xrdp; one test lets ffmpeg read the headers (skipped without ffmpeg). The GPU path itself only runs on a machine with a render node: `dotnet JulOS.dll diag encoders`, see [ENCODERS.md](ENCODERS.md).
To test next to other sessions, start your own compose project with other ports and your `wwwroot` mounted over `/app/wwwroot` (no rebuild after
frontend changes), for example an override file with `ports: !override ["127.0.0.1:18280:8080"]` and `docker compose -p my-ui -f deploy/dev/compose.yaml -f override.yaml up -d`.
Cookies belong to the host name, not the port: two stacks opened as `127.0.0.1:...` in one browser overwrite each other's login, so open yours as
`my-ui.localhost:18280`.
To test a terminal change without a rebuild, mount your `wwwroot` as described above and open a Terminal connection to `test-ssh` (the server image must contain the SSH relay, so rebuild once after backend changes). A changed host key can be provoked by editing `connections.host_key` in the database; the dialog and the confirmation path are then visible.
To connect, add a Desktop connection to `rdp-target` (login `ubuntu` / `ubuntu`) and a Terminal connection to `test-ssh` port `2222`
(user `tester`, password `DEV_TARGET_PASSWORD` from `deploy/dev/.env`).

## Languages

The browser interface is available in **German (default) and English**. The choice is "Deutsch / English / System" (System follows `navigator.languages`) in the phone profile
(Profil, Aussehen) and in the desktop settings. It is stored per user on the server (setting `lang`, value `{ "lang": "de" | "en" | "system" }`, validated in `SettingsRules`,
saved through `prefs.js` like the theme) with a local copy in `localStorage` (`pd.lang`) as a fallback. A change reloads the page: the language is read once at start,
so top-level constants may call `t()`. Before sign-in, `?lang=en` (or `de`, `system`) picks the language for that device. `<html lang>` follows the language; dates, times and
numbers use `Intl` with `de-DE` or `en-GB` (`fmtDate`, `fmtTime`, `fmtDay`, `fmtNumber`, `relativeTime` in `i18n.js`).

- **Module:** `wwwroot/i18n.js` (no library, no DOM needed for the functions): `t('area.key', { name: value })` replaces `{name}`; `tp('area.key', n)` picks `area.key.one` or
  `area.key.other`; `tk('area.key')` marks a key that is resolved later (tables, lists) so the test finds it. Always write keys as string literals.
- **Dictionaries:** `wwwroot/i18n/de.js` and `wwwroot/i18n/en.js`, flat objects `key -> text`, keys grouped by area prefix (`login.`, `mobile.`, `desktop.`, `term.`, `err.`, ...).
  German is the fallback: a key missing in English shows the German text, a key missing everywhere shows nothing (never the raw key, and a warning goes to the console).
- **Static HTML** (`index.html`, `popout.html`): keep the German text in the markup and add `data-i18n="key"` (text), `data-i18n-title`, `data-i18n-aria-label`,
  `data-i18n-placeholder` or `data-i18n-alt` (attributes). `applyDom(root)` sets them; call it for a cloned `<template>` too. If the element has child elements
  (`<label>Text <input></label>`), only its first text node is replaced.
- **Server messages:** the server sends fixed German texts in `{"error": "..."}`. The browser translates the known ones in `wwwroot/i18n-errors.js`: `SERVER_TEXTS` (exact text -> key)
  and `SERVER_PATTERNS` (regular expressions for texts with values). Call `serverMsg(text)` wherever a server text is shown. Unknown texts stay as they are. The server itself does not
  change; German output is exactly as before.
- **Adding a text:** add the key to both `de.js` and `en.js` (same `{parameters}`), use `t('key')` in the code. **Adding a language:** add `i18n/xx.js`, register it in
  `DICTS`, `LANGS`, `LOCALES` and `LANG_CHOICES` in `i18n.js`, allow the value in `SettingsRules` (`Languages`) and add the files to the `SHELL` list in `sw.js` (and raise `VERSION`).
- **Test:** `node --test tests/frontend` (`i18n.test.mjs`) checks that both dictionaries have the same keys and the same parameters, that every key used in the code exists,
  that no key is unused, that the server's fixed error texts (`Error(<status>, "...")` in `src/`) are all mapped, and the fallback rules. The browser tests in `deploy/dev/e2e`
  run in German; one flow switches to English and back.
- **Not translated:** code comments, debug output (`?debug`, `console`), log lines, and the default key bar labels stored in saved layouts (they are shown translated while they are
  the unchanged default). Texts that come from the target machine or from the agent are shown as received.

## Display tests against the test desktop

`deploy/dev/test-display.sh` runs `tests/JulOS.Display.Tests` in an SDK container on the test network (`JULOS_DEV_PROJECT=<compose project>` or `JULOS_DEV_NETWORK=<network>` name another stack's network, for example `julos-xyz_default`). The integration tests (`ScreenStreamTests`) are skipped without `JULOS_TEST_RDP_HOST`; the script sets it and also plays a tone and records the microphone in the desktop in the background, which the sound test (PCM blocks arrive, loud enough) and the microphone test (a 600 Hz tone sent as the browser would arrives in the recording) check. Close any browser tab connected to the same desktop first: a second client takes the xrdp session over.

### If the display tests are red: rebuild the test desktop

Three tests need things that only a **current build** of the throwaway desktop has: `Sound_played_on_the_desktop_arrives_as_pcm` and
`The_microphone_reaches_a_program_recording_on_the_desktop` need PipeWire with `pipewire-module-xrdp` (the devices `xrdp-sink` and `xrdp-source`, started by
`deploy/dev/rdp-target/julos-audio.sh`), and `An_image_and_a_file_from_the_browser_are_taken_by_the_clipboard_of_a_real_xrdp` needs `xclip` and `/dev/fuse` (compose gives the container the device).
A container that was created before those files existed stays as it was: `docker compose up -d` does not rebuild it. All three then fail (no sound, no microphone channel, no files) although the code is fine.
Check with `docker exec julos-dev-rdp-target-1 sh -c 'which pipewire; ls /dev/fuse'` (both must print a path), and rebuild with

```bash
docker compose -p julos-dev -f deploy/dev/compose.yaml --env-file deploy/dev/.env up -d --build rdp-target
```

(`--build` makes the image, the changed compose entry recreates the container; the other services of the stack keep running. Any browser tab or test connected to the desktop drops its session.)
On a freshly started target the first seconds have no session yet: the script retries the recording until the session and PipeWire are up, so the microphone test is green on a cold target too.
To try the tests without touching the shared target, build one of your own: `docker build -t myprefix-rdp-target -f deploy/dev/rdp-target/Dockerfile .`, run it with
`--network <net> --network-alias rdp-target --shm-size 1g --device /dev/fuse --cap-add SYS_ADMIN --security-opt apparmor:unconfined` (container name containing `rdp-target`) and point
`JULOS_DEV_NETWORK=<net>` at that network. Sound and microphone themselves: [AUDIO.md](AUDIO.md).

## VNC tests

`deploy/dev/test-vnc.sh` runs the VNC tests of `tests/JulOS.Display.Tests` against throwaway TigerVNC servers: two containers of `deploy/dev/vnc-target` (Xvnc, openbox, xterm, a probe window that logs keys and clicks, a clipboard probe; one with the VNC password, one with VeNCrypt and a certificate) in a network of their own, with the test password `vnctest1`. Container and network are removed at the end; the test instance (`deploy/dev/up.sh`) is not needed and not touched. Extra arguments go to `dotnet test` (default: the namespace `JulOS.Integrations.Display.Tests.Vnc`). The unit tests of the same namespace need no container and run in `deploy/dev/test-display.sh` as well; the target tests are skipped there (`JULOS_TEST_VNC_HOST` unset). See [VNC.md](VNC.md).

## Browser tests (real browser, Playwright in Docker)

```bash
deploy/dev/e2e.sh             # builds the stack from this working folder, runs fifteen flows in Chromium, tears the stack down (about 1 minute)
E2E_KEEP=1 deploy/dev/e2e.sh  # leave the stack running afterwards (the next run starts in about 40 s); stop it with: deploy/dev/e2e.sh down
```

Nothing is needed on the host except Docker. The script runs its **own stack** in the compose project `julos-e2e`: the services of `deploy/dev/compose.yaml`
(PostgreSQL, the server built from your working folder, the SSH target, the RDP desktop) with `deploy/dev/e2e/compose.override.yaml` on top, which
publishes no port. The test runner (Playwright with Chromium, image `deploy/dev/e2e/Dockerfile`, pinned version) joins the network of the server container,
so for the browser the server is `localhost` (a secure context, like on the phone: WebCodecs and the clipboard work). It does not touch `julos-dev` or the stacks of other sessions.

Why an own stack and not the test instance: the instance is shared (`smoke.sh` and other sessions reset its database, its image can be an older build of
another branch), while the tests need a fresh database (first-time setup is one of the flows) and the code of the folder you are in. The price is a few
hundred MB of memory while it runs; the images are cached, so the start is fast. Each run drops the database of its stack (the targets stay up with `E2E_KEEP=1`).

Credentials are throwaway and live outside the repository in `~/.cache/julos-e2e` (`JULOS_E2E_STATE` changes the folder): `env` with random passwords for the
database and the SSH target (kept, because the database volume remembers its password), and the test account that each run creates itself. The RDP target
uses its fixed test login `ubuntu` / `ubuntu`.

What the flows check (`deploy/dev/e2e/tests/e2e.spec.mjs`, in this order, each builds on the earlier ones: run the whole file; a `-g` filter must include flows 1 and 2, because the account and the connections are created there, for example `deploy/dev/e2e.sh -g '[^0-9](1|2|13|14) [A-Z]'`; next to another session's run use `E2E_PROJECT=<own name> JULOS_E2E_STATE=<own folder>`, which separates stack and credentials):

1. **First-time setup and login:** setup code from the server log, account, authenticator code computed from the shown secret, new device, wrong password is refused, login with password and code.
2. **Create connections:** a desktop (RDP, engine Stream) and a terminal (SSH) through the dialog; both are still there after a reload.
3. **RDP stream shows a picture:** connect with the typed target password, wait until the canvas shows a real picture (not black, several colours) and that the screen WebSocket of the stream is open.
4. **Keyboard and mouse reach the target:** Ctrl+Alt+T opens a terminal in the VM, typed text with special characters sets its window title, a click on its maximise button maximises it (all read back through the agent's window list, i.e. from the VM itself).
5. **Native SSH terminal:** a shell prompt appears, `echo e2e-$((6*7))` prints `e2e-42`.
6. **Layouts:** `/?phone` (390x844, touch) and `/?desktop` (1280x800) load, show the saved connection and log no console errors or page errors.

Flows 7 to 12 (language, clipboard, VNC, program sessions) are described in their titles in the spec. Flows 13 to 15 are the sound and microphone flows and use a **Chromium of their own** (not the runner's default) started
with `--use-fake-device-for-media-stream` (a microphone without hardware that plays a test beep), `--use-fake-ui-for-media-stream` (the permission question is answered yes; flow 15 leaves it out and sets the permission to denied
through the browser protocol) and `--autoplay-policy=no-user-gesture-required` (flows 13 and 14 only). The target's probe service (`deploy/dev/rdp-target/clip-probe.py`) plays a tone (`POST /tone`) and records the microphone (`/record-start`, `/record-level`) inside the desktop session, so the browser container needs no Docker:

13. **Sound:** a tone played in the desktop arrives in the browser (the page is opened with `?debug`, `__pd.cur().client.audio` gives the counters): audio blocks arrive, the AudioWorklet writes samples to the output, the level is near that of the tone; the diagnosis dialog says "playback running";
    after the window is minimised the server hears "off" and nothing arrives, after it is restored the sound comes back.
14. **Microphone:** a program records in the desktop, the microphone is switched on in the menu "Sound", the desktop offers the channel and asks for sound, the recording contains the fake microphone's beep (loud samples above a threshold), the red pill is visible and can be clicked off, the diagnosis shows permission "granted".
15. **Microphone denied:** with the permission denied the menu shows the instructions for Chromium, the microphone stays off, the diagnosis shows "denied".

The VNC flow (9) also checks that the "Sound" menu of a VNC session says there is no sound instead of offering controls.

Against flakiness: every wait is a condition with a timeout (picture, agent, window title, terminal text), never a fixed sleep; each flow uses its own browser context
with the saved login; a failed flow is retried once (flow 1 is not: the account exists after the first try); the whole run has a hard limit of 480 s.
Screenshots and traces of failed flows go to `~/.cache/julos-e2e/out/results` (`npx playwright show-trace <file>/trace.zip`, in any Node setup). The run prints the load first:
the development VM has 6 cores, keep it below about 6 or the waits get slow.

Not covered: H.265 and the GPU encoder, sound and microphone with real hardware and in Safari, the clipboard and file transfer,
the files window, several simultaneous sessions, a real touch keyboard, and any other browser than Chromium. `dotnet test` and `test-display.sh` cover the engine
parts; the phone keeps its own checklist in [PHONE-TEST.md](PHONE-TEST.md). The click in flow 4 uses the position of the maximise button of a new terminal window of the test desktop
(`deploy/dev/rdp-target`); if that image gets another window manager theme or size, the position in the test has to follow.

## Build and test without Docker

```bash
dotnet build JulOS.slnx -c Release
dotnet test --project tests/JulOS.Backend.Tests/JulOS.Backend.Tests.csproj    # database tests are skipped without JULOS_TEST_DB
```

## Server settings (environment)

| Variable | Meaning |
| --- | --- |
| `JULOS_DB` | PostgreSQL connection string (required) |
| `JULOS_ALLOWED_HOSTS` | **fallback** (since 0.18 the list lives in the app, Settings, Security): comma-separated hosts the signed-in user may connect to; empty means any host the server can reach |
| `JULOS_AGENT_SOCKET` | Unix socket of the agent on the same machine, default `/uploads/.agent/agent.sock` (agents on other machines connect outbound, no setting needed; see AGENT_API.md) |
| `JULOS_UPLOAD_DIR` | shared folder for photo uploads, default `/uploads`; its disk is the one the system overview shows |
| `JULOS_FILES_ROOT` | the one folder the read-only shared-folder place of the Files app shows, default `JULOS_UPLOAD_DIR`; `off` disables that place |
| `JULOS_FILES_WRITE` | **fallback** (the switch lives in the app, Settings, Security, "Write files"): `on` allows writing on hosts over SFTP (upload, rename, move, copy, delete, new folder); default and anything else `off` (reading stays on), see [FILES.md](FILES.md) |
| `JULOS_FILES_MAX_MB` | largest file and largest operation of the Files app, default 2048 (1 to 65536) |
| `JULOS_FILES_PREVIEW_MB` | **fallback** (the limit lives in the app, Settings, Security): the biggest image or PDF the Files preview shows, default 50 (1 to 1024); see [FILES.md](FILES.md#preview-the-narrow-inline-answer) |
| `JULOS_FILES_MAX_SESSIONS` | open SFTP connections per user, default 4 (1 to 16); an unused one closes after 60 s |
| `JULOS_SERVICES`, `JULOS_CADDY`, `JULOS_DDNS` | `off` (default), `read` or `control` (Caddy has no `control` yet): the optional modules; their other settings (`JULOS_SERVICES_HOSTS`, `JULOS_CADDYFILE`, `JULOS_CADDY_ADMIN_URL`, `JULOS_CADDY_ADMIN_AUTH_FILE`, `JULOS_CADDY_TLS_CONNECT`, `JULOS_CADDY_LOG_FILE`, `JULOS_DDNS_*`) are in [MODULES.md](MODULES.md) |
| `JULOS_NETTOOLS` | `off` switches the network tools (ping, DNS, port test) off; default on, see [ARCHITECTURE.md](ARCHITECTURE.md) |
| `JULOS_SETUP_CODE` | optional fixed setup code (otherwise a random one is logged while no account exists) |
| `JULOS_MAX_SESSIONS_PER_USER` | most remote sessions (RDP and SSH together) one user may have open at once, default `8` |
| `JULOS_DRIVE_ROOT` | the one folder that connections may hand to the desktop as a drive ; empty or `off` (default) disables drive redirection; see DRIVES.md |
| `JULOS_STREAM_KEEP_SECONDS` | how long a stream (RDP) session lives on without a browser after the connection dropped, default `300`, `0` = off, at most `3600`; see SESSIONS.md |
| `JULOS_CLIP_MAX_MB` | biggest file, and biggest paste in all, the browser may send into the clipboard of the remote desktop (megabytes), default `2048`, at most `65536`; the files lie on the server's disk until pasted; see CLIPBOARD.md |
| `JULOS_CLIP_DIR` | folder for these files, default `julos-clip` in the server's temp folder (give it a disk with room: up to the limit per open session) |
| `JULOS_TRUSTED_PROXIES` | **fallback** (since 0.18 the list lives in the app, Settings, Security): networks whose `X-Forwarded-*` headers are trusted (default: private networks, with a warning) |
| `JULOS_CODEX_SOCKET` | the Unix socket of the Codex container (`/run/codex/codex.sock` in the Compose files); set, the Codex bridge runs there and is released by its self-test, unset, the program is downloaded into the data folder as before; see [CODEX-SIDECAR.md](CODEX-SIDECAR.md) |
| `JULOS_PUBLIC_URL` | **fallback** for the public address of JulOS (the issuer of the sign-in centre, `https`, no path); the app setting (Settings, Security, Anmelde-Zentrale) wins; unset = sign-in centre off, see SIGN-IN.md (the compose files do not pass it on, set it in the app) |

## Container hardening and health

The Compose files (`docker-compose.yml`, `docker-compose.image.yml`) run the server with `no-new-privileges` and `cap_drop: ALL`, and give it a health check: `dotnet JulOS.dll health` asks `/api/health` on the server's own port (the runtime image has no `curl`) and is healthy only when the database answers too (`ok: true`). `docker compose ps` shows `healthy` after the first 40 s. `/data` is a named volume (`julos-data`); the short-lived service `julos-data-init` hands it to `JULOS_UID`, and the server mounts it `nocopy` because Docker would otherwise give an empty volume the owner of the image folder (`app`) on every start and the server could not write `secret.key` there. Checked on a throwaway container: `secret.key` appears in the volume as user 1020, `healthy` within 15 s, `health` exits 1 against a wrong port. The root file system stays writable by default; `read_only: true` with a `tmpfs` for `/tmp` is in the Compose files as a commented option: start and health check were checked with it, a full run (RDP with a GPU, uploads, backup) was not. Image tags are not pinned to digests (needs a bump routine).

The image is built for amd64 and arm64 by one workflow. The SDK stage is `--platform=$BUILDPLATFORM`: restore and publish run natively on the builder and only the small runtime stage is made for arm64 (the output is plain .NET, no native packages, so it is the same for both). Not verified here: an actual arm64 build (needs the builder, the first run of the workflow shows it).

## Continuous integration

`.github/workflows/tests.yml` runs on every push to `main` and every pull request, as three jobs at the same time: `server` (the server tests against a PostgreSQL service, throwaway password set as `JULOS_TEST_DB`), `engine` (the display engine tests, `node --test tests/frontend` and `py_compile` for the agent scripts; no database) and `vulnerabilities` (`dotnet list package --vulnerable --include-transitive`; it only reports in the job summary and a warning, it never fails the build). Tests that need a real target (SSH, RDP, GPU) are skipped there; they run with `deploy/dev/test.sh` and `deploy/dev/test-display.sh`.

`.github/workflows/docker.yml` builds the image (amd64 and arm64) on every push to `main`, every tag `v*` and every pull request; only pushes to `main` and tags publish and log in to ghcr.io.

Keeping the runs short (measured on 2026-11-21 over the last 200 runs: tests about 3.6 min, image 1.5 to 2.5 min with a warm cache):

- **Documentation-only changes start nothing** (`paths-ignore`: `docs/**`, `**/*.md`, `LICENSE`; none of them is in the image, see `.dockerignore`). A tag always builds: GitHub does not apply path filters to tags.
- **A new push to the same pull request cancels its older run** (`concurrency`). Pushes to `main` and tags never cancel each other, so a release build is never aborted.
- **Only `main` writes the Docker layer cache** (`cache-to`); pull requests and tags only read it. The cache of the repository holds 10 GB; runs of tags and pull requests had filled about half of it with copies nobody reads, and once GitHub throws the layers of `main` out, the next build is cold.
- **Not done on purpose:** a NuGet cache (restore takes about 10 s and the cache space is short), native arm64 runners (the SDK stage already runs natively, QEMU is only used for the small runtime stage and its layers come from the cache), a one-platform build for pull requests (it would stop checking that the arm64 image still builds, the image job is not the long one anyway).
- Action versions stay pinned to commit SHAs. Syntax check of the workflows: `docker run --rm -v "$PWD:/repo" -w /repo rhysd/actionlint:latest`.

## Things learned from the test instance

- **A new API request or response type must be listed in `Json/AppJson.cs`** (JSON runs without reflection in the server). `dotnet test` cannot tell you if one is missing: the test host runs with reflection on, so everything works there and the real server answers 500 ("JsonTypeInfo metadata ... was not provided"). It showed only on a real run (`dotnet run` or the image). Check every new endpoint once against a running server.

- Connecting a second time to a disconnected xrdp session ("reconnected session") works, and a full picture (about 80 KB of image data) arrives about 1.3 s after connecting. The browser client hides its loading overlay as soon as the remote reports a picture size, not when the picture is "not black".
- **Black picture on the real VM came from RDP's graphics pipeline (GFX).** The VM runs xrdp 0.10 (Debian 13), which the removed Guacamole engine drove through GFX; the picture then stayed black for seconds, sometimes until a resize, and Windows hosts behave alike. The old test target (xrdp 0.9) never used GFX and so never showed it. The test target is now Debian 13 with xrdp 0.10 like the VM, and the desktop connection ran without GFX: picture after about 0.25 s on a reconnect, no resize nudge needed (with GFX: about 3.5 s and a nudge). The own engine asks for the graphics pipeline only with `JULOS_RDP_GFX=on`, see [RDPGFX.md](RDPGFX.md).
- **Reconnect storm:** two open browser windows on the same connection kicked each other out of the RDP session in turn (each automatic reconnect took the session from the other). Now only one browser connection per *session* stays open (the slot is user + connection + the session id the browser generates for each open window): a newer one with the same session id takes over and the older one gets status 777 ("session taken over") and stays quiet; other sessions, also to the same target, are untouched. Two RDP sessions to the same target and user still take the one desktop from each other (the target allows one per user); the older one then shows "taken over" instead of retrying. Automatic retries only reset their counter after a connection held for 12 s, the client gives up after 20 s without a connection, and it reconnects at once when the phone comes back after more than 4 s (a locked phone leaves a dead connection with the last picture still showing).
- A `u8` string literal such as `"\x89PNG"u8` encodes `\x89` as two UTF-8 bytes; binary signatures must be byte arrays.
- Reconnecting from the client: disconnect the old client only after detaching it (`S.client = null`). Its "disconnected" event fires at once; if the handler still sees itself as the current client it arms a retry timer that kills the fresh connection after 1.5 s, 3 s, 4.5 s. The server log shows it as three short connections (1 s, 2 s, 4 s) before one holds.
- Never cancel a pending WebSocket send with the "soft" token of a takeover: cancelling a pending `SendAsync`/`ReceiveAsync` aborts the whole socket. Only the read from the remote side is cancelled softly, sends use the hard token. Otherwise a slow browser (a phone) that is replaced mid-send gets no "Sitzung übernommen" message and just keeps a frozen picture; this was learned with the removed Guacamole relay and holds for any relay.
- **Remote size and the window bar (phone):** the remote resolution follows the stage, so anything that changes the stage height resizes the VM. The window bar is only rebuilt when the window list changed, room for it is reserved at connect, and every size change goes through `SizeGate` (`wwwroot/layoutlog.js`, tested by `tests/frontend`, run by `deploy/dev/test.sh`): ignore changes under 8 x 16 device pixels, at most one per second, only after the wanted size stayed the same for 0.4 s (debounce, `settleMs`; also the hold after a keyboard change or a focus change of the key input), at most 6 per 20 s (then 4 s pause, logged as `size-storm`). Viewport events are merged per frame, the `ResizeObserver` only counts real stage changes, and in the apps mode a program switch changes the display size only after two equal polls and at most every 8 s (a VM whose focus flips between two programs used to resize the picture on every 2 s poll). Dialogs use `dvh` (with `vh` as fallback) so they follow the keyboard and the address bar. With the on-screen keyboard the menu row "Bei Tastatur" (`pd.kbResize`, `wwwroot/kbpan.js`, tested) chooses: `pan` (default) keeps the remote resolution of the stage without keyboard (`StageBase`, `effectiveStage`), the keyboard only shrinks the visible stage and the picture is moved up (`panOffset`, `panDrag`, two fingers) so the last tapped spot stays visible; `follow` is the old behaviour, now with the debounce. `StreamDisplay.resize` keeps the old picture (stretched) until the first frame of the new size, so a resize never shows black. A feedback loop could not be reproduced with the emulated phone viewport on either engine, so the real-device diagnostics are below.
- **Layout diagnostics (`?debug`):** with `?debug` in the address (kept for the tab in `sessionStorage`) a small box on the picture shows window size, visual viewport, safe-area insets, stage, window bar and dock height, keyboard state, the number of size changes in the last 10 s (sent, reported by the VM, stage, connects) and the last sizes; more than 12 changes in 10 s show a red warning. The server log gets compact `lay`, `sendSize`, `remote-size`, `kbvisible` and `loop` lines (numbers only; `loop` is written without `?debug` too). In the Browser pane (hidden pane: layout and `ResizeObserver` only run when a screenshot renders a frame) a loop can be provoked by toggling `#topbar.hidden` between screenshots. Phone test script and how to reach the dev stack from a phone (USB and `adb reverse`, no open port): [PHONE-TEST.md](PHONE-TEST.md).
- Two instances on `127.0.0.1` with different ports share the session cookie (cookies are not port specific), so logging in to one signs the browser out of the other. Open the second one as `localhost` instead.
- Long black picture on an xrdp target, cause found: the session's `xrdp-chansrv` (channel server for clipboard, sound, drives) had died and was never restarted. On every connect xrdp then waits exactly 10 s (`xrdp.log`: "Connecting to chansrv" ... `ERROR xrdp_mm_chansrv_connect: error in trans_connect chan`) before it sends the picture, so "20 kB erreicht nach" in the server log shows about 11.5 s whatever the client does. Check: `pgrep -u "$USER" -a xrdp-chansrv` as the session user must list one process (a target in Docker runs its own chansrv as another user, so `pgrep` without `-u` is misleading). Do not use the socket `xrdp_chansrv_socket_<display>` as a test: it exists right after chansrv starts and is gone again after a client has connected, while connects stay fast. The reliable symptoms are the `ERROR ... trans_connect chan` line in `xrdp.log` and "20 kB erreicht nach" of about 11 s in the server log. Starting it by hand in the session with the session's variables (`DISPLAY`, `XRDP_SOCKET_PATH`, `XRDP_SESSION`, `XRDP_PULSE_*_SOCKET`, `XDG_RUNTIME_DIR`, `DBUS_SESSION_BUS_ADDRESS`, `XAUTHORITY`) brought the picture from 11.5 s down to 3.5 s without closing any window. A fresh login starts chansrv by itself. chansrv also died again within hours of a manual restart, cause still unknown, so `tools/install-chansrv-watch.sh` installs a watcher (autostart, no root) that restarts it after 10 s and writes every outage with time, open RDP connections and the last chansrv lines to the journal (`journalctl -t julos-chansrv-watch`). A connection that is already open does not get the channels back, reconnect once. Without chansrv the dynamic screen size also stops working.
- Selkies (tested as a picture engine, see `IDEAS.md`) registers a RandR monitor called `selkies-primary` on the X display it captures and leaves it behind when it is stopped. The window manager follows that monitor, so after the test every window maximised to the old phone size and the Claude window stayed half a screen wide. Fix: `xrandr --delmonitor selkies-primary`, then `xfwm4 --replace` (windows stay open); the agent's `screen` field is read from Gdk at start and can stay stale, the client does not use it. Any engine that attaches to a live user display has to clean up its monitor on exit.

## Layout

See [ARCHITECTURE.md](ARCHITECTURE.md). SQL migrations are numbered files in `database/`; they are embedded into the backend and applied at start-up, each once, in a transaction.

- `src/JulOS.Frontend` host: web client (`wwwroot`: PWA for the phone in Material 3 style, desktop interface with windows for wide screens with a mouse), HTTP API, WebSocket; `src/JulOS.Backend` accounts, sessions, connections (PostgreSQL); `src/JulOS.Integrations` display engine (RDP and VNC clients, H.264), SSH client and agent client; `src/JulOS.Workers` background jobs
- `tests/` (`frontend/` runs with node), `database/` (SQL migrations), `deploy/dev/` the test instance with throwaway SSH and RDP targets (see [docs/DEVELOPMENT.md](DEVELOPMENT.md); testing on a real phone: [docs/PHONE-TEST.md](PHONE-TEST.md))
- `tools/julos-agent.py` Linux agent (windows, apps, app mode, outbound link to the server), `tools/julos-clip.py` photo clipboard helper
- `tools/install-agent.sh` (and the thin `tools/install-host-agent.sh`, `tools/install-linux-agent.sh`), `tools/julos-user.sh`, `tools/make-client-cert.sh`
- `CHANGELOG.md` and `RELEASING.md` the versions and how to release one, `AGENT_API.md` the agent API, `HOSTS.md` hosts, `FILES.md` the Files app (shared folder and hosts over SFTP; the explorer rework is specified in `FILES-EXPLORER.md`), `PUSH.md` push messages without AI, `HOST-AGENT.md` the host agent for machines without a desktop (status, updates, disk health, install over SSH, confirmed actions), `ARCHITECTURE.md` the stack and security design, `MODULES.md` the optional modules Services (widgets), Caddy, DDNS and the Home network card (off by default), `caddy/Caddyfile.example`
- `.github/workflows/docker.yml` builds the image for `ghcr.io/<owner>/<repo>` (amd64 + arm64; the SDK stage runs natively, no emulation), `.github/workflows/tests.yml` runs the server tests (with PostgreSQL), the browser-logic tests and a NuGet vulnerability report

- Shift+arrows did not select on a PC, Ctrl+V pasted an old remote clipboard: not the VM, the browser client. Named keys (arrows, Home, End ...) were sent as a bare press and release, so a held Shift/Ctrl never reached the remote (check: key log shows `ff51` without `ffe1`). Ctrl+V was forwarded at once, so the local clipboard never left the browser. Now keys with held modifiers go as a chord (AltGr excluded, it produces characters), Ctrl+V / Shift+Insert wait for the `paste` event, put the text on the remote clipboard and then send the key, and the remote clipboard (Ctrl+C / Ctrl+X) is written to the local one. Test in the Browser pane with `?debug&hwkb`; the pane denies clipboard access, so the paste was tested with a synthetic `paste` event.

## How much to test

`deploy/dev/e2e.sh` runs the **core** flows (1 to 7: setup and sign-in, connections, picture, input, terminal, load without console errors, language). The others (clipboard, VNC, programs, sound, microphone, host login) carry the tag `@full` and run only with `E2E_FULL=1 deploy/dev/e2e.sh`, before big changes in those areas. Known flaky tests are deleted rather than retried; write new tests only for security-critical or pure logic.
