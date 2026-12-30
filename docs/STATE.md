# State

As of 30 Dec 2026.

## What runs

- Latest version built on `dev`: see the newest tag and `Directory.Build.props`. Last recorded on the server: v1.0.1-dev.45 (26 Dec 2026).
- Desk with windows and dock, several accounts on one browser, sign-in for the linked apps, store, updates door, backup, machines, Google set up once, the person's settings and AI switches in every app.
- Losing access (role taken, blocked, deleted) is told to the apps (`access_ended`), and the question before says what ends. An app ends keys and links only with base 2.0.1-dev.189 or newer.

## Open: faults first

As recorded on 27 Dec, not checked since:

- On the phone: keep the app bar, apps vanishing after turning, "no connection" staying.
- After a reload on the phone JulOS loads instead of the open app.
- Store, pictures and "connect with JulOS" lead out of the window.
- Notifications do not arrive: no device is registered.

## Next

- All updates in one place (apps, machines, JulOS itself).
- Search over everything, family, windows like on a desktop, full screen when installed, new icons, own wallpaper.
- The first-start guide installs the docker app and Caddy itself (needs the docker app's core program).

## Questions for the owner

- Should refusing a request for an app also remove the account that never got a role?

## Follow-ups

- HAD-03: close the agent link after the commit. Restore keeps no grants on `drop schema`.
- A release needs the owner's yes.
