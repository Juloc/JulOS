# JulOS: rules of this repository

The home of the person's self-hosted apps: one desktop in the browser, one sign-in for every app, their machines at a glance, store, updates and backup. Built on the shared framework.

`base/` is a copy and is never edited here; a fault or a missing part is mended in the base repository. How an app is built: [base/START.md](base/START.md). What runs and what is open: [docs/STATE.md](docs/STATE.md).

## Special here

- JulOS signs people in to every app: a fault locks everything out. Issuer addresses and ids never change ([docs/SIGN-IN.md](docs/SIGN-IN.md)).
- What only the owner of the centre may do is checked at every door and every way there, also at a reconnect. A second administrator is a person like any other at the owner's account.
- When a person's access to an app ends (role taken, blocked, deleted), the app is told so (`access_ended`); an ordinary sign-out never says it. A new way of taking a role goes through `AppRegistry.EndAccessAsync`.
- Other apps rely on its doors (sign-in, store link, notify, updates, hosts, agent, tools): change them only with their docs.
- The machine agent in `src/JulOS/AgentFiles` runs as root on machines: every change there is a security change.
- Backups are part of the app and are restore-tested ([docs/BACKUP.md](docs/BACKUP.md)); rolled out after the other apps.
- Nothing private in the repository, also not in tests and pictures.

## Where things are

`src/JulOS/` (the app: `Pages/`, `Service/`, `Logic/`, `Data/`, `Texts/`, `Migrations/` by topic, `AgentFiles/` agent and installers for machines), `src/JulOS.Core/` (sign-in library), `src/JulOS.SignIn/` (sign-in service, not deployed), `deploy/start/` (one-command start package).

[ON-BASE](docs/ON-BASE.md) (map of the app and the owner's answers), [ARCHITECTURE](docs/ARCHITECTURE.md) (read by section), [DECISIONS](docs/DECISIONS.md), sign-in: [SIGN-IN](docs/SIGN-IN.md), [SIGNIN-SERVICE](docs/SIGNIN-SERVICE.md), [PASSKEYS](docs/PASSKEYS.md), [OIDC-CLIENTS](docs/OIDC-CLIENTS.md); doors: [STORE-LINK](docs/STORE-LINK.md), [UPDATES-DOOR](docs/UPDATES-DOOR.md), [HOSTS-DOOR](docs/HOSTS-DOOR.md), [AGENT-DOOR](docs/AGENT-DOOR.md), [MCP](docs/MCP.md); [BACKLOG](docs/BACKLOG.md), [IDEAS](docs/IDEAS.md), [VISION](docs/VISION.md), [LESSONS](docs/LESSONS.md).

## Run and check

- Test what you changed: `devq nice -n 10 dotnet test --project tests/JulOS.Tests/JulOS.Tests.csproj -- --filter-class "*<Name>*"` with `BASE_TEST_DB` set. All checks run on GitHub on every push to `dev`.
- Keep `scripts/walkthrough-seed.sql` and `scripts/walkthrough-pages.txt` in step, so every list is walked with rows in it.
