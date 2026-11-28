# Appearance

Settings, section **Appearance** (desktop: the Settings app, phone: Profile). The choice is saved **per user on the server** (setting `appearance`, next to `theme`, `lang` and `keybar`, see
[FOLDERS.md](FOLDERS.md)), with `localStorage` `pd.appearance` as the local fallback, and it takes effect **at once** without a reload (CSS variables set on `html`).
The brightness (light, dark, system) stays in [THEME.md](THEME.md).

| Area | Desktop | Phone | Notes |
| --- | --- | --- | --- |
| Brightness | yes | yes | `theme.scheme`, as before |
| Accent colour | 8 fixed colours and a custom one | the colour of the phone theme (as before) | see below |
| Background | the painted mountain scene, six gradients, two patterns | no | no own picture, see below |
| Dock | mode (always, automatic, collapsible), size (small, medium, large) and *Linux programs in the dock* (on, off), at the **bottom, left or right** (*Seite des Docks*; the tablet offers bottom and right only) | no | the switch: [DOCK.md](DOCK.md) |
| Icons | size (small, medium, large) and style (outline, filled) | size and style | override per connection: [ICONS.md](ICONS.md) |
| Desktop icons | *Neue Verbindungen auf den Desktop legen* (on, off; default on) | no | stored with the icons in the setting `desktop.icons`, not in `appearance` ([SHELL-UMBAU.md](SHELL-UMBAU.md) item 13) |
| Tablet | *Desktop* or *Handy-Ansicht* | the same | only on a touch device with a long side of at least 1000 px; per device, not on the server; takes effect at the next load (see below) |

Each row with a changed value has **Reset** (per area), and "Reset appearance" resets everything (brightness, colours, background, dock, icons, own icons).

## Stored value (`appearance`)

Only differences from the default are stored; a missing field means default, so resetting an area removes its field and an all-default value deletes the key.

```json
{ "accent": "#2f6fe0", "bg": "ocean", "dock": { "mode": "always", "size": "l", "remote": false },
  "icons": { "size": "s", "style": "filled", "over": { "<connection id>": { "k": "database", "c": "red" } } } }
```

The server (`SettingsRules.WriteAppearance`, test `The_appearance_setting_keeps_only_known_fields_and_limits_sizes`) drops unknown fields, checks the colour (`#rrggbb`), the fixed lists (dock mode, sizes, style),
the form of the names (`bg`, icon, colour: short ids; an unknown name falls back to the default in the browser) and the number of own icons (200). The browser normalises everything again
(`normalizeAppearance`), so a value from an old device or another version cannot break the page.

## Accent colour and contrast

The accent is one colour; `accentVars(hex, dark)` (`appearance.js`) computes from it **all** accent-related variables of the desktop (`--dk-accent*`, button gradient, hover and selection tints, the Material
names for dialogs). Hue stays, lightness and saturation are fitted so that, in the light and in the dark scheme, text reaches **4.5:1**, icons and lines **3:1**, and the button text 4.5:1 on both
ends of its gradient. This is checked in two places: `tests/frontend/appearance.test.mjs` (the fitting itself, for all fixed colours and edge cases such as pure yellow, white, black) and
`tests/frontend/theme-css.test.mjs` (the real variables of `desktop.css` with the accent put in, over the worst areas of the painted scene and of every background).
A very light or very dark custom colour therefore comes out as a readable shade of the same hue.

## Backgrounds

The painted scene is the default. The others are gradients and two patterns (dots, grid) of three colours each for light and dark (`WALLPAPERS`); the pattern is white in light and black in
dark, so it never makes the ground worse for text. **An own picture is not offered** on purpose: it would have to travel inside the settings value (there is no file endpoint, and this change
touches the backend only for the setting rule), every settings call would carry it, and the text on the menu bar and dock could not be guaranteed readable over any picture. It can come with a
real, small file endpoint later (IDEAS.md).

## Dock

