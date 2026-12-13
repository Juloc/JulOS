# The `ai` app: plan

Status: **plan, building starts 2026-12-01.** Written by the JulOS chief chat. It moves into the `ai` repository as its `docs/SCOPE.md` once that repository exists. It is step 1 of the system plan ([SYSTEM-PLAN.md](SYSTEM-PLAN.md)) as the owner reordered it.

## The owner's decisions (2026-12-01, JulOS chief chat)

1. Everything AI lives in a system app of its own, `ai`: the gateway for apps, the MCP door, later the assistant and the making of apps.
2. It is built **now, instead of** finishing the hub's AI parts inside JulOS.
3. It is born on **base 1.0**. The JulOS core (desktop, terminal, remote pictures, sign-in centre) stays on its own code for now. It moves onto the base later, when there are tokens to spare.
4. The JulOS chief chat leads `ai` (and `docker`) until their first release; then each gets a chief chat of its own.
5. At most **three builders** at a time; their builds and tests run one after another, at low priority.

## The shape

- **Repository `ai`**, private, made with the base's `scripts/new-app.sh` on the newest base 1.x (looked up live, C-17). It follows the base's layout: `Data/`, `Logic/`, `Service/`, `Pages/` with topics inside; outside systems in `Integrations/`; background work in `Workers/`.
- **Topics:** `Providers` (OpenAI and Anthropic by API key, the Codex bridge), `Apps` (one key per app, scopes, budgets, rate, allowed models), `Usage` (per app, per person), `Gateway` (the API for apps), `Mcp` (later), `Settings`.
- **Running:** its own container and its own PostgreSQL (OPS-01), until the `docker` app brings the shared one. The Codex bridge keeps its own container, as in JulOS today ([CODEX-SIDECAR.md](CODEX-SIDECAR.md)).
- **Sign-in:** through JulOS's sign-in centre (the base's hub sign-in); the app's own form stays for the day JulOS is away.
- **Claude** comes in by an Anthropic API key. A Claude Pro or Max subscription is not used as a bridge the way Codex is: Anthropic's terms keep subscription sign-ins for Claude Code and claude.ai, and point apps to API keys.
- **The contract for apps does not change.** The `ai` app serves:
  - `/api/ai/v1/models`, `/chat` (whole or streamed) and `/usage`, with the same shapes, error codes and headers (`X-AI-Person`, `X-AI-Budget-Warning`) as [AI-GATEWAY.md](AI-GATEWAY.md);
  - the scopes and per-person limits of 2026-11-30.

  The base's AI client changes only its address.
- **No data moves.** The gateway in JulOS was never switched on for real, so nothing is copied. The owner enters provider keys and the Codex sign-in in `ai` himself.

## Steps

Each step ends with a review by the chief, then a merge into `dev` of the `ai` repository.

