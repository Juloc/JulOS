# JulOS

**JulOS puts your computers in your pocket.** Use your PC from your phone or from any browser, see how all your machines are doing, and get to your files wherever you are.
It runs on your own server, so nothing leaves your home. Free and open source.

<img src="docs/screenshots/shell-wide-light.png" alt="The JulOS desktop in a browser: the Connections app with the state of each connection, and the dock with your apps">

## What it does

- **Your PC on your phone.** Use your computer's desktop from your phone, with your normal phone keyboard and the keys a phone is missing (Esc, Ctrl, arrows).
- **Your PC in any browser.** On a laptop or at work your desktop opens in a window, with sound, copy and paste between both sides, a Start menu of the PC's programs and the connection's state at a glance.
- **A terminal with one tap.** Open a command line on any of your machines, or start Claude Code or Codex there, also from your phone.
- **All your files in one place.** Browse, preview and move files on all your machines, like in a normal file explorer.
- **See how your machines are doing.** Every machine on one page: is it on, is the disk getting full, are updates waiting. Install them with one tap.
- **A message when something is wrong.** Your phone tells you when a disk fills up or a service stops.
- **Only for you.** Signing in needs your password and a code from your phone.

<p>
  <img src="docs/screenshots/desktop-wide-light.png" alt="A remote desktop full screen in the browser, with a terminal open inside it and the dock as a bar along the bottom" width="49%">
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