Mode as before (`always`, `auto`, `toggle`; "automatic" is the thin pills that open at the bottom edge, [MULTI-SCREEN.md](MULTI-SCREEN.md)) and now also **size**. The dock is a bar across the full width at the bottom ([SHELL-UMBAU.md](SHELL-UMBAU.md) item 10); the size is its height (small 38 px, medium 44 px, large 52 px, `dockHeight` in `appearance.js`), which is also
the space that maximised and full windows keep free when the dock always shows. The touch tablet always uses large, with 44 px targets. **Linux programs in the dock** (`dock.remote`, on by default, stored only when off) shows the programs of the focused remote Linux desktop in the dock ([DOCK.md](DOCK.md)); off means the dock behaves exactly as before. An old per-device choice (`localStorage` `pd.dockMode`) moves into the setting once after sign-in. **A dock at the left or right is not built:** the bottom edge is
wired into window sizes, snapping, the taskbar of a remote desktop and the edge hover; moving it is a bigger change (BACKLOG).

## Tablet

On a touch tablet the desktop layout comes in a touch variant ([SHELL-UMBAU.md](SHELL-UMBAU.md) item 8): 44 px targets, the dock always large (the size row shows a note instead), long press for context menus. **Tablet** chooses between that (*Desktop*, the default) and the phone layout (*Handy-Ansicht*). It is stored per device in `localStorage` `pd.shell.tablet` (only `phone` is written), because the layout is chosen before sign-in; it takes effect when the page loads next, never in a running session. The row only shows on a device that can be a tablet (`shell-pick.js` `tabletCapable`).

## Files

`appearance.js` (pure: normalise, reset, accent, wallpapers, variables, `applyAppearance`), `icons.js` and `icons.css` (family, mapping, filled style, size), `icon-picker.js` (the row in the connection
dialog), state and sync in `app.js` (`getAppearance`, `setAppearance`, `resetAppearance`, event `julos:appearance`), rows in `settings.js` and their drawing in `desktop.js` and `mobile.js`.


## Dock side (item 19)

`dock.side` is `bottom` (default), `left` or `right` (a backend rule `SettingsRules.WriteAppearance`, test in `SettingsTests`). The island becomes a vertical pill in the middle of the screen's height; in the full-screen state the bar of item 18 becomes a full-height bar at that side. The dock's space for maximised windows, the desktop icons, new window positions and *Fenster nebeneinander* comes from one function, `workArea` in `wwwroot/dock-side.js` (pure, tested for the three sides and the VM taskbar's inset). Menus, panels and the Linux programs' popover open **beside** a side dock, the launcher opens next to it, tooltips open to the side, the clock shows the time only. *automatisch* brings the dock back at its own edge (pointer dwell, or on the tablet a swipe in from that edge). On the tablet *left* does not exist (the browser's back swipe) and falls back to *bottom*.


## Own wallpaper and darkening (item 19)

*Darstellung* has **Eigenes Hintergrundbild** (choose a file, *Entfernen*) and **Hintergrund abdunkeln** (a slider, 0 to 60 %, for every background).

- The browser scales the picture down (long side at most 2560 px) and re-encodes it (WebP, else JPEG, quality stepped down until it is under 4 MB); that strips metadata such as the location in a photo and any animation (`wallpaper.js`, `fitSize` and `nextQuality` tested).
- The server keeps **one picture per person** in the table `user_wallpaper` (migration 033, deleted with the account): `GET /api/wallpaper` (own picture only, `ETag`, `Cache-Control: private, no-cache`), `PUT` (the bytes in the body, at most 4 MB, rate limited), `DELETE`. It accepts **PNG, JPEG and WebP by their first bytes** (not by name or the type the browser claims), does not decode anything, and answers with the detected type, `nosniff` and `Content-Security-Policy: sandbox`. Backend tests: `WallpaperTests`.
- `appearance.bg` becomes `own`, `appearance.bgv` counts the versions (it is part of the picture's address, so every device loads the new picture at once), `appearance.dim` is the darkening. The page falls back to the *dusk* gradient when the picture cannot be loaded.
- A soft veil at the top and at the dock's edge (stronger over an own picture) keeps the menu bar and the dock readable over any background; no picture is ever shown behind app windows.
