# JulOS

**Your machines, your programs, your files: one personal workspace, in your pocket or in any browser.**
Self-hosted and open source: you run the server, and nothing is stored in anybody's cloud.

<img src="docs/screenshots/home-wide-light.png" alt="The JulOS home page in a browser: your connections with their state, recently used, quick actions and the dock">

## What it does

- **A remote desktop that works on a phone.** Your own Android keyboard with suggestions and autocorrect, a bar of extra keys (Esc, Tab, Ctrl, arrows, your own combos), touch that feels like a tablet, and an app mode that shows the programs of your desktop as chips instead of a tiny taskbar.
- **The same desktop in any browser.** On a wide screen every session is a window you can snap, move and pop out; the real keyboard, the clipboard (text, images, files) and the sound go through. RDP and VNC, streamed as H.264 by JulOS's own engine.
- **A terminal, also for your AI tools.** SSH in the browser, and one tap starts Claude Code or Codex on your machine with an input bar and quick keys made for a phone.
- **Files on every machine.** An explorer for the server and every host over SFTP: preview images, videos, PDFs and Office files, edit text, copy across hosts. Writing stays off until you switch it on.
- **All your hosts at a glance.** Load, disks, updates, services and Docker of every machine, with confirmed actions that run in the background and a small agent that connects outbound, so nothing on the target listens.
- **Told when something is wrong.** Push messages to your phone when a host has security updates, a disk fills up or a service fails, with quiet hours.
- **Safe to reach from outside.** Its own sign-in with password and authenticator app, rotating sessions kept only as hashes, encrypted stored passwords, and a checklist for putting it on the internet.

<p>
  <img src="docs/screenshots/desktop-wide-light.png" alt="A remote desktop in a window of the browser, with a terminal open inside it" width="49%">
  <img src="docs/screenshots/terminal-wide-dark.png" alt="A remote desktop and an SSH terminal snapped side by side, dark" width="49%">
</p>
<p>
  <img src="docs/screenshots/files-wide-dark.png" alt="The Files window previewing a photo on the NAS over SFTP, dark" width="49%">
  <img src="docs/screenshots/hosts-wide-light.png" alt="Hosts at a glance: load, memory, disk and updates of each machine, one of them offline" width="49%">
</p>
<p align="center">
  <img src="docs/screenshots/phone-home-light.png" alt="The home page on a phone: continue the last connection, favourites and programs" width="24%">
  &nbsp;
  <img src="docs/screenshots/phone-desktop-light.png" alt="A remote desktop on a phone with the bar of extra keys (Esc, Ctrl, Tab, zoom)" width="24%">
  &nbsp;
  <img src="docs/screenshots/phone-terminal-dark.png" alt="An SSH terminal on a phone, dark" width="24%">
</p>

## Install

You need a Docker host with Compose, and a Linux machine with X11 and **xrdp** (with xorgxrdp) to connect to; it can be the same machine. The desktop agent there needs `python3-gi gir1.2-gtk-3.0 gir1.2-wnck-3.0`.

```bash
git clone https://github.com/Juloc/JulOS.git julos && cd julos
cp .env.example .env            # set JULOS_DB_PASSWORD (openssl rand -hex 16)
docker compose up -d --build    # or the release image: docker compose -f docker-compose.image.yml up -d
docker compose logs julos       # shows the one-time setup code
```

Open `http://localhost:8080` (or `http://<BIND_IP>:8080` from `.env`), enter the setup code, choose a user name and a password and confirm your authenticator code. Then add a connection (Desktop = RDP, Desktop (VNC), Terminal = SSH) and tap it.

To get the window bar, the programs and the clipboard of a desktop, install the agent on that machine: on the server's own machine with `tools/install-linux-agent.sh`, on any other from its host page (**Agent einrichten**), which gives you one command to copy.

For a phone, put JulOS behind a reverse proxy with **HTTPS**: browsers only install the app and allow the clipboard over HTTPS. Caddy examples are in [caddy/](caddy/); read [docs/SECURITY.md](docs/SECURITY.md) before you open it to the internet.

**Update:** get the new version and run `docker compose up -d --build` again (or pull the new image); the database is brought up to date at the start.

**Backup:** JulOS dumps its database every day into a folder you choose and can copy it to a NAS or an SFTP server. Keep the recovery key it shows you in your password manager: the backup alone cannot open stored passwords. How to restore: [docs/BACKUP.md](docs/BACKUP.md).

## More

- Everything it does, in detail: [docs/FEATURES.md](docs/FEATURES.md)
- Security and the internet checklist: [docs/SECURITY.md](docs/SECURITY.md)
- Hosts and the agent: [docs/HOSTS.md](docs/HOSTS.md), [docs/HOST-AGENT.md](docs/HOST-AGENT.md), [docs/AGENT_API.md](docs/AGENT_API.md)
- Files: [docs/FILES.md](docs/FILES.md) · Sessions: [docs/SESSIONS.md](docs/SESSIONS.md) · Touch: [docs/TOUCH.md](docs/TOUCH.md) · Clipboard: [docs/CLIPBOARD.md](docs/CLIPBOARD.md)
- How it is built and how to work on it: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md), [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)

## Licence

MIT, see [LICENSE](LICENSE). Third-party components and their licences: `src/JulOS.Frontend/wwwroot/licenses.txt` and `src/JulOS.Integrations/Display/NOTICE.md`.
