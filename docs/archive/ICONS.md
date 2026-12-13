# Icons: one family, one mapping

Tiles, the dock, the thin pills, window titles, the connection lists of the desktop and the phone, and the host cards all get their icon from **one place**:
`wwwroot/icons.js`. Nobody picks an icon by hand; the user can override one per connection and go back to "automatic".

## The family

- About 50 small stroke icons on a 24 px grid. The ones for operating systems, hosts and programs are **drawn for JulOS**; the older everyday ones (folder, cloud, globe, shield ...) were already in the
  desktop and follow the style of the Feather set (MIT), so `licenses.txt` names it. No brand logos. They draw with `currentColor`; shapes with an area carry `class="f"`, so the style "filled" can tint them (`icons.css`).
- Operating systems and hosts have **neutral** symbols, not logos: Windows is a window with four panes, Linux a prompt in a circle, Proxmox layers, Home Assistant a house with a
  signal, Synology a storage box, macOS a laptop, a Raspberry Pi a chip. `PICK_KEYS` is the part of the family offered in the picker (28 icons), `COLORS` the 11 tile colours
  (a gradient each; the white icon reaches 3:1 on both ends, tested).
- File type icons of the Files app are not part of this and stay as they are.

## The mapping (pure functions, `tests/frontend/icons.test.mjs`)

`iconFor({ conn, host, override })` returns `{ key, color, g, auto }`. Order:

1. **The user's override** for this connection (icon and colour each on their own).
2. **Kind and program:** Claude Code (sparkle), Codex (brackets), a custom command (the first word: `docker` containers, `htop` activity, `vim` pencil, `tmux` grid, `psql` database ... else a bolt),
   a plain shell (terminal), VNC (screen with pointer), RDP (screen).
3. **The operating system of the host, when it says something** (`osFamily(host)` from what JulOS already knows: `os`, `hostname`, `agent.platform`): an RDP desktop of a Windows machine gets the
   Windows symbol; a shell on Proxmox, Home Assistant, Synology or Windows gets the symbol of the host; a plain Debian or Ubuntu shell stays a terminal (that says nothing new).
   Programs keep their own icon on every host.

`appIconFor(id)` does the same for the programs on the phone (Claude Code, Codex ...); the desktop's own apps have their own filled two-tone glyphs in `app-icons.js` (below), `hostIconFor(host)` gives a host its icon by operating system (host cards and the
section headers of the connection list), `connectionIcon(conn, hosts, appearance)` is the one-liner that desktop and phone call.

## App icons of the desktop (style C)

The desktop's own apps (Connections, Hosts, Files, Settings, System, the launcher, Claude Code, Codex and the modules; there is no generic Desktop, VNC or Terminal app, a session shows its connection's icon, item 12) have **filled, two-tone glyphs** in
`wwwroot/app-icons.js`: the main part solid, the secondary part at opacity .55, 24 px grid, `currentColor`. The first five follow the owner's reference
([assets/dock-icons-reference.svg](assets/dock-icons-reference.svg)), the rest are drawn in the same hand. A tile carries only the deep tone of its app (`--at`); `.dk-at` in
`desktop.css` mixes the light tile and the glyph colour from it for light and dark. The same tile style holds the stroke symbols of connections and hosts on the desktop
(their colour from `COLORS`, deep end), so the desktop has no gradient tiles any more; the phone and the icon picker keep theirs. Linux programs of a session keep their own
picture on a uniform neutral tile. See [SHELL-UMBAU.md](SHELL-UMBAU.md) item 11.

## App pictures (calm tiles, 2026-11-28)

The owner replaced the drawn tiles with **pictures**. A first glossy glass set was "almost too fancy", so the set in use is the calmer one: a flat tile with a soft two-tone
gradient in a muted colour that fits JulOS's lavender and violet, a plain white symbol, only a hint of the wave at the bottom and a very light shadow. They were made in ChatGPT
after the owner's reference, cut out at 128 px with transparent rounded corners and saved as WebP. All of them side by side: [assets/app-icons.webp](assets/app-icons.webp).

**JulOS's own apps** (`wwwroot/icons/app/<id>.webp`, in the service worker's cache): launcher (four squares, blue), connections (screen with play, violet), hosts (two server
units, turquoise), files (folder, amber), settings (gear, grey), apps (bag, magenta), system (gauge, berry), widgets (one tall and two small tiles, petrol), caddy (globe with
lock, emerald), ddns (cloud with pin, sky), docker (three containers, indigo), claude (sparkle, terracotta), codex (`</>`, sage). `IMAGE_TILES` in `app-icons.js` lists them;
`appTileHtml()` and the dock's `dockItem()` show the picture and fall back to the drawn glyph tile (style C, above) for any other id.

