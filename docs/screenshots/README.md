# Screenshots

The pictures in the main README. They show the real program on a throwaway test stack; everything on them is made up (base DOC-04, SEC-06):
the account `alex`, the hosts **Workstation**, **nas** and **Media server** (its address `192.0.2.30` is a documentation address with nothing behind it),
and the files on the nas (drawn landscapes, a shopping list, empty backup files). "workstation" is the RDP test desktop of the stack (`deploy/dev/rdp-target`,
login `ubuntu`), "nas" is its SSH test target; both only get these names for the pictures. Load, memory and disk figures are those of the machine the stack ran on.

| File | Shows |
|---|---|
| `shell-wide-light.png` | The desktop on a wide screen (1440x900, light): the Connections app with the state of each connection, desktop icons, the dock. The hero of the README |
| `desktop-wide-light.png` | A remote desktop (RDP) full screen, with a terminal open inside it and the dock as a bar along the bottom |
| `files-wide-dark.png` | The Files window on the nas over SFTP, previewing a photo (dark) |
| `hosts-wide-light.png` | The Hosts app: a row per machine with load, memory, disk, updates and what needs attention; one machine is offline without an agent |
| `terminal-wide-dark.png` | Two windows snapped side by side: the remote desktop (made a window with *Restore*) and an SSH terminal on the nas (dark) |
| `phone-home-light.png` | The home page on a phone (390x844, light): continue where you left off, favourites, programs |
| `phone-desktop-light.png` | The remote desktop on a phone, with the bar of extra keys |
| `phone-terminal-dark.png` | An SSH terminal on a phone (dark) |

## How to make them again

Docker and ImageMagick (`magick`) on the host, nothing else:

```bash
deploy/dev/screenshots.sh          # all pictures, about 5 minutes; they land in docs/screenshots/
deploy/dev/screenshots.sh phone    # only the pictures whose name matches
SHOTS_KEEP=1 deploy/dev/screenshots.sh   # leave the stack running; stop it with: deploy/dev/screenshots.sh down
```

The script runs its own stack (compose project `julos-shots`, credentials in `~/.cache/julos-shots`; `E2E_PROJECT` and `JULOS_E2E_STATE` change them), the same as the
browser tests (`deploy/dev/e2e.sh`, see [DEVELOPMENT.md](../DEVELOPMENT.md)) plus `deploy/dev/e2e/screenshots.override.yaml`, which gives the two targets their made-up names.
It puts the made-up files on the nas, starts the server with an empty database and runs `deploy/dev/e2e/tests/screenshots.mjs` in the Playwright container in two steps:

1. **setup:** first-time setup with throwaway values, English, the hosts and connections, the host login of the nas, one connection to each target (opened through the Connections app, as a person does).
2. Between the steps the script enrols a host agent in both targets (with the codes from step 1) and gives the test desktop the XFCE wallpaper.
3. **shot …:** one picture per flow, each in its own browser context (light or dark scheme, wide or phone). The browser's time zone is chosen so that the clock shows about ten in the morning.

At the end the pictures are reduced to 256 colours (each well below 500 KB) and copied here. Look at every picture before committing: no error message, nothing half loaded, nothing real.

Not shown: dialogs, settings, the host details page (it lists the network addresses of the test containers), program sessions (Claude Code, Codex), VNC, and the phone in landscape.
