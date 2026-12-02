# The Codex container moved to the `ai` app

The Codex bridge (the `codex` program for the ChatGPT sign-in, its own locked container, the socket, the self-test) belongs to the AI gateway and moved with it to the **`ai` app** (part A6 of [AI-APP-PLAN.md](AI-APP-PLAN.md)): see `docs/CODEX-SIDECAR.md` in the `ai` repository. JulOS no longer builds or runs a Codex container; `deploy/codex/`, `tools/codex-gate/`, the `codex` service of the Compose files, the group of the socket and `JULOS_CODEX_SOCKET` are removed. See [AI-GATEWAY.md](AI-GATEWAY.md).
