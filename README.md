# JulOS

**JulOS is the home of your self-hosted apps: one desktop in the browser, one sign-in for every app, and your machines at a glance.**
It runs on your own server, so nothing leaves your home.

<img src="docs/screenshots/desk-wide-light.png" alt="The JulOS desk in a browser: the apps as icons on the wall and the taskbar at the bottom">

## What it does

- **A desktop in any browser.** Your apps open as windows side by side, with a taskbar, a start menu with search, and notices, just like on a PC. On a phone every app fills the screen.
- **One sign-in for all your apps.** Sign in once with your password and a code from your phone (or a passkey). Every connected app knows you, and you decide who may use which app.
- **Your machines at a glance.** See which computers are on, which agent version they run and whether an update waits. Adding a machine takes one step: name it, copy one command.
- **You stay in charge of your AI.** When an AI assistant wants to do something on your machines or in your apps, JulOS asks you first, on the PC or on your phone.
- **Apps with one click.** The store installs, updates and removes the apps of the family on your server.
- **Your data is safe.** A daily backup, a second copy in a folder of your choice, a weekly restore test and a recovery key that only you hold.
- **A message when it matters.** Your phone tells you when someone asks to join an app or an AI asks for approval.

<p>
  <img src="docs/screenshots/hosts-phone-light.png" alt="The list of machines on a phone" width="260">
  <img src="docs/screenshots/approvals-wide-dark.png" alt="The AI approvals in the dark look" width="520">
</p>

## Install

You need a server with Docker and Compose. In this folder:

```bash
docker compose up -d --build
```

```bash
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates your account (password, authenticator app, recovery codes). For anything but this machine, put a reverse proxy with HTTPS in front (for example at `jul.example.com`) and set its address in the app (Settings, Installation).

To see your machines, open **Machines**, choose **Add a machine**, and run the command it shows on that machine.

## More

- Working on JulOS: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- Machines and their agent: [docs/HOSTS.md](docs/HOSTS.md)
- The backup: [docs/BACKUP.md](docs/BACKUP.md)
- Setting up a new server with one command: [deploy/start/README.md](deploy/start/README.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
