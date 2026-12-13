# Backlog and order of work

Kept short on purpose. The owner decides what moves up. New ideas go to [IDEAS.md](IDEAS.md); this page is the order. Last agreed: 2026-11-22 (finish and walk through what is built before anything new; targeted tests, short reports).

## Principle (owner's wish, 2026-11-20)

**Settings live in the app, not in Compose files or environment variables**, wherever that is possible. An environment variable stays as a default or an override for the person who runs the server, but every setting that matters to the owner has a place in the settings page, is stored in the database and takes effect without a restart. The same goes for **updating JulOS itself from the app** (see "Later").

## Now: the shared base (owner's order of 2026-11-23)

The owner moved the order: first the shared base of the app family ([BASE.md](archive/BASE.md); its own repository `base`), then JulOS moves onto it (accounts, sign-in provider, AI gateway). **The walkthrough of the live JulOS with the owner comes after that rebuild**, in the nine parts noted before (updates and host actions, explorer, dialogs as windows, editor, preview, window manager, dock pills and remembered windows, taskbar of an RDP desktop, appearance and icons). JulOS itself gets only fixes until then.

## Done and live (0.18 to 0.23, 2026-11-20 to 2026-11-22)

- **Security** (0.18, 0.20): trusted proxies and allowed hosts in the app, backup key apart from the dump, second factor (TOTP), confirmations in three levels ([SECURITY-REVIEW.md](SECURITY-REVIEW.md)).
- **Push messages without AI** ([PUSH.md](archive/PUSH.md)).
- **Files** (0.21, 0.22): explorer with an address bar like the Windows Explorer, one *Home* and *Root* per host, connections grouped by host, "write files" as a switch in the app, reasons for files that cannot be read, preview of images, video, audio, PDF, Word, Excel and csv, an editor with CodeMirror 6 ([FILES-EXPLORER.md](archive/FILES-EXPLORER.md), [FILES-VIEWER.md](archive/FILES-VIEWER.md)).
- **Dialogs and confirmations as movable windows** (0.22, phone keeps its sheets).
- **Window manager** (0.23): snapping with mouse and keyboard (`Ctrl+Alt`), mouse buttons 4 and 5, thin dock pills, windows remembered per device, the taskbar of an RDP desktop as a framed strip in the dock (step 1, marked by hand) ([MULTI-SCREEN.md](archive/MULTI-SCREEN.md), [DOCK-REMOTE-TASKBAR.md](archive/DOCK-REMOTE-TASKBAR.md)).
- **CI:** tag image build about 70 s, tests in parallel jobs, doc-only changes start nothing.

## Built, not released yet

- **Icons from the programs and an Appearance section** (theme, accent, background, dock mode and size, icon size and style, own icon per connection): [ICONS.md](archive/ICONS.md), [APPEARANCE.md](archive/APPEARANCE.md).

## Half built (decide after the walkthrough)

