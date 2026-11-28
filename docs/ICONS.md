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

## App pictures (glass tiles, 2026-11-28)

The owner replaced the drawn tiles of the desktop's own apps with **pictures**: a glass tile in the app's colour, a soft wave at the bottom, a light symbol straight on the tile,
no shield. They were made in ChatGPT after the owner's reference, cut out at 128 px with transparent rounded corners and live in `wwwroot/icons/app/<id>.webp` (13 files, about
52 KB together, in the service worker's cache). All of them side by side: [assets/app-icons.webp](assets/app-icons.webp).

| id | symbol | tile |
|---|---|---|
| launcher | four squares | blue |
| connections | screen with play | violet |
| hosts | two server units | teal |
| files | folder | amber |
| settings | gear | grey |
| apps | shopping bag | magenta |
| system | gauge | berry red |
| widgets | one tall, two small tiles | cyan |
| caddy | globe with lock | emerald |
| ddns | cloud with location pin | sky blue |
| docker | three containers | indigo |
| claude | sparkle | terracotta |
| codex | `</>` | graphite green |

`IMAGE_TILES` in `app-icons.js` lists the ids that have a picture; `appTileHtml()` and the dock's `dockItem()` show the picture for them and the drawn glyph tile (style C,
above) for everything else (family apps, unknown ids). A new app gets a picture by asking for one more tile in the same style, cutting it the same way and adding its id there.
The picture brings its own tile, shadow and shine, so `.dk-img` drops the CSS tile behind it.

## Overrides

In the dialog of a connection (desktop and phone) the row **Icon** shows the current icon, "Change ..." opens the 28 icons and 11 colours, "Automatic" removes the override.
It is saved at once in the setting `appearance` (`icons.over`, at most 200 entries, key = connection id), per user on the server, so it follows to every device.
See [APPEARANCE.md](APPEARANCE.md).

## Not done

- No brand logos (Debian, Docker, Proxmox ... have trademark rules); the neutral symbols above stand in.
- JulOS does not yet know the operating system of every host (it comes from the agent); without it a connection shows its kind. A Home Assistant or Synology host is recognised only when the agent
  or the host name says so.
