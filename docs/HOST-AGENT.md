# Host agent: look after a machine, with or without a desktop

The JulOS agent (`julos-agent.py`) has two groups of abilities. The **desktop abilities** work inside the graphical session of a machine (window bar, program launcher, photo, file and
clipboard, see [AGENT_API.md](AGENT_API.md)). The **host abilities** report the machine to JulOS and answer a few **read-only** questions (system values, updates, disks, services, Docker), plus the confirmed actions below.
A machine **without a desktop** (a Docker VM, a Proxmox host, any Debian or Ubuntu server) runs one agent in **host mode**: only the host abilities. A machine **with a desktop** runs **two agents** (since agent 0.14.0, see "Two agents on a desktop machine" below):
the **system service** (role `host`, sandboxed, the host abilities) and the agent of **your session** (role `desktop`, the desktop abilities). Before 0.14.0 one agent did both in one process; such an installation keeps working until you run the installer again. It is the same file, the same enrolment, the same outbound connection; nothing listens on the machine.

What you get per host, at a glance (host card on the desktop and on the phone, plus the page "Host-Details"):

| Area | Shown |
| --- | --- |
| Load | CPU load (1, 5, 15 minutes), memory, swap, disks with fill level, uptime, network counters and rate, "reboot required" (the flag file of apt **or a newer installed kernel than the running one**, also on Proxmox) |
| Updates | number of available updates, how many are security updates, kept-back and held packages (what `apt-get upgrade` would hold back, for example a new kernel), half configured packages (from agent 0.14.3 read with `dpkg-query -W`, which needs no root and includes the journal of an interrupted run; `dpkg --audit` wants the lock file and fails for the agent; `brokenKnown` says whether the answer is a real one), Proxmox detected, age of the package lists |
| Disk health | SMART short status with temperature (needs the word `disks`, see below, or a service that may read the disks), software RAID from `/proc/mdstat`, ZFS from `zpool status -x` (a pool with a problem by name, state, scan and errors; **"not readable: reason" or no pools is never a problem and never a pool called `?`**), full disks |
| Services and containers | failed systemd units, Docker containers (running, total, restarting) |
| Identity | host name, operating system, kernel, addresses, virtualised or not, Proxmox host detected |

