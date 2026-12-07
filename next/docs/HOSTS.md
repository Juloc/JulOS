# Machines ("Rechner")

Pages: `/hosts` (list), `/hosts/new`, `/hosts/{id}` (the machine and its agent), `/hosts/{id}/pair` (shows the install command and the code once, valid 10 minutes), `/rename`, `/delete`, `/agent/remove`.
Agent doors (old paths, unchanged): `POST /api/agent-link/enroll`, `GET /api/agent-link` (WebSocket), `GET /agent-files/{name}`. For apps: [HOSTS-DOOR.md](HOSTS-DOOR.md). The agent door for apps: [AGENT-DOOR.md](AGENT-DOOR.md). Decisions 46 to 59.
Code: `Integrations/Agents/` (the link), `Logic/Hosts/` (rules, the store), `Service/Hosts/`, `Pages/Hosts/`, migration `009_hosts.sql`. The agent's Python files are in `src/JulOS/AgentFiles`.
