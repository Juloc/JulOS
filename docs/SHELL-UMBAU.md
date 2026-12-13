# Desktop shell rebuild after the owner's mockup (build plan)

Status: **plan for the build** (2026-11-27). Written by the JulOS chief chat. The owner asked for every item of the mockup comparison ([IDEAS.md](IDEAS.md), "Desktop shell after the owner's mockup") to be built, and will test the whole rebuild at once before anything goes to `main` or live. The first step, the Linux programs in the dock ([DOCK.md](DOCK.md)), is built. The owner set the direction; the chief made the detailed decisions below. If something here does not fit the code, ask the chief before choosing.

## How the work is split

The integration branch is `claude/shell-umbau`. It starts at the dock branch. Every build chat starts from it and works on its own branch. The chief reviews each branch and merges it into `claude/shell-umbau`. The owner tests the result. Only then does it go into `main` and into a release.

At most two build chats run at the same time (shared dev machine, CPU limits).

| Lane | Items | Main files |
| --- | --- | --- |
| A, windows | 1 snap thirds and chooser, 2 named workspaces, 3 immersive mode, 4 fixed resolutions | `desktop-snap.js`, `desktop-wm.js`, `desktop-workspace.js`, `desktop.js`, `app.js`, the workspace and connection rules on the server |
| B, centres | 5 launcher search, 6 control centre, 7 notification centre | `desktop.js` (launcher, menu bar), new `search.js`, `notices.js`, `desktop-centre.js` |
| C, touch (after A or B) | 8 tablet desktop, 9 phone gets the new functions | `shell.js`, `desktop*.js` (touch), `mobile.js` |

Lanes A and B both touch `desktop.js`, i18n, the CHANGELOG and `sw.js`. Keep changes there small and local; the chief resolves conflicts when merging.

Look: unchanged in this rebuild. The family style from `base` comes as its own step once `base` is ready.

## Rules for every item

- Plain JS, no framework.
- Pure logic goes in files without DOM, with tests in `tests/frontend`. No tests for plain display.
- Anything the server stores is validated in the backend, with a test for the limits.
- No shortcut that the remote needs: Alt+Tab and Alt+Space stay with the remote, Ctrl+Alt+arrows stay snap. New actions are reached by menu, button or chooser.
- Content stays out of storage: no window titles, notification texts or clipboard in localStorage or on the server, unless an item says otherwise.
- Docs, README, CHANGELOG under *Unveröffentlicht*, i18n de and en, and the service worker version and file list change in the same commit as the behaviour.

## 1. Snap layouts with thirds and a hover chooser

- **New zones** in `desktop-snap.js`:
  - `l3`, `c3` and `r3` are thirds.
  - `l23` and `r23` are two thirds.
  - The existing halves, quarters and `max` stay as they are.
- `zoneRect` computes the new zones, with tests.
- **Chooser:** hovering the maximise button of a window for 400 ms opens a small panel with these layouts:
  - halves
  - quarters
  - thirds
  - two thirds + one third, both ways
  - maximised
  Each layout is drawn as a mini grid. Clicking a cell snaps the window there, and the panel closes when the pointer leaves it. The keyboard reaches the panel too: focus the button, Enter on a long press, or the window menu entry *Anordnen …*.
- Dragging to the screen edges and Ctrl+Alt+arrows keep working as today. `snapStep` does not cycle through thirds.
- The workspace document already stores `snap`. The new zone names must pass the server check (`MULTI-SCREEN.md`, workspace rules): extend the allowed list, with a test.

**As built (lane A):**
- The thirds split at the same two lines as the two thirds (`floor(w/3)`, `floor(2w/3)`), so `l23` + `r3` and `l3` + `r23` meet exactly; the right third takes the odd pixel.
- The server had no list for `snap`, only a token pattern. It now has one (`WorkspaceRules.Zones`, same as `ZONES` in `desktop-snap.js`); an unknown zone is `invalid_doc`. `desktop-workspace.js` takes its zone list from `desktop-snap.js` instead of a copy.
- "Window menu" is the menu of a window's pill; a right click on the title bar now opens the same menu. *Anordnen …* is in it.
- Keyboard: Enter on the maximise button acts on release; released before 400 ms it maximises or restores as before, held it opens the chooser with the focus on the current zone (or the first cell). In the chooser the arrows move, Enter picks, Escape closes and returns to the button. While the chooser is open the keys do not go to a remote window.
- From a third, `Ctrl+Alt+arrows` behave as from a maximised window (left/right half, up maximise, down restore).

## 2. Named virtual workspaces

- **Limits:** up to 6 workspaces per device, each with a name of 1 to 24 characters. The default is one workspace called *Arbeitsfläche 1*.
- **Storage:** they live in the existing workspace document per device on the server.
  - The document gets `spaces: [{ id, name }]` and `current`.
  - Every window entry gets `space` (an id).
  - The server checks the ids, the count, the name length and the absence of control characters, with tests at the limits.
  - An old document without `spaces` means one workspace.
- **Switching:** a name chip in the menu bar, left of the session chip, opens a list. From it you switch, rename, add, or delete (the windows of a deleted workspace move to the first one).
- The dock's context menu has the same list.
- There is no new keyboard shortcut.
- **Moving a window:** window menu, *Auf Arbeitsfläche …*.
- **Hidden workspaces:** their windows are hidden like minimised ones. Remote sessions keep their connection (as today when minimised), and the dock and pills show only the current workspace.
- The Linux programs in the dock follow the focused session as before; a session on another workspace is not focused.
- Pure model (add, rename, delete, move, the visible windows) in `desktop-workspace.js` or a new `workspaces.js`, tested.

**As built (lane A):**
- The pure model is the new `workspaces.js` (tested); `desktop-workspace.js` writes it into the document. Ids are `ws1`, `ws2` … (first free number).
- The server is strict: more than 6, a doubled id, a name outside 1 to 24 characters (Unicode characters, so an emoji counts once), a control character, a blank name, a `current` or a window `space` that names no workspace are `invalid_doc`. Without `spaces` it drops `current` and `space`.
- Rename and delete act on the current workspace (the list switches first). Rename opens a small dialog window. Deleting needs no confirmation (nothing is lost, the windows move).
- The default name is translated: *Arbeitsfläche 1* in German, *Workspace 1* in English.
- Bringing a window of another workspace forward switches there (macOS-like), so nothing opens invisibly. A new session that takes the place of a "Reconnect" placeholder on another workspace goes there and switches with it.
- *Auf Arbeitsfläche …* also offers *Neue Arbeitsfläche*, which creates one and moves the window there without switching.
- Found while checking: an entry of any desktop submenu closed its own submenu on mouse-enter, so submenus (*Auf Arbeitsfläche …*, but also *Ton → Lautstärke*) could not be clicked with the mouse. Fixed in `menuBody` (only main-menu entries close a submenu).
- *Alle Fenster minimieren*, *Alle Fenster anzeigen*, *Sitzungen nebeneinander* and *überlappend* act on the current workspace only (added with item 4).
- A hidden window uses `visibility: hidden` instead of `display: none`, so its geometry stays readable for saving.

## 3. Immersive mode

- **What it is:** a window state for remote session windows, next to maximised and browser fullscreen. The window fills the whole page and JulOS's menu bar and dock are hidden; the browser stays in its normal window.
- **Turning it on:** in the window menu or the session's *Ansicht* menu, entry *Immersiv*, and in the hover chooser of item 1 as its own cell.
- **The way out must not depend on keys,** because the keys belong to the remote:
  - Moving the pointer to the top edge (2 px) for 400 ms slides the menu bar in, and it has a button *Immersiv beenden*.
  - On touch, a swipe down from the top edge does the same.
- Leaving the top edge hides the bar again after 1 s.
- The state is stored per device in the workspace document like `maximized`, as a new value `immersive`, which the server check allows.

**As built (lane A):**
- Immersive is offered for every connection window, also for the "Reconnect" placeholder, so it survives a reload as a placeholder too; the new session takes it over.
- Entering keeps the state before (free, snapped or maximised) and goes back to it on leaving; *Fenster wiederherstellen* or a snap zone on an immersive window first leaves immersive. Minimising leaves it.
- The VM taskbar strip in the dock is off while immersive (`taskbar()` in `app.js` returns null like in full screen), so the VM shows its own panel.
- While a window is immersive only it and dialog windows are shown. Bringing another window forward (session menu, window switch keys, a new session) leaves immersive.
- A touch tap outside the slid-in bar hides it after 1 s.

## 4. Fixed resolutions

