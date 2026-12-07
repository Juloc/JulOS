# JulOS

JulOS will be the home of all your self-hosted apps: one desktop in the browser, your machines and remote access, and one sign-in for every app of the family.

**This folder is the rebuild in progress.** JulOS is being moved onto the shared base of the app family. Today this version only starts, signs you in and shows a start page; the desktop, machines, remote access and the sign-in centre for other apps come step by step. The JulOS that is running today lives in the parent folder and stays in use until the switch.

## Install

You need Docker with Compose. In this folder:

```bash
docker compose up -d --build
docker compose logs app
```

Open `http://localhost:8080`. At the first start the setup asks for the setup code from the log, then creates the first account (password, authenticator app, recovery codes). For anything but this machine, put a reverse proxy with HTTPS in front (for example at `jul.example.com`) and set its address in the app (Settings, Installation).

## More

- Working on JulOS: [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md)
- Decisions: [docs/DECISIONS.md](docs/DECISIONS.md)
- What changed in each version: [CHANGELOG.md](CHANGELOG.md)
- The rules of the app family: [base/RULES.md](base/RULES.md)