**Apps of the family** (`wwwroot/icons/family/<key>.webp`, loaded on demand): arr (clapperboard with download), worth (rising bars), notes (notebook with pen), caddy, calendar,
finance (wallet), pages (browser window), todo (checklist), drift (car drifting), cook (pot), drive (cloud with folder), photos, health (heart with pulse), life (star with arrow),
pantry (jar), paper (document stack), piano (keys), receipts, renovate (paint roller), wishlist (gift), watch (popcorn), read (open book), ani (cherry blossom), home (house).
`familyImageKey(app)` finds the key from the app's id in the sign-in centre or its name (lower case, letters and digits only; the old names Jularr, FullWorth and JuNotes and a
few German names map to the new keys). An app without a picture keeps its letter tile.

**JulOS itself:** the logo tile (white rounded play triangle on violet to blue) is the browser and home-screen icon (`icon-32/180/192/512.png`, the maskable ones on a full
gradient). A new app gets a picture by asking the same ChatGPT chat for one more tile in this style, cutting it the same way (128 px, rounded alpha) and adding its key.
The picture brings its own tile and shadow, so `.dk-img` drops the CSS tile behind it.

## Connection pictures (item 21, 2026-11-28)

Connections and hosts now show **pictures** like the apps do: `wwwroot/icons/conn/<key>.webp`, 128 px, calm tiles with transparent rounded corners in the style of `icons/app`.
There is one picture for every key of `PICK_KEYS` (28): monitor, vnc, windows, terminal, linux, bolt, layers, smarthome, nas, cpu, laptop, phone, database, cloud, globe, lock, file,
activity, shield, key, star, home as drawn pictures, and spark (= `icons/app/claude.webp`), code (codex), server (hosts), containers (docker), folder (files), grid (launcher) as copies of
the app pictures. They are in the service worker's cache list.

- **The key is still decided by `iconFor` / `connectionIcon`** (override, kind and program, host operating system); only the drawing changed. `hasPicture(key)` and `pictureHtml(key)` in
  `icons.js` are the one place that knows the path; the desktop's `tile()` (dock, island, bar, desktop icons, lists, window titles, menus, launcher, session chips), the dock's connection
  tile, the host section header and host page header, the phone's tiles and the icon picker all use them.
- **The drawn gradient tile with the stroke symbol stays only as the fallback** for a key without a picture (for example the stroke-only keys `sliders` or `edit` used by programs).
- **Colour:** the pictures carry their own colour, so the picker has no colour row any more, and a **stored colour override is ignored** (it is dropped when the appearance is loaded; a stored
  *icon* override still works). `COLORS` remain for the fallback tile and the app glyph tiles.
- A test checks that every `PICK_KEYS` entry has its file and its line in the service worker's list.

## Overrides

In the dialog of a connection (desktop and phone) the row **Icon** shows the current icon, "Change ..." opens the 28 pictures (below), "Automatic" removes the override. There is no colour choice any more: the pictures carry their own colour.
It is saved at once in the setting `appearance` (`icons.over`, at most 200 entries, key = connection id), per user on the server, so it follows to every device.
See [APPEARANCE.md](APPEARANCE.md).

## Not done

- No brand logos (Debian, Docker, Proxmox ... have trademark rules); the neutral symbols above stand in.
- JulOS does not yet know the operating system of every host (it comes from the agent); without it a connection shows its kind. A Home Assistant or Synology host is recognised only when the agent
  or the host name says so.


## Symbols and tones: tiles that follow light and dark (item 23, 0.34.1)

The fixed pastel pictures looked wrong in dark mode. The tile is drawn in CSS again and only the **white symbol** is a picture:

- **Files:** `wwwroot/icons/sym/<group>/<key>.webp`, 128 px, a white symbol with alpha. Groups: `app` (JulOS's own apps), `conn` (the 28 connection and host pictures) and `family` (apps of the family). The old pictures in `icons/app`, `icons/conn` and `icons/family` are gone.
- **Tones:** `sym-tiles.js` holds one deep base tone per symbol (`SYM_TONES`) and the helpers `symHtml(group, key, cls)`, `symStyle` and `hasSym`.
- **Tile** (`.symt` in `icons.css`): a gradient from the tone, in light mode mixed with white (`color-mix(in oklab, tone 38%, white)` to `72%`), in dark mode mixed with the dark surface (`58%` to `86%`); the same soft wave as an SVG layer (white, opacity .18), the same radius (27 %) and a light shadow; on top a white layer masked with the symbol. The variables `--sym-a`, `--sym-b`, `--sym-base` and `--sym-ink` switch with `html[data-scheme="dark"]`.
- **Where:** `appTileHtml`, `familyTileHtml`, the dock's app tiles, `pictureHtml` (every connection and host tile on the desktop, the phone, the host header and the icon picker). The element fills its parent, which gives the size.
- **A new icon:** put the white symbol (WebP, 128 px, alpha) into `icons/sym/<group>/<key>.webp`, add the key with its tone to `SYM_TONES`, add it to the service worker's list (the frontend test fails if a file, a tone or the list entry is missing) and, for an app, to `IMAGE_TILES` in `app-icons.js` (for a connection icon to `PICK_KEYS` in `icons.js`). The JulOS logo and the PWA icons stay as they are.
