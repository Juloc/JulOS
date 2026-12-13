# Plan: system apps (owner, 12 Dec 2026)

The owner decided: JulOS, docker-app, Caddy and ai are **system apps**. They carry a "System" mark, cannot be uninstalled, and on a fresh machine JulOS comes first and a first-start guide brings docker-app and Caddy.

## The owner's choices (12 Dec 2026)

- `ai` is a system app too (docker-app's `docs/SCOPE.md` 7.1 already says so).
- The mark lives in the **catalog** (docker-app owns it): an entry field `system: true`. docker-app refuses to remove a system app itself; JulOS shows the mark and no button. Two locks, not one.
- A system app can only be **updated** in the store: no uninstall, no reinstall.
- A fresh install: **JulOS alone first**, then a guide at the first start installs docker-app and Caddy.

## Part A: docker-app (its chat)

- Catalog entry: optional `system` (bool, default false). The owner's catalog marks `julos`, `docker-app`, `caddy`, `ai`.
- `GET /api/install/v1/apps`: each app gets `system`.
- `POST /uninstalls` and `POST /installs` with `replace: true` for a system app: refusal `system_app`. Its own pages: no remove button for a system app.
- `docs/INSTALL-CONTRACT.md` and `CATALOG.md` say so.

## Part B: JulOS store

- `DockerApp` and `StoreApp` get `System`; the store list shows a "System" chip; the app's page shows Update only (no Uninstall, no Reinstall); `ChangeInstalled` refuses uninstall and reinstall of a system app with its own code before asking docker-app.
- The refusal `system_app` of docker-app gets a text (de/en).
- An app list from an older docker-app (no `system`): JulOS falls back to its own list of the four ids, so no button appears while docker-app is behind.

## Part C: the first-start guide (after a mockup and the owner's yes)

- JulOS without a docker-app address shows the owner a guide at `/setup` (a link on the desk until it is done): 1. set up the agent of this machine (the existing host flow, the owner runs the command himself), 2. install docker-app, 3. install Caddy, 4. link both (install codes as today).
- Steps 2 and 3 are core stacks, not apps (docker-app `SCOPE.md` 7.1): they are started by the root-owned core program on the machine (`julos-core`, `SCOPE.md` 7.2), through the host agent's helper with the permission word `core`. The guide asks the host agent for `core.install {stack}`; `core.install` is a new action beside `core.update`, same rules (pinned fingerprint, fixed arguments, no text from the caller).
- Needs first: the core program (docker-app's plan, not built yet) and the two-agents split (the host role is the only one that reaches the helper).

## Order

A and B now (small, independent files). C after the mockup, the owner's yes, and the core program.

## Status

Part B is built (decision 94): `StoreRules.IsSystem`, refusal in `UninstallApp`/`Reinstall`, chip and hidden buttons. The store has no separate Update button; the update of a system app runs through docker-app (its guarded update).