- **Taskbar of an RDP desktop:** step 2 (agent detection of the panel) and step 3 (JulOS pills for the VM's windows) are open; not verified: a Windows target, a panel at the left or right, HiDPI, real full screen, two VMs.
- **Several browser windows as one desktop** (MULTI-SCREEN steps 2 to 4): windows across the border, several viewers per connection, continue on the phone. Planned, not started.
- **Dock:** one pill per program instead of per window, a dock at the left or right, an own wallpaper picture.
- **Editor:** a read-only look at the end of files over 1 MiB (dropped for now); **preview:** old `.doc` and `.xls` do not open (download offered).

## From the cleanup of all repos (owner via the base chief, 2026-11-29): not started, wait for the owner's go

For every project:
- README rules DOC-01 to DOC-05 (base `docs/RULES.md`): the README is the product page in English, in the words of the person who uses JulOS; screenshots with made-up data from `deploy/dev/screenshots.sh`; every release reads the README again, renews the screenshots when something visible changed, and gets a GitHub Release with notes for users in English (from CHANGELOG.md, not a commit list).
- Commits only as `Juloc <25334456+Juloc@users.noreply.github.com>` (set in this repository's git config on 2026-11-29).
- Nothing private in code, commits, issues, PRs or pictures (examples use example.com, 192.0.2.x).
- Actions pinned by commit hash (OPS-06); Dependabot monthly, one grouped PR per kind; .NET major jumps by the owner.
- Since base 0.4.12: Compose truly minimal (the app has no environment, the database only `POSTGRES_PASSWORD` and never a port); read base `LESSONS.md` before work and keep `docs/LESSONS.md`; names in kebab-case; a missing shared part is built as a marked stopgap, told to the base chief and handed over; versions looked up live, never from memory; Npgsql stays on 10.

For JulOS:
- Flaky `RemoteHttpTests.Drive_switches_are_off_by_default_and_the_server_without_a_root_refuses_to_turn_them_on` (red then green in PR #118): fix the cause or delete it.
- Screenshots: done for 0.34.1. The screenshot stack runs only a host agent, no desktop agent, so app mode and the window list cannot be shown there.
- Dependabot alerts are off in the repository; only the owner can turn them on (Settings, Code security).
- Docker module, ideas from the old docker-scheduler-ui (action_service.py, scheduler_service.py, nas_service.py): start container groups in a fixed order and stop them in reverse, wait for health, a conflict rule, Wake-on-LAN before dependent actions; principle: no destructive Docker actions.
- Real subdomains are only in old commits; issue #104 is cleaned. New texts only with example.com.

## Small things, on the side

- Review the open Dependabot pull requests (two GitHub Actions bumps, green), merge the safe ones; close the old pull request from August.
- The branch `claude/integr-m0` keeps the parked integration layer (M0/M1) of 2026-11-20; not merged.
- Try the Docker actions on the Docker VM with a throw-away container (done for restart, stop, start, pull on 2026-11-20).

## Later (each needs its own plan)

- **The system plan** ([SYSTEM-PLAN.md](archive/SYSTEM-PLAN.md); the owner's idea of 2026-12-01, written out by another chat at his order): JulOS installs and runs everything, every app can be used by his AI, the machines are watched and updated, new apps are made inside. A plan for decision, nothing built. It names the eleven existing decisions it would change, the open decisions, and the order it proposes; its first step is the hub milestone of today ([SCOPE-HUB.md](SCOPE-HUB.md)).
- **A shared base for all apps of the family and one sign-in through JulOS** (owner's wish 2026-11-23): what every app shares (accounts, sessions, look, setup, settings, mail, push, the AI client), JulOS as sign-in provider and AI gateway, every app still runs alone. Draft with open questions: [BASE.md](archive/BASE.md). Nothing built.
- **JulOS updates itself from the app:** shows the new version, release notes, a button; the server pulls the new image through a small, separate helper that has access to the container runtime (never the server itself), with a health check and an automatic way back. Needs a decision on the helper (a sidecar container versus the existing Compose manager of the owner). **Plan with the variants compared: [SELF-UPDATE.md](archive/SELF-UPDATE.md)** (recommendation: notice and release notes first, S/M; the pin raised by a bot in the stack repo; a real "Update now" only after the owner's decision).
- **Assistant** ([ASSISTANT.md](archive/ASSISTANT.md)): phase 1 read and propose (Codex bridge, API keys, internal MCP tools, notes per host, budget and usage), phase 2 free commands with modes, phase 3 files.
- **Home Assistant in JulOS (state and updates):** a card on the host page through the Home Assistant API with a long-lived token the owner creates in his profile and types into JulOS: version, updates (Core, OS, add-ons), add-on status, read only first, installing updates later with confirmation. Files and the terminal already work through the stored host login (SFTP to `/config`, `/backup`, `/share`; checked live on 2026-11-20); a host agent is not possible on the appliance. Plan: [INTEGRATIONS.md](archive/INTEGRATIONS.md), milestone for Home Assistant.
- **Integrations** ([INTEGRATIONS.md](archive/INTEGRATIONS.md)): Docker through a socket proxy, Proxmox API, Home Assistant API, Synology, Caddy read-only.
- **Update overview of all hosts** and a **maintenance window** with a report (opt-in, never silent).
- **One SSH key per host** instead of stored passwords (JulOS makes the key, the agent installs it).
- **Backup:** encryption with a passphrase, a second target outside the Docker VM.
- **Sign-in:** a client certificate at the proxy (passkeys came with 0.28.0, [PASSKEYS.md](PASSKEYS.md)) ([SECURITY-REVIEW.md](SECURITY-REVIEW.md), recommendations).
- **Windows agent and Windows management**, reminders.
- **A Home Assistant add-on** instead of an agent (the appliance cannot run an agent).
- **A mascot in the progress panel** of the Claude mod (parked on request).

## Waiting for the owner

- The walkthrough above, on the real screen and on the phone (everything was only tested by the assistant in a browser pane).
- Restart the Docker VM and the Proxmox host so that the new kernels apply (the owner decides when).
- Settings, Security: enter the trusted proxy address and keep the recovery key; switch push on at the phone.
- Dev VM sound: the owner runs the `apt install` line from [AUDIO.md](archive/AUDIO.md) and signs in again; Dev VM: `claude auth login`.
- `AiBridgeTests.Cancelling_before_the_answer_to_turn_start_still_interrupts_the_turn` failed once (the marker "interrupted" did not appear within 5 s) during a loaded full run on 2026-11-29; it passed in the three other full runs. Not looked at yet.
- `tests/agent/test_installer.py` `DesktopBranchTests.test_the_user_service_is_an_option_and_an_existing_one_stays` fails on a machine with a graphical session of the current user (seen on the dev machine, on `dev` too, 2026-12-01): the dry run then prints no "systemd user service" line. The test depends on the machine it runs on; make it independent of the session.
- **Lost last output at the end of a terminal session (rare, not understood):** in a loop of `exec sh -c 'cat; echo MARK'` followed by Ctrl+D in the browser, about 1 session in 12 shows no `MARK` and the WebSocket closes with code 1006 and **no end message** (frames seen in the browser: the echoed command, then the close). A raw WebSocket client against the same server saw all output in 26 of 26 sessions; the server log shows no error. Open: whether the relay aborts the socket (only `ws.Abort()` on a silent line, which did not log) or something in the browser path. Makes `@full` e2e test 10 (Ctrl+D step) flaky; the e2e core is not affected.
  - **Update (three runs of a 40-session browser loop, 8 to 12 losses each on a busy machine):** in every loss the last frame the browser sends is the Ctrl+D (one data byte); 4 to 15 ms later the page's socket closes with 1006 (not clean), and **no frame at all** comes from the server after it: no `MARK`, no end message, no close frame. The server log shows nothing (no `Leitung still`, no error). In every loss the Ctrl+D came very soon after the echo of the command line, so it may have hit bash before `exec` (then no `MARK` is expected, a test artefact), but the missing end message and the abrupt 1006 are real. Ruled out by running: (1) a failing write of the last key ending the receive loop first: a unit test showed that path really lost output and end, it is fixed (`DrainTimeout`, teardown catches everything), but the new log line never appeared in the loop; (2) closing with unread data: `CloseAsync` now does a proper close handshake, the rate did not change.
  - **Without the browser it does not happen:** a throw-away test (real `SshNetSession` against the test target through the real `SshRelay` and an in-memory socket pair, the same `exec sh -c 'cat; echo MARK'`, Ctrl+D right after the echo) ran 40 sessions: in all 40 the `MARK` and the end message arrived. So SSH.NET, the target's sshd and the relay logic are not the cause; it needs the real browser connection (a real TCP socket and Chromium with its pings). A reset (RST) by the server on a real socket, which makes the browser drop what it has not read yet, stays the best guess. Next: a packet capture on the loopback while the loop runs, or the same loop with a raw WebSocket client that also sends pings. Harness for the browser loop: scratchpad `n37.mjs` (about 4 minutes a run).

