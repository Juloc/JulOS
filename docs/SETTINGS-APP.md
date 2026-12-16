# The settings app (plan, not built)

JulOS's settings become ONE built-in app, "Einstellungen". It is built only after base has finished its UI layer plan, including the `SettingsSection` page pattern. Until then nothing of it is visible in JulOS.

## What the person sees

- On the desk: one window, the sections in a sidebar on the left, the open section on the right.
- On the phone: full screen, the list of sections, a section, back. No JulOS bottom bar.
- Store and AI approvals stay their own built-in apps, in the same app frame. Every built-in part opens as an app (a desk window, or full screen on the phone), never as a page with the site bar.

## Sections

| Section | What goes in |
|---|---|
| Konto & Anmeldung | base `/account`, `/preferences` (sign-in, passkeys, language) |
| Personen | base `/people`, with the invitation (`/invite`) under it |
| Mitteilungen | base notifications, quiet hours |
| Sicherung | `/settings/backup` |
| Verbundene Apps | the sign-in centre (`/centre`), base connections (`/settings/connections`, `/settings/connected-apps`) under it |
| Geräte | the machines (`/hosts`) |
| KI | slim: the AI choice (`/settings/ai-julos`) and the AI app's address |
| Darstellung | look and colour |
| Diagnose | `/settings/diagnose` |
| Info & Updates | base `/settings/installation`, the versions part (moved out of Diagnose) |

People, Invite, Sign-in centre, Machines and Diagnose are no longer desk icons of their own.

## How it is built

- Only base kit components and base's `SettingsSection` pattern; no new component and no CSS of JulOS's own (an app's CSS sets tokens only). A missing part is built in base.
- Editing is a dialog by default (large size where needed, full screen on the phone).
- JulOS's settings places use the shell's `SettingsGroup` and `Place.Parent`; JulOS takes `AppFrame.TopBar` (no bottom bar on the phone); the phone's home stays the launcher at `/`.
- Base builds the sidebar inside a desk window as part of `SettingsSection`. To check when building: the phone path list, section, back in the top-bar frame.
