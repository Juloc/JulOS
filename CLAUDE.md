# JulOS: working rules

Short list. If a rule does not help, delete it.

1. **Scope first.** Read [docs/SCOPE.md](docs/SCOPE.md) before starting. One open item at a time. New ideas go into [docs/IDEAS.md](docs/IDEAS.md), not into code.
2. **Design in [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md).** Minimal APIs, plain SQL, no ORM, no framework layers for their own sake.
3. **Nothing private in the repo or its history.** No IP addresses of the home network, no domain names, no hostnames, no keys, tokens, passwords, `.env` files or personal paths. Use placeholders in examples. Check `git diff` and `git log -p` before every push.
4. **Security is not traded for convenience.** Every API and WebSocket needs a session; no exposure to the internet without it.
5. **Never type a password for the user.** Credentials are entered by the user. Test accounts use throwaway values on localhost only. Exception by the owner's choice (2026-11-28): an AI agent working in the shared terminal (MCP, [docs/MCP-TERMINAL.md](docs/MCP-TERMINAL.md)) may send any input, also at a password prompt; JulOS marks such input in the audit, never its text.
6. **Test sparingly, verify by running.** Start the program and look at it first (browser pane, live checks). Automated tests only for security-critical and pure logic, never for plain display; a flaky test is deleted, not retried. Per release one full backend run and the e2e core (`deploy/dev/e2e.sh`; `E2E_FULL=1` only before big changes to picture, sound, clipboard or programs). Side sessions run their own tests plus the fast node and python tests. Say what was not verified.
7. **Small and readable.** Prefer a few clear functions over abstractions. Comment the reason, not the line.
8. **Docs change with behaviour.** Update the README and the relevant page in `docs/` in the same commit.
9. **Commits** are small, with a clear subject. Work goes to `dev`: pushing there, merging build branches and dev pre-releases (`vX.Y.Z-dev.N`) need no question. `main` gets releases (only with the owner's yes) and small fixes; never force (global rule C-04, owner's yes for JulOS on 2026-11-30).