Reading is the default and needs nothing. **Actions** (install updates, reboot, control services and containers, read logs, pull images) exist since agent 0.6.0, but they are **off until you switch them on per host**
and every single one is **confirmed by you in the app, every time**: see [Actions](#actions-stage-3). Nothing is ever started by a schedule or by the agent itself.

### Where you see it

The **host card** (list of hosts, phone and desktop; see [HOSTS.md](HOSTS.md)) shows state, kind of agent, load, memory, the main disk, and notes only when there is something; the notes are buttons (the updates note reads "Updates ansehen und installieren"), and the card menu has the simple actions (below). **Details** opens the **page "Host-Details"**: no dialog, on the desktop a view in the window of the Hosts app (side list of sections, arrow back to the list), on the phone its own page with a back arrow and tabs. Every host has the same page with the same sections; what an agent does not deliver, the section says in one sentence with the button **Agent aktualisieren / einrichten**. What is shown follows the **capabilities the agent reports** (`caps` and `allow` in its hello) and the server's `agent.hostSupport`, not the name of its platform: `yes` (the agent has the word `host`) is read, `update` (an old desktop agent before 0.7.0) says "liefert noch keine Systemwerte" with the button **Agent aktualisieren / einrichten**, `none` (new enough, not Linux) says so without that button, `unknown` (not connected) says the agent is not connected. Every section is a few cards:

| Section | Cards |
| --- | --- |
| Überblick | what needs attention (each with "Ansehen" to the right section), the three key figures, the machine (system, kernel, name, virtualisation, uptime, reboot) |
| Auslastung | load for 1, 5 and 15 minutes per core, memory (without cache) and swap, each with a bar |
| Datenträger | one bar per mount point with percent, size and file system; **health** with one plain statement ("Platten in Ordnung", "Problem bei den Platten" with the reason, or "nicht lesbar" and why), then SMART per disk, RAID and ZFS |
| Netzwerk | the real interfaces first (IPv4 prominent, IPv6, link-local `fe80` addresses only as a count, traffic since boot, the rate from two readings); Docker and bridge interfaces (`docker0`, `br-…`, `veth…`, `virbr…`, …) folded into one group |
| Updates | security updates first, then the others, kept-back and held packages, the age of the lists; the buttons below |
| Dienste, Docker | failed services and the containers, with their buttons |
| Agent | state of the agent, **Jetzt aktualisieren**, automatic update, **Agent entfernen**, and the one flow **Agent einrichten** (ticks, command to copy or install over SSH); the way out of every empty state ("Agent aktualisieren / einrichten") |
| Logs, Aktionen, Verlauf | for an agent that reports capabilities, from 0.6.0: [Logs](#logs-from-a-list), the level, the pause switch and the local permission, restart and power off, the history |

The numbers in the navigation (updates, failed services, restarting containers, `!` for a disk problem) show where to look. Everything the agent sends (host names, packages, addresses, output) is escaped; the markup is built in one place (`hostview.js`).

**Simple actions on the card.** The card menu offers **Paketlisten aktualisieren**, **Updates installieren** (all), **Neu starten**, **Ausschalten** and **Logs ansehen** without opening the page first. Each one goes through the usual two-step confirmation (a small sheet with host, action, target and, by the action's level, a warning with a tick; routine actions need only the tap on "Ausführen"); nothing is executed by the menu itself. An entry that the keys do not allow is **greyed out with the reason and the way to unlock it**: "Aktionen sind für diesen Host aus" (level off), "Alle Aktionen sind pausiert" (pause), "Auf dem Rechner nicht erlaubt (Wort reboot): Agent mit --allow reboot neu einrichten" (local word), or that the agent is not connected, too old or reports nothing; the first group leads to the section **Aktionen** when tapped. Without an agent the menu has no actions. **Logs** opens the page at the section Logs, where you pick the service.

The hint "Die Listen aktualisiert nur root, auf dem Host: sudo apt update." appears only when the button **Paketlisten aktualisieren** is not available (level off, the word `updates` missing on the host, pause); with the button there only the age of the lists is shown.

## Modes

| | Desktop mode (since 0.7.0: both groups) | Host mode |
| --- | --- | --- |
| For | a machine with a graphical session (X11, XFCE tested) | a machine without one (Docker VM, Proxmox, servers) |
| Needs | Python 3.8+, PyGObject, GTK 3, Wnck, a display (the host abilities need only the standard library) | Python 3.8+ and nothing else (standard library) |
| Runs as | **your user**, in your session (autostart or user service); never root, never sudo | its own system user `julos-agent` without login shell, as a systemd system service |
| Platform in `hello` | `linux-x11` | `linux-host` |
| `caps` in `hello` | `desktop`, `host`, and what the machine can: `sysinfo`, `updates`, `services`, `docker`, `wol` (0.14.1, while a wake target is set) | `host` and the same words (as far as the machine can); JulOS keeps and shows `wol` since 18 Dec |
| Requests | `/v1/windows`, `/v1/apps`, `/v1/mode`, clipboard, **and** `/v1/host/*` (below) | `/v1/host/*` (below) |

The mode is chosen when the agent starts: `--host` forces the host mode, `--desktop` forces the desktop mode, and without either the agent uses the host mode **when the desktop Since 0.14.0 `--role host` (the system service: host mode) and `--role desktop` (the session: desktop mode, no host requests, no root helper) name the role; without `--role` the agent behaves as before (one agent for both).
stack (PyGObject, GTK, Wnck) is missing**. If the stack is there but `DISPLAY` is not (for example a user service that starts before the login), the agent refuses to start with a clear
message instead of silently becoming a host: a desktop machine must not change its role because of a start order. `julos-agent.py check` and `status` say which mode applies.

### Two agents on a desktop machine

A machine with a desktop **and** an interesting server side (a workstation that also runs Docker, a development VM) has **two agents**, each with a **role** that the app stores with its token (`agents` has one row per machine and role):

| Role | Runs as | Answers | Root helper |
| --- | --- | --- | --- |
| `host` | the system service (`julos-agent` account, sandboxed systemd unit, `--role host`) | `/v1/host/*`: system values, updates, services, Docker, files as root, the confirmed actions | its socket belongs to this account only |
| `desktop` | your user, in your session (autostart or user service, `--role desktop`) | everything else: window bar, programs, mode, photo, file, clipboard | never: it answers `/v1/host/*` with `403 not_permitted` (`role: desktop`) and never opens the helper's socket |

This is also **safer** than one agent for both: before, the agent in the session owned the root helper's socket, so every program of your user could ask the helper for what the permission file allows. Now only the sandboxed service can. The permission words (`--allow`) go to the system service only.
The server routes by path: a request under `/v1/host/` goes to the `host` link, every other one to the `desktop` link (`AgentRoute` in the app). **Fallback for an installation of before:** the other link is used only when the machine has **no agent of the wanted role enrolled at all** (its rows, not its live links: a system service that is offline is still enrolled) **and** the other agent's row is **legacy** (the server marked every agent that existed when migration 011 ran; a new enrolment is never legacy) **and** its words hold the needed word (`host` for `/v1/host/*`, `desktop` for the rest). What an agent says in its `hello` (words, role) never opens the fallback.
Enrolment: the app makes **one code per role** (`--code-host`, `--code-desktop`); a code gives the token of its role only, and enrolling one role again replaces that role's token and never touches the other. The self-update, the switch "update by itself" and the update button work on every agent of the machine.

An existing single agent (0.7 to 0.13) is stored as role `desktop` when its words held `desktop` or its platform is not a `-host` one (otherwise `host`), is marked legacy and keeps its token. Running the installer again switches its start line to `--role desktop` and adds the system service; once the service is enrolled the fallback ends for that machine; the old agent's words and helper socket move to the service (see "Moving from older installations").

**`caps` in the `hello`** says what an agent can do; the server asks and shows by these words and **not by the platform name**:

| Word | Means |
| --- | --- |
| `desktop` | window bar, programs, mode, photo, file, clipboard |
| `host` | answers the `/v1/host/*` requests (set when at least one of the following is there) |
| `sysinfo`, `updates`, `services`, `docker` | the four read abilities (see "What the agent reads"); each is announced only if the machine can do it |

An agent of role `desktop` says only `desktop` and no `allow`; it also says `role` in its `hello`. `allow` (the words of the local permission file) is reported by the system service. For agents before 0.7.0 the server fills in the words so the app can ask uniformly: a host agent 0.5/0.6 gets `host`, an old desktop agent gets `desktop`.
An **old desktop agent (0.5.x/0.6.0)** is still valid; it has no system values. `GET /api/hosts` shows this as `agent.hostSupport`: `yes` (an agent answers host requests), `update` (a desktop agent before 0.7.0: "liefert noch keine Systemwerte", the update to 0.7.0 brings them; the status calls answer `state: unsupported`, never an error),
`none` (new enough but no host abilities, for example not Linux) or `unknown` (not connected and nothing known about it); it is taken from the agent that answers the host requests. The self-update of such an agent **never switches a word on**: it replaces only `julos-agent.py`; the permission file is root's and is not touched (without it the new agent can read, nothing more).
The host page shows the two agents as two lines, **System** and **Desktop**, each with state, version, last seen and words. The list and the door for apps show the machine as one agent: the values of the agent that answers host requests, online when either is, with the words of both.

## Install: one installer for every machine

In the app: open the host page at the section **Agent** (**Agent verwalten** in the card menu, or **Agent einrichten** on a host without one). **One flow for every machine**, no separate "desktop agent" and "host agent" flows: choose what the agent may do with the ticks (**Updates installieren, Logs lesen, Dienste, Container, SMART der Platten lesen, Neu starten und ausschalten**; none is ticked by default, see [Actions](#actions-stage-3)), then **Agent per SSH installieren** or **Befehl kopieren**. The ticks become `--allow a,b` (always in the order updates, logs, services, docker, disks, reboot; only these words ever reach the command) and, only with Docker ticked and the extra tick "Docker-Zugriff geben (Gruppe docker: entspricht root auf dem Rechner)", `--docker-group`. JulOS creates a one-time code, opens the SSH connection of this host in the terminal and **puts the finished command onto the terminal's command line without sending it**. You read it, press Enter, and type your `sudo` password **in the terminal yourself**. JulOS never stores, sees or sends the sudo password.
If the host has no terminal connection, the page shows the command to copy and you run it on the host.

The command downloads the installer into a file (so you can look at it) and runs it with sudo. It is the same line on every machine; the installer finds out what the machine is:

```sh
curl -fsSL https://SERVER/agent-files/install-agent.sh -o julos-install-agent.sh && sudo sh julos-install-agent.sh --server https://SERVER --code-host ABCDE-FGHIJ --code-desktop KLMNO-PQRST [--allow updates,logs,services,docker,disks,reboot] [--docker-group] [--allow-http] [--dry-run] [--uninstall]
```

`install-agent.sh` (POSIX `sh`, `shellcheck`-clean, idempotent) decides. The app makes both codes; a machine without a desktop uses the first only (the second runs out unused after ten minutes):

- **Desktop**: the user who called `sudo` (`SUDO_USER`, or `--user`) has a graphical session (per `loginctl`; without it the display variables) **and** the desktop stack (python3-gi, GTK 3, Wnck) is installed. The installer installs **both agents**: first the **system service** (role `host`, the host installation of the next list: account `julos-agent`, `/opt/julos-agent`, the permission file, the root helper if a word needs it),
  then the **session agent** (role `desktop`) **as that user, in the user's session**: files in `~/.local/share/julos` (an existing installation is updated **where it already is**), enrolment as that user, an autostart entry (or with `--systemd` a systemd **user** service; one that exists stays) that starts `julos-agent.py --desktop --role desktop`,
  then it stops an old agent of that user and starts the new one in the session (when `DISPLAY` is known; otherwise at the next login). The session agent stays a user process: **no root, no sudo**. Besides `julos-agent.py` it gets `julos-clip.py` (the clipboard helper), as before. Without sudo only the session agent is set up and the installer says so.
- **Host**: no desktop (or none that can be used): only the system service (role `host`), as it always was.
- **An old single agent** (an autostart entry or user service of 0.7 to 0.13) is **switched**: its start line gets `--role desktop`, its token stays, and the system service is added. No second code is needed for the session part; without `--code-host` the service is installed but not enrolled (it says so) until you enrol it. A host agent that exists is updated as before and the session agent is added when the machine has a desktop.
  A graphical session without the desktop stack is **not** guessed to be a host: the installer says what to install (or you add `--host`).
- `--desktop` and `--host` install only that one agent (`--code` is then its code). The old refusal "one machine, one agent" is gone. The words of `--allow` belong to the system service; with `--desktop` alone they are ignored with a note. An older helper socket that belongs to your user is given to the system service the next time the installer runs the host part.
- The installer gives each one-time code to the agent through stdin (`julos-agent.py --code-stdin`, first line), not as an argument, so the code never stands in a process list. Enrolling by hand works the same way: `printf '%s\n' CODE | julos-agent.py --role host --server https://SERVER --code-stdin`.


In both kinds the same rules hold: the permission file is root's and **empty of words unless you name some with `--allow`**, the root helper is installed **only** if one of `updates`, `reboot`, `services`, `logs`, `disks` was chosen (its socket is reachable only by the system service's account: its own group, mode 0660; the session agent never reaches it), the downloads come only from your server and are checked, and a password is never read or typed.
The old commands keep working: `install-host-agent.sh` and `install-linux-agent.sh` are thin callers that print a note and forward to `install-agent.sh` (with `--host` and `--desktop` in front); when the new script is not next to them they fetch it from `--server` the same checked way.

The host installation, step by step:

1. creates the system user `julos-agent` (no login shell, home `/var/lib/julos-agent`),
2. downloads `julos-agent.py` **from your own JulOS server only** (`/agent-files/`, no redirects, at most 2 MB), checks it against `/agent-files/SHA256SUMS`, its release signature (see [Signed updates](#signed-updates-agent-0160)) and as valid Python, installs it in `/opt/julos-agent`,
3. creates `/etc/julos-agent/permissions` (owned by root, see [Security](#security)); it is **empty of words** unless you named some with `--allow`,
4. enrols the agent with the code (as `julos-agent`; the token lands in `/var/lib/julos-agent/.config/julos/agent.json`, mode 0600),
5. installs and starts the systemd service `julos-agent` (`Restart=on-failure`, `NoNewPrivileges`, `ProtectSystem=strict`, `ProtectHome=read-only`, `PrivateTmp`, no capabilities, only `/var/lib/julos-agent` and `/opt/julos-agent` writable),
6. **only if you allowed something that needs root** (`updates`, `reboot`, `services`, `logs`, `disks`): downloads `julos-agent-helper.py` the same way (own server, checksum), installs it as root in `/usr/local/libexec/julos-agent/` and sets up
   the socket-activated services `julos-agent-helper.socket` and `julos-agent-helper@.service` (see [The root helper](#the-root-helper)). Re-running the installer updates the helper; the agent's self-update never touches it.

Options: `--dry-run` (shows every step and the unit files, changes and downloads nothing, needs no root), `--desktop` / `--host`, `--user NAME` (host: the service account; desktop: the user), `--allow WORDS` (comma separated from `updates reboot services docker logs disks files-root`, written to the
permission file; **never a default**, see [Actions](#actions-stage-3); `--allow-updates` is the same as `--allow updates`), `--docker-group` (host: see below; desktop: it only checks whether your user is in the group `docker` and tells you, the installer **never changes your groups**), `--systemd` (desktop: user service instead of autostart), `--allow-http` (test instance only), `--no-start`, `--uninstall`.
Without systemd the files are installed and the command to start the agent by hand is printed.
The checksum protects against a damaged or truncated download; it does **not** protect against a hostile server (both come from the same server). That is the same trust as the existing desktop agent update.

Requirements on the host: `python3` (3.8 or newer), `curl` or `wget`, `sudo`/root. For a desktop also python3-gi, GTK 3 and Wnck (the installer names the packages). Nothing else is installed.

### Moving from older installations

| You have | Do | What happens |
| --- | --- | --- |
| a **desktop agent 0.5.x/0.6.0** (autostart entry or user service from `install-linux-agent.sh`) | nothing, or **Jetzt aktualisieren** in the section Agent of the host page | the self-update brings 0.7.0; the host reads (system values, updates, services, Docker) appear without any new right. |
| the same, and you want actions | run the one command above **without a new code** (`--server` only, or with a fresh code, either works) plus `--allow ...` | the agent files are updated where they are, the token stays, the autostart entry is rewritten, the old agent is replaced, the permission file and (if needed) the root helper are set up. |
| a **host agent** on a server | re-run the command as before (or `install-host-agent.sh`, which forwards) | updated like before; nothing changes about its user, service or words. |
| a **single agent** (0.7 to 0.13) on a machine with a desktop, or a host agent on one | run the new command with both codes (`--code-host`, `--code-desktop`; the old agent keeps its token, only the service needs a code) | the old agent becomes the session agent (`--role desktop`), the system service is added, a helper socket of the old agent goes to the service. |

### Updating

Use **Jetzt aktualisieren** (or the automatic update) in the section Agent of the host page, exactly like the desktop agent ([AGENT_API.md](AGENT_API.md) "Updating the agent"): the agent downloads
`/agent-files/julos-agent.py` from its own server, checks the SHA-256, replaces its file atomically and restarts itself. For this the service user owns `/opt/julos-agent`.
Re-running the installer does the same by hand.

### Uninstall

```sh
sudo sh install-agent.sh --uninstall           # or: --dry-run --uninstall first; --host or --desktop to remove only one kind
```

Without `--host` or `--desktop` it removes whatever is installed here. A **host** installation: it stops and removes the service, the root helper and its two units, `/opt/julos-agent`, `/etc/julos-agent`, `/var/lib/julos-agent` (log, token, results of actions) and the user (only if the installer created it).
A **desktop** installation: `julos-agent.py uninstall --yes` as the user (stops the agent, removes the autostart entry or user service, the files, token and log; `~/julos-uploads` stays), and with root also the root helper and `/etc/julos-agent`. Then use **Agent entfernen** in the
section Agent of the host page so the token is also dead on the server. The agent file on the machine is the only thing JulOS ever installs.

## What the agent reads

Only fixed requests, answered with JSON, never a file or a log. Each capability appears in the `hello` (`caps`) only if the machine can do it.

| Capability | Request | Reads |
| --- | --- | --- |
| `sysinfo` | `GET /v1/host/sysinfo` | `/proc/meminfo`, `/proc/uptime`, `/proc/loadavg`, `/proc/mounts` + `statvfs`, `/proc/net/dev`, `/etc/os-release`, `ip -o addr`, `/var/run/reboot-required`, `systemd-detect-virt`, Proxmox markers (`pveversion`), health (below), **temperatures** (agent 0.11.0: `/sys/class/hwmon/*/name` and `temp*_input`, else `/sys/class/thermal/thermal_zone*`; only known CPU and board drivers such as `coretemp`, `k10temp`, `cpu_thermal`, not ACPI zones, disks or GPUs; nothing in a VM or container; values 5 to 125 °C; at most 8, as `temps: [{label, c}]`), and **`bootId`** (agent 0.15.1: `/proc/sys/kernel/random/boot_id`, a new value after every boot, `null` when it cannot be read; an app compares it to see that a restart really happened) |
| `updates` | `GET /v1/host/updates` | `apt-get -s dist-upgrade` (a simulation, no root), `apt-mark showhold`, age of `/var/lib/apt/lists`; `dnf -C check-update`, `apk list -u`, `checkupdates` in the simplest form (no security flag there) |
| `services` | `GET /v1/host/services` | `systemctl --failed`, `systemctl is-system-running` |
| `docker` | `GET /v1/host/docker` | one request on the local Docker socket: `GET /containers/json?all=1` (also the Compose project label of each container, so the app can warn about JulOS' own group) |
| `services` + right `services` | `GET /v1/host/units` | `systemctl list-units --type=service --all`: the list of loaded services, the only source of service names for actions; needs the local word `services` (`403 not_permitted` without it) |
| (always) | `GET /v1/host/jobs` | the last 20 actions with state, progress and result, so the server can fetch a result after a lost connection (see [Progress and the way back](#progress-and-the-way-back)) |

**Updates.** Security updates are the ones whose origin carries `security` (Debian `Debian-Security`, Ubuntu `-security` and ESM). The agent never refreshes the package lists: that needs
root. It shows their **age** instead ("package lists were updated 3 days ago: `sudo apt update` on the host"), so "no updates" is never a silent lie. Most systems refresh them by a timer (`apt-daily`).

**Disk health.** SMART needs `smartctl` and permission to read the disks; a plain service user has none, then the card says "not read" and why, **and how to allow it**. Two ways: the word **`disks`** (`--allow disks`, tick "SMART der Platten lesen"): the agent then asks the root helper's **read-only** verb `smart.health` (below), which finds the disks itself and runs `smartctl -H -A -j /dev/<name>` for each (status ok, failing or unknown, and the temperature when smartctl gives one; the agent never names a disk, and without the word the helper is never asked); or giving the service access to the raw disks
(group `disk`), a decision you make on the host (it lets the service read every disk); the installer does not do it. When `smartctl` is missing the card says so. RAID state comes from `/proc/mdstat` (degraded, rebuilding with percent, inactive),
ZFS from `zpool status -x`, read with its return code: *all pools are healthy* is fine, *no pools available* means no pools (nothing shown), a listed pool is a problem and shows name, state (DEGRADED, FAULTED, UNAVAIL, or ONLINE with errors), the `scan:` and `errors:` lines and the first `status:` line; anything else (ZFS modules not loaded, userland and kernel module out of step after a half finished upgrade, a failed call) is **"ZFS: not readable: <short cleaned message>"**, never an alarm and never a pool called `?`. Disk fill level is part of the disks list; a disk at 90 % or more is marked. The first read of the SMART data runs in the background (it can take seconds); later reads use a
ten-minute memory. Btrfs and LVM are not read yet (see the roadmap).

**Docker.** For reading the agent only sends `GET /containers/json?all=1`, but **access to the Docker socket is access to root on that machine**: the `docker` group is root-equivalent. So the
default is "no access", and the card says so. Two ways: run a socket proxy and give the agent its socket (`--docker-socket` or `JULOS_AGENT_DOCKER_SOCKET`; recommended, see
INTEGRATIONS.md (git history) 2.1), or accept the risk for this host with `install-host-agent.sh --docker-group` (adds the supplementary group `docker` to the unit). A **read-only** proxy blocks the container actions: for them
the proxy must allow `POST /containers/<id>/start|stop|restart`, `GET /containers/<id>/json|logs`, `GET /networks/<id>` (the restart's address clash is not healed without it) and the image pull (`POST /images/create`, `GET /images/<name>/json`); the agent answers `docker_denied` otherwise. Containers that keep restarting are counted
(`restarting`); the per-container restart counter is not in the list answer and is a roadmap item.

## Server side

| Method | Path | Notes |
| --- | --- | --- |
| GET | `/api/hosts/{id}/status` | system values (`info`), session needed, 404 for a host that is not yours. `?live=1` (item 29, only this route): the desktop bar polls every **3 s** and the server re-reads from the agent when the stored value is older than **2.5 s** (the stored value counts from the arrival of the answer, so a floor of exactly 3 s would read only every second poll, that is every 6 s) instead of every 60 s, with a limit of its own (45 a minute per person). **Cost:** one `sysinfo` call every 3 s (never more often than every 2.5 s, also with two windows) to the agent of the host of the focused session, only while the bar is visible, the browser tab is shown and the host has an online agent with `sysinfo`; nothing is asked otherwise. Everything else (the Hosts view, the overview, the 5-minute sampler) keeps the 60 s cache |
| GET | `/api/hosts/{id}/updates` | list, counts, age of the package lists |
| GET | `/api/hosts/{id}/services` | failed units |
| GET | `/api/hosts/{id}/docker` | containers |
| GET | `/api/hosts/{id}/units` | loaded systemd services (targets of actions); only when the server level of the host allows `services`, else `403 control_off` |
| POST | `/api/hosts/{id}/actions/prepare` | step 1 of an action: checks everything and returns the one-time confirmation (below) |
| POST | `/api/hosts/{id}/actions/run` | step 2: runs the confirmed action, answers `202` with the job id at once |
| GET | `/api/hosts/{id}/actions/{job}` | state, progress, live `tail` and result of a job (also fetches a lost result from the agent) |
| GET | `/api/host-jobs` | the user's running and last-hour writing jobs with host, for the task bar after a reload |
| GET | `/api/hosts/{id}/audit?limit=` | the history (audit) of this host, newest first, at most 200 |
| PUT | `/api/hosts/{id}/agent/control` | `{level}`: `read` (default, no actions), `updates` (updates and logs) or `full` |
| PUT | `/api/host-actions/pause` | `{paused}`: the pause switch (below) |
| GET | `/agent-files/install-agent.sh` (and the thin callers `install-host-agent.sh`, `install-linux-agent.sh`), `/agent-files/julos-agent-helper.py`, `/agent-files/SHA256SUMS`, `/agent-files/<file>.sig` | public like the other agent files; `SHA256SUMS` is `sha256sum` format over exactly the served bytes |

Answer shape: `{"state", "at", "stale", "error"?, "info"|"updates"|"services"|"docker"?}`. `state` is `ok`, `offline` (agent enrolled, not connected), `no_agent`, `unsupported` (the agent lacks the capability: the agent is not even asked) or `error`
(`error` is a short code such as `timeout`, `apt_failed`, `invalid_answer`; free text of the agent is never passed on). On `offline` and `error` the last good data is still returned with `stale: true`.

- **Cache, and one small exception to "no polling".** The server asks the agent when a browser asks it (someone is looking), keeps each answer in memory for **60 seconds** per host and kind, and lets simultaneous requests share one question.
  **Exception (since [SHELL-UMBAU.md](SHELL-UMBAU.md) item 15):** for the curves of the hosts overview, a sampler asks every **connected** host agent with `sysinfo` once every **5 minutes** for its system values (one request, through the same 60-second cache, so it costs nothing while someone looks anyway). It keeps 24 hours per host (288 points: CPU load per core, RAM, main disk, highest temperature) **in memory only**; nothing is written to disk, and after a restart the curves start empty. Hosts without a connected agent are skipped; a host whose agent fails waits 1, 2, 4, 8 and at most 12 rounds (one hour). It never asks for updates, services or Docker on its own.
  `?fresh=1` (the "Neu lesen" button) may read again, but not more often than every **15 seconds**. The browser asks only while the Hosts view or the Server page is drawn.
- **Allowlist.** The server sends exactly four paths (`/v1/host/sysinfo|updates|services|docker`), chosen by the endpoint, never by the browser, and only when the agent announced the capability.
- **Limits.** Answers are at most 600 kB (link limit), packages 500, containers 100, other lists 64 entries. Every field is read one by one: texts are cut and stripped of control characters, numbers clamped, wrong types dropped,
  IP addresses must parse. Hostile or broken answers cannot reach the page as markup (the front end also escapes everything).
- **Rights.** Every route needs the session cookie (ApiGuard) and shows only your own hosts; 90 requests per minute and user.
- **`GET /api/hosts`** gains, inside `agent`: `kind` (`host` or `desktop`: the platform), `caps` (the words above: `desktop`, `host`, `sysinfo`, ...), `allow` (what the agent allows locally for actions), `control` (the server-side level), `hostSupport` (`yes`, `update`, `none`, `unknown`, see "One agent per machine"); at the top `actionsPaused`. Old fields are unchanged.
  **Ask `caps`, not `kind`**: a desktop agent 0.7.0 has `kind: desktop` and also `caps: [host, sysinfo, ...]`; everything the app shows for the host abilities (values, updates, actions) follows the words.
- **Migration 017** adds `agents.control` (`read`, `updates`, `full`; default `read`); **migration 018** adds the table `host_audit` (016 is an intentional gap).

## Signed updates (agent 0.16.0)

An agent installs an update only when the new file carries a signature made on GitHub when the version was released. The server holds no private key, so it cannot make one.

- **Signing:** the release workflow signs every file of `src/JulOS/AgentFiles` with `ssh-keygen -Y sign` (OpenSSH signatures, no own cryptography) through `scripts/sign-agent-files.py`, with the private key from the repository secret `AGENT_SIGNING_KEY`.
  The namespace names the file (`julos-agent-update:<file name>`), so the signature of one file is none for another. `FILE.sig` goes into the image beside the file. A build without the secret (a fork, a local `docker build`) has no signatures.
- **Checking:** the agent fetches the file, compares the SHA-256, fetches `<address>.sig` and runs `ssh-keygen -Y verify` (`/usr/bin/ssh-keygen` or `/usr/local/bin/ssh-keygen`, fixed arguments, 20 s limit) against the public keys built into it (`UPDATE_KEYS`).
  The checked bytes are the bytes written. The name (`AGENT_NAME`) and the version inside the file must fit, and the version must be higher than the running one.
- **Refused:** the file is not replaced, the running agent goes on and tells JulOS (the host page says what to do) one fixed word: `unsigned` (the server has no signature), `bad_signature`, `no_ssh_keygen` (none, or older than OpenSSH 8.1: install `openssh-client`) or `verify_failed`.
- **The first hop:** an agent older than 0.16.0 does not know signatures and takes this one version without one. Every version after it must be signed.
- **The installer** checks the signature of what it downloads when `ssh-keygen` is there, and says so when it cannot (no `ssh-keygen`, or a server without signatures); a signature that does not fit ends it. A first install still trusts your server: the installer itself comes from it.
- **A new key:** release a version whose `UPDATE_KEYS` names the old and the new public key (and the same list in `install-agent.sh`), let every machine take it, then change the secret; a later version drops the old key.

## Security

The design follows INTEGRATIONS.md (git history) section 3. For this agent specifically:

- **Outbound only.** The agent connects to the server over `wss://` (system certificate store, no "insecure" switch); a plain `http://` server is refused except `localhost` or `--allow-http` for tests. Nothing listens on the machine.
- **The desktop agent is a user process, with no host rights.** It runs as the user of the session (never root, never with `sudo`) and answers **no** `/v1/host/*` request and never opens the root helper (role `desktop`, agent 0.14.0): the permission file, the root helper and the words belong to the sandboxed system service, whose helper socket only that account reaches. A hostile program of your own user can therefore no longer ask the helper for what a word allows (with agent 0.7 to 0.13 it could). An old single agent that is not moved yet still has that weakness: run the installer again. The default is no word. `--docker-group` belongs to the system service: the user's membership in the group `docker` is not touched by the installer.
- **Own user, no shell, locked down.** `julos-agent` has no login shell and no password; the unit has `NoNewPrivileges`, `ProtectSystem=strict`, `ProtectHome=read-only`, `PrivateTmp`, an empty capability set, and writes only to its own two folders.
- **No shell, no free command.** Programs are fixed argument lists (`subprocess` with a list, never a shell string); names are checked against patterns **and** against the lists the agent itself reported; the agent never gets `sudo` and keeps `NoNewPrivileges`.
  Reading uses only `apt-get -s` (simulate); everything that writes is in the [Actions](#actions-stage-3) section below and behind the keys described there.
- **The agent can't give itself rights.** `/etc/julos-agent/permissions` counts only when **root owns it and it is not writable by group or others** (otherwise it is ignored and a warning is logged). The words are `updates`, `reboot`, `services`, `docker`, `logs`, `disks`, `files-root` and (agent 0.14.1) `wol` (see [Wake-on-LAN](#wake-on-lan-wol-agent-0142)); the file is empty of words after the installation. `disks` is the only word that grants a **read**: the SMART health of the disks through the root helper (never a default). **One exception, for Wake-on-LAN targets only (agent 0.14.2, decision 137):** an app with the hub right `agent` can set the agent's own targets (name, MAC, broadcast) through the agent door, so nobody edits the file by hand after the installation. That gives no right: the targets live in `wol-targets.json` in the agent's state folder, never in the permission file, a name in the root-owned file always wins, the broadcast address must be `255.255.255.255` or private (the agent never sends to a public address), and at most 4 targets exist in all.
  (The command-line flags `--allow-updates` / `--allow-reboot` still add to the **agent's** answer, but the root helper reads only the file.)
- **Two keys, plus your confirmation.** An action needs the server (`agents.control`, session, rate limit, pause switch) **and** the agent (the local file) to agree, **and** a one-time confirmation from you. The agent reports its local words in `hello` (`allow`) so the app can show why an action is not offered.
- **The agent is not the server.** Its answers are untrusted input (see "Limits" above). It cannot ask the server for anything: the server only sends fixed requests.
- **Token.** 256 bits, stored on the server as SHA-256 only, on the host in a 0600 file of the service user; removing the agent in the app kills it at once.
- **The agent file belongs to the service user** (so it can replace itself on update). Someone who already is that user could change the agent; that user has no rights beyond what is listed here, which is why it must stay unprivileged (no `docker` group by default, no `sudo` rules).
  That is also why the root helper is a **separate file owned by root**: a root process never runs code the service user can write. What that user can still do with the helper is exactly what the permission file allows (see [The root helper](#the-root-helper)).

## Actions (stage 3)

**Second factor (0.18):** `actions/prepare` (the first step) needs a fresh authenticator code of the session (`403 step_up_required`, window 10 minutes by default, see [SECURITY-REVIEW.md](SECURITY-REVIEW.md), "Second factor for actions"); the confirmation and `run` stay as described below. The same applies to the control level, agent codes, agent update and removal.

Actions are the first thing in JulOS that changes a machine, so they are built to be hard to trigger by accident, by a stolen browser tab, or by a hostile agent.

| Action (id) | Right | What the agent does | Target |
| --- | --- | --- | --- |
| `updates.refresh` | `updates` | `apt-get update` (root helper) | none |
| `updates.install` | `updates` | one package: `apt-get install --only-upgrade --no-remove`; all: `apt-get upgrade` (never removes or adds packages). **On Proxmox, and elsewhere only if you tick "full-upgrade" in the confirmation:** `apt-get dist-upgrade`. Before it the helper checks `dpkg --audit` and refuses with `dpkg_broken` when packages are half configured | `all` or one package **of the update list** (not on Proxmox: it is updated as a whole) |
| `updates.repair` | `updates` | `dpkg --configure -a`, then `apt-get -f install` (root helper, fixed argument lists); offered when a run left packages half configured, when `dpkg --audit` shows some, or when an update is refused with `dpkg_broken` | none |
| `power.reboot`, `power.poweroff` | `reboot` | answers "accepted" first, then `systemctl reboot` / `poweroff` after a short delay (root helper) | none |
| `power.restart` | `reboot` (and `updates` with `kernel: true`) | updates in (if asked), notes what runs, restarts, brings the containers back, see [Restart with a way back](#restart-with-a-way-back-agent-0150) | none |
| `service.start`, `service.stop`, `service.restart` | `services` | `systemctl <verb> -- <unit>` (root helper); never the agent or its helper | a service **of the reported list** (`GET /v1/host/units`) |
| `docker.start`, `docker.stop`, `docker.restart` | `docker` | one `POST /containers/<id>/<verb>` on the Docker socket the read functions already use | a container **of the container list** |
| `docker.pull` | `docker` | fetches the image of that container again (`POST /images/create`) and says whether it changed; the container keeps running the old image until it is recreated | a container of the list; not for images that are only an id or a pinned digest |
| `logs.unit`, `logs.container` | `logs` | last 10 to 200 lines (default 100, each at most 400 characters) of `journalctl --unit=<unit>` (root helper) or of the Docker logs | a service or container of the lists |

#### Restart with a way back (agent 0.15.0)

For the role `host` only (any other agent answers `404 unsupported`). The root helper is unchanged: it does `apt.upgrade` (`full`) and `power reboot`.

`GET /v1/host/restart` (read, gate as `sysinfo`): `{needed, newKernel, kernelWaits, blocked, bootId, phase, job, startedAt, backAt, endedAt, code, fixed: [{name, code}], missing: [{name, code}]}`. `needed`: the flag file of apt or a newer installed kernel. `kernelWaits`: a kernel package (`linux-image-*`, `linux-headers-*`, `proxmox-kernel-*`) is among the packages `dist-upgrade` would install. `blocked`: `null`, `proxmox`, `broken` (half configured packages) or `would_remove` (the simulation removes a package). `phase`: `idle`, `installing`, `restarting`, `returning`, `done`, `partial` or `failed`. Times are Unix seconds. `code` is `null`, `not_checked`, `docker_away`, `interrupted`, `internal`, `no_restart` or why it failed. The simulation is repeated at most once a minute and not while a restart runs.

`POST /v1/host/restart {job, kernel}` (nothing else in the body):

1. `403 not_permitted` without `reboot`, or without `updates` when `kernel` is true; `409 busy` while a restart runs or the agent downloads or replaces itself; `409 apt_locked` while a package program runs (`apt`, `apt-get`, `dpkg`, `aptitude`, `unattended-upgrade`, read from the process names in `/proc`; a simulation and the waiting `unattended-upgrade-shutdown` do not count).
2. The running containers are read **before** anything changes (not `--rm` ones). No Docker socket: no Docker, nothing to note (a socket named with `--docker-socket` or the variable that is not there counts as unreadable). Socket there but access denied: the restart goes and ends `done` with code `not_checked`. Any other failure (time-out, error, cut answer; the list may be 16 MB) is tried for 60 s, then `409 docker_unavailable`. More than 1000: `409 too_many`. What the last note (younger than 24 h) still has in `missing` (not `gone`) and does not run now is noted again, so `done` is never said while one of them is down.
3. Refused with `409 proxmox`, `would_remove` or `dpkg_broken`. This simulation is the last step before the helper is called.
4. The note `restart.json` (state folder, mode 0600) takes the boot id and the list. If it cannot be written, nothing changes.
5. With `kernel: true` and waiting packages: `apt-get dist-upgrade`. Afterwards the list is read again (for up to 3 minutes, Docker may have restarted) and what runs in addition is added; nothing is taken out.
6. When the upgrade fails, the list cannot be read afterwards (`docker_unavailable`, `too_many`), or anything else fails after the upgrade began: **no restart**, the way back runs at once, phase `failed` with that code and `fixed` and `missing` filled. The job answers when it is done.
7. The restart is ordered. A refusal of the helper ends in phase `failed`. When the boot id is still the same 10 minutes later, the way back runs for all noted (the shutdown may have stopped some) and ends `failed` with `no_restart`.

An agent that ends (or a machine that goes down) during the upgrade takes the way back up at its next start, on the same or another boot id; it ends `failed` with `interrupted`. A note older than 24 hours is dropped, and so is a holder (below) that could not be started for that long; a broken or foreign note is ignored.

**The way back** starts when the host agent starts, the note says `restarting` and the boot id is another one (`returning`, in its own thread). An interrupted way back (the note says `returning`, same or other boot id) is taken up again, at most 3 attempts in all, then `partial` with `interrupted` and everything that does not run in `missing`. While the phase is `installing`, `restarting` or `returning` the agent's self-update is refused (`409 busy`, the server asks again later), and the way back holds the action lock the whole time: every other writing action answers `409 busy`.

Before anything is started or stopped it waits for a running package program to end (looked at every 5 s, two quiet looks in a row, at most an hour, after a restart of the machine at most 5 minutes; then it goes on). A package program inside a container does not count: it may be waiting for the very container the way back has to start. While the way back that runs by itself only **waits** longer than 5 minutes, it gives the action lock free and takes it again before it acts; a second restart and the self-update stay refused. In a job (repair, after a failed upgrade) no wait is longer than 5 minutes, then `docker_away`. The self-update looks again right before it replaces the file.

It waits for Docker (5 minutes, else `partial` with `docker_away`), gives the restart policies time (until all noted run or nothing changes for 30 s, at most 3 minutes), then starts every noted container that does not run, **oldest first**, with up to 3 passes over those that failed as long as a pass brings one more up; a container with `network_mode: container:X` waits for X. A paused one stays. Starting and stopping needs the word `docker`, read again before each way back: without it nothing is started or stopped, and what does not run is `missing` with `not_permitted`.

When a start fails because the container's **fixed** address is taken, the holder is moved only if it has no fixed address of its own there, is not paused or `--rm`, and no other container lives in its network (`network_mode: container:<holder>`, else `missing` with `address_shared`): it is stopped with its own stop time or 60 s, whichever is longer, the wanted one started, the holder started again. The holder is written to the note before it is stopped, so even a crash of the agent does not leave it stopped; while one is stopped and Docker is away, Docker is waited for (every 5 s, for an hour).

After 10 s every noted one is looked at again; one that ended without a restart loop (its database was not ready) is started once more and looked at after another 10 s. `fixed` codes: `started`, `address`; `missing` codes: `gone`, `start_failed`, `stops` (stopped again or restarting in a loop), `address_shared`, `not_permitted`. `done` without a code means every noted container was seen running (or paused). Nothing is created, removed, recreated or reconfigured, and no container that did not run before is touched, except a holder of an address.

`POST /v1/host/restart/repair {job}` (right `docker`; phase `partial`, or `failed` with something in `missing` or a holder still stopped, else `409 not_partial`) does the way back again for what is `missing` and for the holders only, so that what a person stopped afterwards stays stopped (after `docker_away` nothing had been looked at, so all noted are). After a `failed` end it stays `failed` with the same code, `missing` empty when all are back (nothing was installed or restarted). It skips the two waiting times and answers with the new state (the fields of `GET`, without the restart's `job`).

#### Logs from a list

The section **Logs** of the host page offers the services of the agent's own list (`GET /api/hosts/{id}/units`, the list `GET /v1/host/units` above) and a number of lines from 10 to 200; the button opens the usual two-step confirmation, nothing is read before it. There is **no free input** of a name: the list is the only source, and the server checks the target against the same list (`unknown_target` otherwise). Logs of **containers** and of the **failed services** keep their button at the entry.

Limit, without loosening the keys: the list needs the local word `services` on the host **and** the level "alles" on the server (`GET /units` is a service query). With only `logs` (level "Updates und Logs", or no word `services`) there is no list, and the dialog says so; the logs of failed services and containers stay available from their lists. Reading logs does not give services control.

**Output with line breaks.** The output of a program (for example `apt`) keeps its line breaks end to end (the agent sends them, the server keeps them: control characters are dropped, a tab becomes a space, at most one blank line in a row, at most 4000 characters) and the dialog shows it as text with `white-space: pre-wrap`, never as HTML.

Paths are fixed: `POST /v1/host/updates/refresh|install`, `/reboot`, `/poweroff`, `/restart`, `/restart/repair`, `/service/start|stop|restart`, `/docker/start|stop|restart|pull`, `/logs/unit|container`. Body: `{"job": "<32 hex>", ...target}`. Answers: `200 {ok, job, action, ...}`, `400 invalid_request`,
`403 not_permitted`, `404 unknown_target`, `409 busy|duplicate_job|protected_unit|no_registry_image`, `500 <short code>` (`apt_locked`, `apt_failed`, `systemctl_failed`, `docker_failed`, ...), `501 not_implemented`, `503 helper_unavailable|docker_unavailable`.

### The confirmation (two steps, on the server)

1. `POST .../actions/prepare {action, target}` checks everything (below) and answers with a confirmation: a random token of 256 bits (the server keeps **only its SHA-256, in memory**, for **60 seconds**) and the exact content: host, action, target (with the container's name),
   warnings, and the **level** of the action (below): `confirmLevel` (`routine`, `dangerous`, `critical`), `confirmMode` (what `run` will ask for: `click` nothing, `check` the tick, `type` the machine name), `confirmWarn` and `confirmCritical` (keys of the warning texts; the page translates them) and, only in mode `type`, `typeToConfirm` (the machine name the agent reports). Nothing has happened yet.
2. `POST .../actions/run {token, action, target, acknowledged?, typed?, full?}` runs it (`full: true` is the tick "full-upgrade", only meaningful for all updates). The confirmation is **single use** (it is removed on first sight, also when something does not match), bound to **your session, this host, this action and this target**, and expires. **The server enforces the level:** without the tick (`acknowledged: true`) or the name (`typed`) that `prepare` asked for it answers `400 confirm_required` (a wrong name: `400 typed_mismatch`) and runs nothing; the confirmation then stays valid until it expires. The page is not trusted to carry the check alone.
   Before running, **every check is repeated**: between the steps the pause switch, the level or the connection may have changed. The mode that counts is the one at `prepare` time (60 seconds at most).

**Three levels per action (fixed in the code, `ConfirmPolicy`).** Only the mode is a setting.

| Level | Which actions | What you do |
|---|---|---|
| **Routine** | refresh package lists, install updates (one package or all), repair, start/stop/restart a service, Docker start/stop/restart/pull, read logs; in Files: upload, rename, new folder, copy, move, delete **one** file or an empty folder (an overwrite on a normal SSH place is shown in the sheet, nothing more), reading a root file | the small sheet (title, host, action, target) and **Ausführen**. No typing, no tick |
| **Dangerous** | restart and power off a host; in Files: delete several items, delete a folder with content, any delete as root, overwrite on a root place | a **yellow warning in plain words** (what happens, on which host, what cannot be undone) and, until you tick **"Ich habe die Warnung gelesen"**, **Ausführen** stays off |
| **Very dangerous** | power off a host on which JulOS itself runs (seen from the host's Docker list and services, when the agent reported them), stop or restart a JulOS container or service; in Files: delete, rename or move a path right under `/` or a home folder (`/home/name`) on a root place | like "dangerous", plus a **second line in red** |

**Setting "Bestätigung bei gefährlichen Aktionen"** (Settings, Security; stored in the instance settings, valid without a restart; changing it needs the second factor like the other security settings and appears in the security history as `confirm_mode.set`): **Häkchen** (default), **Rechnernamen tippen** (as before, for the careful: the machine name must be typed for dangerous and very dangerous actions) or **Nur Klick** (the warning is shown, one tap on Ausführen; the page warns that an accidental tap is then enough). **Very dangerous never drops below the tick**: with "Nur Klick" it asks for the tick. Routine is routine in every mode. Decision (2026-11-20): "all updates" is routine now (it used to need the typed name); the host name is typed only in mode `type`.

The page shows a small sheet with host, action and target (and, by level, the warning with the tick or the typing field); after "Ausführen" it shows progress and result. Closing the dialog does not cancel a running action.

**Updates and Proxmox in the confirmation.** `prepare` for all updates adds `options`: `proxmox` (the machine is a Proxmox VE, Backup Server or Mail Gateway: package `pve-manager` installed, or `/etc/pve`, `/etc/proxmox-backup`, `/etc/pmg` present), `fullChoice`, `full`, `keptBack` and `removals`. **On Proxmox** all updates always run `apt-get dist-upgrade` (Proxmox needs it; `apt-get upgrade` leaves it half configured), the sheet says "Proxmox wird vollständig aktualisiert. Laufende VMs laufen weiter. Bei neuem Kernel ist danach ein Neustart nötig (dann laufen die VMs für kurze Zeit nicht)." and installing a single package is refused (`409 proxmox_whole`, the page shows no per-package button). **Elsewhere** the default stays `apt-get upgrade`; when it would hold packages back (`keptBack`, read from a second simulation `apt-get -s upgrade`, for example `linux-image-amd64`) the sheet shows them and offers the explicit tick "Auch Pakete mit neuen Abhängigkeiten installieren (full-upgrade)", **off by default**, and shows how many packages a full upgrade would remove. The history records such a run as target `all (full)`.

### Who must agree (the keys)

Server: the **pause switch** (`JULOS_HOST_ACTIONS=off` in the environment, or "Alle Aktionen pausieren" on the page; the environment wins), the **level** per host (`agents.control`, default `read` = no action; `updates` = updates and logs; `full` = everything), your **session**,
the **rate limit** (30 requests per minute and user, at most 20 open confirmations), an **agent of version 0.6.0 or later that is connected and announced the capability**, and the agent's **`allow`** from its hello. Agent: the **local word** in `/etc/julos-agent/permissions`
(`updates`, `reboot`, `services`, `docker`, `logs`, `disks`, and since 0.8.0 `files-root`), checked again for every request (`403 not_permitted`). The root helper checks the file **a third time**. Missing any one: refused, and the refusal is written to the history.

### One action at a time

Per host only one writing action runs (`409 busy`), on the server **and** in the agent. A job id (`job`) is used once: the same request twice does nothing (`409 duplicate_job`). After a reboot or power off the agent stays "busy" for two minutes.

### Progress and the way back

Long actions send `{"t":"progress","id":N,"text":"...","done":k,"total":n}` messages over the link (rate limited to about two per second; for updates `done` counts "Setting up" lines against the number of packages). The app polls `GET .../actions/{job}` every 1.5 s (see [Background tasks](#background-tasks)); while a job runs the answer also carries `tail`, the last output lines the agent sent (the progress messages bundle the lines since the last one, at most 20 of 200 characters).
A lost link **does not abort the action**: the agent keeps working and stores the result (last 20 jobs in `~/.local/state/julos/jobs.json`, mode 0600, never the content of logs). The server marks the job `lost`, and as soon as the agent is back (or when the page asks) fetches `GET /v1/host/jobs`
and completes the job and the history entry. A job that was still running when the agent process died is reported as `interrupted`, never as success. Reboot and power off report **"accepted"** to the server first and run after a delay of five seconds, so the answer still arrives.
After updates the result says `rebootRequired` when `reboot-required` is set **or a newer kernel than the running one is installed** (the flag file does not exist on Proxmox), and the page shows a hint.

#### Error summary and log of an update

The root helper keeps the **whole output** of an apt or dpkg run, bounded (last 2000 lines, 240 characters per line, 200 kB in all; the indentation stays, because apt lists packages indented) and the agent sends it with the result (`log`) together with a **summary** it reads from it (`summary`): the `E:` lines, the packages named by `Errors were encountered while processing:` / `dpkg: error processing package ...` / the `dpkg --audit` list, the packages `apt` keeps back, whether dpkg wanted to ask about a configuration file, whether the package manager was locked, and how many packages said `Setting up`. The page shows the summary on top in plain words and the full log folded under it (as text, never HTML). The agent's job file keeps only the **last 200 lines** of the log and all of the summary (the log is not secret, but it is not the agent's to keep in bulk); a result fetched after a lost link therefore has the end of the log, not all of it. The server cuts everything once more (2000 lines, 240 characters, only valid Debian package names in the lists).
The result also says `needsRepair` when packages stayed half configured, and the page then offers **Pakete reparieren** (`updates.repair`, its own confirmation).

Return codes of the update actions: `apt_failed` (apt stopped for another reason), **`dpkg_failed`** (dpkg could not finish setting up packages, for example `Errors were encountered while processing: ...`), `apt_locked` (another apt or dpkg runs), **`dpkg_broken`** (refused before anything ran: `dpkg --audit` lists half configured packages; repair first), `timeout`, `not_installed`, `helper_unavailable`. Nothing asks a question: no terminal input (`stdin` is closed), `DEBIAN_FRONTEND=noninteractive`, `--force-confold --force-confdef`, `UCF_FORCE_CONFFOLD`, `needrestart` only reports and never restarts a service by itself. Time limits: lists 10 minutes, install 60 minutes, repair 30 minutes per step, a held lock waits 60 seconds. There is **no cancel**: stopping `apt` or `dpkg` in the middle is what leaves a machine half updated, so closing the window only closes the window and the action runs to the end, also when the agent or the page goes away.

#### Background tasks

An action does not block the app. The confirmation stays a small sheet; after "Ausführen" it closes and the action runs as a **background task**: on the desktop a discreet entry in the menu bar (text such as "Updates installieren auf pve: 12 von 63" and a progress bar; with several tasks "2 Aufgaben laufen" and a list), on the phone a bar under the header; a click opens the **panel** (a movable window on the desktop, a page with a back arrow on the phone) with the live output, the error summary and the folded log. Several tasks (on different hosts) are visible at once; per host still only one writing action runs (`409 busy`). When a task ends, a notice with the result and a "Ansehen" button appears. Read-only actions (logs) still show their result in the sheet, which is the point of them.
After a reload of the page the app finds running and recently finished tasks again: `GET /api/host-jobs` lists the signed-in user's writing jobs that run or ended within the last hour (newest first, with host id and name, state, progress, live `tail`; a finished one carries its result). The server keeps these in memory (a restart of the server forgets them; the agent still has its last 20 results and the history has the entries). Removed tasks (a button in the list) stay away after a reload, per browser.

### The history (audit)

Table `host_audit` (migration 018): time, user, host (id and name of that time), action, target (the container as `name (id)`), `event` and a short `detail` code. Events: `prepared` (a confirmation was requested), `denied` (with the reason: `control_off`, `paused`,
`agent_not_permitted`, `confirmation_invalid|expired|mismatch`, `typed_mismatch`, `unknown_target`, ...), `started` (with `detail` = `level:mode`, for example `dangerous:check`, never a content), `ok`, `failed` (error code), `accepted`, `lost`, and `control.set` when you change the level. `confirm_required` and `typed_mismatch` are `denied` reasons. **No secret and no content**: no token, no log lines, no command output.
The entry `started` is written **before** the action is sent; if it cannot be written, the action is not run (`audit_failed`). The last 500 entries per host are kept; the history survives deleting the host. It is shown in the dialog Host-Details under "Verlauf" (`GET .../audit`).

### The root helper

`tools/julos-agent-helper.py` is a small program (standard library only, about 200 lines) that runs **as root, one request per connection**, started by systemd's socket activation (`julos-agent-helper.socket`, `/run/julos-agent-helper.sock`, mode 0660, group = the service account; for a desktop agent the socket belongs to the user with mode 0600; `Accept=yes`).
It exists because the agent is deliberately an unprivileged user with `NoNewPrivileges` and a read-only file system: it cannot run `apt-get` itself, and `sudo` would not work under that sandbox (and would be a much bigger door). The helper:

- reads **one JSON line**, accepts only a fixed set of verbs (`apt.refresh`, `apt.upgrade` (with `full` for `dist-upgrade`), `apt.repair`, `power`, `service`, `journal`, the read-only `smart.health` with the word `disks` and, with the word `files-root`, the nine file verbs below), checks the matching word in `/etc/julos-agent/permissions` (root-owned, not writable by others), validates every value (package pattern **without a trailing `-`**,
  which would mean "remove" to apt; unit pattern; never `julos-agent*`) and runs **exactly one fixed program as an argument list**: no shell, no `sudo`, no environment from the caller (`DEBIAN_FRONTEND=noninteractive`, `needrestart` only reports); before every upgrade it runs `dpkg --audit` and refuses with `dpkg_broken` when the package database is not in order; `smart.health` takes no argument from the agent at all: it finds the disks with `lsblk -dn -o NAME,TYPE` (type `disk` only, names checked against a pattern) and runs `smartctl -H -A -j /dev/<name>` for each, 25 seconds at most per disk;
- streams the program's output lines back as progress and ends with a short result code; when the agent hangs up, the action **runs to the end** (a half-finished `apt` is worse than an unread result);
- is **not replaced by the agent's self-update**: it is installed and updated only by re-running `install-agent.sh` as root. The installer installs it only when you allow `updates`, `reboot`, `services`, `logs`, `disks` or `files-root`. Without systemd it is not installed and those actions answer `helper_unavailable`.

Honest limit: the permission file is the access control for the helper, and anyone who can write to the agent's user (or to the helper's socket group) can ask for **exactly the actions the file allows, with values the helper validates**, without your confirmation in the app. That is why the user stays
unprivileged, the words are never a default, and `reboot`/`services` should be allowed only on machines where this is acceptable.

### Files as root (`files-root`, agent 0.8.0)

The Files app can show and change files of the machine **as root** ([FILES.md](FILES.md#root-access-files-as-root)). For the agent that is one more word and one more family of requests: `POST /v1/host/files/<verb>` with a JSON body, verbs `list`, `stat`, `read`, `create`, `write`, `rename`, `delete`, `rmdir`, `mkdir`. Each request checks the word `files-root` in the permission file (`403 not_permitted` without it, nothing is forwarded), takes only the known fields of the body, forwards them as one line to the root helper (verb `files.<verb>`, which checks the word **again**) and returns its answer; helper codes become HTTP statuses (`not_found` 404, `denied` and `protected_path` 403, `exists` and `bad_offset` 409, `invalid_*` 400, no helper 503 `helper_unavailable`). The agent itself never opens a file as root and never sees more than the one block it passes through.

The file verbs of the helper: `list` (up to 2000 entries, links with the kind of their target), `stat`, `read` (`offset` and `length`, at most 48 KiB, only regular files), `create` (exclusively a new `.julos-<12 hex>.part` file, mode 0600), `write` (`offset`, Base64 data of at most 48 KiB, **only** into such a file and only exactly at its end), `rename` (the one way to replace a file: the finished temporary file or any file; a replaced file keeps owner and mode, never a link or folder replaced), `delete` (a file or a link, never a folder), `rmdir`, `mkdir`. The data travels as Base64 in the JSON lines (the request line is limited to 128 KiB). Paths must be absolute without `..`; the parent folder is resolved once and used as a descriptor, the last name is never followed; `/` and the agent's own files (`/etc/julos-agent`, `/usr/local/libexec/julos-agent`, `/opt/julos-agent`, `/var/lib/julos-agent`), also reached through a link, are never changed.

This is a very large right. The word is never a default; it works only with the level "Alles" for the host in the app, and every action is confirmed there. With this word the installer starts the helper **without** `ProtectHome` and a private `/tmp` (otherwise the Files app would see an empty `/home`). Anyone who can write to the agent's user or the helper socket can use the helper's file verbs **without a confirmation in the app** (as with the other verbs, but now on any file): that is the price of the word, and the reason it should be allowed only on machines where a compromise of the agent's account is already as bad.

### Wake-on-LAN (`wol`, agent 0.14.2)

A container on a Docker bridge cannot broadcast into the LAN, but the system service (role `host`) can. `POST /v1/host/wol` with the body `{}` (the first target) or `{"target":"nas"}` sends one magic packet (6 x `0xFF`, then the MAC 16 times, UDP port 9, `SO_BROADCAST`) and answers `200 {"sent":true,"target":"nas","mac":"aa:bb:cc:dd:ee:ff"}`. **The caller of a wake never chooses a MAC or an address**, only a name. The targets come from two places, the file first:

1. Lines of the root-owned `/etc/julos-agent/permissions`, one MAC each and an optional IPv4 broadcast address (default `255.255.255.255`), names `a-z 0-9 _ -`:

```
wol nas aa:bb:cc:dd:ee:ff 192.0.2.255
wol desk 11:22:33:44:55:66
```

2. Since 0.14.2, own targets that an app with the hub right `agent` sets through the agent door (below); they live in `wol-targets.json` in the agent's state folder (mode 0600, written atomically, read at every request; a broken file counts as empty, one warning in the log).

File targets and own targets together are at most 4. On the same name the file wins. A line of the file that does not fit the form is ignored (with a warning in the agent log). Without the word `wol` and without an own target: `403 {"error":"not_permitted","need":"wol"}`; unknown name: `403 {"error":"unknown_target"}`; any other body field: `400 invalid_request`; a second packet to the same target within 5 s: `429 rate_limited`. The agent lists `wol` in its capabilities while the file allows it or an own target exists. It is not a stage 3 action: no confirmation and no root helper, because it changes nothing on the machine itself.

Setting the own targets (role `host` only, like the wake; no word is needed):

| Request | Answer |
|---|---|
| `PUT /v1/host/wol/targets/<name>` with `{"mac":"AA-BB-CC-DD-EE-01","broadcast":"192.0.2.255"}` (`broadcast` optional, default `255.255.255.255`) | `200 {"saved":true,"target":"<name>","mac":"aa:bb:cc:dd:ee:01"}`; the MAC may use `:` or `-` in any case and is stored in lower case with `:`; setting an existing own name replaces it |
| `DELETE /v1/host/wol/targets/<name>` | `200 {"removed":true}` or `{"removed":false}` |
| `GET /v1/host/wol/targets` | `200 {"targets":[{"name","mac","broadcast","source":"file"\|"app"}]}` |

Refused: a bad name, MAC or broadcast, a broadcast that is not `255.255.255.255` and not a private address, or any other body field: `400 invalid_request`; a name that stands in the root-owned file (also on `DELETE`; the file is never overwritten): `409 {"error":"fixed_target"}`; a fifth target: `409 {"error":"too_many_targets"}`.

Over the server link the agent takes `PUT` and `DELETE` only for `/v1/host/wol/targets/<name>`; every other request stays `GET` or `POST`. An agent older than 0.14.2 answers `PUT`/`DELETE` with `400 {"error":"ungueltig"}` (and `GET /v1/host/wol/targets` with `404`): a caller reads that as "agent too old".

### Limits

- Installing updates, refreshing lists and repairing: **apt only**. `dpkg` never gets a terminal (it keeps the existing configuration files, `--force-confold`); a held package or a broken state shows up as `apt_failed`, `dpkg_failed` or `dpkg_broken` with the summary and the log (see above).
- `apt-get upgrade` does what `upgrade` does: packages that need new dependencies or removals stay "kept back"; they are shown, and "full-upgrade" in the confirmation (always on Proxmox) installs them with `dist-upgrade`, which may also remove packages (the sheet says how many).
- The repair verb cannot fix everything: it runs `dpkg --configure -a` and `apt-get -f install`, then checks `dpkg --audit` again; if packages are still broken the result says `dpkg_broken` and the log says why. What needs a decision (a package that cannot be configured) stays manual work on the host.
- Stopping a service that your SSH or network depends on is possible (and only a confirmation away); the agent's own units are protected.
- The JulOS server's own containers (Compose project `julos` or an image with `julos` in its name) and services (`julos*`, not the agent's, which are protected) are **very dangerous** to stop or restart: the confirmation shows the red line and the tick; they are not blocked. That JulOS runs on a host is recognised only from what the agent reported (cached list of containers and services); if it is not recognisable the power off counts as "dangerous", not "very dangerous".
- The server keeps confirmations and job states **in memory**: a restart of the server forgets open confirmations (harmless) and job states (the history entry `started` then has no result entry; the agent still has it).
- Real systemd, real `apt` and real Docker are not exercised by the automated tests (they use a recorder and fakes); see the CHANGELOG for what was verified by hand.

## Proxmox

A Proxmox VE (or Backup Server, Mail Gateway) host is a **Debian machine**: the host agent installs and runs there like anywhere else and shows load, memory, disks, **ZFS state** (`zpool status -x`),
RAID, the Debian updates of the node, failed units and the reboot need (the flag file **or a newer `proxmox-kernel` than the running one**). The agent detects Proxmox (`pveversion`, `/etc/pve`) and the card names it ("Proxmox VE 9.x"). Use SSH once to install, as above.

**Updating Proxmox:** a Proxmox node must be updated as a whole with `apt-get dist-upgrade`; `apt-get upgrade` installs the new packages but leaves some half configured (typically `pve-manager` and `proxmox-mail-forward`: `Errors were encountered while processing`). So on Proxmox "Alle Updates installieren" runs `dist-upgrade` and single packages are not offered. Running VMs and containers keep running during the update; a new kernel only takes effect after a reboot, and the VMs are down for a short time then (the page says "Neuer Kernel installiert" and offers the reboot with its own confirmation, **JulOS never reboots by itself**). A host that an earlier `upgrade` left half configured shows "N Pakete sind halb eingerichtet" in the section Updates with the button **Reparieren**.

What the agent cannot give you is the Proxmox view: guests, cluster state, storage pools by name, backup jobs, tasks. That comes **in addition, later**, from the Proxmox API with a read-only token (milestone M2 in
INTEGRATIONS.md (git history) 2.2) and links guests to hosts (M6a). The two do not replace each other: the agent tells you the *node* is fine, the API tells you what runs on it.

## Home Assistant OS

Home Assistant OS is an appliance: there is **no normal shell and no package manager you may use**, and a Python agent installed by hand would be wiped by an update. So no host agent runs there, and none is planned.
The plan is, in this order of preference:

1. **Home Assistant API** (milestone M3 in INTEGRATIONS.md (git history) 2.3): a long-lived token with the least rights, selected entities only. Many of the host values are available as entities (the *System Monitor* and *Supervisor* integrations expose CPU, memory,
   disk, uptime, available updates, add-on state). This needs no software on the appliance.
2. **A Home Assistant add-on** (later, only if the API is not enough): an add-on is the supported way to run your own code there. It would be a small container running this host agent in a restricted mode, with the add-on's own read-only access. Not started; it needs its own plan
   (repository, signing, updates through the add-on store).
3. A **Home Assistant Container or Supervised** install on a normal Debian machine is just a Linux host: use the host agent.

## What is deliberately missing

- **Actions for dnf, apk, pacman** (installing updates and refreshing lists is apt only: `501 not_implemented`), **recreating containers** after an image pull (the pull only fetches the image; recreate with Compose yourself), **registry logins** for private images, **stopping the agent or its helper through itself** (`protected_unit`), **unit files** that are not loaded (only `systemctl list-units` shows what can be controlled), an **"undo"** for any action.
- **Anything unattended**: no schedule, no automatic update, no action started by the agent. That is stage 5 and needs its own opt-in.
- **Windows** agent (planned, see [AGENT_API.md](AGENT_API.md)), macOS, BSD. The host mode needs Linux.
- **Refreshing package lists silently**: `apt-get update` needs root; it is the explicit, confirmed action "Paketlisten aktualisieren" of stage 3 and never runs by itself.
- **Two agents on one host.** One host has one agent, and since 0.7.0 that one agent can do both (desktop abilities and host abilities); there is no reason for two. A machine with a desktop and a host agent installed is refused by the installer.
- **Btrfs and LVM health**, per-container restart counters, Docker stats (CPU/memory per container), log search or streaming (logs are bounded, on request).
- **A history.** Values are a snapshot; there are no graphs and no alerts yet (see "Later").
- **dnf/apk/pacman details**: no security flag, no list age, and `dnf` only from its cache.

## Roadmap

The user's decisions for the host agent (answers collected before the build) are binding for the following stages.

### Stage 1 and 2 (this version): read and show, install over SSH

Done in this version: the host mode, the four read capabilities, disk health, the endpoints with cache, the host cards and the host page with its sections, the SSH install, the permission file and the `control` level (unused).

### Stage 3: actions (write), every one confirmed, never silent: built, see [Actions](#actions-stage-3)

The binding rules of the user's decisions (kept here because later stages must keep them): always confirmed in two steps on the server and never by a schedule or the agent; two keys (server level and local permission per machine and kind of action);
an audit entry for every request, refusal and result; narrow fixed requests with checked values; progress and a way back after a lost link; the fixed message form `{"t":"req","id":N,"method":"POST","path":"/v1/host/<action>","body":{...}}` answered `403 not_permitted`, `501 not_implemented`
or the result, with `allow` in the `hello`. What was built, how, and its limits are in the [Actions](#actions-stage-3) section.

### Stage 4: Docker and Proxmox depth

Docker through the planned socket proxy and the Docker integration (M1, M5a in INTEGRATIONS.md (git history)): per-container stats, restart counters, logs, label gate; Proxmox through its API (M2, M5b): guests, storage, backups, start/stop with the typed-name confirmation. The host agent stays the "node health" source.
Effort: as listed there (M to L).

### Stage 5: convenience (each its own plan)

| Item | Notes | Effort |
| --- | --- | --- |
| Notifications to the phone for full disks, failed services, new security updates | needs push (Web Push, VAPID) and a small rule table; the data is already there | M |
| Schedule for automatic updates in a maintenance window, with a report | stage 3 first; unattended by definition, so it needs its own opt-in, a window, a "what changed" report and an off switch per host | M to L |
| Install programs on the host by button (Claude, Codex, ...) | links the host dialog to `tools/julos-setup-ai-cli.sh` (AI-CLI-SETUP.md (git history)); runs it in the SSH terminal like the agent install, the user types the sudo password | S |
| Saved terminal shortcuts per host | commands stored per host and pasted onto the command line, never sent automatically | S |

## Tests

- `tests/agent/test_host.py`: parsers with fixtures (apt with security, new and kept-back packages, empty list, Ubuntu origins; dnf, apk, pacman; mdstat, zpool, smartctl; failed units; Docker over a real Unix socket), `sysinfo` from fake `/proc` files, permissions (owner and mode rules), the request table, the mode decision, a real `Link` against a small WebSocket server.
- `tests/agent/test_installer.py`: `install-agent.sh` in dry-run (no root, no network): the host branch as before, the desktop branch (detection by faked desktop, forced kinds, existing installation decides, socket owned by the user, no service account or sudo for a desktop, docker note), and the thin old installers (forwarding, fetching the installer with a checksum from a local server); argument checks and `shellcheck`.
- `tests/agent/test_unified.py`: the desktop agent answers `/v1/host/*` through the real link with the same checks (route table, `hello` with `caps` and `allow`, refusal without the word and nothing run, the allowed action sends exactly its request), the local socket does not know the host paths, and the self-update never touches the permission file.
- `tests/agent/test_files_root.py`: the file verbs of the helper on a throw-away directory (blocks, temporary file and rename, replace keeping owner and mode, links, protected paths also through links, wrong offsets, hostile values, the word checked again) and the agent's `/v1/host/files/*` routing with its word check and status mapping.
- `tests/agent/test_actions.py`: every action against a **request recorder** (it proves that exactly the expected requests reach the helper and the Docker socket, and that any real program aborts the test), one refusal test per missing right, injection tests (package names like `x; rm -rf /`, trailing `-`, `=`, newlines; unit names; container ids; job ids), busy and duplicate jobs, progress, results that survive a restart,
  the helper's verbs with an injectable runner, and the agent talking to the real helper code over a real Unix socket.
- `tests/JulOS.Backend.Tests/HostActionTests.cs` and `ConfirmPolicyTests.cs`: the two-step confirmation (expired, reused, wrong session, wrong host, changed action or target, the level per action, the tick or typed name per mode and `400 confirm_required`, the fall back of "very dangerous" with "click only"), the keys (level, local permission, version, offline, pause switch from the setting and from the environment), rate limit, history entries and ownership, target checks, one action per host, progress, failure codes,
  lost connection and fetching the result, failing closed when the history cannot be written.
- `tests/frontend/hostactions.test.mjs`: when buttons appear, the confirmation text, the levels (tick, name, click only), progress and result, error texts, the history, HTML escaping, and that the browser knows no other way than prepare then run.
- `tests/agent/test_updates.py`: the error summary with the real Proxmox failure (`Errors were encountered while processing: proxmox-mail-forward pve-manager`, `E: Sub-process /usr/bin/dpkg returned an error code (1)`), kept back, `dpkg --audit` text, lock and conffile question, hostile text; the helper with an injectable runner (argument vectors of upgrade, dist-upgrade and repair, the audit refusal, failure codes, bounded log, `smart.health` with names from `lsblk` only); the agent side (Proxmox dist-upgrade, single packages refused, `full` only on request, repair, bounded stored log, progress lines); ZFS parser fixtures for every case; kernel comparison; SMART through the helper. No real apt, dpkg, smartctl, lsblk or zpool is ever started.
- `tests/JulOS.Backend.Tests/HostUpdateTests.cs`: repair as its own confirmed action, Proxmox options and `proxmox_whole`, `full` only with the tick, summary and log in results, bounded and hostile output, live lines and the job list after a reload, ZFS and SMART fields, the word `disks`.
- `tests/frontend/hosttasks.test.mjs`, `hostupdates.test.mjs`: the task store (polling, several hosts, reload, dismiss, vanished job), bar and panel texts, confirmation with Proxmox and full-upgrade, summary, repair offer, ZFS and SMART display.
- `tests/JulOS.Backend.Tests/HostInfoTests.cs`: endpoints with a fake agent: all four reads, cache and refresh limits, simultaneous requests, offline and stale, no agent, unsupported, error codes, hostile data, session and ownership, migration 017 and the control check.
- `tests/frontend/hostinfo.test.mjs`, `hosts.test.mjs`: formatters, card lines, HTML escaping, the store, the install command, the choice of the terminal connection.
- `tests/JulOS.Backend.Tests/UnifiedAgentTests.cs`: a desktop agent with `caps` host shows values and allows actions with the same keys; an old desktop agent (0.5.x/0.6.0) stays valid, gets no host request and shows `hostSupport: update`; the support rule; the installer is served with a checksum.
- By hand: the installer in a throw-away `debian:trixie` container without desktop against a test instance; the agent connects, status and updates show up (see the CHANGELOG entry for what was verified).
