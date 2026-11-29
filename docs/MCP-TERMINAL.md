# Shared terminal for AI agents (MCP): plan

Status: **released in 0.34.0** (owner's wish 2026-11-28; built on the branch `claude/mcp-terminal`, merged; see [As built](#as-built)). Part of [MCP.md](MCP.md); its own page so the branches of the MCP phases do not collide.

## Why

An agent such as Claude Code that works on a host through JulOS today drives the terminal tile in a browser and reads the output from **screenshots**: slow, lossy (long
output scrolls away, text has to be read from pixels) and expensive. The owner wants agents to use console programs (shell, `htop`, `docker`, logs, `journalctl` ...) **as text**.

## Order (owner, 2026-11-28: "alles nacheinander")

1. **Shared terminal** (this page).
2. **MCP phase 2**, proposals and logs: built on the branch `claude/mcp-stufe-2-d721bf` (2026-11-26, service worker pd-v86, migration 030), **not merged yet**; the shell rebuild is released (0.34.0), so the merge is due ([SCOPE-HUB.md](SCOPE-HUB.md), part B).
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

## As built

Branch `claude/mcp-terminal` (2026-11-28). Server: `TerminalScreen`, `TerminalKeys`, `LiveTerminal` in `src/JulOS.Integrations/Ssh/`, the relay hook in `SshRelay`; `TerminalShares` and
`McpTerminalTools` in `src/JulOS.Frontend/Mcp/`. Browser: `terminal-share.js` (dialog, marker texts), `terminal-session.js` (menu, strip), `desktop.js` (title bar), `desktop-remote.js`
(session menu). Tests: `TerminalScreenTests.cs` (parser, keys, redaction of key blocks), `McpTerminalTests.cs` (security, through the real relay with an SSH session in memory),
`tests/frontend/terminal-share.test.mjs`. No migration: shares live in memory only, like the terminal sessions they belong to.

- **Where terminals live.** A terminal session is one WebSocket of the tile to `SshRelay`; it does not survive a closed tab (only tmux program sessions reattach, and then they are a
  new relay session). The relay lists every open session in `LiveTerminals` by slot (user, connection, the browser's session id). Sharing is bound to that relay session: when it ends
  for any reason (tile closed, shell exited, sign-out found by the relay's 15 s check, taken over by a new tab, a tmux reattach), the share ends with it.
- **Sharing.** Terminal menu *Mit KI-Agent teilen …* (desktop: the session menu in the menu bar; phone: the session menu). The dialog lists the clients that are active, not expired and
  have `read` on the host of the tile's connection, and the time (15 min, 30 min, 1 h default, 2 h, 4 h, 8 h). `POST /api/mcp/terminals {connection, sid, client, minutes}` behind the
  session, **always** with the second factor (`StepUpPolicy.Always`, also when "second factor for actions" is off), rate limited with the other MCP writes. The server checks: MCP on,
  own terminal connection, own active client with `read` on its host, the terminal open now, not shared yet, at most **4 shared per user**. An end date of the client caps the time.
  Quick Connect tiles have no host and cannot be shared.
- **Marker.** The server tells the tile over the terminal's own WebSocket (message 5: `on`, id, client, until / `on: 0` with the reason). Desktop: a red chip in the window's title bar
  ("Claude Code liest mit und tippt · bis 15:30") with *Teilen beenden* and a red window frame; phone and immersive windows: a red strip above the terminal with the same text and
  button. The tile shows a short note when sharing starts and when it ends, with the reason.
- **Ending.** `DELETE /api/mcp/terminals/{id}` (no second factor: ending must be instant; always 204) and every condition of the plan: relay session gone (`closed`), sign-out of the
  sharing device (`sign-out`, at once in `/api/auth/logout`; `logout-others` ends the others'), client blocked (`blocked`) or deleted (`deleted`), its host removed from the client
  (`no_access`), the MCP switch off (`mcp-off`), time up (`timeout`, a sweeper every 5 s, so the marker goes away without a call). Each tool call checks again that the client may read
  the host and that the owner's app session is alive. Unblocking a client does not bring a share back.
- **Screen model.** Only while shared a `TerminalScreen` is fed from the same bytes the tile gets (before they go to the browser). VT parser: cursor movement, erase in line and display,
  insert and delete characters and lines, scroll region, index and reverse index, the alternate screen (47, 1047, 1049), application cursor keys, autowrap, origin mode, tab stops,
  DEC line drawing (ESC ( 0, so htop's and mc's frames come out as box characters), UTF-8 split across reads, wide characters. Colours, titles, OSC/DCS and queries are dropped (the
  browser's xterm answers queries, the model never writes to the shell). Finished lines go into a ring of 2000: a line is finished when a line feed leaves it on the normal screen
  (wrapped parts are joined); the alternate screen writes nothing into the ring. The model sees only what comes after sharing started, so at the start the server shrinks the
  terminal by one row and restores it 250 ms later: full-screen programs and the shell repaint (the tile flickers once).
- **Tools.** `terminals_list`; `terminal_read {terminal, mode: screen|new|scrollback, lines 1..2000, default 200}` (screen: all rows, cursor from 1, `alternate`, `passwordPrompt`; new: lines
  finished since the last `new` or `wait` plus the current line, `skipped` when lines fell out of the ring; scrollback: the last lines); `terminal_send {terminal, text ≤ 4096, keys ≤ 64}`
  (a newline in text is Enter; keys: Enter, Tab, Shift+Tab, Esc, Backspace, Delete, Insert, arrows, Home, End, PageUp, PageDown, F1 to F12, Space, Ctrl+letter (and the few signs xterm knows: `[`, `\`, `]`, `^`, `_`, `?`), Alt+char;
  arrows, Home and End in application mode when the program asked for it); `terminal_wait {terminal, until ≤ 200, quiet_ms, timeout_ms ≤ 60000, default 30000}` (`until` is plain text,
  searched in lines finished since the last read and, after new output, in the current line and the alternate screen; at most 2 waits per terminal at once; the answer is like `new`
  plus `reason`: until, quiet, timeout, ended). `terminal_send` has `readOnlyHint: false`. The agent's input goes through the same write lock as the tile's keys.
- **Password prompt.** `terminal_send` answers `password_prompt` and types nothing (not even Enter or Ctrl+C) while the cursor line, or the last written line just above it, ends in a
  prompt: password, Passwort, passwd, passphrase, passcode, Kennwort, PIN, verification code, one-time, OTP, token code, followed by a colon. The owner types in the tile (and can
  cancel there). **Echo off is not detectable** through SSH (the terminal modes stay on the target), so only the text of the prompt counts. A command line that itself ends in
  `password:` is refused too; a false alarm costs a rephrased command.
- **Redaction and size.** Every line goes through `McpRedact`, and a private key block over several lines is blanked from BEGIN to END (`McpRedact.Lines`; a block split across two
  `new` reads loses only its first part this way, the long base64 lines are caught by the blob rule anyway). Answers are capped at 100,000 characters like phase 1; for `new` and
  `scrollback` the oldest lines are dropped instead (`truncated`, `skipped`).
- **History.** `mcp.terminal.share` (client, connection, until) and `mcp.terminal.end` (client, connection, reason) in the security history, with the user. Every tool call in `mcp_audit`
  with tool, host and code (`ok`, `timeout`, `terminal_not_found`, `password_prompt`, `bad_args`, `busy`). For `terminal_send` the row is written **before** the input goes to the shell
  (no row, no input). Never text, keys, output, the `until` text or the terminal id.
- **Limits.** Terminal tools: 120 calls a minute per client, counted apart from the 60 of the host tools; a coarse limit of 180 for all calls of a client comes first. `initialize`
  tells the client about terminals, password prompts and that output is data.
- **Not found.** A terminal shared with another client, an ended share and an id that never existed give the same answer `terminal_not_found`.
- **Left out on purpose:** opening a terminal, another host, resizing, extending the time (no tool for any of it); VNC/RDP pictures; MCP phases 2 and 3.
- **Not verified:** see the report of the build (live check on a separate dev stack with `curl` only, no real Claude Code session, the phone layout only by reading).

## Tabs and split panes (item 20 of [SHELL-UMBAU.md](SHELL-UMBAU.md), merged 2026-11-28)

A terminal window can hold several tabs, each with split panes. **Every pane is its own terminal session** (own session id, WebSocket and SSH connection), so **sharing is per pane**:

- The menu entry *Mit KI-Agent teilen …* (menu *Terminal* on the PC, the session menu on the phone) and *Teilen beenden* act on the pane that has the focus; the dialog is opened with that pane's session id.
- A shared pane has the red frame; the red chip in the window's title bar and the strip on the phone show the share of the focused pane, or of another pane (with the note *anderer Bereich*) when the focused one is not shared. Ending one pane's share does not end another's.
- A share ends with its pane: closing the pane or its tab, the shell ending or the line dropping ends that share only. A reconnect of a tmux pane is a new relay session, so it is **not shared again** (as before for a whole tile).
- `terminals_list` shows one entry per shared pane (the same connection and host name for panes of one window; the ids differ). The limit of four shared terminals per person counts panes.
- Nothing changed on the server: a pane is just another terminal ticket and relay session. The `tab` number of a ticket only changes the tmux session name of a program connection.

