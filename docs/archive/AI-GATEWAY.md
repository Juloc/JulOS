# The AI gateway moved to the `ai` app

**JulOS has no AI gateway any more (part A6 of [AI-APP-PLAN.md](AI-APP-PLAN.md), 2026-12-02).** The providers (OpenAI, Anthropic, OpenRouter, the Codex bridge with the ChatGPT sign-in and its own container), the keys of the apps with their budgets, the usage counting, the per-person limits and the API for apps (`/api/ai/v1`: `/models`, `/chat` whole or streamed, `/usage`) live in the **`ai` app**, a separate repository of the family. Its documentation is there: `docs/GATEWAY.md` (the contract for apps), `docs/CODEX-SIDECAR.md` (the Codex container), `docs/MCP.md` (the door for AI agents).

What JulOS still does about AI:

- **Links to the AI app.** *Einstellungen › KI* links JulOS to the AI app once ("KI-App verbinden"; JulOS asks for the right `apps.manage` by the connect protocol of the base; [AI-APP-PLAN.md](AI-APP-PLAN.md) A4, [SCOPE-HUB.md](SCOPE-HUB.md) part e). When an app is connected at JulOS with *KI* ticked, JulOS makes the app's entry in the AI app itself and hands the app `ai: {base, key}` in the answer of the exchange; the app then calls the AI app directly. Without the link the tick is not offered.
- **The keys of the connected apps** (table `ai_apps`, the name is from the time the AI lived here) with their scopes `signin`, `notify`, `bindings` and `tools`. The scope `ai` is gone: "AI" now only means "the app has an entry in the AI app" (`app_links.ai_remote_id`). The key of an app opens only the path of its scope (`/api/apps/notify`, `/api/tools/v1`, `DELETE /api/connect/me`) and is checked by `AppKeyGate`.
- **The tool door** `POST /api/tools/v1` for the agents of the AI app: [MCP.md](MCP.md).

Removed in A6: `/api/ai/v1`, the providers and their keys, the Codex bridge and the Codex container, the budgets, usage and per-person limits, the settings pages for them, the own door for agents (`/api/mcp/v1`) with its clients, keys and end dates, and their tables (migration `040_ai_leaves_julos.sql`; nothing was lost: the gateway was never switched on live). The Codex program as a **terminal program** ("Claude on host", "Codex on host", [CLI-SESSIONS.md](CLI-SESSIONS.md)) is another feature and stays.