| Step | What | Done when |
|---|---|---|
| A1 | **Skeleton.** Repository, `new-app.sh`, the example feature replaced, roles (owner, admin), sign-in through a JulOS dev stack, CI | `check-app.sh` green; the app runs on `127.0.0.1`; sign-in through JulOS works |
| A2 | **Providers.** Port the provider code of `JulOS.Integrations/Ai` into `Integrations/` (OpenAI, Anthropic, the Codex bridge with device sign-in, self-test and its own container), and add **OpenRouter** (owner, 2026-12-01: its free models too; every OpenRouter model counts as not trusted, so money, documents and health never reach it); settings pages: switch, key (encrypted by the base's key store), test, turn on; the model list | the fake provider and the self-test green; pages looked at, 375 px and wide, light and dark |
| A3 | **Apps and the API.** App entries with one key and scopes, budgets per day and month, rate per minute, 2 at the same time, allowed models, files; `/api/ai/v1` as services under a door (streaming as `Op.Execute` with its reason); counting and limits per person; usage pages; audit. Port JulOS's gateway tests | the ported tests green; the base's AI client works against it with only its address changed |
| A4 | **Linking through JulOS.** JulOS stays the one place where an app is connected ([SCOPE-HUB.md](SCOPE-HUB.md) part e). JulOS and `ai` are linked once by the same *connect* protocol with the roles reversed: in JulOS, *KI-App verbinden* sends the owner to `ai`'s `/connect` (want `apps.manage`); `ai` grants JulOS a key that may only create, change and remove app entries (`/api/system/apps`). `ai`'s granting half is ported from JulOS's connect code, marked as a stopgap until the base's granting half (base 1.1) replaces it. When `ai` is ticked at JulOS's connect, JulOS creates the app's entry in `ai` with that key, and its answer carries `ai: {base, key}` | an app connected at JulOS calls `ai` with no key pasted; JulOS and `ai` were linked without pasting a key |
| A5 | **The MCP door moves.** `ai` serves `/api/mcp/v1` (the same three JSON-RPC methods) to the owner's AI clients: their keys, end dates and history live in `ai`. Tools come from sources; the first source is JulOS. `ai` connects to JulOS by *connect* with `want=tools` (a new JulOS key scope) and calls JulOS's **tool door** `POST /api/tools/v1` (`tools/list`, `tools/call`) with that key and the header `X-Tool-Client: <ai client id>` (plus its name). **JulOS keeps every rule it has today:** each client seen through `ai` appears in JulOS's settings as "über die KI-App: <name>" with level `none` per host until the owner raises it; terminal sharing picks among these clients as today; JulOS checks level, share and limits and writes its own history. `ai` only routes, joins tool lists (names prefixed by source, e.g. `julos.host_status`) and keeps its own history. JulOS's own `/api/mcp/v1` stays until A6 | Claude Code sees JulOS's machine tools through `ai`, with JulOS's levels, shares and history unchanged |
| A6 | **JulOS lets go.** *Einstellungen › KI* points to `ai`. JulOS's gateway and MCP code are removed after `ai`'s first release and the owner's switch | JulOS has no AI code left; docs say where it went. **Built 2026-12-02**, see [A6 as built](#a6-as-built) |

Later, in `ai`: the assistant ([ASSISTANT.md](ASSISTANT.md)), the making of apps, the update advisor (system plan, steps 1.4, 1.6, 2.3).

## Codex and the extras (owner, 2026-12-01)

The Codex bridge is the one JulOS has: like Jularr's (`codex app-server`, models and efforts from `model/list`, the plan windows), in its own locked container with a self-test, with budgets and limits per app and per person. Three extras:

1. **The plan stays the owner's first.** Apps stop using Codex when a plan window passes a mark the owner sets (default 70 %), with `plan_limit` and the window's reset time.
2. **A fallback model per app,** off by default: on a limit, a call goes on once to a model the owner chose; the answer names the model used and warns `fallback`. A money, documents or health app never falls back to a provider that is not trusted.
3. **PDF input** besides pictures, where the provider supports it; otherwise `unsupported_input`.

## What stays in JulOS

- The sign-in centre, connecting apps (part e), messages from apps (`notify`, part d), the desktop and the phone, machines and the terminal.
- The key scopes (`signin`, `notify`, `bindings`, `tools`) stay as the rights of the key of a connected app; the person label and the scope `ai` went with the gateway in A6.

## Builders now

1. JulOS: connecting apps (part e).
2. JulOS: the session status in the bar and the VM Start menu (items 29, 30).
3. `ai`: steps A1 to A3, one after another.

A4 and A5 start after A3 and part (e) are reviewed.

## A6 as built

JulOS has no AI code of its own any more (migration `040_ai_leaves_julos.sql`, branch `claude/a6`).

**Removed:** the gateway `/api/ai/v1` and its settings API (providers, keys, budgets, usage, per-person limits), `JulOS.Integrations/Ai` (OpenAI, Anthropic, the Codex bridge, device sign-in, self-test, installer, runners), the Codex container (`deploy/codex`, `tools/codex-gate`, the `codex` service and its volumes in all Compose files, the second image in the workflow), the own door `/api/mcp/v1` with its clients, keys, expiry and re-key, the pages and texts for all of it, and their tests. Tables dropped: `ai_providers`, `ai_usage`, `ai_usage_person`; columns dropped: the AI columns of `ai_apps` (allowed, budgets, rate, files) and `key_hash`, `key_hint`, `expires_at` of `mcp_clients`; the instance settings `ai.enabled`, `ai.defaultModel`, `ai.codexConfirmed`, `ai.codexSelfTest`, `ai.personDayTokens`, `ai.personMonthTokens`. Checked: the gateway was never switched on live, so there was nothing to take along; migrated data is only rows of connected apps (`ai_apps` keeps entries that belong to a link or carry another scope, minus the scope `ai`) and the accesses "über die KI-App".

**Kept:** the link to the AI app (A4: *KI-App verbinden*, entries made at connect time, the pending removals), the tool door `/api/tools/v1` with its via-clients, levels, terminal shares and history (A5), connect and notify, the keys of the connected apps (table `ai_apps`; the table name stays, it is no longer about AI) with the scopes `signin`, `notify`, `bindings`, `tools`. `AppKeyGate` replaces the key check of the old gateway for the doors without a cookie.

**Changed for the owner:** *Einstellungen › KI* shows what the AI app does, the link to it and the connected apps (see, change scopes, block, remove); the consent page of connect offers the *KI* tick only while the AI app is linked (it makes the app's entry there; without the link the tick is refused); the accesses for AI agents are only the ones the AI app announces (no own keys, no end dates).

**Not verified:** a real run of the AI app against this JulOS after A6 (the tests and the end-to-end run were made before the removal), a migration on a copy of the live database, and the phone and wide look of the changed settings dialog in a browser.