- **The setting:** per connection, *Auflösung*. Choices:
  - *Folgt dem Fenster* (default, today's behaviour)
  - 1280×720
  - 1600×900
  - 1920×1080
  - 2560×1440
- It is stored with the connection on the server (desktop and VNC kinds only). The server allows only these values and checks them, with a test.
- **With a fixed value:**
  - The session asks for exactly that size when it connects, and sends no resize on window changes.
  - The picture is scaled to fit the window with letterboxing, keeping its proportions.
  - Pointer coordinates are mapped through the scale.
  - The display size menu (*Anzeigegröße*) is greyed out with a tooltip.
- VNC usually cannot ask for a size; there the setting only turns off resize requests and scales the picture.
- Reuse the scaling that the phone's tablet mode uses (`touch-gestures.js` `clampView`/`zoomAbout`, `app.js` `fitDisplay`) instead of a second path.

**As built (lane A):**
- The letterbox math is `letterbox` (and `parseResolution`) in `touch-gestures.js` next to `clampView`, tested; `app.js fitDisplay` uses it for the scale, and the border goes into the existing base offset of `applyPan`, so the tablet zoom (`clampView`/`zoomAbout`) and the touch mapping (`toVm` over the picture's rectangle) work unchanged. The desktop mouse subtracts the border itself and clamps a point in the border to the picture's edge.
- When the 1:1 rule of `fitDisplay` applies (scale within 2 % of one screen pixel) it keeps that scale and only the borders are computed.
- With a fixed resolution the VM taskbar is not moved into the dock (the VM keeps its panel in the picture); the strip would change the VM's size.
- The display size entries of *Ansicht* stay visible but grey, with the tooltip and a caption *Feste Auflösung …*; the keyboard bar's zoom on touch shows a short note instead of changing anything.
- The setting is in the connection dialog under the keyboard layout, for desktop and VNC.
- A resumed session (the server kept it) or a target that ignored the size at connect still has its old size; the session then asks once per connection for the fixed size (`fixedAsked`), never again, so VNC that cannot resize does not loop.
- The setting takes effect at the next connect of a session (a running one keeps what it started with).
- Found while checking: `fitDisplay` measured the stage with `getBoundingClientRect` while a new window's opening animation still scaled it (`scale(.965)`); a transform fires no resize event, so the picture stayed about 3.5 % too small until the next resize. It now uses the layout size (`offsetWidth/Height`); this also helps windows that follow the window size.

## 5. One launcher that also searches

- **One field:** the existing launcher gets one search field that searches, in this order of groups:
  - open windows: JulOS windows and, for the focused remote session, its windows from `W.list`
  - programs: JulOS apps and the Linux programs of the focused session from `W.apps`
  - connections
  - hosts
  - services (modules such as Caddy, DDNS)
  - settings rows (from a static index of the settings pages, label plus keywords, de and en)
- **No new server API:** all of this is already loaded in the page, so search stays in the browser.
- **Pure ranking** in `search.js`, tested:
  - prefix before word start before substring, ignoring case and accents
  - at most 6 hits per group
  - the arrow keys move across groups
  - Enter runs the first hit
- **Actions:**
  - a window is activated; a remote window is activated through the agent and its session window comes forward
  - a program is started
  - a connection is opened
  - a host or service opens its page
  - a settings row opens Settings at that row and highlights it for 2 s
- The menu bar search button and the existing launcher key open the same launcher.

### As built (item 5)

- `search.js` (pure, `tests/frontend/search.test.mjs`): `search(query, items)` → groups in the order windows, programs, connections, hosts, services, settings, at most 6 each; `fold` (case, accents, ß); a hit in the name beats the same kind of hit in the keywords; ties keep the given order. `flatten` and `moveSelection` for the arrow keys (they stop at the ends, no wrap). `settingsEntries(GROUPS, platform, {de, en}, t)` is the static settings index: every row with its label in both languages, its group title and a new `kw` field per row in `settings.js` (German and English keywords without umlauts). No DOM, nothing desktop-specific: the phone can use it as is.
- "The focused remote session" is the one whose programs the dock shows, else the active desktop session with an agent; its Linux programs come from `loadApps` (loaded once when the launcher opens, if the dock has not loaded them yet).
- Services are the module apps (Services/widgets, Caddy, DDNS) when the server has them on; they are not repeated under programs.
- "The existing launcher key" is the launcher button in the dock; there is no keyboard shortcut for it (none existed), and none was added.
- The quick connect entry for an address stays, after the groups.
- A settings hit scrolls only the settings pane (not with `scrollIntoView`, which also moved the whole desktop under the menu bar); the highlight survives the redraw after `/api/about`.
- Found by hand, not changed (not this item): when the test desktop's agent starts a moment after the first connect, the session keeps "no agent" until it reconnects (`startWindowBar` asks once).

## 6. Control centre

- **The button:** a menu bar button (icon *Schalter*) left of the clock opens a panel. Contents:
  - **Sound** of the focused remote session: on/off and volume. Reuse the existing *Ton* menu actions; nothing new is sent to the target.
  - **Microphone** of that session: on/off. If the browser has not granted it yet, the browser's own prompt appears and nothing else is done.
  - **Quick switches:**
    - light/dark
    - *Linux-Programme im Dock*
    - dock mode
    - *Nicht stören* (item 7)
    - the keyboard bar
  - **A short line about the focused session:** host label and connection quality. Use the existing status bar data.
- With no remote session, the sound and microphone rows are disabled with a reason.
- Every switch calls the same code as its existing place; nothing is duplicated.

### As built (item 6)

- `desktop-centre.js` draws the panel (no JulOS globals: texts, glyphs, the model and the actions are passed in, like `desktop-remote-apps.js`), so the phone's bottom sheet (item 9) can reuse it. The glue is in `desktop.js` ("Kontrollzentrum"); it opens like a menu (click beside it or Escape closes it, the keys stay out of the remote while it is open).
- Sound and microphone go through `remoteApi.audio`, `audioAct('sound' | 'mic')` and `setVolume`, the same hooks as the *Ton* menu; the volume is a slider instead of the menu's five steps (the same `setVolume`). "The focused remote session" is the active session (`Sessions.active`), which stays the last desktop session while a JulOS window has the focus, as for the *Ton* menu.
- The session line uses a new read-only hook `remoteApi.status()` (title, state text, the status bar's `perf.sample` and `LinkStats`): state, frames per second, reaction, reconnects. It is refreshed once a second while the panel is open; the rest of the panel is redrawn only after an action or when the session or sound state changes.
- Quick switches: dark calls `setTheme({ scheme })` (as the settings buttons; it sets light or dark, not "system"), *Linux-Programme im Dock* calls the new `setDockRemote`, which the settings row now uses too, the dock mode calls `setDockMode` (the dock menu's code). *Nicht stören* comes with item 7.
- **The keyboard bar switch is left out on the desktop:** the desktop layout has no keyboard bar (its keys are the *Tasten* and *Kombinationen* menus, and DEVELOPMENT.md rules out a keyboard mode). Lane C adds the switch where a key bar exists (tablet desktop, phone sheet).
- New glyphs in `icons.js`: `toggles` (the button), `moon`, `volume`, `mic`, `bell` (item 7).

## 7. Notification centre

- **Collecting:** everything that today goes through `notify()` / toast is also recorded in a list:
  - host task results
  - connection events
  - errors
  - the hints such as "trusted proxies not set"
  Each entry has a source group (*Hosts-Aufgaben*, *Verbindungen*, *System*), a time and its action button, if it had one.
- **Panel:**
  - A bell in the menu bar shows the unread count, at most "9+".
  - Its panel lists the entries grouped and newest first; an entry can be cleared, or a whole group, or all.
  - Opening the panel marks everything as read.
- **Storage:** the page's memory only, at most 100 entries. A reload empties it, the same rule as the clipboard.
- **Nicht stören:** toasts do not pop up but are still listed; errors that need an action still pop up.
- Not in this build: notifications from the Linux side. They would carry window content through the agent, which `AGENT_API.md` rule 2 forbids. The chief will ask the owner separately.
- Pure store (add, group, cap at 100, unread, clear) in `notices.js`, tested.

### As built (item 7)

- `notices.js` (pure, `tests/frontend/notices.test.mjs`): `createNotices()` with `add`, `list`, `grouped` (fixed group order tasks, connections, system; newest first inside), `unread`, `markRead`, `remove`, `clearGroup`, `clear`, `subscribe`; at most 100 entries, text cut at 500 characters, unknown groups become *System*. `badgeText` (empty, 1 to 9, "9+") and `shouldToast(entry, dnd)` are pure too. The panel is the second component in `desktop-centre.js` (`createNoticeCentre`); entry texts are set only as text.
- `notify(msg, ms, action, { group, error })` in `desktop.js` records every notice before it decides whether to show the toast. Host task results and starts go to *Hosts-Aufgaben* (a failed one is an error with its *Ansehen* action, so it still pops up with *Nicht stören*); a session ending with a message goes to *Verbindungen*; everything else (shell notices, errors, hints) to *System*.
- **Connection events:** today a dropped or taken session does not reach `notify` (the session window shows its own state). The desktop now lists a session's state changes to *reconnecting*, *disconnected*, *error*, *taken*, and *connected* after one of them, in *Verbindungen*, without a toast (the window already shows them). The small toasts inside a session window (zoom, copied, file sent) stay where they are and are not listed: they are feedback on what you just did, not events.
- **The proxy hint:** `security.js` `check()` now returns whether the trusted proxies are unset; `shell.js` then calls `proxyHint()`, which lists the hint once per sign-in in *System* with *Jetzt einstellen* (opens Security), without a toast (the start screen already shows it).
- **Nicht stören** is a switch in the control centre (and the bell is dimmed while it is on). It is a per-device choice in `localStorage` (`pd.dk.dnd`), not content; the entries themselves stay in the page's memory only. Signing out clears the list.
- Opening the panel marks everything read; entries that arrive while it is open count as read at once.

## 8. Tablet desktop

- **Who gets it:** a touch device with a wide screen (at least 1000 px wide in landscape) now gets the desktop shell in a touch variant instead of the phone shell. The rule is in `shell.js`, `WIDE`.
  - A new setting under Darstellung, *Tablet*, chooses between *Desktop* (default when wide) and *Handy-Ansicht*.
  - `?desktop` and `?phone` still force a shell.
- **Touch variant of the desktop:**
  - Hit targets are at least 44 px: menu bar height, dock size `l`, window buttons.
  - A long press (500 ms) acts as a right click on JulOS's own elements.
  - Windows can be dragged by the title bar with a finger.
  - The snap zones work by dragging to the edges, and the chooser of item 1 opens by a long press on the maximise button.
  - The Linux programs in the dock already have long press.
  - Inside a remote session the existing tablet mode of `app.js` applies (gestures, keyboard bar), unchanged.
- Turning the device to portrait below 1000 px switches to the phone shell only after a reload, never in the middle of a session.

**As built (lane C):**
- **The rule** is `pickShell` in the new `shell-pick.js` (pure, `tests/frontend/shell-pick.test.mjs`); `shell.js` measures once at load and asks it. A touch tablet is `(pointer: coarse)` without `(pointer: fine)` and at least 1000 px wide at load. A laptop with a touchscreen (its main pointer is the mouse) keeps the mouse desktop; a browser that reports no pointer at all gets the phone, as before.
- **The setting *Tablet*** (*Desktop* / *Handy-Ansicht*) is a per-device choice in `localStorage` `pd.shell.tablet` (only `phone` is stored), not a server setting: it must be known before sign-in, when the shell is chosen. It shows under Darstellung on both shells, but only on a device that can be a tablet (touch as main pointer, long side at least 1000 px). Changing it saves and says it takes effect at the next load; nothing switches in the running page.
- **Forcing:** `?phone` and `?desktop` as before (`?desktop` on a touch tablet gives the touch variant). New `?tablet` makes the page act as a touch tablet (touch variant, the *Tablet* setting applies and is shown), so the variant can be checked in a browser without touch.
- **Touch variant** = `html.dk-touch`, set by `shell.js` before `desktop.js` loads. Menu bar 44 px (`BAR_H`), every bar button, menu entry, window button, control centre row and settings button at least 44 px, title bar 48 px, wider resize grips (20 px edges, 36 px corners). The dock is always size `l` (65 px icons); the settings row *Größe des Docks* shows a note instead of the choice. The chooser grid is 150×100 px per layout, so a third is 46 px wide. To fit 44 px targets at 1180 px, the clock shows only the time and the "Tastatur → …" chip is hidden (it is about a hardware keyboard).
- **Long press:** one generic path in `desktop.js`: a finger held 500 ms (10 px slop, `createLongPress` from `files-core.js`) fires a `contextmenu` event at the finger, so every place that already has a context menu (title bar, dock, pills, Files, workspace chip menu …) gets it without own code. The click after the press is swallowed; Android's own long-press `contextmenu` is dropped so nothing opens twice. Left out: the remote session (`.sv`, its own gestures), the Linux programs in the dock (they had a long press already), the VM taskbar strip and text fields (the browser's text menu stays).
- **Chooser by long press:** the maximise button now opens the chooser on `contextmenu`, which the long press fires. This also means a right click with the mouse on the maximise button opens the chooser instead of the window menu (small change on the mouse desktop; the window menu is still on the rest of the title bar).
- **Dragging:** the title bar and grips have `touch-action: none`, so a finger drags the window and the page does not scroll; the snap edge is 20 px for fingers (8 px with the mouse, `snapEdge`).
- **Dock *automatisch*** has no hover on touch: a tap in the bottom 24 px shows it, a tap elsewhere hides it after 0.7 s.
- **Inside a session window** the phone's key bar (`app.js`, unchanged: Esc, Strg, Tab, zoom, menu, expand, keyboard) stands at the bottom of the window, and the tablet mode gestures work on the picture as on the phone. The VM's window bar stays off (the dock shows the programs). This is where the *keyboard bar* switch of item 6 lives: the control centre on the tablet has *Tastenleiste* (per device, `pd.dk.keybar`), which hides the bar in all session windows. The touch settings row (*Touch-Bedienung*) also shows in the desktop settings on the tablet.

## 9. Phone gets the new functions

- **Look:** the phone keeps its shell and look (Material 3, `mobile.js`), brought a little closer to the desktop, with the same names and icons for the same things.
- **New:**
  - The window strip of a remote session uses `remote-apps.js`: grouped by program, pins from `dock.pins` (the same server setting), and long press for the title list.
  - The launcher search of item 5 lives in the home search field (same `search.js`).
  - The control centre of item 6 is a bottom sheet, opened from the session's top bar.
  - The notification centre of item 7 is reached by a bell on the home screen with the unread count, as a full screen list.
- Snap, workspaces and immersive mode stay desktop and tablet only.

**As built (lane C):**
- **Window strip** (`app.js` `renderWindows`, the phone's bar at the top of a desktop session with the agent): one chip per program from `groupWindows` (`remote-apps.js`), pinned ones first, a count when a program has several windows, a pin mark; a pinned program without a window is an outlined chip. A tap does what a click in the dock does (`clickAction`: start, bring forward, minimise the active one, or the list). A long press (480 ms, as before) opens the sheet with the window titles (tap brings forward, × closes without asking, as in the dock), *Neues Fenster*, *Anheften* / *Lösen* and the existing *Anzeigegröße für dieses Programm merken*. The old per-window entries (forward with or without maximising, minimise) are gone: a tap brings forward (maximised in Apps mode, as before), a tap on the active one minimises. Pins are the same server setting `dock.pins` as the desktop dock: loaded with `GET /api/settings` when the strip starts, saved with `PUT`/`DELETE` (checked: a pin made on the phone shows in the desktop dock). The program list (`loadApps`) is loaded once per session for the names and icons.
- **Home search:** a search field at the top of Home; the search icon of the top bar now jumps there (the *Verbindungen* page keeps its own filter). Same `search.js` and groups as the desktop: open sessions and the windows of the active session's Linux desktop, programs (the phone's pages *Verbindungen*, *Dateien*, *Hosts*, *Profil*, Claude Code, Codex, and the Linux programs of the active session), connections, hosts, services (modules that are on), settings rows (`settingsEntries` with the phone's rows). Enter runs the first hit; a settings hit opens *Profil* at the row and lights it for 2 s. No arrow-key selection on the phone.
- **Control centre:** a bottom sheet with the same element as the desktop (`desktop-centre.js`). "The session's top bar" exists only for desktop sessions with the agent, so the sheet opens from a button at the end of the window strip **and** from *Kontrollzentrum* in every session's menu (⋮). Switches: *Dunkel*, *Nicht stören* and *Zweite Tastenreihe* (the key bar's expand, which is the phone's form of the *keyboard bar* switch: the bar itself stays, it carries the menu). No dock switches on the phone. The session line is `statusLine` (moved from `desktop.js` into `app.js`, used by both).
- **Notification centre:** the phone records every snackbar (`snack` now takes `{ group, error }`), host task starts and results (*Hosts-Aufgaben*, a failed one is an error), a session ending with a message and the connection events (*Verbindungen*; the rule is the new pure `connectionNotice` in `notices.js`, used by both shells; the first state of a new session is not an event) and the proxy hint (`shell.js` now calls `proxyHint` on either shell). *Nicht stören* is the same per-device key as the desktop (`pd.dk.dnd`). The bell sits in the top bar on Home only, with the unread count; it opens a full-screen page with the desktop's list element (`createNoticeCentre`), which marks everything read. While the page is open the proxy hint banner is hidden (it is in the list). Signing out clears the list.
- **Same names and icons:** the bell and the control centre button use the desktop's glyphs (`icons.js`), and the texts are the desktop's keys (`dock.ra*`, `centre.*`, `notices.*`, `search.*`).

## Done means, per lane

- The lane's tests are green (frontend suite, backend suite once through `devq` if the server changed).
- Every item is run by hand in the dev stack with screenshots:
  - desktop at 1300×820 with `?desktop`
  - for lane C also a touch tablet (the browser pane at 1180×820 with touch) and the phone (375×812)
- A short report to the chief:
  - branch and commits
  - tests
  - hand checks
  - what was not verified
  - any decision you had to take yourself, written into the "As built" section of this file under the item

## After all lanes

The chief does the following:
1. Merges the lanes into `claude/shell-umbau`.
2. Runs the full backend suite and the e2e core (`deploy/dev/e2e.sh`) once.
3. Gives the owner the whole rebuild in the dev stack to test.

Only with his yes does it go into `main` and into a release.

## 10. Full screen session and the dock as a slim bar (owner, 2026-11-27, after seeing the build)

The owner compared the build with his mockup. A remote program should fill the screen with **only JulOS's system bar on top**. Nothing else of its own should show: no JulOS window frame and no panel of the VM. The dock becomes a **slim bar at the bottom** that focuses on the programs of the open session. His answers:
1. **Full screen is the default for every desktop session.**
   - A desktop (RDP) session window opens in a new state `full`: it fills everything between the system bar and the dock bar, without a title bar or frame.
   - The window buttons move into the system bar on the right: minimise, *Wiederherstellen* (back to a floating window, today's look) and close. The session's menus already live there (Tasten, Kombinationen, Ansicht, Fenster, Ton).
   - The VM's own panels hide through the agent's `apps` mode, as the dock already does.
   - VNC and terminal windows keep today's floating default.
   - Immersive (item 3) stays as the step beyond: it also hides the system bar and the dock bar.
   - `full` is stored in the workspace document like `max`; the server check allows the new value.
2. **The dock is a bar,** 44 px high and the full width of the screen, docked at the bottom (no floating, no gap), in the family look.
   - Left: launcher/search button and the workspace chip.
   - Middle: the programs.
   - Right: the status of the focused session (the short line the control centre shows: CPU/RAM/link if available), the control centre button, the bell and the clock. These move from the system bar to the dock bar, so the system bar keeps the brand, the session's menus, the keyboard chip, the session chip and the window buttons.
   - The dock modes (auto/always/toggle) and dock sizes still apply to the bar; auto hides it to the bottom edge as today.
3. **Programs of the session come first.** The Linux programs of the focused session (running and pinned, `remote-apps.js`) sit in the middle at full size; the active one is clearly highlighted (accent background and dot). JulOS's own apps (Home, Files, Hosts, settings, modules …) are a compact group to their left, smaller, behind a thin separator. With no remote session in focus, the JulOS apps take the middle at full size as today.
4. **Tablet (item 8)** gets the same bar with 44 px targets.
5. **Phone (item 9)** is not changed by this item.

Tests:
- The pure parts need tests: the state `full` in the workspace model and in the server rules, and which group comes first in the bar (a small pure function).
- Plain display gets no test.

Done means:
- By hand at 1300×820 `?desktop`, with screenshots:
  - a desktop session opens full with only the system bar and the dock bar
  - the Linux programs sit in the middle with the active one highlighted
  - *Wiederherstellen* gives the floating window
  - immersive hides both bars
  - with Home in focus, the JulOS apps take the middle
- Tablet width with touch.
- Frontend tests, and the backend suite once.

### As built (item 10)

- **`full` is a flag on a maximised window** (`w.full`, class `dk-full`), so it uses the geometry of `max` (between the system bar and `--dk-reserve`) and the window manager treats it like `max` for the arrow keys and for *restore*. `setMax(w, on, full)` in `desktop.js` sets both; `canFull(w)` allows it for desktop (RDP) sessions and their "Reconnect" placeholders only, so VNC and terminal windows stay floating. `wm.apply(w, 'full')` falls back to `max` where `canFull` says no.
- **Opening:** a new desktop session opens `full`, unless it takes the place of a "Reconnect" placeholder; then the placeholder's state counts (also `full`). The floating rectangle (saved size or the default) becomes the restore rectangle, so *Wiederherstellen* gives today's floating window.
- **Maximise on a floating desktop session** (button, double click, *Ansicht → Fenster maximieren*) goes to `full`. `Ctrl+Alt+Up` and the *Maximiert* cell of the chooser still give `max` with its title bar; the chooser has an extra cell *Ganze Fläche (ohne Rahmen)* for `full`, next to *Immersiv*.
- **Window buttons in the system bar** (`#dkWinCtl`, right end after the account button): *In eigenem Fenster öffnen* (when the session can pop out), minimise, *Wiederherstellen*, close. They show only while the focused window (or the owner of a focused dialog) is `full` and not immersive. The title bar's state dot is not repeated there; the session chip and the dock bar's status dot show the state.
- **Immersive from `full`** comes back to `full` (`immBefore = 'full'`).
- **Workspace document:** state `full`; a minimised `full` window is `min` with `snap: "full"`. The server allows `full` as a state and as a `snap` value (`WorkspaceRules.SnapValues`, not in `Zones`: it is not a snap zone). Tests: `desktop-workspace.test.mjs`, `WorkspaceTests.Full_is_a_window_state_and_a_minimised_window_remembers_it_as_snap`.
- **Dock bar:** `buildDock` has three parts, `.dk-dl` (launcher, workspace chip), `.dk-dm` (JulOS apps `.dk-jo`, then the Linux programs), `.dk-dr` (status, control centre, bell, clock). The search button of the system bar is gone: the launcher button of the bar opens the same launcher with its search field. The account button stays in the system bar (item 10 did not place it). Panels opened from the bar (control centre, notifications) open upwards, anchored at their bottom.
- **Height:** `dockHeight` is now the bar: 38, 44, 52 px for small, medium, large (was 96 px × scale for the floating dock). `--dk-dock-h` carries it to the CSS; items are `height − 10` px, the compact group half the height. On the tablet the bar is large (52 px) and every target 44 px, the compact group included: it moves aside but does not shrink below 44 px.
- **Which group leads** is `barLayout(entries, focused)` in `remote-apps.js` (tested): the session's programs lead only while that session has the focus; with Home or another JulOS window in front, the JulOS apps are full size and the programs of the last session stay, small and dimmed.
- **The active Linux program** has the accent ring and background (`.dk-ra-i.act`), its first dot wide.
- **Status of the focused session** (right of the bar): CPU and RAM of its host only if the Hosts view has already loaded them (the bar asks for nothing), frames per second, reaction, reconnects; the whole control-centre line is the tooltip; a click opens the control centre. Refreshed every 2 s while the bar is visible, from page data only.
- **Dock modes stay:** the default is still *automatisch* (the bar slides in at the bottom edge, `full` then reaches down to the pill strip). With *Immer sichtbar* `full` ends at the bar. Changing the default was not part of the owner's answers; the chief may want to ask.
- **Found while checking:** closing a dialog (for example *Programm starten* of the agent) left no window focused, so a `full` session lost its menus in the system bar. A dialog that had the focus now gives it back to its owner (`closeWin`). The proxy hint banner (`.sec-hint`, bottom left) sat on the launcher; on the desktop it now stands above the bar. The toast stands above the bar instead of 100 px up.
- **Seen, not changed:** in apps mode the agent hides the XFCE panels by autohide, so the pointer at the VM's top edge (just below the system bar) slides the VM panel in for a moment. That is the agent's way of hiding and was the same with `max`.

## 11. Calmer desktop: account in the JulOS menu, floating dock, no Start window (owner, 2026-11-27, after testing item 10)

The owner tested the combined build. Too much sits in the dock, and the Start window that holds everything is not what he wants. His answers:

1. **The account button leaves the top right.** Its entries (account, sign out, and what the account menu holds today) move into the JulOS menu at the left end of the system bar. The right end of the system bar then holds only the keyboard chip, the session chip and, for a `full` window, the window buttons.
2. **Two dock looks, chosen by the screen.**
   - **A window is `full` on the current workspace** (or immersive is left): the dock is the full-width bar from item 10.
   - **Otherwise:** the dock is a **small floating island**, centred at the bottom with a gap to the screen edges and free space left and right, sized to its content. It uses the family look (rounded, light glass).
   - The switch follows the focused or visible `full` window and animates briefly. The dock modes (auto/always/toggle) and sizes keep working for both looks; `--dk-reserve` follows the look that is shown.
3. **Less in the dock.** It keeps exactly:
   - left: the launcher button with search
   - middle: the programs (item 10's rules: the session's Linux programs first, with JulOS's own apps compact beside them; with no session in focus, the JulOS apps)
   - right: the control centre button, the bell and the clock
   - **Out of the dock:**
     - the workspace chip: switch workspaces through the *Desktop* menu in the system bar and the existing shortcuts
     - the status line of the focused session (name, frames per second): the session chip and the control centre already show it
4. **The Start window goes away.** There is no window with a side bar of areas any more. Each area becomes **its own app with its own window and its own dock icon**:
   - *Verbindungen*, *Hosts* (with the host page), *Dateien*, *System*, *Einstellungen*
   - *Apps* is the launcher, not a window
   - The welcome card, "Deine Verbindungen" and "Zuletzt benutzt" go away; recent sessions are reached through the launcher and the *Verbindungen* app.
   - **Default pins in the dock:** *Verbindungen*, *Hosts*, *Dateien*, *Einstellungen*. *System* and the modules are in the launcher and can be pinned.
   - **After sign-in the desktop shows only the wallpaper and the dock.** Everything that opened Start opens the launcher instead: the menu entry, the shortcut, the dock's home icon (which goes away) and an empty desktop.
   - **Saved workspaces may still hold the old `home` window.** On restore it opens the app of the area it showed, or nothing for the start view. The server rules must accept the new window ids.
5. **Tablet (item 8)** gets the same, with 44 px targets. **The phone (item 9)** keeps its own start screen and is not changed.
6. **Own app icons, filled and two-tone** (the owner: proper icons like the Jularr and FullWorth logos, no cheap strokes).
   - **Glyphs:** every JulOS app and module gets a drawn glyph on the 24 px grid. Each glyph is filled, not a stroke; its main part is solid and its secondary part is at opacity .55.
   - **Reference (replaced 2026-11-28 by pictures, see [ICONS.md](archive/ICONS.md) "App pictures"):** the owner approved the first five glyphs in [assets/dock-icons-reference.svg](assets/dock-icons-reference.svg): Verbindungen, Hosts, Dateien, Einstellungen, System. Draw the rest in the same hand, keep them all in one icon file, and replace today's gradient tiles.
   - **Tile (style C):** a light tile in the app's colour, with the glyph in the deep tone of the same colour. The colours are violet for Verbindungen, green for Hosts, amber for Dateien, grey for Einstellungen and berry for System; the modules get their own.
   - **The same icons everywhere:** dock, launcher, window titles and the system bar's menus.
   - **Linux programs of the session** always show their VM icon on a uniform neutral tile of the same size.
   - **The active program:** a dot under the tile and a slightly stronger tile.

Tests:
- Pure parts only:
  - which dock look is shown, as a small pure function of the windows
  - mapping an old `home` window to its app on restore
  - the server's window ids, if they change
- Plain display gets no test.

Done means:
- By hand at 1300×820 `?desktop`, with screenshots:
  - after sign-in only the wallpaper and a floating island
  - opening a desktop session switches to the full bar, and *Wiederherstellen* switches back to the island
  - each app opens its own window from its dock icon and from the launcher
  - the account entries sit in the JulOS menu
  - an old workspace with a `home` window restores without errors
- Tablet width with touch.
- Frontend tests, and the backend suite once if the server changed.

### As built (item 11)

- **JulOS menu:** the logo at the left end of the system bar opens a menu (it opened Start before): the user name, *Passwort und Authenticator …*, *Geräte und Sitzungen …*, *Launcher öffnen*, *Einstellungen*, *Über JulOS*, *Abmelden*. The account button (`#dkUser`) is gone; the right end holds the keyboard chip, the task chip, *Immersiv beenden*, the session chip and, for a `full` window, the window buttons. The *System* menu keeps its entries as before.
- **Which look:** `dockLook(windows)` in the new pure `desktop-apps.js` (tested): `bar` while a window that is `full` is on the current workspace and not minimised (also when a floating window lies in front of it, and when immersive is left back to `full`), else `island`. `renderDock` asks it on every change of the windows; a change of look fades the dock in (0.22 s) and re-flows snapped windows, because the free area changes.
- **Island:** centred, 10 px above the bottom edge, as wide as its content (at most the screen minus 32 px), rounded 18 px with the glass of the bar, a border and a shadow; thin lines separate launcher, programs and the right group. It is 8 px taller than the bar (`dockHeight(size, look)`: 46, 52, 60 px), so its tiles have air. `--dk-dock-h` is the height of the look shown, `--dk-dock-gap` the gap, `--dk-dock-top` the distance from the bottom edge to the top of the dock; `--dk-reserve` (*Immer sichtbar*, *Einklappbar* open) is that distance, so maximised windows end just above the island. Launcher, toast, pills, the fold knob and the proxy hint stand above `--dk-dock-top`; the launcher opens above its own button. Dock modes and sizes work for both looks; *automatisch* hides either.
- **What the dock holds:** left the launcher; middle the JulOS apps (`.dk-jo`) and the Linux programs (item 10's `barLayout` unchanged); right control centre, bell, clock. The workspace chip and the session status line are gone (`renderSpaceChip`, `renderDockStatus` removed). Workspaces are switched, added, renamed and deleted at the end of the *Desktop* menu (the same entries as the chip had) and in the dock's context menu.
- **Apps instead of Start:** the Start window with its side bar is gone. *Verbindungen* (`connections`), *Hosts* (`hosts`), *System* (`system`) and *Einstellungen* (`settings`) are windows of their own (`APP_WINS`, `openApp`, `renderApp` in `desktop.js`), *Dateien* and the modules keep theirs, *Apps* is the launcher. The window id is the app id. Each opens at its own size (at most 82 % of the width and 90 % of the free height), slightly offset from the last one; a size you chose is remembered as before.
  - *Hosts* shows the host cards; *Details* opens the host page in the same window, its arrow (or mouse button 4) goes back to the list.
  - *Verbindungen* got a *Schnell verbinden* button next to *Verbindung hinzufügen* (Start's quick actions are gone; the programs are in the launcher).
  - The *Heimnetz* card (only with a module on) moved from Start to the top of *System*.
  - The program entry *Monitor* (it opened Start's System view) is now the app *System*.
  - Welcome card, "Deine Verbindungen", "Zuletzt benutzt", quick actions and the *Apps* view are gone, with their texts.
- **Default pins and pinning:** the JulOS apps in the dock are the pinned ones (default *Verbindungen*, *Hosts*, *Dateien*, *Einstellungen*), followed by apps that are open but not pinned (the app windows, and a running Desktop, VNC, Terminal, Claude Code or Codex session as its kind), each with a dot. A right click on an app in the launcher or in the dock offers *Öffnen* and *Im Dock behalten* / *Aus dem Dock entfernen*. The list is stored in the existing setting `dock.pins` under the key `julos` (next to the Linux programs per connection; the key passes the server's rules, so the server is unchanged). Unpinning everything brings the default pins back at the next load, because the server drops empty lists. JulOS pins cannot be reordered (not asked for).
- **After sign-in:** only the wallpaper and the dock, unless the workspace remembers windows. Read against "Done means", an empty desktop does not open the launcher by itself; it is one click away. Every entry that opened Start (logo, *Desktop* menu, the dock's home icon) now opens the launcher or the app it meant (*Hosts verwalten* opens *Hosts*, a host in the *Hosts* menu opens its page, *Einstellungen* and *System-Übersicht* their apps).
- **Old workspaces:** the old Start window was saved as window `home` with the app of its area (`services`, `hosts`, `system`, `settings`, `apps`, `home`). `restoreApp` (tested, also with `planRestore`) maps `services` to *Verbindungen*, the others to their app, and `home` and `apps` to nothing; an app that also has a new window of its own comes back once. New documents store the app ids. Window ids and app tokens of the new windows fit the server's patterns (`WorkspaceRules`), so the server did not change and needs no new test. Checked by hand: a document with `home`/`hosts` restored the *Hosts* window without errors.
- **Icons (style C):** the new `app-icons.js` holds all app glyphs: the five approved ones and, in the same hand, Apps (launcher), Desktop, VNC, Terminal, Claude Code, Codex, Widgets, Caddy, DDNS and Docker, each filled with a second tone at opacity .55. A tile gets only the deep tone of its app (`--at`); `.dk-at` in `desktop.css` mixes the light tile and the glyph colour from it for light and dark (`--dk-at-*`), so no colour pair is stored twice. Colours: Verbindungen violet, Hosts green, Dateien amber, Einstellungen grey, System berry, the others their own. Used in the dock, the launcher (grid and hits), window titles, pills and the system bar's menus (menu entries with `app:`).
  - Tiles of connections and hosts (launcher hits, the *Verbindungen* list, session titles) use the same tile with their own colour and stroke symbol, so no gradient tile is left on the desktop. The icon picker of the connection dialog and the phone keep their look.
  - Linux programs of the session show their VM icon on a uniform neutral tile (`--dk-ra-tile`); the active one has a stronger tile and its wide dot (the accent ring of item 10 is gone). An app whose window has the focus has a stronger tile and a wide dot.
- **Tablet:** the same, the island is 60 px high with 44 px targets. The phone is unchanged.
- **The window pills are gone** (owner, after testing item 11): the row of thin pills above the dock (`desktop-pills.js`, one per open window) duplicated the dock, which already shows open apps and sessions. File, CSS and string removed; with *automatisch* nothing is left at the bottom edge until the pointer comes there, so maximised windows reach the edge (`dockReserve` 0 instead of the 10 px pill strip). The window menu stays on the title bar.

## 12. One full screen for everything, the island always, no "Desktop" app (owner, 2026-11-27, after testing item 11)

The owner tested item 11. His answers:

1. **No "Desktop" app.**
   - A session is a connection to one particular machine, so the launcher, dock, menus and window titles never show a generic "Desktop" (or "VNC", "Terminal") app.
   - A running session appears under its connection: the connection's name and its own icon and colour, as on the connection's tile.
   - Opening sessions goes through *Verbindungen* and the launcher's search hits for connections.
2. **Every window can be `full`, and all `full` windows behave the same.**
   - Today `canFull` allows only desktop (RDP) sessions. Now JulOS apps, VNC and terminal windows can be `full` too: no frame, the window buttons in the system bar, the same look in the system bar and the dock.
   - Desktop (RDP) sessions still open `full` by default.
   - **JulOS apps open floating, but remember their last state per app:** full or floating, plus the floating rectangle. They reopen that way. The same applies to VNC and terminal windows, per connection.
3. **The dock is always the island**, also while a window is `full`.
   - The full-width bar of item 10 goes away; `dockLook` and its tests change accordingly.
   - While a `full` window is in front, the island hides and comes back when the pointer reaches the bottom edge, whatever the dock mode. The `full` window then fills everything below the system bar.
   - The island keeps item 10's grouping: the session's Linux programs first, the JulOS apps beside them.
   - Icons keep their full size in every state; nothing in the dock may shrink or look cut off.
4. **Tablet:** the same, with 44 px targets; the island comes back with a swipe up from the bottom edge. **Phone:** unchanged.

Tests:
- Pure parts only:
  - `dockLook` (or its replacement): when the island hides
  - `canFull` for every kind
  - remembering an app's last state
- Plain display gets no test.

Done means:
- By hand at 1300×820 `?desktop`, with screenshots:
  - Einstellungen maximised to `full` looks exactly like a full desktop session (system bar on top, no frame, island hidden until the bottom edge)
  - closing and reopening Einstellungen brings it back `full`
  - no "Desktop" app anywhere; a running session shows under its connection's name and icon
  - the island's icons are crisp and full size with a session in front
- Tablet width with touch.
- Frontend tests.

### As built (item 12)

- **No generic app:** `desktop`, `vnc` and `terminal` left `APPS`, the pins (`PINNABLE`; old pins of them are dropped when loading) and `app-icons.js`; the *Apps* menu lost *Desktop/VNC/Terminal verbinden …* (`pickConnection` is gone). Claude Code and Codex stay in the launcher as programs (they pick a connection, now shown with the connection's own tile).
  - **Open sessions in the dock:** one tile per connection (`connItem`), with the connection's icon and colour (`connectionIcon`, the same as on its row in *Verbindungen*) and its name as tooltip, after the JulOS apps and right before the session's Linux programs. A dot while open, a stronger tile while one of its windows has the focus. A click brings the window forward, minimises the active one or restores a minimised one; with several sessions of one connection it lists them. A right click lists the sessions and, for one, the window menu. A "Reconnect" placeholder counts as its connection. The machine's name before the Linux programs is hidden (the tile says it).
  - The session chip's menu and the program choice of Claude Code and Codex show connection tiles too (menu entries can carry a `tile`).
- **`full` for every window:** `canFull(kind)` in `desktop-apps.js` (tested) allows every kind but dialogs; `desktop.js` names the kind of a window (`winKind`: `app`, `desktop`, `vnc`, `terminal`, `placeholder`, `task`, `dialog`). Maximise (button, double click, *Fenster maximieren*) gives `full` everywhere; the window buttons in the system bar work for apps as for sessions (*In eigenem Fenster öffnen* only for sessions). A `full` window now fills everything below the system bar (only the VM taskbar inset is kept free), independent of the dock mode.
- **Last state:** `rememberedState` and `opensFull` (tested). Apps (Verbindungen, Hosts, System, Einstellungen, Dateien, modules) remember `full` or `float` per app, VNC and terminal windows per connection, in `localStorage` (`pd.dk.state.<app>` / `pd.dk.state.session.<connection>`, next to the remembered rectangle `rect.*`, this device only). Written whenever `full` changes, not while a workspace is being restored. They open floating unless they were last `full`. Desktop (RDP) sessions always open `full` and remember nothing (the spec keeps their default; a floating RDP window is one click away). A restored workspace still wins: its state replaces the remembered one for that window.
- **Always the island:** the bar look, `dockLook` and the fade between looks are gone; `dockHeight(size)` is the island's height (46, 52, 60 px). `dockAway` (tested) decides: with a `full` window in front (`fullFront`) the island is away in every mode until the pointer dwells at the bottom edge (or, on the tablet, a swipe up of 24 px that starts there; a plain tap no longer brings it there, so taps at the bottom of a session reach the session). Moving away hides it again after 0.7 s. Without a `full` window in front the dock modes work as before. The fold knob hides while a `full` window is in front.
- **Nothing shrinks:** the compact sizes of item 10 (`.dk-jo.compact`, `.dk-ra.compact`) are gone; `barLayout` only marks which group leads (`data-lead`). JulOS app tiles, connection tiles and Linux programs keep their full size (42 px at the medium size, 44 px on the tablet), stroke symbols at 54 % of the tile.
- **Checked by hand** (1300×820 `?desktop`): Einstellungen maximised is frameless below the system bar, the window buttons are in the system bar, the island is away and comes back at the bottom edge; closed and reopened it comes back `full` (and floating after *Wiederherstellen*). With Testdesktop in front the dock shows Launcher, the four apps, the Testdesktop tile (active) and the two Linux programs, all 42×42, no "Desktop" app. Tablet (`?tablet`, 1180×820): 44 px targets; with Einstellungen `full` in front a tap at the edge leaves the island away and a swipe up brings it (synthetic touch events).
- **Not checked by hand:** VNC and terminal windows (no such connection in the test account; they go through the same `canFull` and `opensFull`), the phone (unchanged).

## 13. Desktop icons, the Apps app with store and library, drag and drop, "always" means always (owner, 2026-11-28, after testing item 12)

1. **Icons on the desktop.**
   - The wallpaper can hold icons: connections and apps.
   - A new setting under *Einstellungen → Aussehen*, *Neue Verbindungen auf den Desktop legen*, is **on by default**. With it on, every new connection gets an icon on the desktop.
   - Icons can be moved freely with the mouse (and touch on the tablet). They snap to an invisible grid and stay where they were put, saved per user on the server like the dock pins.
   - Double click (tap on the tablet) opens; right click offers *Öffnen*, *Ins Dock legen*, *Vom Desktop entfernen*.
   - Deleting a connection removes its icon.
2. **"Apps" becomes an app** (its own window and dock icon; the launcher stays the quick start with search). It has two areas:
   - **Bibliothek:** everything the user has
     - the JulOS apps
     - the modules that are switched on
     - the apps of the family that sign in through JulOS (Anmelde-Zentrale)
   - **Store:** what can be added
     - the JulOS modules that are switched off, with a button to switch them on (and off again in the library; the same rules and server checks as today)
     - the apps of the family that are not added yet
   - From the library an app can go **into the dock or onto the desktop**, by dragging it there or by right click (*Ins Dock legen*, *Auf den Desktop legen*).
   - Family apps open as a window in JulOS.
3. **Drag and drop in the dock.**
   - Pinned icons can be reordered by dragging. The order is saved like the pins.
   - Dragging an icon out of the dock unpins it.
   - Dragging from the Apps app or the desktop into the dock pins it at the drop place.
4. **Bug: "Immer anzeigen" must always show the dock.** With the dock mode *immer*, a `full` window (for example Einstellungen) ends above the island, and the island stays visible. Only *automatisch* hides it behind a `full` window.
5. **Tablet:** the same with touch: long press starts dragging. **Phone:** unchanged.

Tests:
- Pure parts only:
  - the grid placement of desktop icons (snap, free cell on collision)
  - the dock order after a drop
  - which entries are library or store
  - when the island hides (the dock mode *immer* never)
  - the server's checks for the new settings (sizes, ids), if new settings are added
- Plain display gets no test.

Done means:
- By hand at 1300×820 `?desktop`, with screenshots:
  - a new connection appears on the desktop
  - icons move and stay after a reload
  - the Apps app shows library and store
  - switching a module on in the store
  - dragging from Apps into the dock and onto the desktop
  - reordering the dock by drag
  - Einstellungen `full` with *immer* keeps the island visible
- Tablet width with touch.
- Frontend tests, and the backend suite once if the server changed.

### As built (item 13)

- **Desktop icons:** a layer `.dk-icons` between the wallpaper and the windows (it lets clicks through to the wallpaper; only the icons take them). The rules are in the new pure `desktop-icons.js` (tested): a grid of 96×100 px cells over the area below the system bar and above the island, snapping to the nearest cell, the nearest free cell on a collision (equal distance: further left, then further up), new icons column by column from the top left, and a display layout that moves an icon whose cell is taken or outside a smaller screen without changing what is saved. Mouse: a click selects, a double click or Enter opens, a right click offers *Öffnen*, *Ins Dock legen* / *Aus dem Dock entfernen*, *Vom Desktop entfernen*. Tablet: a tap opens.
  - **Saved** per user on the server in the new setting `desktop.icons`: `{ "auto": false (only when off), "items": [{ "k": "a" | "c" | "f", "id", "x", "y" }] }`. `SettingsRules` accepts at most 200 icons, kinds `a`/`c`/`f`, ids like a connection id, cells 0 to 99, no doubles (`SettingsTests.Desktop_icons_...`).
  - **New connections:** the first connection list after sign-in is the baseline; a connection that appears later in this page (created here) gets an icon if *Neue Verbindungen auf den Desktop legen* is on (Einstellungen → Aussehen, default on, stored in `desktop.icons`). A connection created on another device gets no icon here. A deleted connection takes its icon with it (pruned once connections and the setting are loaded).
- **The Apps app** (`apps`, its own window and dock icon, the new glyph "store" in violet; the launcher keeps its grid icon). The rule for what goes where is `catalog` in `desktop-apps.js` (tested).
  - **Bibliothek:** the JulOS apps, the modules that are on, the added family apps.
  - **Store:** modules that are off and family apps that are not added yet.
  - **Modules, a decision of my own:** a module exists only when the server switches it on (environment variables, docs/MODULES.md). There is no server switch to turn one on from the interface, and adding one would mean a new security surface (Caddy files, DDNS changes) that the spec's "the same rules and server checks as today" does not cover. So the button in the store switches a module **back on for this person** after they switched it off in the library (right click, *Ausschalten*). That only hides or shows it (setting `apps.library`, `modulesOff`); the server's checks stay exactly as they are. A module the server has off is in the store with *Am Server aus* and a tooltip naming its variable, without a button. **The chief should confirm this or ask the owner.**
  - **Family apps:** the new `GET /api/apps/family` (session required) lists the enabled apps of the Anmelde-Zentrale in which the person has a role (the owner: all), only id, name and the origin of the first return address (`OidcAdminTests.The_family_apps_list_...`). *Hinzufügen* puts one into the library (`apps.library`, `family`, at most 50). They show as a tile with their first letter in a colour from their id.
  - **Family apps open in a browser window of their own**, not inside a JulOS window: the CSP of JulOS allows no foreign frames, JulOS's own pages (sign-in through JulOS) refuse to be framed (`frame-ancestors 'none'`), and loosening either would trade security for convenience. **This differs from the spec ("open as a window in JulOS"); the chief should decide.** Not checked by hand: no family app is registered in the test account, and registering one needs the second factor.
  - Old saved Start windows with the *Apps* view now restore as the Apps app; `apps` is among the default pins (`connections`, `hosts`, `files`, `apps`, `settings`; stored pins stay as they are).
- **Drag and drop** (`desktop-drag.js`): every element with `data-drag` can be dragged: pinned dock icons, desktop icons, the tiles of the library. Mouse: after 5 px with the button held; finger: after 500 ms (and a long press that is released without moving opens the context menu, as before). A ghost of the tile follows the pointer, the dock shows itself (also in *automatisch*) and lights up when it is the target; the click after a drag is swallowed. On release:
  - **over the dock:** the entry is pinned at the place (`insertPin` and `dropIndex`, tested), or moved there when it was pinned;
  - **over the free desktop** (wallpaper or an icon): the icon is placed in that cell (or the nearest free);
  - **anywhere else**, a pinned dock icon is unpinned (dropped on the desktop it is unpinned and lies there).
  - Pins can now also be connections (`c:<id>`) and family apps (`f:<id>`) in the same `dock.pins` key `julos`; a pinned connection opens its session or brings it forward.
- **"Immer" means always:** `dockAway` now depends only on the mode (tested): with *Immer sichtbar* the island stays in front of a `full` window, which ends above it (`--dk-reserve`, as maximised windows); *Einklappbar* follows its knob; only *automatisch* hides it behind a `full` window until the bottom edge brings it. The `full` height override of item 12 is gone.
- **Server:** two new setting keys (`desktop.icons`, `apps.library`) and the family list; backend suite once: 1090 passed, 11 skipped, 0 failed.
- **Checked by hand** (1300×820 `?desktop`, own tab):
  - a new connection (a throwaway terminal connection "Icon-Test" to 127.0.0.1) appeared on the desktop at once, was dragged to another cell and stayed there after a reload;
  - the Apps app shows library and store; Widgets switched off in the library and on again with *Einschalten* in the store (the dev stack ran with `JULOS_SERVICES=read` for this check only and was put back afterwards);
  - System dragged from the library into the dock at the drop place, Codex onto the desktop; System dragged to a new place in the dock and then out of it onto the desktop (unpinned); the Icon-Test icon dragged from the desktop into the dock (pinned as a connection);
  - Einstellungen `full` with *Immer sichtbar*: the island stays, the window ends at its top edge.
  - Tablet (`?tablet`, 1180×820, synthetic touch events): long press drags a desktop icon, a long press without moving opens its menu, long press reorders the dock; 44 px targets.
- **Not checked by hand:** family apps (none registered), deleting a connection with an icon (the rule is in code; I did not delete the test connection), connections created on another device.

## 14. Planned, not built: a real server switch for modules, family apps inside JulOS (owner, 2026-11-28, after item 13)

The owner answered the two decisions item 13 left open.

1. **A real server switch for modules.**
   - In the store a module can be switched on and off at the server, not only hidden per person.
   - This is new security surface (Caddy files, DDNS changes, Docker access), so it gets its own design:
     - only for admins
     - with the second factor (step-up)
     - written to the database, with the environment variable still able to force a module off
     - an entry in the security review
   - Until then item 13's per-person hiding stays.
2. **Family apps either in their own browser window or inside a JulOS window.**
   - **Per app, by right click:** *In JulOS öffnen* or *In eigenem Fenster öffnen*, remembered per person.
   - **Embedding needs the app's consent.** A family app tells JulOS once per version or change, through its `about` document of the base contract, whether it may be embedded and from which origin.
     - JulOS keeps that answer until the app's version changes.
     - It allows the frame only for exactly that app's origin (CSP `frame-src` per registered app).
     - The app itself must send `frame-ancestors` for the JulOS origin.
     - Without the app's consent there is only the own window.
   - **The base chief owns the contract field.** This needs a change to the base contract (`about`), agreed with the base chief before it is built.

### As built (item 14)

**Part 1: the switch at the server.**
- **Rule** (`ModuleSwitches.Effective`, tested in `ModuleTests`): `JULOS_X=off` or an unknown value forces the module off. An empty or unset variable leaves it to the stored switch (`instance_settings`, `modules.switches`); switched on it runs at `read`. With `read`/`control` set and nothing stored, it stays on as before; stored off turns it off. `ModuleEnv.From` tells "unset" from "off": the compose files pass an empty value, so a server that never set the variable is now switchable, while `off` stays a hard no.
- **Endpoint:** `PUT /api/security/modules/{name}` `{ on }`. Owner only (403), always step-up (`StepUpPolicy.Always`, also with "second factor for actions" off; one code holds for the set window, 10 minutes by default), rate limited, audit `module.on`/`module.off`, 409 when the environment forces it off. Tested in `ModuleHttpTests`: other person 403, owner without a fresh second factor `step_up_required`, on works at once and is audited, off again 404 on the module's path, the environment wins also over a value written into the table by hand, a set mode can be switched off.
- **At runtime:** the Caddy, DDNS and services paths read the switch per request (`ModuleSwitches.On/Mode` instead of the startup mode), and the DDNS auto worker skips its rounds while DDNS is not at `control`. Nothing needs a restart, so the UI has no "wirkt nach Neustart" hint. `GET /api/modules` adds `switches: { canSwitch, forcedOff }`; `modules.js` passes it on (tested).
- **In the Apps app:**
  - **Owner:** *Einschalten* in the store switches a module on at the server (after the second factor; a module only hidden for themselves just comes back). *Am Server ausschalten* in the library's right-click menu switches it off for everyone.
  - **Everyone else:** item 13's per-person hiding.
  - **Labels:** a module the environment forces off shows *Am Server aus* with the variable in its tooltip.
- Security review: F-50 in [SECURITY-REVIEW.md](SECURITY-REVIEW.md).

**Part 2: family apps inside JulOS.**
- **Consent** (`EmbedRules`, `FamilyEmbed`, tested in `EmbedTests`): the server reads `/api/about` of each enabled app at its origin (origin of the first return address), through the sign-in centre's guarded client: no redirects, 5 s, 64 KB, private addresses only when the app allows private back-channel. It reads at most every 5 minutes, on `GET /api/apps/family` and once in the background after start. The field name is `EmbedRules.Field`/`HubField` (`embed.hub`) in one place; a missing field or anything but `true` is no.
  - The answer is stored in `instance_settings` (`family.embed`) per app with its `about.version`.
  - A yes holds until the version changes.
  - **A decision of my own:** a no of the same version may still become a yes. The base says yes only once the app is linked to the hub, which can happen without a new version; holding a no until the next release would block a correctly linked app.
- **CSP:** `frame-src` lists exactly the origins of the enabled, registered apps with consent, sorted, else `'none'`; computed at start, after reading `about`, and after every change to the sign-in centre's apps. Before this, same-origin frames were allowed through `default-src 'self'`; JulOS only uses `srcdoc` frames, which `frame-src` does not restrict.
- **Desktop:** `GET /api/apps/family` returns `embed`.
  - `familyOpen` and `sameSite` in `desktop-apps.js` (tested) decide: *In JulOS öffnen* only with consent **and** same site. Same site means https on both and the same registrable domain, simplified to the last two labels without a public suffix list (documented limit: under `co.uk` all names would count as the same; the browser then keeps the cookie away and the frame does not sign in).
  - The right-click menu of a family app (dock, desktop, library) offers *In JulOS öffnen* (only when possible) and *In eigenem Fenster öffnen*, remembered per person in `apps.library` (`open: { id: "hub" | "window" }`, checked by the server). Without a choice it opens in JulOS where possible.
  - The JulOS window (`fam:<id>`) holds an `iframe` with `sandbox="allow-scripts allow-same-origin allow-forms allow-popups allow-downloads"` and a title-bar button for the own window. It counts as running in the dock and remembers full/floating and its size like an app.
- **A consent that arrives after the page loaded:** the CSP of the loaded page does not know it yet. The window catches the `securitypolicyviolation` and offers *Seite neu laden* or the own window.
- **Sign-in inside the frame:** checked in `OidcEndpoints`. With a JulOS session and a role, `/oidc/authorize` answers a plain `302` to the app (`Issued`), and with `SameSite=Strict` the cookie comes along in a same-site frame. Without a session (or with a cross-site frame) JulOS would show its bounce or sign-in page; those keep `frame-ancestors 'none'` and are blocked inside the frame. `'self'` would not help, because the frame's parent is the app, not JulOS; allowing it would mean listing app origins as ancestors of the sign-in page, which I did not do. The person can use the own window then.
- Security review: F-51.

**Checks.**
- Frontend tests pass; the backend suite ran once (see the report).
- No real app of base 0.4.4 runs here, so the consent and the frame are tested with a fake `about`.
- In the browser I checked the module switch with the owner of the test account. The second factor needs the owner's code, so that step was not done by me.

## 15 to 19. Surface round 2: hosts, phone, notifications, VM taskbar, dock side (owner, 2026-11-28, after item 14)

Asked in a form after item 14. Built on its own branch `claude/oberflaeche-2` (from `claude/shell-umbau`), so the owner's test of items 11 to 14 on port 18090 is not disturbed; the builder's own test stack runs on port 18092. One item at a time, in this order. **Each item starts with a short inventory and proposal in this file (what is there, what changes, two or three screenshots or a mockup); the orchestrator reviews it before code.** The owner's words: "Host-Management, Notification, PWA, mobile Ansicht, ganz wichtig bessere Leistungs- und Update-Übersicht, einfacher verwaltend; mobile will ich wie bei Caddy die fliegende Pill (von der Base; wenn nicht in der Base, dann in die Base und JulOS), wo man scrollt".

### 15. Hosts: a clear performance and update overview, simpler management (most important)
- One overview of all hosts: health at a glance (online, CPU, memory, disk, temperature where known), a short trend, and **updates waiting** per host (how many, security ones marked), sorted so that what needs attention is on top.
- From the overview, the common actions in one or two clicks (update, restart a service, open terminal or files), with the existing confirmations and step-up unchanged.
- The host page gets calmer: the important numbers first, details behind a click. Same on the phone.
- Uses what the agent and the server already report; new agent data only if the inventory shows a real gap (then named in the proposal).

#### Inventory (item 15)

- **Data that exists** (agent, `GET /api/hosts/{id}/status|updates|services|docker`, server cache 60 s, asked only while someone looks):
  - load 1/5/15 min and cores, memory and swap, every mount point, network interfaces, uptime, reboot needed (with kernel), virtualisation, Proxmox markers;
  - updates: count, security count (apt only), broken and held packages, age of the package lists;
  - failed systemd units; Docker containers, restarting ones counted;
  - SMART per disk with its temperature, RAID and ZFS state.
- **What is missing for the wish:**
  - **No CPU or board temperature.** Only disk temperatures from SMART, and only with the word `disks`.
  - **No trend.** The server keeps the last answer for 60 s and never asks on its own, so a curve does not exist anywhere.
  - **No overview of all hosts in one call.** The Hosts app draws one card per host and each card asks up to four endpoints.
- **How it looks today:**
  - **Desktop:** the Hosts app is a grid of large cards (header, agent kind, three bars, notes, connection chips, *Details* and a menu).
  - **Host page:** ten sections in a side list (Überblick, Auslastung, Datenträger, Netzwerk, Updates, Dienste, Docker, Agent, Logs, Aktionen/Verlauf).
  - **Phone:** the same cards below the server's load, and the same page as tabs.
- **Actions that exist:** the card menu has refresh lists, install updates, restart, power off and logs; the page has the rest (service and container actions, agent).
  - Everything goes through prepare/run, the confirmation level and the step-up. **This stays unchanged.**
  - Missing on the card: open a terminal or files for the host, and restart a failed service.

#### Proposal (item 15)

![Hosts overview on the desktop](assets/item15-hosts-overview.png)

1. **The Hosts app becomes an overview list** (desktop; mockup above): one row per host.
   - **Columns:** state, name and system; CPU load per core, RAM and the main disk, each with value, a 2-hour curve and a bar; temperature; updates (count, security in red); short notes as chips.
   - **Row actions:** one main button that fits the most urgent thing (*23 Updates installieren*, *Dienst neu starten*, *Neu starten*, *Agent prüfen*), then terminal, files and the menu.
   - **Summary line on top:** hosts, how many need attention, updates (security), not connected.
   - **Sorting:** what needs attention first: offline or error, security updates, failed services, disk or health problems, high load, other updates, all fine. The ranking is a small pure function, tested.
   - The big cards go away on the desktop. *Details* is a click on the row.
2. **One call for the overview.** A new `GET /api/hosts/overview` returns for every host what the row needs: state, key figures, update counts, failed services, restarting containers, health flags, temperature and the curve.
   - It is built from the existing caches; it asks the agent no more often than the cards do today.
3. **A short trend on the server.**
   - **Sampling:** a small sampler asks every connected host agent with `sysinfo` once every 5 minutes. It keeps 24 hours per host **in memory only** (288 points of CPU, RAM, disk and temperature); the data is gone after a restart, and nothing goes into the database.
   - **Trade-off:** this is a change to "the server asks only when someone looks": one small request per host every 5 minutes.
   - **Alternative without it:** curves only for the time a view is open (weaker).
4. **One gap in the agent: temperature.**
   - `sysinfo` adds `temps: [{label, c}]`, at most 8 entries, read from `/sys/class/thermal/thermal_zone*/temp` and `hwmon` (plain reads, no root, no new word).
   - The overview shows the highest value. Without it (older agent, a VM without sensors) it shows "–". This needs a new agent version, which updates itself.
5. **A calmer host page** (mockup below).
   - **Sections:** six instead of ten. *Überblick*, *Leistung* (load and network), *Speicher* (disks and health), *Updates*, *Dienste & Docker*, and *Verwaltung* (agent, actions, logs, history).
   - **Überblick:** four tiles (CPU, RAM, disk, temperature) with their curves, then one list of what is pending, each line with its button. Nothing else.
6. **Phone:** the same ranking and summary line, then compact rows (four numbers, updates, at most two notes). The top row gets its main button directly; *⋯* holds the rest. The host page uses the same six sections as tabs. The mockup shows the floating pill of item 16 already.
7. **Unchanged:** confirmations, levels, pause, step-up, the agent's rights, the 60-s cache per endpoint.

![Host page, Überblick](assets/item15-host-page.png) ![Hosts on the phone](assets/item15-hosts-phone.png)

**Tests (pure):** the ranking, the summary line, the main action per host, and the ring buffer of the sampler. **Backend:** rights and shape of `/api/hosts/overview`, the sampler only for connected agents with `sysinfo`, and the agent's `temps` parsed and clamped.

**Open for the review:**
- (a) **The sampler:** yes, or curves only while a view is open?
- (b) **The temperature from the agent:** yes, with a new agent version?
- (c) **Remove the big cards on the desktop**, or keep a switch between list and cards?

**Decisions (owner, 2026-11-28):**
- **Sampler:** yes, every 5 minutes, 24 hours, memory only.
- **Temperature:** yes, but only from real sensors; "–" without one, and no column when no host has one.
- **Cards:** the big cards go away; the list only.

#### As built (item 15)

- **Agent 0.11.0** (`tools/julos-agent.py`, `read_temps`): `sysinfo` adds `temps: [{label, c}]`, read from `/sys/class/hwmon` (driver name, `temp*_input`, `temp*_label`), else `/sys/class/thermal/thermal_zone*`.
  - **Only real CPU and board drivers count** (`coretemp`, `k10temp`, `zenpower`, `cpu_thermal`/`soc_thermal`, `x86_pkg_temp`, the Super-I/O chips `nct`/`it8`/`f71`/`w83`, a few laptops).
  - **Never:** ACPI zones (`acpitz`, often a fixed value), disks (they have SMART), GPUs or Wi-Fi.
  - **Nothing in a VM or container** (`detect_virt`), so the owner's VMs report none.
  - **Values:** 5 to 125 °C, hottest first, at most 8.
  - Tested in `tests/agent/test_temps.py`; the version tests moved to 0.11.0. The served version is read from the file, so hosts are offered the update.
- **Server** (`Hosts/HostReports.cs`, `HostTrend.cs`, `HostInfoEndpoints.cs`):
  - **Parsing:** `HostSysinfo.Temps`, parsed and clamped again (at most 8, label 32 characters, 5 to 125).
  - **Sampler:** `HostSampler` (hosted) runs every 5 minutes, starting 30 s after the start.
    - It asks each **connected** agent that announced `sysinfo`, through `HostInfoService` (same 60-second cache).
    - It stores a point (CPU load per core in %, capped at 400; RAM; main disk; highest temperature) in `HostTrend`: 288 points per host, memory only.
    - After a failure a host skips 1, 2, 4, 8 rounds, at most 12.
    - "Paused" hosts: JulOS has no read pause; the action pause only stops writes, so the sampler only skips hosts that are offline or have no agent.
  - `GET /api/hosts/overview`: all own hosts in one call, asked in parallel. Per host: state, system values, update counts (no package list), failed services and the first five unit names, restarting containers, and the last 2 hours of the curve.
  - `GET /api/hosts/{id}/trend`: 24 hours, 404 for a host that is not yours.
  - **Tests:** `HostInfoTests`: overview shape, temperatures cleaned, rights; the sampler asks only `sysinfo`, records, backs off and recovers; the trend keeps at most a day.
- **Rules** (`hostlist.js`, tested in `hostlist.test.mjs`):
  - **Urgency (rank):** offline or error, then security updates or broken packages, then failed services, disk health or a disk ≥ 90 %, then load, RAM, reboot needed or restarting containers, then other updates, then all good, then no agent.
  - **Also:** the summary line, the one main action per host, the temperature (`maxTemp`, `hasTemps`) and the curve points.
- **Desktop Hosts app** (`desktop.js renderHosts`, `hostview.js hostRowHtml`, styles in `hostui.css`):
  - **Layout:** a summary line and one row per host, most urgent first.
  - **Each row:**
    - name with state dot and system or uptime ("zuletzt gesehen" when offline);
    - CPU (load / cores), RAM and disk, each with value, curve and bar;
    - temperature (column only when some host has one);
    - updates (security in red, a click opens the Updates area);
    - up to three notes as chips that open their area.
  - **Buttons:** the main button, then terminal (the last used shell connection of the host), files (the host's first place in Files, new `enterHost`) and the old card menu (`hostMenuHtml`).
  - **Main button:** if the action is allowed (level, pause, local word) it runs it through the usual confirmation; otherwise it says *Updates ansehen* / *Dienste ansehen* / *Neustart ansehen* and opens the area.
  - **Refresh:** the list reloads at most every 55 s while it is open and visible, and at once after an action. The big cards (`hostCardHtml`) are no longer drawn on desktop or phone; the function stays with its tests.
- **Phone** (`mobile.js hostsHtml`): the same rows as compact cards: four numbers, updates top right, two notes, the main button and the menu (44 px). The page *Hosts* keeps the server's load above.
- **Host page** (`hostview.js` `PANELS`, `hostpage.js`, desktop and phone):
  - **Six areas:** Überblick, Leistung (load, network), Speicher, Updates, Dienste & Docker, Verwaltung (actions, logs, history, login, agent).
  - **Navigation:** an area with several sections shows them one below the other; a link to a section (`data-goto`, `data-hgoto`) opens its area and scrolls to it. An explanation shared by sections (no agent) shows once.
  - **Überblick:** four tiles with the 24-hour curve (CPU, RAM, disk, temperature only with a sensor), what is pending with its button (install updates, restart the failed service, restart, plus *Ansehen*), and the machine behind *Mehr zur Maschine*.
  - **Loading:** the *Verwaltung* area loads login, history and units when it opens, as their sections did before.
- **Checked by hand** in my own stack (`julos-ui`, port 18092, throwaway account). A real agent 0.11.0 ran in a throwaway Alpine container on the stack's network (state stored inside the container).
  - **Desktop:** the overview shows the host with values, 4 updates and "Hohe Last" (the dev machine was busy), *Updates ansehen* (the level is read-only), files and the menu; no temperature column (a container has no sensor).
  - **Host page:** six areas and the Überblick tiles; *Verwaltung* shows the sections one below the other.
  - **Phone:** the compact card.
- **Not checked by hand:** the curves with several points (the sampler had only just started), the temperature on real hardware (tested with fake `/sys` trees), a service restart from the row, terminal and files from the row.

### 16. Phone: the floating pill menu, a cleaner phone view, a proper PWA
- The phone menu becomes the **floating white pill you swipe sideways** from base 0.4 (`base/ui/base.css`, "the menu on a phone (0.4)": about 68 px per place, the current one scrolled to the middle, faded edges). JulOS does not use the base UI kit, so the pattern is copied into JulOS (MIT, own code) and kept close to the base; if the base lacks a piece JulOS needs (for example a badge on a place), it is added to the base too and noted for the base chief.
- Go through the phone screens (home, connections, hosts, files, settings) for spacing, touch targets and readability; the proposal lists what changes.
- PWA: the new logo icons (done), name and colours in the manifest, an installable check (Chrome and iOS Safari), a calm offline page, the update prompt when a new version is there.

#### Inventory (item 16)

- **Phone menu today:** `#mNav` (`mobile.js`, `.m3-nav` in `m3.css`) is a 56 px bar along the bottom edge, full width, glass, part of the page layout.
  - Five fixed places: Home, Verbindungen, Dateien, Hosts, Profil; labels 11 px; the current place gets the soft pill behind its icon; arrow keys move between places.
  - No badge on a place; the only count is the bell in the header.
- **The base pill (base 0.4.5, read only):** `.shell-tabs`, `.tabs-scroll`, `.tab`, `.tab-pill`, `.nav-badge` in `base.css`; `fades()`, `centre()`, `navBadge()` in `base.js`.
  - It floats 12 px above the bottom and from the sides (max 420 px), white, radius 30 px, soft shadow.
  - About 68 px and a 44 px target per place, label 10.5 px, scroll snap; the edges fade where more places are hidden; the current place scrolls to the middle (no smooth scroll with reduced motion); a dot or a count can sit on a place.
  - On a 375 px phone five JulOS places need about 340 px of the 339 px inside: they just fit, the swipe is for longer labels and for later places.
- **Phone screens** (own stack, 375 × 812, left picture below):
  - **Targets:** every visible button is at least 40 px, most 44 px. Nothing to fix there.
  - **Small text:** menu labels 11 px; the CPU/RAM/Speicher labels of the server tile 11 px and the host list keys 11.5 px (item 15); help lines 12 px (allowed).
  - **The security hint** (trusted proxy addresses) floats over the content on every screen, about 70 px above the menu, and covers what is below it (on Home "Aktivitäten" is cut).
  - **Titles:** Verbindungen, Hosts (as "Server") and Profil have a page title, Dateien has none; Home shows "JulOS" next to the logo, the other screens only the logo.
  - **Hosts:** the own server's block (load tile, memory, storage, network) fills the first screen; the host list from item 15 starts below the fold.
- **PWA:**
  - **Manifest:** id, name and short name JulOS, German description, `lang`, standalone with `fullscreen` as the first override, the new logo icons (192/512, any and maskable). `background_color` and `theme_color` are the dark `#141218`, while JulOS starts light: the splash on Android is dark, then the app is light.
  - **`index.html`:** theme colour per scheme (then set by the app to the current theme), `apple-mobile-web-app-capable`, `apple-touch-icon` 180. Missing: `apple-mobile-web-app-title` and the status bar style.
  - **`sw.js`:** network first, cache as fallback; a navigation without network gets the cached start page, which then fails at its first API call (login screen or errors). On install it calls `skipWaiting()` at once: **a new version takes over silently** while the open page still runs the old code. There is no update prompt and no offline page.
  - **The base** has `pwa()`: two quiet lines at the top, "Offline …" and "Neue Version · Neu laden" (the new worker waits, the button sends `skip-waiting`, the page reloads on `controllerchange`, an update check when the tab becomes visible again).

#### Proposal (item 16)

![The phone today, the floating pill, the pill swiped](assets/item16-phone-pill.png)

1. **The floating pill, copied from the base** (own code in JulOS, MIT, kept close to the base names so later changes can be compared):
   - Markup in `mobile.js` (nav, scroll strip, a button per place with the pill behind the icon), styles in `mobile.css` with JulOS colours (surface white, the same shadow as the island). The base's `fades()` and `centre()` become two small functions in a pure module with a node test for the fade decision.
   - **Same places, same order;** arrow keys and `aria-current` stay; the current place scrolls to the middle (instant with reduced motion).
   - **Badges:** Hosts gets a red count of hosts that need attention (from the item 15 overview, only once it has been loaded; no extra polling). Profil gets a dot while a security setting is open (see 2).
   - **Room:** the page gets bottom padding for the pill (pill height + 24 px + safe area); snackbars and hints sit above the pill, never on it.
   - **Keyboard:** while a text field has focus on the phone the pill fades out, so it does not ride on the keyboard (the viewport resizes with the keyboard). Full-screen sessions keep hiding it as today.
2. **Phone screens:**
   - **Security hint:** floats only on Home (above the pill, closable as today); on the other screens Profil carries the dot, and the hint stays in Profil › Sicherheit as it is. Nothing about the hint itself changes.
   - **Titles:** Dateien gets its title like the others; the header shows the logo only on every screen, the page title says where you are.
   - **Hosts:** the host list comes first, the own server becomes one compact card under it ("Dieser Server · CPU 57 % · RAM 57 % · Platte 27 %"), a tap opens today's details.
   - **Text:** the 11 and 11.5 px labels go to 12 px; menu labels stay 11 px (the base uses 10.5 px; 12 px would make "Verbindungen" wider than a place).
   - **Spacing:** one side gutter (16 px) and one gap between cards (12 px) on all five screens, checked screen by screen in the browser.
3. **PWA:**

   ![Offline page, update and offline lines, install check](assets/item16-pwa.png)

   - **Manifest:** `background_color` and `theme_color` to the light start colour `#fdf8ff` (one value only; the manifest cannot follow light/dark, the app sets the bar colour itself after start); short description kept.
   - **iOS:** add `apple-mobile-web-app-title` (JulOS) and `apple-mobile-web-app-status-bar-style` (`default`), keep the 180 px icon.
   - **Calm offline page:** `offline.html` (logo, "Keine Verbindung zu JulOS", one sentence, "Erneut versuchen"; reloads by itself on `online`), precached. A navigation that gets no answer gets this page instead of the cached start page: JulOS without its server can show nothing true. Style and script as own files (CSP stays strict).
   - **Update prompt** (the base's pattern): the new worker no longer skips waiting on its own. The page shows a quiet line at the top, "Neue Version · Neu laden"; the button sends `skip-waiting` and the page reloads once the new worker has taken over. **Never an automatic reload** (a running desktop or terminal would be cut). Same line on the desktop, at the top centre above the windows. An update check runs when the tab becomes visible again.
   - **Offline line:** while JulOS is open and the device goes offline, a quiet line "Offline" at the top (own text: "Keine Verbindung, JulOS versucht es weiter"; the base's "shows what was loaded last" is not true for live data). Sessions keep their own reconnect.
   - **Installable check:** Chrome DevTools (manifest, worker, installable) on my stack; iOS Safari "Zum Home-Bildschirm" only by the owner on a real phone (not possible here).
4. **What the base would need** (for the base chief; nothing is changed in the base repo):
   - The pill rides on the keyboard: with `interactive-widget=resizes-content` the fixed pill sits on top of the keyboard while you type. The base could hide `.shell-tabs` while a text field has focus on a narrow screen.
   - Optional: a navigation fallback to an offline page in the base worker for apps whose data is live (the current line says "Gezeigt wird, was zuletzt geladen war", which is only true for apps with cached data).
   - Badges, centring and fades are already there; JulOS needs nothing else from the base.
5. **Tests:** the node test for the fade decision; the existing mobile, i18n and `sw-shell` tests adjusted (offline page in the shell list, `VERSION` bump); a check that the worker answers `skip-waiting` only to its own pages. Shown in the browser at 375 px and on the desktop; no new e2e.

**Open questions (item 16):**
- Keep `fullscreen` as the first display mode? On Android the installed app then hides the status bar (clock, battery). Proposal: plain `standalone`.
- Badge on Hosts (attention count) and the security hint only on Home plus a dot on Profil: agreed?
- A row "Als App installieren" in Profil (button in Chrome, a short hint with the share icon on iOS, "Installiert" when it is)? Not in the item text; proposed as optional.

#### Decisions (item 16, owner and coordinator, 2026-11-28)

- Plain `standalone`, no `fullscreen` (the status bar stays); the remote desktop still goes full screen by itself where it did.
- Count badge on Hosts: yes. The security hint floats only on Home, with a dot on Profil elsewhere: yes.
- "Als App installieren" in Profil: yes, only when the browser offers it (`beforeinstallprompt`); on iOS a short hint instead.
- Hiding the pill while typing and the offline fallback come later in **base 0.4.7** (owner rule CODE-07: parts of the look are built in the base). JulOS keeps small own versions, marked in the code with "eigene Fassung, entfernen sobald base 0.4.7 das hat".

#### As built (item 16)

![The phone as built: floating pill with the count on Hosts, the security hint above it on Home](assets/item16-phone-built.jpg)

- **The pill** (`m3.css` "Das Menue als schwebende weisse Pille", markup and logic in `mobile.js`, pure parts in `navpill.js`):
  - It floats 12 px above the bottom and from the sides (max 420 px), white in light and the darkest surface in dark, radius 30 px. It is no longer part of the page layout: pages, the snackbar, the security hint and the selection bar of Files keep `--m3-nav-space` free at the bottom.
  - Same five places and order; arrow keys and `aria-current` as before (`#mNav` and `.mb[data-go]` stay, so nothing else had to change).
  - `fades()` and `centre()` (names as in the base): the edges fade where places are hidden, the current place scrolls to the middle (instant with reduced motion). A `ResizeObserver` re-centres once the phone view becomes visible.
  - **Places are at least 64 px, not the base's 68:** with 64 the five places fit a 375 px phone without swiping ("Verbindungen" is the wide one). Wider phones look the same as the base.
  - **Badges** (`.nb`, like `navBadge` of the base): Hosts shows the count of hosts that need attention (`summary().attention` from item 15). The hosts overview is now also loaded once when the phone view appears and when the tab comes back (the same 55 s limit, no polling). Profil shows a dot while the proxy hint is open, except on Home where the hint itself stands. The place's `aria-label` names the count or the hint.
  - **While typing** (`isTyping()`: text, search, number and similar fields, text areas, editable elements inside the phone view) the pill fades out and back on blur. *Own version, to be removed with base 0.4.7.*
- **Phone screens:**
  - The proxy hint floats only on Home (`html.m3-home`); nothing else about it changed (Profil › Sicherheit, the bell list).
  - Header: the logo alone on every screen; the page title moves into the bar when you scroll, as before.
  - Dateien has its page title; the Files app mounts below it (its bar stays sticky).
  - **Hosts:** title "Hosts" with *Host hinzufügen* in the title row, then the summary chips and the host list. Below, "Dieser Server" as one line (name, CPU, RAM, storage) that unfolds to the old tiles, memory, storage and network (open state kept across the 15 s refresh). Without the load API the line is simply missing; the "comes soon" card and its three texts are gone.
  - Text: the labels of the load tiles are 12 px (were 11). Side gutter `--m3-pad` 16 px (was 14) on all screens; gaps between cards were already the shared tokens.
- **PWA:**
  - **Manifest:** `display: standalone` only, `background_color` and `theme_color` `#fdf8ff` (the light start colour). `index.html`: `apple-mobile-web-app-title` and `apple-mobile-web-app-status-bar-style` (`default`).
  - **`pwa.js`** (replaces the bare registration in `app.js`; the pattern of the base's `pwa()`): registers the worker; a new version waits and a quiet line at the top says "Neue Version · Neu laden". The button sends `skip-waiting`, and the page reloads once the new worker has taken over. Never an automatic reload. An update check runs when the tab becomes visible. When the device reports offline, a second quiet line "Keine Verbindung, JulOS versucht es weiter" stays until it is back. Both lines hang on the root element, above windows and sessions (`style.css` `.pwa-lines`).
  - **`sw.js`** (pd-v102): no `skipWaiting()` on install any more; `skipWaiting()` only on the `skip-waiting` message. A navigation without network, or with 502/503/504 from the proxy in front, gets `offline.html`. *Own version of the offline fallback, to be removed with base 0.4.7.* `offline.html` with its own `offline.css` and `offline.js` (CSP unchanged; texts from the dictionary; *Erneut versuchen* and an automatic reload on `online` load the address you wanted, not the offline page).
  - **Install row** in Profil › Aussehen (phone only): the button when Chrome offers it (one `beforeinstallprompt` is kept for it and for the existing menu entry of a session, which now uses the same code); on iPhone and iPad a hint ("Teilen-Symbol, dann Zum Home-Bildschirm"); no row when installed or not offered. Search finds the row only while it is shown.
- **Tests:** `tests/frontend/navpill.test.mjs` (fades, centre, typing fields, badge text) and `tests/frontend/pwa.test.mjs` (install row states, iOS detection, the worker waits for the message and serves the offline page, manifest). Frontend 705/705.
- **Checked:** at 375 × 812 in the browser pane (own tab, own address `127.0.0.1:18092`): pill on all five screens light and dark, count on Hosts with a stopped agent, dot on Profil away from Home, the pill hiding while the Home search has focus, Dateien title, Hosts with the unfolding server line, the install row with a simulated offer (the browser's dialog was called, the row went away), the two top lines. **In headless Chromium against the own stack** (the pane does not run service workers): the worker controls the page; with the server stopped a reload shows the offline page and *Erneut versuchen* brings JulOS back; after a change to `sw.js` the line "Neue Version · Neu laden" appears and the button brings in the new worker; Chrome's installability check reports no errors.
- **Not verified:** a real phone (Android install banner, iOS "Zum Home-Bildschirm", the pill above a real on-screen keyboard), the first update from pd-v101 on a live device. Pages of pd-v101 do not know the line yet, so pd-v102 waits until JulOS is closed and opened again; from then on every version offers the button.
- **For the base (0.4.7):** hide `.shell-tabs` while a text field has focus, and an offline page as the navigation fallback. JulOS drops its own versions then.

### 17. Notifications
- Inventory first: where notifications come from (alerts, push, system), how they look in the bell and on the phone.
- Then: grouped by source, clear actions (open, mark done, mute this kind), the count in the island correct, push on the phone matching the bell. Nothing is sent by AI.

#### Inventory (item 17)

![The bell today on the desktop: one group "System" with the proxy hint](assets/item17-bell-now.png)

- **Where notifications come from today:**
  - **The page itself** (`notices.js`, item 7): every toast of the desktop (`notify`, about 30 places) and every snackbar of the phone (`snack`) also goes into the list behind the bell. Groups: *Aufgaben* (host tasks started or finished), *Verbindungen* (drop, reconnect, error, taken over, back), *System* (everything else). This covers errors and the proxy hint, but also small confirmations and tips ("Arbeitsfläche gelöscht", "Fenster verschoben", the dock and immersive tips, "pins full"). The list is kept **only in the page's memory**, at most 100 entries, and is empty after a reload.
  - **The server's host alerts** (`AlertWorker`, docs/PUSH.md): security updates, disk almost full, service or container failed, agent offline, restart needed, back to normal. They are written to `alert_log` (last 50 shown) and sent as Web Push. **They are not in the bell:** they are only visible in Settings › Push-Meldungen, as a list without read state or actions except "open the host".
  - **Passkey events** (`PasskeyService`): "Neuer Passkey eingerichtet" or "entfernt" go out **only as push**; they are not written to `alert_log`, so neither the bell nor the settings list shows them.
  - **Sessions:** the remote session has its own toasts (`app.js toast`), which are not in the list; its connection events are (*Verbindungen*).
  - **AI:** nothing is sent by AI anywhere today.
- **How it looks:**
  - **Desktop:** the bell in the island with the unread count ("9+"); a panel above it with the groups, per entry the time, its action button and ×, "Alle löschen" and per group. Opening the panel marks everything read.
  - **Phone:** the bell only on Home, with the count; a full page with the same panel. *Nicht stören* (per device) holds back toasts and snackbars except errors with an action.
  - **Push** (`sw-push.js`): the text is made on the device from codes (own German and English table in the file, a copy of `alerts.r.*`), several events become one message, and a tap opens the host page.
- **Found while looking (bugs):**
  - **Push messages have no handler since 0.18.0:** the merge `442ca688` (2026-11-20) dropped `importScripts('/sw-push.js')` from `sw.js`, and it never came back. A push arrives, but the worker has no `push` or `notificationclick` handler. Chrome then typically shows its own "updated in the background" notice, and a tap does not open the host.
  - In the settings list a passkey event would read "Testmeldung" (`alerts.js` knows no `passkey_*` text). It does not happen today only because passkey events are not logged.
  - The count in the island counts small confirmations as unread, and it is lost on every reload. A host alert never raises it.

#### Proposal (item 17)

![Proposal: one list by source with Open, Done and Mute this kind; the same on the phone; push equals the entry](assets/item17-proposal.png)

0. **First, as its own small commit (a fix for the live version):** `importScripts('/sw-push.js')` back into `sw.js`, with a test in `sw-shell.test.mjs` so a merge cannot drop it again.
1. **One list, grouped by source,** in this order:
   - **Hosts:** the server's alerts. They come from `alert_log`, so they stay over a reload and on every device of the person.
   - **Aufgaben** and **Verbindungen:** as today, in the page only.
   - **Sicherheit:** the proxy hint; passkey events, now also written to `alert_log` with their own text.
   - **System:** errors.
   Small confirmations and tips stay a toast or snackbar and **no longer enter the list**. The rule: an entry is kept if it is an error, has an action, or belongs to *Hosts*, *Aufgaben*, *Verbindungen* or *Sicherheit*.
2. **Clear actions per entry:**
   - **Öffnen:** the host page, the task, the connection or the security page.
   - **Erledigt:** the entry leaves the list. For host and security entries this is stored on the server (new column `alert_log.done_at`, migration 032); page entries just go.
   - **⋯ → Diese Art stummschalten:**
     - *Hosts:* switches off that rule in the push settings (the same switch as in Settings, with an undo snackbar).
     - *Verbindungen:* a switch per device, "Verbindungsereignisse nicht in die Liste".
     - *Security entries cannot be muted.*
   - **Alle erledigt** at the top, **Erledigt** per group.
3. **The count is right and the same everywhere** (desktop island and phone bell): the entries not yet seen, summed over all sources. Opening the panel marks them seen (as today); *Erledigt* removes them.
   - **Loading host entries:** a new `GET /api/notices` (the user's own `alert_log` rows not done, newest 50, with `seen`). It is asked at start, when the tab becomes visible, every 60 s while visible, and at once when a push arrives (the worker tells open pages).
   - **Server calls:** `POST /api/notices/seen` (up to an id) and `POST /api/notices/{id}/done` and `/done-all`. All behind the session, with header and origin as every change, and only rows of the same user.
4. **Push matches the bell:**
   - **Same words:** the message uses the same text as the entry. The German and English texts in `sw-push.js` stay (a worker cannot load the dictionary module), and a node test checks that they equal `alerts.r.*`, `alerts.ok.*` and the new `passkey_*` keys word for word.
   - **Tap:** opens the host page as today, and the entry counts as seen.
   - **Android:** the message gets two buttons, *Öffnen* and *Erledigt*. *Erledigt* calls the same `done` route from the worker, with the session cookie and the JulOS header. iOS shows no buttons; a tap opens.
   - **Payload:** gets the log id per entry (`l`), still no paths, output or secrets.
5. **Not changed:** quiet hours, the rules and their thresholds, *Nicht stören* (per device, only toasts), the 30-minute pause per host and rule, the limit of 50 entries. **Nothing is written or sent by AI**; there is no AI source in the list.
6. **Tests:**
   - node tests for which entries are kept (rule 1), the count over sources, and the push texts against the dictionary;
   - backend tests for the three routes (own rows only, done and seen) and the passkey log entry;
   - the backend suite once, since this changes server code.
   - A real phone push stays for the owner (the test button).

**Open questions (item 17):**
- Mute per host ("Nur für nas stummschalten") as well? PUSH.md lists per-host rules as "later". I would leave it out of this item.
- The *Erledigt* button inside the Android notification: yes, or keep the notification as tap-only?
- Should connection events stay page-only (privacy rule of item 7, names of connections), as proposed?

#### Decisions (item 17, owner and coordinator, 2026-11-28)

- No mute per host (later, as PUSH.md says).
- *Erledigt* as a button in the Android notification, next to *Öffnen*; a tap still opens.
- Connection events stay page-only (privacy rule from item 7).
- The rest as proposed: migration 032, the routes, one count, push text equal to the entry, passkey events in the log, nothing from AI.
- Step 0 (the lost `importScripts`) was fixed by the coordinator on `claude/shell-umbau` (5b5aa43f, ships with 0.34.0) and merged in here.

#### As built (item 17)

![The bell as built: by source on the desktop and on the phone, with Öffnen, Erledigt and Diese Art stummschalten](assets/item17-built.png)

- **Server:**
  - `032_notices.sql` adds `alert_log.seen_at` and `done_at`. Existing rows count as seen, so the bell does not jump up after the update.
  - `PushStore` gets `NoticesAsync` (not done, without the test message, newest 50), `SeenAsync`, `DoneAsync` and `DoneAllAsync` (group `hosts`, `security` or all). Every query names the user.
  - Routes in `PushEndpoints`: `GET /api/notices` (items with `group`, plus `unseen`), `POST /api/notices/seen`, `POST /api/notices/{id}/done` and `POST /api/notices/done-all`.
  - `PushItem` carries the log number, written as `l` in the payload; `AlertRunner` passes it.
  - `PushService.LogAndSendAsync` writes a passkey event to the log and sends it at once, also in quiet hours as before. `PasskeyService` uses it.
- **Browser:**
  - **`notices.js`:** groups `hosts`, `tasks`, `connections`, `security`, `system`.
    - `keepNotice`: only errors, entries with an action and the fixed sources enter the list. Small confirmations and tips stay a toast or snackbar.
    - `setRemote` holds the server's entries next to the page's; something read here stays read across a reload of the list. `unread` counts both.
  - **`noticefeed.js`** (new):
    - The rule texts, shared with the settings list (`alerts.js` imports them), and `toEntry`: the title is the name, the text is the rule, as in the push message.
    - `muteKey` and `canMute`: host rules, or for "back to normal" its recover switch; connection events per device; security never.
    - `noticeTime`: the day is shown when the entry is not from today.
    - `createFeed`: loads at sign-in, when the tab becomes visible, every 60 s while visible, and when the worker says a push arrived. It also sends seen, done and done-all.
    - `muteRule`: switches the rule off with the same settings call as the push dialog and returns the old settings for *Rückgängig*.
  - **The panel** (`desktop-centre.js`, the same element on the phone):
    - Per group the name, the count and ✓ *Erledigt*. Per entry the title, text, time and *Öffnen*.
    - On the right ✓ *Erledigt*, and the bell-off icon *Diese Art stummschalten* where `canMute` allows it. At the top *Alle erledigt*.
    - Opening it marks everything seen, also on the server.
  - **Desktop and phone** (`desktop.js`, `mobile.js`):
    - The feed starts at sign-in and stops at sign-out.
    - The proxy hint is under *Sicherheit*.
    - Muting shows a toast or snackbar with *Rückgängig*. It also appears under *Nicht stören*, because it answers the person's own click.
    - The count on the bell (island, phone Home) is `unread()` over all sources.
  - **Connection events:** a switch per device, *Verbindungsereignisse in der Glocke zeigen (dieses Gerät)*, in the dialog Push-Meldungen; *Diese Art stummschalten* on such an entry turns it off.
  - **`sw-push.js`:**
    - The texts gain *Öffnen* and *Erledigt*, and each message carries the log numbers.
    - With numbers, the notification has the two buttons. *Erledigt* calls `done` from the worker with the session cookie and the JulOS header, without opening JulOS. A tap opens as before and posts `seen`.
    - Every push tells open pages to reload the bell.
  - New glyph `bellOff`; service worker pd-v103.
- **Tests:**
  - **Frontend 713/713,** with these new or changed:
    - `noticefeed.test.mjs`: entry from a row; mute rules; time; push texts equal to the dictionary word for word (the worker file is run in a `vm`); the worker uses the JulOS header and the session cookie.
    - `notices.test.mjs`: keep rule, server entries mixed in, read kept, *Erledigt* returns the entry.
  - **Backend:** `NoticeTests`, 3 tests:
    - store: own rows only, seen up to, done, done-all per group, the test message left out;
    - routes: session, header, 404 for another person's row, 400 for an unknown group;
    - a passkey event in the log, and the log number in the payload.
  - **Full suite:** 1075 passed, 38 skipped (no SSH target), 1 failed: `OidcHardeningTests` (14 parallel token requests, three got 500 under load). That class alone passed 35/35 right after. No file of that area changed here.
- **Checked:**
  - In headless Chromium against my stack (`127.0.0.1:18092`), with three log rows inserted by hand plus a real "Agent offline" from the worker:
    - the desktop panel by source with the count 5, *Erledigt* gone on the server;
    - *Diese Art stummschalten* switched the rule off and *Rückgängig* switched it back;
    - after the desktop opened the list, the phone page showed the same groups and its bell only the local proxy hint.
  - In the browser pane: the groups, the buttons per entry, `seen` on the server.
- **Not verified:**
  - a real push on a phone, so neither the Android buttons nor a tap;
  - the worker calling `done` (it can only be triggered from a real notification);
  - iOS.

### 18. Taskbar of a VM: its windows in the JulOS island (owner chose "In der JulOS-Insel")
- In a full-screen session the island shows the VM's open windows as entries (icon, title on hover, active one marked); click switches, middle click or menu closes; the VM's own panel is cut away (step 2 and 3 of [DOCK-REMOTE-TASKBAR.md](archive/DOCK-REMOTE-TASKBAR.md), now with the island instead of pills).
- The window list comes from the host agent (X11/Wayland on Linux; Windows later). Without the agent, the session falls back to the strip of step 1. Read only plus the window actions; no other new rights for the agent.

#### Inventory (item 18)

- **Much of it exists already** ([DOCK.md](DOCK.md), built 2026-11-27; island from items 11 and 12):
  - **Agent:** while a desktop session has the focus and the desktop agent is there, the island shows the session's tile and then the VM's programs (`remote-apps.js` `groupWindows`, `desktop-remote-apps.js`). The agent's window list (`/v1/windows`, every 2 s through the session's `pollWindows`) and app list (`/v1/apps`) feed it.
  - **One entry per program**, with a dot per window (at most 3); the active program has a stronger tile and a wide dot. Pinned programs stay as launchers.
  - **Click:** start when nothing runs, bring forward or minimise one window, show the title list for several. **Hover** (300 ms), long press or the context key opens a popover with the window titles (click activates, × closes), *Neues Fenster*, *Anheften* / *Lösen*, *Nach links* / *Nach rechts*. **Middle click** starts a new window.
  - **The VM's panel** is hidden through the agent's *Apps mode* (`POST /mode {apps}`). The agent writes `autohide-behavior` of the XFCE panels with `xfconf-query` and restores it after 90 s without requests. **This works only under XFCE and is a write on the host.** Elsewhere the panel stays in the picture.
  - **Without an agent:** step 1 of [DOCK-REMOTE-TASKBAR.md](archive/DOCK-REMOTE-TASKBAR.md), the marked panel strip cut from the picture and shown in the dock (per connection, in this browser).
  - **Full-screen session** (item 12): the island hides while a window in *ganze Fläche* is in front and comes back at the lower edge; then it shows the same programs.
- **The agent and the window systems:**
  - The desktop agent uses Wnck and Gdk, so it needs an **X11 session**; it refuses Wayland without XWayland (`missing_requirements`). The xrdp desktops JulOS connects to are X11.
  - **Wayland has no common way for a foreign program to list or switch windows.** GNOME needs a Shell extension; KDE has its own scripting. A Wayland window list is therefore not a small step.
  - **Windows:** no agent yet.
  - The agent reads the screen size and windows but not the panel's place. Gdk's *work area* (screen minus panels) can be read without new rights or packages.
- **What the item asks beyond this:**
  - entries per **window**, not per program;
  - **middle click closes** (today it starts a new window);
  - the VM's panel **cut away** on any X11 desktop, not only XFCE, and without writing on the host.

#### Proposal (item 18)

![Today: programs grouped, the VM panel hidden through xfconf or still in the picture. Proposal: one entry per window, the panel cut from the picture](assets/item18-island.png)

1. **One entry per window** while a desktop session with an agent has the focus (floating or *ganze Fläche*):
   - **Entry:** the window's icon (from the agent, the app's icon as fallback), the title as tooltip and accessible name, the active window marked (stronger tile, wide dot), a minimised one dimmed.
   - **Order:** windows of the same program stand next to each other, in the order they first appeared (the stable order of `groupWindows` per window). Pinned programs without an open window stay as launchers at the front, as today.
   - **Click** activates, or minimises the active one. **Middle click closes** the window, with the existing close call and no confirmation, as × in the popover.
   - **Menu** (right click, long press, context key): *Schließen*, *Minimieren*, *Neues Fenster* (moved here from the middle click), *Anheften* / *Lösen*.
   - **Many windows:** above 10 windows the entries of one program fold into one entry with a count and the title list, as today, so the island never grows beyond the screen.
   - **Pure logic** in `remote-apps.js` (`windowEntries`) with node tests; `desktop-remote-apps.js` draws it.
2. **The VM's panel is cut away, not hidden on the host:**
   - **Agent 0.12.0:** `/v1/windows` adds `workarea: {x, y, w, h}` from Gdk (the monitor's work area, read only).
   - **Session:** from screen size and work area it derives side and depth of the panel (pure function, tested). It then asks the VM for the size plus the panel, as step 1 does with a marked strip, and **does not show the strip**: the picture has no panel, and the island lists the windows.
   - **Works on every X11 desktop with a panel** (XFCE, GNOME on Xorg, KDE on X11, MATE), with no write on the host.
   - **Apps mode** (the `xfconf` write) is no longer needed for the dock. I propose to stop calling it from the dock; the mode switch in the session's own window bar stays for those who want it.
3. **Fallback and limits:**
   - **Without an agent, or an agent older than 0.12.0:** the step 1 strip in the dock, if marked, as today.
   - **Wayland:** the agent stays X11 (it says so when it starts). A window list there needs a GNOME Shell extension and is not part of this item.
   - **Windows:** later, with a Windows agent.
   - **Phone:** keeps its window strip (item 9), and gets the per-window logic from the same file. Its look does not change.
4. **Rights:** read only plus the window actions that exist (activate, minimise, close); no new right for the agent. AGENT_API.md documents `workarea`.
5. **Tests:**
   - `windowEntries` (order, folding, active, pinned launchers) and `panelFromWorkarea` (four sides, no panel, odd values);
   - an agent test for `workarea` with a fake Gdk;
   - no server change and no backend suite (the server only offers the new agent version);
   - checked by hand against the XFCE test desktop of the dev stack (with the agent).

**Open questions (item 18):**
- Stop calling *Apps mode* (the `xfconf` write on the host) from the dock, as proposed, now that the panel is cut from the picture?
- Fold windows of one program above 10 windows, or a different limit?
- Middle click closes a window without asking (as × in today's popover): agreed?

#### Decisions (item 18, owner and coordinator, 2026-11-28)

- **XFCE panel write:** the dock stops writing it; the panel is cut from the picture. The old write stays only where it is an explicit user action: the switch in the session's window bar and its menu entry. The dock's automatic call and its restore calls are removed.
- **Folding:** one program's windows fold above 10.
- **Middle click** closes without asking, using the normal close request, so the program can still ask about unsaved work (like × today).
- **Testing:** own RDP target and agent in the julos-ui stack, never the 18090 stack.

#### As built (item 18)

![As built: a desktop session in the own stack; the XFCE top panel cut from the picture, both terminal windows in the island, the active one marked](assets/item18-built.png)

- **Agent 0.12.0** (`workarea_of`, `primary_monitor`): `/v1/windows` adds `workarea: {x, y, w, h, mw, mh}`. These are the primary monitor's area without panels and its full size, in pixels, read from Gdk (scale factor applied, offset relative to the monitor). It is `null` when there is nothing to read. Read only, no new right, no new package.
- **`remote-apps.js`:**
  - **`windowEntries`:** one entry per window, key `w:<id>`, windows of one program side by side in the stable order of `groupWindows`; pinned programs without a window stay launchers. Above `FOLD_AT` = 10 windows in all, programs with several windows fold back into one entry.
  - **Pins:** the pin belongs to the program. Only its first window carries `pinned`, for the order and dragging; every window carries `pinnedApp`, for the menu.
  - **`panelFromWorkarea`:** the side with the widest margin outside the work area, depth 8 to 400 px and at most half the screen, otherwise none. **Only one side is cut;** a second panel stays in the picture.
- **Session** (`app.js`):
  - `strip()` is the strip that leaves the picture: the cut panel while the dock shows this session's windows (`setPanelCut`, `cutting()`), else the marked strip of step 1. `syncPanelCut` reads the work area on every window poll and re-sizes only when side or depth change (one pixel of rounding is ignored).
  - The geometry (`computeRemote`, `fitDisplay`, the offset for pointer and picture) uses `strip()`.
  - `taskbar()` (the strip drawn in the dock) is empty while a cut is active, so a marked strip and the cut never show together.
  - The same places as step 1 apply: desktop layout, not real full screen, not immersive, not a pop-out, not a fixed resolution.
  - The unused `setAgentMode` is removed.
- **Dock** (`desktop.js`, `desktop-remote-apps.js`):
  - The island uses `windowEntries`. **Middle click** on a window entry sends the normal close; on a launcher it starts the program as before.
  - **Menu** of a window entry: the title with ×, *Minimieren*, *Anheften* / *Lösen* (for the program), *Neues Fenster*. The label of a window entry is "title (program)".
  - `syncRemoteApps` calls `setPanelCut(true)` for the session it shows and `false` for the one it leaves. It no longer calls `POST /mode` at all.
- **Phone:** unchanged (its window strip groups per program as before).
- **Docs:** DOCK.md, DOCK-REMOTE-TASKBAR.md (steps 2 and 3 built), AGENT_API.md (`workarea`, modes), CHANGELOG; service worker pd-v104. BACKLOG lists the flaky `OidcHardeningTests`.
- **Tests:**
  - Frontend 716/716, new: `windowEntries` (order, pins, launchers, folding) and `panelFromWorkarea` (four sides, two panels, none, too thin, too deep, bad values).
  - Agent: `workarea_of` with a fake monitor (3 tests); the version tests are updated to 0.12.0. No server code changed, so the full backend suite did not run; the agent-version test (class `AgentLinkTests`, which holds the version check) passed 98/98 with 0.12.0. The agent's own suite: 225 of 226 pass; the one failure is the installer test (`test_the_user_service_is_an_option_and_an_existing_one_stays`), which depends on this machine's setup and was red before this round.
- **Checked** in headless Chromium against the own stack, with an own RDP target (XFCE, agent 0.12.0 from this branch):
  - The agent reported the top panel, and the session cut `top, 27 px`. The picture has no panel, and the VM was asked for the window plus 27 px.
  - Two terminal windows appeared as two island entries, the active one marked.
  - The menu showed close, *Minimieren*, *Anheften*, *Neues Fenster*.
  - A middle click closed one window.
  - The agent stayed in `desktop` mode, so nothing was written on the target.
- **Not verified:**
  - GNOME, KDE or MATE on X11;
  - a panel at the left or right (only the arithmetic is tested);
  - HiDPI;
  - real full screen;
  - the browser pane by hand (I used headless Chromium only);
  - a desktop with two panels: only the wider is cut, the XFCE test desktop's bottom dock hides itself.

#### Addendum (item 18): full-width bar in the full-screen state (owner, 2026-11-28, proposal)

Owner's wish: when an app or window is full screen, the dock becomes a full-width bar, even when nothing extra is shown. Think about what could usefully sit in it for other apps.

![Today: the island floats over a full-screen window. Proposal: the same dock as a full-width bar, the window ends above it](assets/item18-fullbar.png)
(The mockup is composed from the real dock of the item 18 screenshot; the bar's final spacing is decided while building.)

**How the island becomes a bar**
- **When:** exactly in the state the dock already knows as "a full window is in front" (`fullFront()`, item 12). Without a full window the floating island stays as it is.
- **Look:** the same calm dark surface and rounding language as the island, but the full width at the bottom edge with a thin top line instead of a floating pill. No new colours, no new symbols.
- **Icons:** the same size as the island's (42 px at the medium size, 44 px on the tablet, strokes at 54 % of the tile). The bar gets taller only by its own padding; nothing shrinks (the complaint of item 12).
- **Three zones, same order as the island:**
  - Left: launcher, the JulOS apps and the connection tile(s), as now.
  - Middle: whatever the front window offers (below), otherwise **empty**. The VM's windows of item 18 are the first content of this zone; the Linux programs' pinned launchers stay as they are today.
  - Right: the status (control centre, notifications, clock), as now.
- **Modes keep their rules:**
  - *automatisch*: the bar hides while a full window is in front and comes back at the lower edge (swipe up on the tablet), as the island does today. It is then a bar over the window, not a pill.
  - *immer*: the bar stays, and the full window ends above it (the window area loses the bar's height, as it already loses the island's).
  - Other modes follow the same line: wherever the island would show over a full window, the bar shows.
- **Not changed:** floating windows, snapping, the phone (its pill menu), item 19's dock side (a bar at the left or right would be a column; to be settled there).
- **Where it lives:** `desktop.css` (a `.dk-dock.bar` variant on the existing element, so the zones, sizes and hide logic are reused), `desktop.js` (`fullFront()` toggles the class; `dockHeight` stays the bar's height for the window area). Pure logic for what the middle zone shows goes into a small tested function; the drawing gets no test.

**What could sit in the middle, per app** (honest list; "worth it" is my view)

| Front app | Middle zone | Worth it? |
|---|---|---|
| Session (desktop, VNC) | The VM's windows, one entry per window (already built) | Yes, this is the reason for the bar |
| Dateien | Open folders as tabs, or the places (home, recent, bookmarks) | Maybe: only if Dateien gets tabs; places duplicate the sidebar. Not for the first build |
| Hosts | Hosts that need attention (offline, update pending), a click opens that host | Yes, small and useful: it is the one thing one wants to see while a host page is full screen. Hidden when all is fine, so the middle stays empty |
| Verbindungen | Recently used connections | Little: the launcher and its search do this |
| Einstellungen, System, Apps | Nothing | No |
| Modules | Nothing now. An app could later offer a few entries (an API) | Not now; it would be a new interface to keep stable |

My proposal for the first build: the bar itself, the session's windows in the middle, and Hosts' attention list. Everything else stays empty.

**Open questions**
- Is the bar's top line enough to tell it from the window, or should it be a little lighter than the island?
- Should *automatisch* bring the bar back at the lower edge as today, or stay hidden until a key press? (I keep the edge.)
- Hosts' attention list in the first build, or the bar alone and the session's windows?

#### As built (item 18 addendum: full-width bar)

![As built: a desktop session full screen; the dock is a full-width bar, launcher and apps left, the VM's window in the middle, status right](assets/item18-fullbar-built.png)

Decisions of the coordinator: the same surface as the island plus the thin top line (no lighter; if the line is too weak in dark mode, a soft shadow upward, which is in); *automatisch* keeps the lower-edge return; first build = bar, session windows, Hosts attention list; Files and the rest stay empty; the side is item 19.

- **State:** `applyDock` puts the class `bar` on `.dk-dockrow` exactly while `fullOn` (a full window in front, `fullFront()`); otherwise the floating island as before.
- **Look** (`desktop.css`, `.dk-dockrow.bar`): full width, no gap to the edge, no rounding, only the top line, an upward soft shadow. Same surface colour and the same icons (42 px at the medium size, 44 px on the tablet).
- **Zones:** `.dk-dm` is `display: contents` in the bar, so launcher, JulOS apps, the middle (`.dk-ra` or `.dk-hb`, centred, growing) and the status (pushed right) are direct neighbours. Without content the middle is empty.
- **Space:** `dockTop()` loses the island gap while `fullOn`, so with *immer* the full window ends directly above the bar (reserve 52 px at the medium size, was 62). With *automatisch* the bar is away until the edge brings it back, as the island does.
- **Hosts attention list:** `barHosts` in `hostlist.js` (tested) takes the hosts of rank 0 to 3 from the overview, most urgent first, at most 4 and "+n weitere". Shown in `#dkHostBar` only while the Hosts app is the full window in front; it is hidden when all is fine. A click opens that host; the tooltip names the reason. Marks: red for not connected or security updates, amber otherwise (existing status colours). It refreshes with the overview load (`renderBarMid`).
- **Tests:** frontend 717/717, new: `barHosts` (order, tone, cut, nothing to show). No server code changed, so no backend suite. The i18n and CSS-colour checks of the frontend tests ran and caught two mistakes, now fixed. Service worker pd-v105.
- **Checked** in headless Chromium against the own stack at 1400x860 `?desktop`: with the Testdesktop session full screen the bar is 1400 x 52 at the bottom, icons 42 x 42, one island entry per VM window in the middle, status right; the session stage ends above the bar. The Hosts app maximised shows the bar with the chip "Mein Rechner" (agent not connected) in the middle.
- **Not verified:** the *automatisch* mode and the edge return in this build (only the unchanged `dockAway` logic and *immer*), the tablet width and touch, light mode, a Hosts list with several attention hosts and the "+n weitere" text (pure function tested only), the shadow in dark mode by eye on a bright window, the browser pane by hand.

#### Handover (item 18, 2026-11-28; building moves to another session)

- **Done:**
  - The VM window part of item 18, as above: agent 0.12.0 `workarea`, one island entry per window with folding above 10, middle click closes, the panel cut from the picture, no XFCE write from the dock.
  - Docs (DOCK.md, DOCK-REMOTE-TASKBAR.md, AGENT_API.md, CHANGELOG, BACKLOG) and tests (frontend, agent).
- **Not done yet:**
  - **The owner's full-width bar (new wish, 2026-11-28).** When any window is full screen, the island becomes a full-width bar at the bottom: same calm look, same icons at full size, launcher, apps and status where they are in the island, an empty middle when there is nothing to show; the *automatisch* and *immer* rules stay (*immer*: the window ends above the bar); without a full-screen window it stays the floating island. Plus a short, honest list of what could sit in the middle per app (session: the VM's windows; Files: open folders or places; Hosts: the hosts needing attention; Settings: nothing), with the ones worth it marked. **Proposal and one mockup first, then the coordinator's OK, then build.** Nothing of it is written or built yet.
  - Checks by hand in a browser tab (only headless Chromium so far); GNOME/KDE on X11; a side panel; HiDPI.
- **Next concrete steps:**
  1. Write the full-width bar addendum here (short text, one mockup in `docs/assets/item18-fullbar.png`), commit, report, wait for the OK.
  2. After the OK: in `desktop.js` the dock already knows "a full window is in front" (`fullFront()`, `syncFullFront`, item 12). Add a full-width variant of `.dk-dock` for that state in `desktop.css`, keeping icon sizes, with the remote-apps part in the middle; check *automatisch* and *immer* and that windows end above the bar in *immer*.
  3. Then item 19 (inventory and proposal first).
- **Test setup** (all on this machine, nothing in the repo):
  - **Stack:** compose project `julos-ui` from this worktree, `docker compose -p julos-ui --env-file <scratch>/ui/env -f deploy/dev/compose.yaml -f <scratch>/ui/ports.yaml up -d --build <service>`. Ports: the server on `127.0.0.1:18092`, postgres on `127.0.0.1:45434` (backend tests use `JULOS_TEST_DB` against it).
  - **Services:** `julos` and `postgres`; `rdp-target`, the XFCE test desktop with the agent built from this branch, reachable only inside the stack as `rdp-target:3389` with the fixed test login from `deploy/dev/compose.yaml`. Also a throwaway host-agent container `julos-ui-agent`.
  - **Account:** the throwaway account `uitest`; its password and TOTP secret are only in the builder's scratch folder (`ui/account`), never in the repo.
  - **Connections:** a connection "Testdesktop" on the host "Testdesktop" points at the RDP target. It must not hang on "Mein Rechner", which has a connected host agent and would take the window requests.
  - **Browser:** use `127.0.0.1:18092` only; on `localhost` the session cookie would clash with the owner's 18090 stack. Headless Chromium scripts in the old scratch folder (`m16/n18.mjs`) log in with a fresh TOTP code, take over the kept session and read the island.

### 19. Dock at the left or right, an own wallpaper
- Appearance: dock position bottom, left or right (the island turns vertical; snapping and full-screen rules keep working).
- Appearance: upload an own wallpaper (stored per person on the server, size limit, image types checked, shown on all devices of the person).

#### Inventory (item 19)

- **Dock position today: bottom only, built into many places.** `APPEARANCE.md` says "at the bottom only". What depends on it:
  - **Space for windows:** `dockReserve()` (a height) feeds `--dk-reserve`, which `.dk-win.max` and full windows subtract from their height; `viewport()`, `appSize`, `defaultRect`, `fitRect`, the `autoHeight` max height and the Files window all use `BAR_H` (top) and `dockReserve()` (bottom).
  - **The VM taskbar inset** already has four sides (`taskbar.inset()` gives top, right, bottom, left as `--dk-tb-*`): the right pattern to copy, and it must add to a side dock.
  - **Dock layout:** `.dk-dockrow` (bottom, centred), `.dk-dock` (a row, `border-top`, tooltips above), the fold knob, the island's hide/return at the *bottom* edge (`dockAway`, edge dwell, tablet swipe up), the full-width bar of item 18 (a row), the launcher panel (`bottom: var(--dk-dock-top)`), toasts, `.sec-hint`, the notification and control panels, menus and popovers opening "above" an anchor (`'above'`), the Linux programs' popover, desktop icons area (`deskArea`: `h = clientHeight - BAR_H - dockTop()`), snap layouts (item 1: the snap targets use the viewport minus the bar and the reserve).
  - **Touch:** the tablet's swipe up from the bottom brings the island back; a side dock needs a swipe in from that side (and must not collide with the browser's back gesture on the left edge, or Android's gesture bars).
  - **Appearance setting:** `dock: { mode, size, remote }`, normalised on both sides (`normalizeAppearance`, `SettingsRules.WriteAppearance`, a backend test): a new field `dock.side` is a small, safe addition.
  - Phone: has its own shell (pill menu), unaffected.
- **Wallpaper today:** `appearance.bg` is one of 8 ids (`scene`, five gradients, two patterns); `wallpaperCss(id, dark)` builds the CSS and sets `--dk-bg-image`; the colours were chosen so text stays readable (`theme-css.test.mjs`). `APPEARANCE.md` explains why there is no free picture: **the menu bar and the dock would have to stay readable over any picture**.
- **Server side for a picture:** nothing exists. Settings are small JSON values (`SettingsStore`), no binary store. There is no image library on the server (only signature checks in the Files preview and the AI gateway's allowed types). The CSP already allows `img-src 'self' data: blob:`, so a picture served by the same origin needs no policy change.

#### Proposal (item 19)

![Dock on the left as a vertical island, and on the right as a full-height bar in the full-screen state](assets/item19-dock-side.png)
(The mockup is composed from the real dock pictures; spacing is decided while building.)

**1. Dock side: bottom (default), left or right**

- **Setting:** `appearance.dock.side` = `bottom` | `left` | `right` in *Darstellung*, next to the size, also in the control centre's dock row; saved per person like the rest. One server rule (the field is checked against the three words), one backend test.
- **One work area instead of a bottom height:** a pure function `workArea(viewport, { side, dock, bar, taskbarInset })` returns `{ x, y, w, h }` (tested for all three sides, all modes, with and without the VM taskbar inset). Everything that today computes `v.h - BAR_H - dockReserve()` asks it. The CSS variable `--dk-reserve` becomes four variables `--dk-in-t/r/b/l` (the VM taskbar's `--dk-tb-*` stay and add on).
- **The island:** `.dk-dockrow` sits at the chosen edge; `.dk-dock` becomes a column (`flex-direction: column`), the dividers turn horizontal, the Linux programs group stays after the sessions, the status (control, bell, clock) at the end; the clock shows hours and minutes stacked, and the date as tooltip. Icons keep their size (42 px, 44 px on the tablet), the tooltips open to the side, popovers and menus that opened "above" open "beside".
- **Modes keep their rules** (*automatisch*, *immer*, *einklappbar*): the edge that brings the island back is the dock's edge, the fold knob sits on that edge; with *immer* windows and the desktop icons end beside the island (`workArea`).
- **Full-screen state:** the full-width bar of item 18 becomes a **full-height bar** at that side, same look and zones (launcher at the top, apps, the middle with session windows or the Hosts list, status at the bottom).
- **Tablet:** the swipe starts at the dock's edge; the left edge is only offered on the tablet when it does not collide with the browser's back swipe (I would offer *left* and *right* on the desktop first and on the tablet only *bottom* and *right*, decided after a try on a real tablet).
- **Other bottom-anchored things** move with the side: the launcher panel opens beside the dock (at its end), toasts and the sec hint stay at the bottom centre above the bottom dock only; with a side dock they sit at the bottom edge of the work area, the desktop icons area, snap targets and window default positions follow `workArea`.
- **Not touched:** the phone, the thin VM strip of the old step 1 (still bottom), workspaces (they store window rectangles in pixels; a rectangle that no longer fits the work area is fitted as today).
- **Tests:** `workArea` and the side rules (pure), `normalizeAppearance` with `dock.side`, the backend rule; display and the menu entries by hand.

**2. Own wallpaper (per person, on the server)**

- **Choosing:** in *Darstellung* under the background, next to the eight ones: *Eigenes Bild* (choose a file, drag a file onto the card, *Entfernen*). `appearance.bg` gets the value `own`; the picture itself is not in the setting.
- **Storage:** a new table `user_wallpaper(user_id primary key, content_type, data bytea, updated_at)` (migration 033, plain SQL like the others), at most one picture per person, at most **4 MB** stored; it is part of the data that sign-out and account deletion remove. `GET /api/wallpaper` (own picture only, behind the session, `ETag`, `Cache-Control: private, max-age=3600`), `PUT /api/wallpaper` (replace, JulOS header and same origin as the other writes), `DELETE`.
- **The page makes the picture safe, the server checks it again:**
  - the browser **re-encodes** the chosen picture (canvas, at most 2560 px on the long side, WebP or JPEG at quality about 0.85): that strips metadata (EXIF location), animation and anything odd, and keeps the upload small;
  - the server accepts only PNG, JPEG and WebP by **signature** (not by name or the claimed type), limits the size, stores the bytes and serves them with the content type it detected, `X-Content-Type-Options: nosniff` and `Content-Security-Policy: sandbox` on that response. It does not decode the picture (no image library, nothing to attack). A hostile client could upload a malformed but correctly signed file: the browser then simply fails to draw it and falls back to the scene.
- **Readability over any picture:** the menu bar and the dock keep their frosted glass; for `own` a soft dark scrim (a gradient behind the bar and the dock, strength by theme) and a *Helligkeit des Bildes* slider (dim 0 to 60 %) so text stays readable; the text contrast of the bar is checked against the darkest and the lightest case of the scrim. A picture is never used behind app windows.
- **All devices:** the page asks `GET /api/wallpaper` when `bg === 'own'` and caches the blob in the service worker's runtime cache and as an object URL; a version number in the setting (`appearance.bgv`) makes other devices refetch after a change. The phone shell uses it only if it draws the desktop background (it does not today), so unchanged.
- **Fit:** *Füllen* (cover, centred) by default; *Einpassen* and *Kacheln* later if wanted.
- **Tests:** `wallpaperCss('own')`, the picture signature check (backend, security-relevant: wrong signature, too big, other user), the ETag and ownership of `GET`, no private data in logs. Checked by hand at 1300x820 with two pictures.
- **Security note:** no new third party, no URL input (so no server-side fetch), per-user rows only, the response cannot run script.

**Open questions (item 19):**
- Dock *left* on the tablet only if it does not fight the browser back swipe: first build for the desktop and the tablet's *right* edge, then decide on a real tablet?
- Wallpaper size limit 4 MB after re-encoding, one picture per person: enough?
- A brightness slider and the scrim only for own pictures (my proposal), or also for the existing backgrounds?
- Build order: the side first (the bigger refactor: `workArea`), the wallpaper second (own migration and endpoint)?

## 20. Terminal like the Windows Terminal (owner, 2026-11-28)

His words: "warum hab ich doppelt eigene Eingabe ... und Kopieren tut nicht, und generell Steuerung will ich wie native Windows Terminal App". Decisions he made in a form:

1. **Input line:**
   - The terminal's own input line (field "Eingabe" + Senden, the button bottom right that opens it) goes away entirely.
   - On the desktop you type straight into the terminal.
   - On phone and tablet only a slim key row stays above the phone keyboard: Esc, Tab, Strg (sticky), arrows, maybe Alt. No input field, no Senden.
2. **Copy, paste and keys:**
   - Ctrl+C copies when text is selected, otherwise sends ^C.
   - Ctrl+V pastes. Ctrl+Shift+C and Ctrl+Shift+V always copy and paste.
   - Right click copies the selection, or pastes when nothing is selected.
   - Ctrl+Shift+F searches the scrollback.
   - Ctrl+mouse wheel and Ctrl+= / Ctrl+- / Ctrl+0 change the font size.
   - Pasting several lines asks first (bracketed paste stays).
   - Find and fix why copying does not work today (cause named in the inventory below).
3. **Tabs and split view:**
   - Several terminals in one window as tabs: Ctrl+Shift+T new, Ctrl+Tab / Ctrl+Shift+Tab switch, Ctrl+Shift+W close.
   - Split the window like Alt+Shift+D (side by side or one below the other), and move between panes with Alt+arrows.
   - Each tab or pane is its own SSH session, and sessions keep their existing resume behaviour.
4. **Menu:** its own terminal menu instead of "Tasten, Kombinationen, Ansicht" (those come from the remote desktop). Contents: Kopieren, Einfügen, Suchen, Schrift größer/kleiner, Neuer Tab, Teilen, Neu verbinden.

Interplay to mind: browser shortcuts that cannot be caught; the shared terminal for AI agents (branch `claude/mcp-terminal`, not merged, read only); the phone terminal's touch work ([MOBILE-TOUCH.md](archive/MOBILE-TOUCH.md), `keys-sticky.js`).

### Inventory (item 20)

- **Files** (`src/JulOS.Frontend/wwwroot/`):
  - `terminal.js` (`TerminalView`: xterm.js, WebGL, one SSH WebSocket, copy and paste, the key handler `_keyHandler`, touch gestures, the small right-click menu, font size `fontSize`).
  - `terminal-input.js` (`TerminalBar`: the input line "Eingabe" with Senden and Einfügen, the quick keys of `terminal-programs.js` per program, *Mehr*, zoom).
  - `terminal-session.js` (`TerminalSession extends RemoteSession`: one session = one window; `sid` is the relay slot).
  - `desktop-remote.js` with `MENU_LABELS` (keys, combos, view, windows, sound): the menu bar of every session, built for remote desktops.
  - `keys-sticky.js` (`StickyMods`, Ctrl/Alt/Shift that stay down), `term-paste.js`, `term-upload.js`.
- **Input line today.** `TerminalBar` is created with every terminal session (`terminal-session.js` `start()`); it holds a multi-line field, Senden, a paste button and the quick keys. On the desktop the button at the lower right opens it. Dictation and long input on the phone were its reason ([CLI-SESSIONS.md](archive/CLI-SESSIONS.md)). With a hardware keyboard `HW_KB` is true and xterm takes keys itself, so the field is a second place to type (what the owner sees as "doppelt").
- **Keys that already exist** in `_keyHandler`: Ctrl+Shift+C copies, Ctrl+Shift+V pastes (through the browser's paste event), Ctrl+Insert / Shift+Insert, Ctrl+C copies when something is selected and otherwise is ^C. Missing: plain Ctrl+V on its own is left to xterm (works as a paste event, but not documented or tested), Ctrl+Shift+F (no search addon), Ctrl+wheel and Ctrl+= / - / 0 (font only by the bar's buttons and by pinch), right click copy-or-paste (today a small menu), multi-line paste confirmation, Alt+Shift+D, tabs.
- **Why copying does not work: reproduced** in the own stack (`test-ssh`, headless Chromium with the clipboard permission granted):
  - **What works:** in a plain shell, a mouse selection followed by Ctrl+Shift+C, Ctrl+C or *Kopieren* in the right-click menu puts the selection into the clipboard. So the plain shell is not the failing case.
  - **What fails, and is the cause:** program sessions (Claude Code, Codex) run in **tmux with `mouse on`** (`SshLaunch.cs`, "Maus an: Wischen scrollt den Verlauf"). As soon as a program turns mouse reporting on (tmux, htop, mc, vim with a mouse), xterm.js hands every drag to the program instead of selecting text:
    1. A plain drag selects nothing in the terminal (reproduced: the selection stays empty, the clipboard stays unchanged, no message).
    2. What tmux then marks lives in tmux's own buffer. tmux would hand it to the browser as an **OSC 52** sequence, but `terminal.js` has no OSC 52 handler (reproduced: a written OSC 52 leaves the clipboard unchanged). So nothing reaches the clipboard.
    3. Shift + drag does select in the browser (reproduced), the same as the Windows Terminal, but nothing tells the user.
  - Secondary risks, not reproduced: `navigator.clipboard` needs HTTPS or localhost (there is an `execCommand` fallback); a copy that happens after a delay (OSC 52 arriving from the network) may lack the browser's click permission.
- **Menu today.** `MENU_LABELS` and the session menu in `desktop-remote.js` are the remote desktop's: *Tasten*, *Kombinationen*, *Ansicht*, *Fenster*, *Ton*. A terminal session shows *Tasten, Kombinationen, Ansicht* (the sound menu is hidden). The terminal's own actions live in the little right-click menu and in the bar.
- **Windows and sessions.** One `TerminalSession` is one window (`sessWins`: session id to window). A terminal window has one `TerminalView`, one WebSocket, one relay slot `(user, connection, sid)`. Reconnect after a drop re-attaches only tmux program sessions (`keep`, `RETRY_CODES`); a plain shell session is gone with its socket.
- **The shared terminal for AI agents** (`claude/mcp-terminal`, `docs/MCP-TERMINAL.md` on that branch, not merged):
  - A share is bound to **one relay session**, found by its slot `(user, connection, sid)`; it ends when that session ends.
  - The relay's session list (`LiveTerminals`), the tile's marker (WebSocket message 5) and the title-bar chip and the *Teilen* menu belong to one terminal.
  - The server shrinks the terminal by one row for 250 ms when sharing starts, so it must be the real terminal.
  - Consequence for tabs and panes: **every tab and every pane must keep its own `sid`, its own WebSocket and its own `TerminalView`**, and share and marker per pane. The menu entry *Teilen* acts on the focused pane. A tab strip must not multiplex several shells over one socket.
  - The red marker and *Teilen beenden* move from the window's title bar to the pane (a red strip above its terminal, as the branch already does for immersive windows and phone), the window's title bar only shows that some pane is shared.
  - This touches `terminal-session.js`, `terminal.js` and `desktop.js` as the branch does, so a later merge will need a manual join of the share UI into the new pane structure. I would build the panes so the share code can address a view directly and tell the owner of the branch.
- **Browser shortcuts.** A page cannot take Ctrl+T, Ctrl+W, Ctrl+N or Ctrl+Tab in a normal browser tab (they close or switch the browser's tabs before the page sees them). Ctrl+Shift+T reopens a closed tab in Chrome and Edge, Ctrl+Shift+W closes the window, and Ctrl+Shift+N opens an incognito window; the page can take some of them with `preventDefault`, but Chrome keeps Ctrl+Shift+W, Ctrl+Shift+N and Ctrl+Shift+T unavailable in a normal tab. In an installed app window (PWA) Chrome and Edge let the page take Ctrl+T, Ctrl+W and Ctrl+Tab (the browser-chrome keys do not exist there); that is to be checked on the real install, not in headless Chromium.
- **Phone.** `mobile.js` opens terminal sessions through the same `TerminalSession` in a full-screen view. The quick keys and the sticky modifiers are `terminal-input.js` and `keys-sticky.js`; the phone touch work ([MOBILE-TOUCH.md](archive/MOBILE-TOUCH.md): swipe to scroll, long press to select, two fingers for font size, soft-keyboard handling with `externalKeyboard`) sits in `terminal.js`. All of it stays.

### Proposal (item 20)

Built in four small steps, each one releasable; I would build them in this order.

1. **Copy that works, and the keys.**
   - **OSC 52:** `terminal.js` answers OSC 52 *write* requests (never read) by putting the text in the clipboard with the existing `copy` fallbacks; max 100 KB; a quiet note "In die Zwischenablage kopiert". Query requests (`?`) are ignored, so a program cannot read the clipboard. tmux gets `set-option set-clipboard on` in `SshLaunch.cs`, so a tmux selection reaches the browser.
   - **Shift + drag** is mentioned once: when the program has mouse reporting on and the user drags, a note "Umschalt halten zum Markieren" shows (once per session).
   - **Keys** (pure function `termKey(event, state)` with tests, drawn by `_keyHandler`): Ctrl+C copy-or-^C, Ctrl+V paste, Ctrl+Shift+C/V, Ctrl+Insert/Shift+Insert, Ctrl+Shift+F search (xterm's search addon, a small bar), Ctrl+wheel and Ctrl+= / Ctrl+- / Ctrl+0 for the font size (the existing `fontSize`, saved as now), right click = copy when something is selected, else paste (the small menu moves to a long press and to the terminal menu).
   - **Paste of several lines** asks first (a small dialog with the first lines, *Einfügen* / *Abbrechen*, a tick "nicht mehr fragen"); a one-line paste does not ask; bracketed paste stays. Single paste of a *file or image* stays as built.
   - Ctrl+V without Shift: sends ^V only in a program that wants it? The Windows Terminal always pastes; I follow that.
2. **The input line goes, the key row stays on touch.**
   - `TerminalBar`'s field, Senden, Einfügen and the open button are removed from the code, not just hidden. Typing goes straight into xterm on every device.
   - The slim **key row** (touch devices only, where `HW_KB` is false): Esc, Tab, Strg (sticky, from `keys-sticky.js`), Alt (sticky), the four arrows, and the program's own extras (Umschalt+Tab for Claude) in *Mehr*. It sits right above the phone keyboard, on tablets too. On the desktop with a mouse there is no row.
   - **Honest cost:** the field's real use was dictation and long text on the phone. Dictating directly into xterm's hidden textarea works with most keyboards but some compose text and send it only at the end; I will test the phone keyboard behaviour and report which cases break. If the owner later wants a text box back it would be an add-on, not part of this item.
   - Quick keys of a program ([CLI-SESSIONS.md](archive/CLI-SESSIONS.md)) stay for touch.
3. **A terminal menu.** For a terminal session the menu bar shows *Terminal* instead of *Tasten, Kombinationen, Ansicht*: **Kopieren, Einfügen, Suchen, Schrift größer, Schrift kleiner, Schrift zurücksetzen, Neuer Tab, Teilen (Fenster), Neu verbinden**, plus the existing *Mit KI-Agent teilen* where the branch adds it. The same list is the long-press and context menu. The remote-desktop menus stay for desktop and VNC sessions. On the phone the session menu gets the same entries.
4. **Tabs and panes.**
   - **Model:** a terminal window holds a layout tree of **panes**; each pane is a full `TerminalSession`-like unit (own `sid`, own WebSocket, own `TerminalView`, own tmux session where the connection has one). A **tab** is one such tree. Closing the last pane of a tab closes the tab, the last tab closes the window. Sessions keep their resume behaviour per pane (a tab restored after a drop re-attaches its tmux session).
   - **Where they live:** one terminal window can hold several tabs. A new tab uses the *same connection* as the window (a new SSH session to the same host, a new tmux session name for a program session). A tab strip appears at the top of the window only with two or more tabs; a window with one tab looks as now.
   - **Keys:** Ctrl+Shift+T new tab, Ctrl+Tab and Ctrl+Shift+Tab next and previous tab, Ctrl+Shift+W close the pane or tab, **Alt+Shift+D** split (alternating side by side and below, as in the Windows Terminal), **Alt+Shift+plus** and **Alt+Shift+minus** split right and down, **Alt+arrows** move the focus between panes, Alt+Shift+arrows resize. Ctrl+Shift+1 to 9 jump to a tab.
   - **What works where:** installed app (PWA): Ctrl+T, Ctrl+W, Ctrl+Tab can be added in the app window because Chrome and Edge do not reserve them there (to verify on the real install). **Normal browser tab:** only the Ctrl+Shift variants and Alt combinations that the browser leaves to the page; Ctrl+Tab and Ctrl+W switch or close the browser's own tabs. I will mark which work in a table in the final As built after testing in a real Chromium (not only headless), and show the working keys in the menu entries.
   - **Share (MCP branch):** each pane has its own share and marker; the menu's *Teilen* targets the focused pane; the terminal agent tools address terminals by the id the share creates, which stays per pane. I will not touch that branch and will tell its owner what changes. The server side needs nothing new: a pane is just another terminal ticket and relay session.
   - **Limit:** at most 8 panes per window and 6 tabs, because every pane is a live SSH session with its own relay session and screen; the existing per-user session limits of the server still apply.
   - **Phone:** no tabs or panes (the phone shows one terminal at a time); sessions are listed as now.
5. **Tests** (pure logic only): `termKey` (every key and the copy-or-^C decision), the multi-line paste decision, OSC 52 parsing and limits (write only, size), the pane tree (split, close, focus move, tab order, caps). Drawing and the menu get no test. Checked by hand against `test-ssh` in headless Chromium: copy in a plain shell and with mouse reporting on, OSC 52, all keys, tabs, two panes, close, and the real browser-tab and installed-app behaviour as far as the setup allows. The shared-terminal flow is not re-run (the branch is not merged).
6. **Docs:** a new section in the terminal doc (CLI-SESSIONS.md and MOBILE-TOUCH.md updated: the input line is gone), README, CHANGELOG, service worker bump, As built here.

**Open questions (item 20):**
- **OSC 52 write on:** is it fine that any program in the terminal can write the clipboard (write only, 100 KB, with a short note)? The Windows Terminal allows it. It is the only way tmux's mouse selection can reach the clipboard.
- **tmux `mouse on`:** keep it (wheel scrolls history, but plain drag does not select without Shift), or turn it off in program sessions so a plain drag selects in the browser and the wheel scrolls the browser's scrollback? Without tmux's mouse a tmux scroll needs keys. My recommendation: keep it, add OSC 52 and the Shift note.
- **Dictation on the phone** without the input field: accepted as the owner decided, or keep a text box for the phone only?
- **Tabs as window tabs or as separate windows** of the dock? I propose tabs inside the window (as asked); the dock keeps one tile per window.
- **Ctrl+V** always pastes (like the Windows Terminal, even for programs that use ^V): agreed?

### As built (item 20)

Decisions of the coordinator: OSC 52 write only (one line in SECURITY-REVIEW), tmux keeps `mouse on` and gets `set-clipboard on` plus a one-time Shift tip, no text box on the phone, tabs inside one window with one dock tile, Ctrl+V always pastes (vim's block mode needs another mapping, said in CLI-SESSIONS.md), the "to verify on the real install" marks go on the owner's checklist.

- **Copy.** The cause (tmux `mouse on`, no OSC 52 handler) is fixed: `terminal.js` answers OSC 52 *write* (`parseOsc52`: no query, 100 KB, valid base64 and UTF-8 only), `SshLaunch.cs` adds `set-option set-clipboard on`, and the first plain drag while a program has mouse reporting on shows the Shift tip once per browser session.
- **Keys** (`term-keys.js`, pure and tested): Ctrl+C copy-or-^C, Ctrl+V and Ctrl+Shift+V and Shift+Insert paste, Ctrl+Shift+C and Ctrl+Insert copy, Ctrl+Shift+F search, Ctrl+wheel and Ctrl+`=` / `-` / `0` font size, tabs and panes as in the proposal. **Not bound:** Ctrl+T, Ctrl+W, Ctrl+N (the shell uses them). Right click copies the selection (and clears it) or pastes; on a device without a fine pointer the small touch menu stays. Several lines ask first (dialog with the first lines, "Nicht mehr fragen" per device); the bracketed paste stays.
- **Search** is an own small search over the xterm buffer (`findInLines`, tested: forward, backward, case-insensitive, wrap), no new library.
- **Input line gone.** The field, Senden, the paste button and the open handle are removed from code, CSS and the language files. `prefill` (the host agent's install command) pastes onto the command line without Enter. **Phone and tablet** get a slim key row (`TerminalBar`, only where there is no mouse and keyboard): Esc, Tab, sticky Strg and Alt (once, double tap locks, `StickyMods`), four arrows and *Mehr* (all keys, copy, paste, font, sign-in help).
- **Menu.** For terminal sessions the menu bar shows one menu *Terminal* (copy, paste, search, font larger, smaller, reset, new tab, split (side by side, stacked, automatic), close pane, reconnect) with the key hints, instead of *Tasten, Kombinationen, Ansicht*.
- **Tabs and panes** (`term-layout.js` pure and tested, `terminal-session.js`): one `TerminalSession` (one window, one dock tile) holds tabs, each a tree of panes; **every pane is its own `TerminalView`, session id, WebSocket and SSH connection**. At most 6 tabs and 8 panes. The strip shows from two tabs. Ending a pane's shell closes it; the last pane shows the old overlay; closing the pane that carried the reconnect logic hands it to another. A tmux program connection gives each extra pane its own tmux session: the ticket carries `tab` (0 to 9, clamped), `SshLaunchRules.SessionName` appends `-t<n>` (tab 0 keeps the old name; backend test added).
- **MCP shared terminal:** each pane keeps its own relay session id, so a share (bound to that slot) fits per pane. The branch `claude/mcp-terminal` was merged afterwards (release preparation, below) and its share UI joined into the panes.
- **Tests:** frontend 724 pass (new: `term-keys`, `term-layout`; the old input-line tests removed, `primaryKeys` and the host-info prefill test updated), backend `SshLaunchTests` (tab suffix, `set-clipboard`); the full backend run is in the report. Service worker pd-v106.
- **Checked** in headless Chromium (mouse-like pointer) against `test-ssh`: no input field; plain shell: mouse select then Ctrl+C copies, right click copies, right click on nothing pastes, OSC 52 sets the clipboard; the multi-line paste dialog shows "2 Zeilen einfügen?"; Ctrl+Shift+F opens the search and selects the match; Ctrl+wheel, Ctrl+`=` and Ctrl+0 change and reset the size; Ctrl+Shift+T opens a second connected tab (strip with two tabs), Ctrl+Tab and Ctrl+Shift+Tab switch, Alt+Shift+D splits into a third connected pane, Alt+Left moves the focus, Ctrl+Shift+W closes panes and the strip disappears with one tab; the *Terminal* menu lists all entries.
- **Not verified:** dictation into the hidden xterm textarea on a real phone keyboard (headless has no dictation); the phone and tablet key row by hand (only the code path, the headless pointer was set to mouse); tmux with a real selection (no tmux on `test-ssh`: OSC 52 and mouse reporting were simulated by escape sequences, and the `set-clipboard` line only by the unit test); that the multi-line paste then runs on the target; real browser-tab and installed-app key behaviour (Ctrl+Tab, Ctrl+Shift+T and Ctrl+Shift+W in a normal tab or a PWA) and Safari and Firefox; the Shift tip; resizing panes with Alt+Shift+arrows by eye; the MCP share with panes.

## 21. Connection pictures (owner, 2026-11-28: "Verbindungs-Apps haben noch keine Icons")

The owner's words: connection apps still have no icons. The coordinator supplied 22 calm picture tiles (`icons/conn/<key>.webp`, 128 px, transparent corners) for the keys monitor vnc windows terminal linux bolt layers smarthome nas cpu laptop phone database cloud globe lock file activity shield key star home; the other six keys reuse app pictures.

### As built (item 21)

- **Files:** the six remaining `PICK_KEYS` are copies in `icons/conn/`: `spark` (claude), `code` (codex), `server` (hosts), `containers` (docker), `folder` (files), `grid` (launcher). All 28 are in the service worker's list (pd-v108 with item 22).
- **`icons.js`:** `hasPicture`, `picturePath` and `pictureHtml` are the one place that knows the path. `iconFor` / `connectionIcon` decide the key as before.
- **Where the pictures show:** the desktop's `tile()` (island and bar entries through `connItem`, desktop icons, Verbindungen list rows, window titles, menus, the launcher's hits and chips, session chips), the dock's connection tile (`dk-img`), the host section header and the host page header (`hostview.js`), the phone's connection tiles and the Claude and Codex program tiles, and the icon picker (grid of pictures and the preview).
- **Fallback:** the drawn gradient tile stays for a key without a picture.
- **Colour:** the colour row of the picker is gone, a stored colour override is ignored and dropped when the appearance loads, the stored icon override still works (`cleanOverride`). The `ico.color` language key is removed.
- **Tests:** `icons.test.mjs` (override rules, every key has its file and service worker line), `appearance.test.mjs` updated, `hostview.test.mjs` (the escape checks now look for the injected `<img src=x`, since the host header has an `<img>` of its own). Frontend 725/725.
- **Checked** in headless Chromium: see the report (the Verbindungen list, the dock and a desktop icon).
- **Not verified:** the phone views and the icon picker by eye, a light theme, the pictures at the tablet size.

## 22. The newest copy wins: a late picture no longer overwrites a newer host copy (owner, 2026-11-28)

The owner's words: "wenn ich ein Bild paste, es von meinem Host in die VM sende, dann ein neues kopiere und sende, überschreibt es meine Host-Zwischenablage wieder mit dem ersten".

### As built (item 22)

- **Reproduction** (own stack, headless Chromium with clipboard read and write permission and focus emulation, the RDP test desktop with its agent; two different random pictures as PNG so decoding takes time):
  1. Put picture 1 on the device clipboard, send it with `sendImage` (the real path: RDP channel and agent), copy picture 2 to the device clipboard.
  2. **Late echo:** call `onRemoteImage` with picture 1 now: the device clipboard became picture 1 again (before: 600x400 replaced 500x300).
  3. **Waiting item:** make the page report no focus, call `onRemoteImage` (it waits in `devPending`), restore focus, copy picture 2, then a pointer-down in the session: the waiting picture 1 overwrote picture 2.
  4. **Loading order:** call `onRemoteImage` with a 3000x2000 noise picture and at once with a 120x90 one: the large one finished last and won.
  The test desktop itself never sent a late echo during a 20 s watch after a real send (the xrdp clipboard did not announce it), so the late arrival in step 2 was simulated by the call; the cause (the agent path sets the VM clipboard seconds after the RDP announcement, outside the server's 1.5 s filter) is read from the code, not observed on a real VM.
- **Fix:** see [CLIPBOARD.md](archive/CLIPBOARD.md) "The newest copy wins": echo filter for pictures and files by signature, drop a waiting item when the page loses focus, compare the device clipboard before writing where reading is granted, numbered remote copies and an ordered write queue. The IDEAS entry is removed.
- **After the fix** the same script: the late echo leaves picture 2 on the clipboard, a genuinely new remote picture is still written, the waiting item is not written over picture 2 and is dropped (`B_pending` null afterwards), a blur drops a waiting picture, and the small newest picture wins over the slow older one.
- **Tests:** `clip-sync.test.mjs` (echo filter with fake time, newest and the write queue, `moved`, signatures, `away` drop rule). Frontend 730/730. No server code changed for this item.
- **Not verified:** a real VM that echoes (Windows, other desktops), real browser focus changes and the real second copy in another application (focus and the outside copy were simulated through `document.hasFocus` and a second clipboard write), Safari and phones, the `clipboard-read` prompt, large pictures at the 40 MB limit, a picture that the VM re-encodes.

### As built (item 19, part 1: the dock side)

- **Setting:** `appearance.dock.side` (`bottom`, `left`, `right`), row *Seite des Docks* under *Darstellung* (the tablet lists bottom and right; `effectiveSide` turns a stored *left* into *bottom* there). The control centre's dock row has no side switch (not built; the setting row is enough). Backend rule and test added; the server also takes `bgv` and `dim` for the wallpaper part.
- **`dock-side.js`** (pure, `dock-side.test.mjs`): `effectiveSide`, `dockInset`, `workArea`, `atEdge`, `swipeIn`. `desktop.js` asks `area()` (the work area) for default window positions, app sizes, the Files window, *Fenster nebeneinander* and the window manager's `area`; a dock at the left or right adds its width to `--dk-tb-l` or `--dk-tb-r` (the VM taskbar's own inset keeps `--dk-vm-l/-r` for the dock's position), so maximised and full windows end beside it. The desktop icons' layer and the drop maths use the same width.
- **Look:** `.dk-dockrow[data-side]` in `desktop.css`: a column, dividers horizontal, status at the end, tooltips to the side, dots on the side, the clock as time only, the fold knob on the dock's edge; in the full-screen state a full-height bar of the dock's width.
- **Behaviour:** the edge dwell and the tablet swipe use the dock's edge; menus, the control and bell panels and the Linux programs' popover open beside the tile; pin dragging in the dock and in the VM's program row follows the column; the launcher opens next to the dock; hints and toasts stay at the bottom edge.
- **Checked** in headless Chromium at 1400x860 against the own stack: dock left and right in *immer*: the island is 52 px wide at the edge and the icons 42 px; a maximised Einstellungen window starts beside the dock; a desktop session in full screen leaves the stage at 1348x826 with the dock bar of full height on the left (and on the right), the VM window beside it. Desktop icons start beside a left dock.
- **Not verified:** *automatisch* and *einklappbar* with a side dock (edge dwell and the knob), the tablet (swipe, no left), menus and panels beside a side dock by eye, the launcher panel, pin dragging in a column, a VM taskbar at the same edge, light theme.

### As built (item 19, part 2: own wallpaper and darkening)

- **Server:** migration `033_wallpaper.sql` (table `user_wallpaper`, one row per person, `on delete cascade`), `WallpaperRules` (signature check and size), `WallpaperStore`, `WallpaperEndpoints` (`GET`, `PUT`, `DELETE /api/wallpaper`, ETag, `sandbox`, `nosniff`, rate limit); `SettingsRules` takes `bgv` and `dim`. Backend tests `WallpaperTests` (5, all pass against the dev database) and the extended appearance test.
- **Browser:** `wallpaper.js` (`fitSize`, `nextQuality`, `prepare`, `upload`, `remove`; the first two tested), rows *Eigenes Hintergrundbild* and *Hintergrund abdunkeln* under *Darstellung*, an *Eigenes Bild* button in the background choice once a picture exists. `wallpaperCss('own', dark, version)` puts the picture over the dusk gradient (fallback). The darkening (`--dk-bg-dim`) and the soft veil (`.dk-wp::before` and `::after`, stronger over an own picture, along the dock's edge) apply to **every** background.
- **Tests:** frontend 738/738 (`wallpaper.test.mjs`, `dock-side.test.mjs`, appearance additions), the rest as in part 1. Service worker pd-v110.
- **Checked** in headless Chromium: a 4000x2500 test picture went through `prepare` (WebP, 25 KB, 2560x1600), `upload` and the setting; the desktop shows it under the menu bar with the veil, `--dk-bg-dim` is 0.2, the served file has the type `image/webp`, `sandbox` and `private, no-cache`. The two settings rows exist.
- **Not verified:** the file chooser and the slider by hand (the upload was driven by script), a second device loading the new picture, JPEG fallback in a browser without WebP encoding, light theme, a picture on a phone (the phone shell draws no desktop background), a 4 MB picture at the limit.

### Release preparation: merges and the shared terminal per pane (2026-11-28)

- **Merged** `claude/shell-umbau` (only the rule change in CLAUDE.md: the owner allows any input from an agent in the shared terminal) and `claude/mcp-terminal` into this branch. Conflicts: CHANGELOG and SECURITY-REVIEW keep both sides; `sw.js` keeps the newer file (importScripts and the list) plus `/terminal-share.js`, version pd-v111; `desktop.css` and `terminal.css` keep both; `desktop.js` takes both imports; `terminal-session.js` was joined by hand.
- **Security findings renumbered:** F-50 and F-51 (module switch, family frame), F-52 (shared terminal, was F-53 on its branch), F-53 (OSC 52), F-54 (wallpaper), F-55 (OIDC code replays). The branch of MCP phase 2 numbers F-50 to F-52 on its own: renumber when it is merged.
- **Shared terminal per pane** (`terminal-session.js`): `pane.share` per pane, `this.share` is what the window shows (title-bar chip through the unchanged `sharechange` event, strip on the phone, red frame of the pane); the menu entry and *Teilen beenden* act on the focused pane and open the dialog with that pane's session id; a share ends with its pane (closing it, the shell ending, the line dropping). Documented in MCP-TERMINAL.md.
- **Flaky tests** (see the CHANGELOG, *Behoben*): `Jobs_belong_to_their_user ...` failed about one run in four under load; cause: the test's fake file system was not thread-safe and two background jobs shared it. `OidcHardeningTests.Presenting_one_code_many_times ...` got 500 for 2 or 3 of 15 requests; cause: each waiting replay held a pooled database connection (reproduced by shrinking the pool to 14); the server now lets replays of one code wait in memory (`KeyedLock`).
- **Checked** (headless Chromium, merged build): with a split window the menu entry says *Mit KI-Agent teilen …* for the focused pane and *Teilen beenden* when that pane is shared; a simulated share message for one pane marks only that pane (red frame), shows the chip, and ending it clears it. Full backend suite on the merged branch: 1158 passed, 0 failed, 11 skipped (no libopenh264 here); frontend 741/741. **Not verified:** a real MCP client sharing a pane end to end.
- **Owner checklist** for everything from items 15 to 22 that only he can check: [CHECKLIST-0.34.md](archive/CHECKLIST-0.34.md).

## 23. Icons that fit light and dark mode (owner chose "eigene App-Farbe", 2026-11-29)

The pictures of item 21 are fixed bright pastels and looked wrong in dark mode. The tile is built in CSS again, with the white symbol of each picture as a mask and one deep tone per icon (material from the coordinator: `icons/sym/<group>/<key>.webp` and `tones.json`).

### As built (item 23)

- **Files:** `icons/sym/app` (13), `conn` (28), `family` (24); the old `icons/app`, `icons/conn`, `icons/family` pictures are removed from the repository and from the service worker's list; sw.js pd-v112 lists the 65 symbols and `sym-tiles.js`.
- **Code:** `sym-tiles.js` (`SYM_TONES`, `symHtml`, `hasSym`); `app-icons.js` (`appTileHtml`, `familyTileHtml`), `desktop.js` (dock tiles) and `icons.js` (`pictureHtml`, so the connection tiles of the desktop, the phone, the host headers and the picker) use it. `.symt` in `icons.css` draws the tile: light `tone 38%` to `72%` mixed with white, dark `58%` to `86%` mixed with a dark surface, the wave as an SVG layer at .18, radius 27 %, light shadow, the symbol as a white mask. Colour variables switch with `html[data-scheme="dark"]`.
- **Tests:** `icons.test.mjs` checks that every symbol file has a tone, every tone a file, every file a line in the service worker, and that all `PICK_KEYS` and `IMAGE_TILES` have a symbol. Frontend 743/743.
- **Found on the way and fixed:** the dock rules of item 19 used the selector `[data-side]` without a value, so they also hit the default bottom dock and made it vertical. Only left and right were tried then. The rules are now limited to `left` and `right`, and `dock-side.test.mjs` forbids a bare `[data-side]` in `desktop.css`. This bug was in 0.34.0.
- **Checked** in headless Chromium, light and dark: the dock, the launcher, the Verbindungen list with host headers and a desktop icon. **Not verified:** the phone views, the icon picker and the tablet by eye, a family app tile (no family app in the test stack), the symbol edges at other sizes.

### 0.34.1 work (2026-11-29)

- **Screenshots** (`deploy/dev/screenshots.sh`, runner `deploy/dev/e2e/tests/screenshots.mjs`): the runner reaches things like the e2e spec now: Connections, Hosts and Files are apps opened through the top bar's menus (or, while a session is in front, the dock tile), a connection is started with the button in its row, and a desktop session opens full screen, so the picture with two snapped windows first turns it into a window with the system bar's *Restore*. `home-wide-light.png` (the old Start page) is replaced by `shell-wide-light.png`; README and `docs/screenshots/README.md` are updated; all eight pictures were made again after item 23 and looked at one by one. The setup step prints page errors now.
- **Found while doing it:** (1) the menu entries' label landed in the new symbol tile (a selector took the first inner `span`): fixed in `desktop.js`; (2) the Ctrl key of the touch key row said "Strg" in the English UI: now translated (`term.keyCtrlShort`); (3) the dock rules of item 19 broke the bottom dock (see item 23).
- **Tests:** `LostUpdateTests` and the database tests, see the CHANGELOG (*Behoben*). CI run 46239606800 (32 server failures before the merge): 31 were `53300 too many clients already`, one a JSON parse error in a test; the post-merge server job was green. The database tests now run at most five at a time with pools of 8; the local peak of server connections went from about 70 to about 57 (the stack's own baseline is 12).
- **Session-end bug (lost last output):** not understood, in BACKLOG with the reproduction and what was ruled out.


## 29. Status of the focused session in the bar (owner, 2026-11-30)

The status was planned in item 10 and **removed on purpose in item 11** (calmer desktop: "the session status line is gone"), so it was not lost by accident. The owner asked for it again, as a compact element with live host numbers.

### As built (item 29)
- **Where:** `.dk-bs` in `.dk-dr`, before the control centre. Shown while a remote window is in front (`remoteActive()`), hidden otherwise. A click opens the control centre; the tooltip holds the whole line and the three values.
- **Connection part:** dot (`connLevel`), frames per second, reaction, data rate from the session's existing counters (`remoteApi.status`, `perf.js`); one 1 s timer renders, nothing is polled for it. `remoteApi.status` now also says `connected`.
- **Host part:** `HostPoll` asks `GET /api/hosts/{id}/status?live=1` every 3 s, only while the bar is not folded away, the tab is visible, and the host has an online agent with `sysinfo` (`wantsLive`). One request at a time, a 30 s pause after an error, an answer for a host that is no longer in front is dropped. Bars: load per core, memory, disk (`hostBars`), yellow from 75 %, red from 90 %.
- **Server:** `HostInfoService.GetAsync` has an optional `maxAge`; `?live=1` on the status route passes `LiveFloor` (2.5 s: the bar polls every 3 s and the stored value counts from the answer, so a floor of 3 s would read only every second poll) and counts against its own limit (`host-live`, 45 a minute); the 60 s cache and the 15 s `?fresh` of everything else are unchanged. Cost in [HOST-AGENT.md](HOST-AGENT.md): one `sysinfo` call every 3 s to the focused host's agent.
- **Corrected in my proposal:** the server cache for host values is 60 s (`HostInfoService.Ttl`), not the 12 s I wrote (that is the agent request timeout).
- **Load, not CPU:** the agent sends no CPU percentage, so "CPU" is the one-minute load per core (labelled *Last* / *Load*).
- **Tests:** `bar-status.test.js` (levels, bars, which host is asked, the poll: one at a time, pause, stale answers), `HostInfoTests` (3 s floor, own limit, other routes unaffected). Display not tested.
- **Debug hook:** with `?debug`, `window.__shell.state` shows connections and hosts (for checking in the browser).

## 30. A Start menu for the VM's programs (owner, 2026-11-30)

In a full-screen desktop session the VM's own panel is cut away (item 18), so its start menu is gone.

### As built (item 30)
- **Button:** `.dk-start-btn` first in the bar's middle zone (top of it with a side dock), only while `raSess` (a session whose agent knows the programs). A click opens the panel above the bar (`showPanel`, so Esc, a click outside and one panel at a time behave as for the control centre).
- **Panel** (`desktop-start.js`, `start-menu.js`): search field first (Enter starts the first hit, arrows move), then **pinned** (the same `dock.pins` as the dock, a star on every row pins and unpins), **recently started from JulOS** (last 8 per connection, in the browser: programs started by hand inside the VM are not seen) and **all programs**. Starting a program uses `launchApp`.
- **Categories:** agent 0.13.0 adds `categories` (the `Categories=` list of the `.desktop` file, at most 8) to `/v1/apps`. Programs are grouped by the first matching main category (office, internet, graphics, multimedia, development, games, system, accessories, education, other). With an older agent (no categories at all) the list is A to Z with letter headings.
- **Tablet:** rows 48 px, pin button 44 px and always visible.
- **Only with the agent:** without it the button is hidden (no program list). A freshly logged-in remote desktop starts its agent only after the first picture, so the one probe at connect came too early and the dock and menu stayed empty until the next connect (found while checking): `startWindowBar` now asks again every 5 s for a minute.
- **Checked end to end** (julos-ui stack, real agent 0.13.0, no stubs): 6 real programs with their real icons and the categories System and Accessories, a launch of *Xfce Terminal* really opened the window, the entry appeared under "recently started from JulOS"; also seen in light mode, with the dock on the left, and in the tablet shell (rows 48 px, pin buttons 44 px).
- **Tests:** `start-menu.test.js` (grouping, A to Z, search order, resolve, recent, keys), `test_agent.py` (categories). The panel's look is checked in the browser, not by tests.


## 27. Tab previews on the phone (owner, 2026-11-29; idea from an outside project)

### As built (item 27)
- **Cards, not rows:** in the phone shell the session switcher sheet (`openSwitcher`) and the "open sessions" block of the start page show every open session as a card, two per row (more on a wide screen). A card has the connection symbol, the title, the state dot and text, the close cross, and below it the last picture of the session; the open one has a green border. A tap on the card switches (and closes the sheet), the cross only closes that session. Tablet and desktop are unchanged (they have real windows).
- **The picture is taken once** when the sheet opens (the start page at most every 3 s, it redraws often), kept only in the page's memory (`PreviewStore`: nothing on disk, nothing to the server), and dropped when the session closes. A session that draws nothing now (ended, reconnecting) keeps its last picture.
- **Sources** (`tab-previews.js`): RDP and VNC of the own engine: `display.flatten()` (video plus the lossless layer) scaled to at most 480 wide, JPEG 0.72; a terminal (xterm.js): the visible lines are drawn again on a small canvas with the terminal's colours and cursor (the WebGL canvas cannot be read back reliably; the text has no per-character colours); everything else (files, databases, pages): the large symbol. A tall picture fills the card width from the top, a wide one is shown whole.
- **Attribution:** the idea is the outside project's (MIT, `tab-previews`, 0.61.0 and 0.62.0); the code is new.
- **Tests:** `tab-previews.test.js` (scale rule, fit rule, source choice, terminal lines, the store). The cards' look is checked in the browser.
