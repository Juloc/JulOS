# Linux programs in the JulOS dock (build plan)

Status: **built** (2026-11-27, not released yet). Planned by the JulOS chief chat; every decision below is made by the owner (interactive, 2026-11-27) or by the chief. How it was built, and the small choices the plan left open, are in [As built](#as-built) at the end. Context: the owner's desktop mockup ("JulOS – Complete Desktop Shell", not in the repo: it holds private names) and its comparison with today's JulOS, summarised in [IDEAS.md](IDEAS.md) "Desktop shell after the owner's mockup".

## Goal in one sentence

The programs of the remote Linux desktop that has the focus appear in the JulOS dock like JulOS's own apps: running ones grouped by program, favourites pinned and started with one click, a title list on hover, and the VM's own panel hides by itself while JulOS shows them.

## Decisions (owner, 2026-11-27)

1. **Running and pinned.** Open windows grouped by program, plus pinned favourites that start the program in the VM (`/v1/apps/launch` exists).
2. **Hover shows a title list,** not pictures: the agent never returns window contents ([AGENT_API.md](AGENT_API.md), rule 2), and that stays.
3. **Only the focused machine.** The dock follows the session window with the focus; a small host label says which machine. When a JulOS window (Home, Files …) has the focus, the dock keeps the programs of the last focused desktop session, dimmed.
4. **The VM panel hides automatically** (existing `apps` mode) while the dock shows the programs; it comes back by itself after 90 s without requests, as today. *Replaced by item 18 of [SHELL-UMBAU.md](SHELL-UMBAU.md): the dock no longer writes the XFCE panel setting; the panel is cut from the picture with the work area the agent reads (0.12.0). The `apps` mode stays only as the explicit switch in the session's window bar.*
5. **Look:** the family style from `base` (owner's choice); this build does not restyle anything. Write the new dock part so it can move to `base` later ([BASE.md](archive/BASE.md) rule 3: built in JulOS first): no JulOS globals inside the component, data and actions passed in.
6. **Phone:** not in this build. The phone keeps its look and gets the same grouping and pins in a later step, using the same logic file.

## What exists and must be reused

- `app.js` `RemoteSession`: `W` (window state), `pollWindows` (every 2 s while the window bar is on), `activateWindow`, the window menu (minimise, close), the apps list and launch (`/apps`, `/apps/launch`), the mode switch (`/mode`).
- `desktop.js` builds the dock (JulOS apps; the collapsed pills were removed in [SHELL-UMBAU.md](SHELL-UMBAU.md) item 11); `desktop-taskbar.js` cuts the VM's own taskbar from the picture ([DOCK-REMOTE-TASKBAR.md](archive/DOCK-REMOTE-TASKBAR.md)): keep it; it is the fallback for machines without an agent.
- Settings per user: `GET/PUT /api/settings/{key}` with `SettingsRules` (`src/JulOS.Backend/Logic/SettingsRules.cs`) validating every key.

## Agent (0.9.1 → 0.10.0)

`/v1/apps` gets one new field per app: `wmclass`, from `Gio.DesktopAppInfo.get_startup_wm_class()` (empty string if none). A new field is allowed under rule 3 (no `/v2`). Old agents: the browser falls back to matching the lower-cased app id without `.desktop` against the window `class` (and the first word of the name). Bump `AGENT_VERSION`; no server minimum change (the field is optional).

## Browser

### New pure logic: `remote-apps.js`

No DOM, unit-tested (`tests/frontend/remote-apps.test.mjs`):
- `groupWindows(windows, apps, pins)` → ordered entries `{key, appId?, name, icon, windows:[{id,title,active,minimized}], pinned, running, active}`. Key = app id when known, else `class:<class>`. Order: pinned in the user's order first, then running unpinned in order of first appearance (stable between polls: a window that closes does not reshuffle the rest).
- `matchApp(window, apps)`: `wmclass` equal (case-insensitive) → id without `.desktop` equal to class → first word of name equal → none.
- `clickAction(entry)` → `launch` (not running), `activate` (one window, not active), `minimize` (one window, active), `list` (several windows).
- `validPins(value)`: an object `{ <connectionId>: [appId, …] }`, at most 20 connections, at most 24 ids each, id ≤ 200 characters, no control characters. The same rules on the server.

### Dock part: `desktop-remote-apps.js`

- Mounted in the dock after JulOS's own apps, behind a thin separator, with the host label (connection name, truncated) before the first entry.
- Entry: the agent's icon (`data:image/png;base64,` only after checking the string is base64 of at most 16 KB; otherwise the generic app icon), a dot per open window (max 3 dots), an active marker. Name as tooltip and `aria-label` ("Chromium, 2 Fenster").
- Click: as `clickAction`. Middle click or the menu entry *Neues Fenster*: launch again.
- Hover (desktop, 300 ms) or long press (touch) or the context key: a small popover with the window titles (click activates, × closes with the existing close call, no confirmation, as everywhere), *Anheften* / *Lösen*, *Neues Fenster*, *Nach links* / *Nach rechts* (for pinned entries; also keyboard reachable).
- Drag to reorder pinned entries (pointer events, desktop only); the order saves after the drop.
- Polling: use the session's existing `pollWindows`; do not start a second timer. While the dock shows a session's programs, that session polls even if its own window bar is hidden.
- Mode: when the dock starts showing a session's programs and the agent is there, `POST /mode {apps}`; when the setting is turned off or the session closes, `POST /mode {desktop}` (best effort). Keep the existing 90 s fallback.

### Setting

Appearance, Dock: *Linux-Programme im Dock* (on by default for desktop sessions with an agent). Off = today's behaviour exactly. Pins in a new settings key `dock.pins` (per user, server-side, follows to every device), validated in `SettingsRules` like `validPins`.

## Tests

- Frontend (pure): grouping, ordering stability, matching with and without `wmclass`, click action, pin validation and the icon check (non-base64 and oversize refused).
- Backend (security-relevant): `dock.pins` refused when too many connections or ids, too long, or with control characters; accepted at the limits.
- Agent: if the agent has tests, one for `wmclass` in `list_apps` with a fake `AppInfo`; else note it as not tested.
- No test for plain display.

## Docs in the same commits

`docs/DOCK.md` status → built, README line under the window bar, `docs/AGENT_API.md` (`wmclass`), `docs/APPEARANCE.md` (the switch), CHANGELOG under *Unveröffentlicht*, i18n de and en, service worker version +1 and the new files in its list.

## Done means

- Tests green (frontend suite, backend suite once through `devq`).
- Run by hand in the dev stack (test desktop with the agent): Chromium and the terminal appear in the dock while their windows are open; pin Chromium, close it, start it from the dock; two terminal windows show two dots and a title list; reorder two pins and reload: order kept; the VM panel hides and comes back after turning the switch off. Report it with screenshots.
- Not verified, say so: the real dev desktop of the owner, the phone (not part of this build), the browser e2e suite unless run.

## As built

- **Files:** `remote-apps.js` (pure, `tests/frontend/remote-apps.test.mjs`), `desktop-remote-apps.js` (the dock part; it imports only `remote-apps.js` and gets `layer`, `text`, `glyph`, `genericIcon` and the actions passed in), the glue in `desktop.js` (section "Linux-Programme im Dock"), small session helpers in `app.js` (`loadApps`, `launchApp`, `windowAction`, `setAgentMode`, `setDockWatch`, event `windowschange` after each `pollWindows`).
- **Stable order:** `groupWindows(windows, apps, pins, prev)` takes an optional fourth argument, the keys of the previous poll; entries already shown keep their place, new ones go to the end.
- **Icon check:** `iconSrc` accepts clean base64 (length a multiple of 4) whose decoded PNG is at most 16 KB (16384 bytes).
- **Pins:** `dock.pins` refuses empty and duplicate ids besides the limits above (browser and server alike); the server drops empty lists. Pinning a 25th program shows a notice instead.
- **The switch** is `appearance.dock.remote` (default on, stored only as `false`), so it follows the user like the other dock choices and *Reset* of the dock area turns it back on.
- **Activate from the dock** brings the window forward without maximising it (the window bar in Apps mode still maximises), and also brings the JulOS session window forward; a click on the active program while a JulOS window has the focus brings the session forward instead of minimising.
- **Switching machines:** when the focus moves to another desktop session, the previous one keeps its mode (its own window bar keeps polling while it is visible, so its panel stays hidden until the 90 s fallback or the switch is turned off). `POST /mode {desktop}` is sent when the switch is turned off or the session showing in the dock closes.
- **Apps mode side effects** stay as before: per-program zoom profiles apply in Apps mode.
- **Dock bar** ([SHELL-UMBAU.md](SHELL-UMBAU.md) item 10, replaced by items 11 and 12): the dock is the floating island; the session's tile (its connection's name, icon and colour) stands right before its programs, all at full size; the active program has a stronger neutral tile and a wide dot. The name of the machine before the programs is hidden, the tile says it.
- **JulOS apps** ([SHELL-UMBAU.md](SHELL-UMBAU.md) items 11 and 13): the same setting `dock.pins` holds the pinned entries of the dock under the key `julos`, in the person's order: app ids (`connections`, `hosts`, `files`, `apps`, `settings` ...), connections as `c:<id>` and family apps as `f:<id>`; without that key the dock shows the first five. Pinned entries can be dragged to a new place, out of the dock (unpinned) and from the Apps app or the desktop into it. The key passes the same rules as a connection id, so the server did not change.
- **One entry per window** ([SHELL-UMBAU.md](SHELL-UMBAU.md) item 18): the island shows each window of the focused desktop as its own entry (`windowEntries` in `remote-apps.js`), windows of one program side by side; above 10 windows, programs with several windows fold back into one entry with the title list. Middle click closes a window (the normal close request, the program may still ask about unsaved work), *Neues Fenster* is in the menu, which also has *Minimieren*. The pin belongs to the program (its first window carries it for the order).
- **Phone** (later step, [SHELL-UMBAU.md](SHELL-UMBAU.md) item 9): the phone's window strip uses the same `remote-apps.js` and the same `dock.pins`, so a pin made on one device shows on the other.
