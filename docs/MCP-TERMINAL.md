# Shared terminal for AI agents (MCP): plan

Status: **planned, not built** (owner's wish 2026-11-28). Part of [MCP.md](MCP.md); its own page so the branches of the MCP phases do not collide.

## Why

An agent such as Claude Code that works on a host through JulOS today drives the terminal tile in a browser and reads the output from **screenshots**: slow, lossy (long
output scrolls away, text has to be read from pixels) and expensive. The owner wants agents to use console programs (shell, `htop`, `docker`, logs, `journalctl` ...) **as text**.

## Order (owner, 2026-11-28: "alles nacheinander")

1. **Shared terminal** (this page).
2. **MCP phase 2**, proposals and logs: already built on the branch `claude/mcp-stufe-2-d721bf` (2026-11-26, service worker pd-v86, migration 030); merge after the shell rebuild
   is released, then release.
3. **MCP phase 3**, commands through the host agent (see [MCP.md](MCP.md)), with its own security review first.

## What the owner does

- On a **terminal tile** (desktop and phone): menu *Mit KI-Agent teilen*, pick a client from Settings, *Zugang für KI-Agenten*; confirm with the second factor.
- While shared the tile shows a **clear marker** in its title bar (the client's name, "liest mit und tippt") and a button *Teilen beenden*.
- Sharing ends with that button, when the tile or the session closes, at sign-out, when the client is blocked or deleted, and after a time the owner picks (1 h default, at most 8 h).

**Rights inside a shared terminal (owner's choice: "alles"):** the agent reads and types **without asking for each input**, for as long as the sharing runs. The owner watches live
and can end it at once. Security comes from the explicit sharing per tile, the marker, the time limit and the history, not from a prompt per keystroke.

## Tools (MCP, only for the client the tile is shared with)

| Tool | Answer |
|---|---|
| `terminals_list` | the terminals shared with this client: id, connection name, host, since, ends at |
| `terminal_read {terminal, mode, lines}` | `screen`: the visible screen as text (rows × columns, for full-screen programs like `htop`, `vim`, `less`); `new`: lines written since the agent's last read (line programs, logs); `scrollback`: the last `lines` (at most 2000). Plain text, colours and escape codes removed, cursor position given |
| `terminal_send {terminal, text, keys}` | types `text` and/or named keys (`Enter`, `Tab`, `Esc`, `Ctrl+C`, `Ctrl+D`, arrows, `PageUp` ...) as the person would |
| `terminal_wait {terminal, until, quiet_ms, timeout_ms}` | waits until the output contains `until` (plain text, not a pattern) or has been quiet for `quiet_ms`, at most 60 s; answers like `terminal_read new`. Saves polling |

No tool opens a new terminal, connects to another host, changes a setting or extends the time; only the owner shares.

## How it works (for the builder)

- The terminal bytes already pass the server (SSH relay, `SshRelay`). For a shared terminal the server keeps a **screen model**: a small VT parser (cursor movement, erase,
  scroll region, alternate screen; enough for `htop`, `less`, `vim`, `top`) plus a ring buffer of finished lines. It runs only while the terminal is shared and is fed from the same
  stream the tile gets, so the tile does not need to be open in a browser.
- Input of the agent goes the same way as typed input of the tile (one writer per session; the owner's keystrokes and the agent's are interleaved, never mixed within one key).
- Size: the agent sees the tile's size; it cannot resize.

## Security

- **Off unless shared.** Without a shared tile the tools answer "no terminals"; the client's level on the host (`read` or more) is required as well; sharing needs the second factor.
- **Passwords are typed by the owner.** `terminal_send` is refused while the screen shows a password prompt (last line ends in `password:`, `passphrase`, `Passwort:` ..., or the
  terminal echo is off) with `password_prompt`; the agent is told to ask the owner. The owner types it in the tile.
- **Output is redacted** like every MCP answer (`McpRedact`): key blocks, tokens, passwords in URLs. Input is not stored.
- **History:** sharing start and end (`mcp.terminal.share`, `.end`, with client, connection, who) in the security history; every tool call in `mcp_audit` with tool and result code,
  never text, keys or output.
- **Text from the host is data.** The answers carry it as plain fields; `initialize` tells the client so.
- **Limits:** 120 calls a minute per client, answers capped like phase 1, at most 4 terminals shared at once.
- **Honest limit:** a shared shell can do anything the logged-in user can do on that host. That is the point of sharing; share only the tile you mean, and use a user without
  `sudo` rights where possible.
- **Tests** (security-critical, automated): no sharing means no access; a terminal shared with client A is "not found" for client B; sharing ends at close, sign-out, block,
  delete and timeout; the password-prompt refusal; redaction of the screen; no tool can open or extend; the history never holds text.

## Graphical sessions (later, own item)

VNC and RDP stay pictures. A later tool `screen_capture {session}` could hand the agent the current frame of a **shared** desktop tile directly (PNG, scaled), without a browser,
plus `screen_click` / `screen_type` with the same sharing rules. Not part of this step.

## Done means

Claude Code on the development machine, with a tile on the server shared, runs `docker ps`, reads `htop` and follows `journalctl -f` through `terminal_send`, `terminal_wait`
and `terminal_read`, without a browser and without a screenshot; the owner sees every step live in the tile.
