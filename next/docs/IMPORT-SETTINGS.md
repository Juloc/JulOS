# Settings of the old JulOS, and where they go

For the owner. The import (`import-accounts`, step 9b) carries what has a place in the new JulOS and says, in its report, what it left out and why. The reasons are in `docs/DECISIONS.md` (82 to 86). The table below is printed from `Logic/Import/SettingsMap.cs`, the one table the code uses; a test keeps it whole.

## How it works

- The import reads `instance_settings`, `user_settings` and the number of rows of `user_wallpaper` from the restored copy (the same read-only snapshot as everything else). A copy that lacks `user_settings` or `user_wallpaper` imports without them.
- Every carried value is converted, then checked by the NEW setting's rule (`Normalize`), and what the rule returns is what is stored. A value the rule refuses is **not written** and is listed in the report with the old key, the new key and the reason, never the value itself.
- A person's settings go to that person's new id (the import keeps the ids). Settings of a person who is not carried (an unconfirmed account) are counted and left out.
- A key that is not in the table is **unknown**: it is listed in the report, never guessed and never carried.
- Everything is written in the import's one transaction, with the rest; the report's table of counts gets a line `instance_settings` and one `user_settings` (old rows, carried rows, left out).

## The installation

| Old key | What happens | New setting | Why / conversion |
|---|---|---|---|
| `oidc.issuer` | carried earlier | `oidc.issuer` | carried with the sign-in centre (step 3b) |
| `oidc.owner` | carried earlier | `oidc.owner` | carried as the pinned owner (step 3a) |
| `security.trustedProxies` | carried | `proxy.trusted` | the same list of addresses and networks; an empty list is not carried (old: trust nobody; new: empty means the private networks) |
| `security.allowedHosts` | left out |  | the list of target hosts of remote connections, files and the proxy app: those features left JulOS |
| `security.stepUp` | left out |  | the window of the proof is fixed in the base (AUTH-15, 5 minutes) and cannot be switched off or lengthened |
| `security.confirmMode` | left out |  | how the old shell confirmed dangerous actions of remote and files; the new JulOS asks for the proof |
| `security.filesWrite` | left out |  | the files app left JulOS (its own app now) |
| `security.filesPreviewMb` | left out |  | the files app left JulOS (its own app now) |
| `backup.copyKey` | left out |  | the plain copy of the key is weak and needs the proof to switch on (decision 72): switch it on again at /settings/backup if wanted |
| `backup.recovery` | left out |  | wraps the OLD secret key and cannot apply: make a new recovery key at /settings/backup |
| `backup.recoveryPending` | left out |  | a recovery key that was never confirmed, wrapping the OLD secret key: make a new one at /settings/backup |
| `modules.switches` | left out |  | the modules (proxy, DDNS, services) left JulOS |
| `family.embed` | left out |  | a cache of what the apps said about framing; the desk reads it again from each app's /api/about |
| `mcp.enabled` | left out |  | the old MCP door is not in the new cut; agents go through the agent door and the AI approvals |
| `ai.link` | left out |  | holds a key of the AI app sealed with the OLD secret key and for the old apps.manage way; the AI app reconnects like every app (links, step 4) |
| `ai.link.pending` | left out |  | state of an unfinished link, nothing to carry |

`julos.identity` and `julos.peer` of the old code are items of a request, not settings, and are not in the copy. A setting the old server took from the environment (`JULOS_TRUSTED_PROXIES`, `JULOS_ALLOWED_HOSTS`, `JULOS_FILES_WRITE`) is not in the database and is not carried: set the new one in the new JulOS's settings.

## Each person

| Old key | What happens | New setting | Why / conversion |
|---|---|---|---|
| `lang` | carried | `lang` | {lang: de | en | system} becomes the word |
| `theme` | carried | `scheme, accent` | scheme: auto | light | dark as it is; seed: a colour that is not the old default becomes the accent, 'system' and the old default are not a choice |
| `appearance` | carried | `accent, desk.dock` | accent as it is (wins over the theme's seed); dock.side becomes the side of the desk's dock; background, picture, dimming, dock mode and size, icon sizes and styles have nothing to go to |
| `keybar` | left out |  | the key bar of the remote terminal (remote app) |
| `touch` | left out |  | touch control of the remote desktop (remote app) |
| `files` | left out |  | the view of the files explorer (files app) |
| `dock.pins` | left out |  | Linux programs of a connection pinned in the dock: the remote app's |
| `desktop.icons` | left out |  | icons placed in grid cells of a free desktop for places that no longer exist (apps of the old shell, connections); the new desk has no grid and lists every app the person has a role in |
| `apps.library` | left out |  | the apps added to the old 'Apps' library, how each opens and the modules hidden; the new desk shows every app the person has a role in |
| `hostActions` | left out |  | a pause switch for actions on machines (the old host app) |

A person's colour: the old JulOS kept two (`theme.seed`, the older, and `appearance.accent`). `appearance.accent` wins when both are there. The seed `#9a67ea` was the old default for everybody, so it is not a choice and is not carried; `system` neither.

## The wallpaper (not carried, a gap of the base)

The old JulOS let each person upload a picture as the background (`user_wallpaper`, one row per person, up to 4 MB). The base has no setting or store for a picture, and JulOS builds none of its own (the owner's cut: a part the base lacks is the base's to build). The import **counts** the rows and says so in its report; the pictures stay in the backup copy of the old database. It goes to the base chief chat as a gap.

## What the owner does after the import

1. Make a new recovery key at `/settings/backup` (the old one wrapped the old secret key and cannot apply), and switch the plain key copy on again only if wanted (it needs the proof).
2. Look at the report's "UNKNOWN" and "NOT written" lines. A refused value usually means the old value was valid for the old rules only (a list entry that is no address); set it by hand in the new settings.
3. If the old server had a trusted-proxy list from the environment, or none (it then believed every private network), set `proxy.trusted` at the new JulOS to the proxy's address.
