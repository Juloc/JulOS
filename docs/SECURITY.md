# JulOS: security

How JulOS protects remote access, and what to do before it faces the internet. The design behind it: [ARCHITECTURE.md](ARCHITECTURE.md); the review with every finding: [SECURITY-REVIEW.md](SECURITY-REVIEW.md).

Remote control must not be protected by the desktop password alone.

- **Own login:** password (Argon2id) plus authenticator code, ten recovery codes, long-lived rotating sessions kept as hashes in PostgreSQL, lockout with growing delay. Every API and the WebSocket need a session; see [docs/ARCHITECTURE.md](ARCHITECTURE.md).
- **Passkeys (released in 0.28.0):** sign in without password and code with a fingerprint, face or device PIN (discoverable passkeys, user verification required; also as autofill in the user-name field) and confirm dangerous actions with one instead of the authenticator code; password with authenticator stays a full way. Verified by the Fido2 library, no attestation. See [docs/PASSKEYS.md](PASSKEYS.md).
- **Sign-in centre (in the image since 0.25.0, waiting for a second review and a real trial):** other apps of the family can sign in through JulOS with standard OpenID Connect (authorization code with PKCE); each app gets a secret and a role per person, and signing out at JulOS ends their sessions. See [docs/SIGN-IN.md](SIGN-IN.md).
- **First start:** the first account is created in the browser with a one-time setup code from the server log. Afterwards the setup is closed.
- **Connections** use one-time tickets (30 s). The target password is typed per connection (held in memory for at most 30 s, never logged) or, on request, stored AES-256-GCM encrypted with a key that lives only in the server settings, either per connection or once per host (the host login, bound to the host's addresses); it is never sent back to the browser. Root has no stored password: root actions go through the agent.
- PostgreSQL has no published port. Open connections end when their session ends.
- **mTLS** in the proxy (optional extra layer): only your phone with a client certificate reaches the login page. Create one with
  `tools/make-client-cert.sh <name>` (you type the passphrase yourself); the Caddy example has the `client_auth` block.
- The agent API is only reachable through the server with a live session. Agents either answer on a Unix socket (mode 0600, same machine) or connect outbound with a per-host token (stored only as a hash on the server, revocable, one-time enrolment code).
- Never expose xrdp (3389) or the server port directly to the internet without the proxy in front.
- **Internet checklist** (details and effort in [docs/SECURITY-REVIEW.md](SECURITY-REVIEW.md)): enter the proxy's address under Settings, Security (trusted proxy addresses; the page warns while it is empty) and let only the proxy reach port 8080, list the allowed target hosts there too, create the recovery key (the backup no longer holds the key; keep the recovery key in your password manager), leave the second factor for actions on, use [caddy/Caddyfile.internet.example](../caddy/Caddyfile.internet.example) if hosts with agents connect from outside, and rebuild/pull the images at least monthly (base image patches; see [docs/RELEASING.md](RELEASING.md)). Dependencies are checked monthly by Dependabot (one grouped pull request per kind) and weekly for known vulnerabilities (`dotnet list package --vulnerable`).

Roll-out order: proxy config, port forward 443 to the proxy, DNS; optionally a client certificate on top.

## HTTPS and installing the PWA

Browsers only install PWAs and allow the clipboard API on **HTTPS**. Put a reverse proxy in front (Caddy examples: [caddy/Caddyfile.lan-first.example](../caddy/Caddyfile.lan-first.example) for a first HTTPS test inside your network,
[caddy/Caddyfile.example](../caddy/Caddyfile.example) with client certificate and proxy secret for internet access). Over plain HTTP in the LAN the page works but passwords travel unencrypted.

## AI gateway: scopes and the person label

Details in [AI-GATEWAY.md](AI-GATEWAY.md). Two rules for the keys of the apps at `/api/ai/v1`:

- **Scopes.** A key has scopes (`ai`, `notify`, `bindings`); only `ai` has a route today. A key without `ai` gets `403 scope_missing` after the key is verified and before anything reaches a provider. Changing scopes is a dangerous change like the others (second factor, audit event `ai.app.edit` with the scope names). A new scope never widens an old key: the migration gives existing apps `ai` only.
- **`X-AI-Person` is a stored, pseudonymous identifier.** It is a random id chosen by the app for one of its people (22 to 64 characters of `A-Z a-z 0-9 _ -`). It is stored only as the key of a usage counter (per day, app, provider, model), so the owner can limit tokens per person across apps; Settings show its first 8 characters. It is **not** used to sign anyone in, to authorize anything, or to find who a person is, and it is never written to the log, the audit trail or an error text and never sent to a provider. An app must not put a name, a mail address or a token in it; JulOS cannot tell, it only checks the shape. Counters are deleted with the app and after 400 days. Because it can still be linked to a person by the app that chose it, treat the table as personal data in the sense of a pseudonym.
