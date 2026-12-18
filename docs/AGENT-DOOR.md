# The agent door

An app (files, remote, calculator ...) can send a request to the agent on a person's machine. The agent keeps its one link to JulOS; JulOS forwards the request without understanding it, so a new feature of your app never needs a JulOS update. What the agent answers is the agent's own: its permission file decides what it allows (see `docs/HOST-AGENT.md`, "Security").

## Getting the right

Ask for the scope `agent` in the connect flow. The owner of this JulOS grants the right (another administrator cannot give it, decision 122), and the consent says so: "Send requests to the agents on the machines of every person of this JulOS (the agent decides for itself what it allows)". The key is not bound to the person who agreed: the app names the person in `X-JulOS-Person` and may name any active person (decision 42, the same trust as the right `signin`). Grant it only to an app you trust with every person's machines. Find the machine ids with the hosts door (`docs/HOSTS-DOOR.md`, scope `hosts`).

## Asking

```
curl -X POST https://julos.example.com/api/agent/v1/hosts/00000000-0000-7000-8000-0000000000b1/request \
  -H "Authorization: Bearer $KEY" \
  -H "X-JulOS-Person: $PERSON" \
  -H "Content-Type: application/json" \
  -d '{"method":"GET","path":"/v1/host/sysinfo","timeout":10}'
```

`$PERSON` is the person's `sub`. The machine must belong to that person. Body fields:

| Field | Meaning |
|---|---|
| `method` | `GET`, `POST`, `PUT` or `DELETE` |
| `path` | the agent's path, starts with `/v1/`; at most 512 printable ASCII characters; no `..`, `//`, `#` or blank, and no `%` before the query. A query (`?a=b`) belongs to the path |
| `body` | any JSON, at most 256 KiB; leave it out for none |
| `timeout` | seconds to wait for the agent, 1 to 120, default 30 |

## Answer

HTTP 200 whenever the agent answered, whatever its own status was:

```json
{"status":200,"body":{"hostname":"server.example.com","load":[0.1,0.2,0.1]}}
```

`status` and `body` are exactly what the agent sent. An agent's refusal (for example 403, or 429 when it has too many requests of its own running) is `status` inside the 200.

## Errors

`{"error":{"code":"...","message":"..."}}`

| Status | Code | When |
|---|---|---|
| 400 | `bad_request` | the body is not a JSON object |
| 400 | `bad_method`, `bad_path`, `bad_body`, `bad_timeout` | a field breaks the rules above |
| 401 | | no or a wrong key, or the key has no `agent` right |
| 404 | `not_found` | the machine is unknown or is not the person's (one answer for both) |
| 404 | `unknown_person` | the `sub` is unknown, the person is blocked, or the person holds no role in the calling app (the owner of the centre holds `admin` in every app without a row and always passes while the app's sign-in client is enabled) |
| 409 | `no_agent` | no agent is set up on the machine |
| 409 | `agent_offline` | the agent is not connected now (or the link broke meanwhile) |
| 413 | | the request body is over 256 KiB |
| 429 | `busy` | 8 requests to this machine are already running (retry later; they are never queued) |
| 429 | `rate_limited` | more than 120 requests a minute with this key |
| 502 | `agent_bad_answer` | the agent's answer was too large: its `body` is over 600,000 bytes (UTF-8 bytes, not characters: a two-byte letter counts twice) |
| 504 | `agent_timeout` | the agent did not answer within `timeout` |

## Size of an answer

The answer's `body` may be 600,000 bytes of JSON text (UTF-8); more is `agent_bad_answer` and the link stays open. The whole message the agent sends on the link, `res` frame included, may be 1,000,000 bytes: an agent that sends more than that closes its own link (the protocol breaks), so this request and every other one running on that machine's link fail with `agent_offline` until the agent connects again. An agent that keeps its bodies below 600,000 bytes never meets either.

## Which agent answers

A machine with a desktop can have two agents (decision 93): the system service (role `host`) and the session agent (role `desktop`). JulOS picks by `path`, so an app needs no change: a path under `/v1/host/` goes to the system service, every other path (`/v1/windows`, `/v1/apps`, clipboard, photo, file, mode) to the session agent. A session agent never receives a `/v1/host/` request and answers `403` itself if one reaches it. A machine whose only agent is a legacy single one (enrolled before agent 0.14.0, one agent for both) still gets both kinds from it, until the system service is enrolled. If the agent that should answer is not connected, the answer is `agent_offline`, even when the other one is.

## Example: wake a machine

An app such as the NAS app asks the system service of the server to send a Wake-on-LAN packet. From agent 0.14.2 the app sets the target itself first (name, MAC, optional private broadcast address; no hand step on the machine, [HOST-AGENT.md](HOST-AGENT.md#wake-on-lan-wol-agent-0142)), then wakes it by name. Both go through the same door; `$HOST` is the machine's id:

```
curl -X PUT https://julos.example.com/api/agent/v1/hosts/$HOST/request \
  -H "Authorization: Bearer $KEY" -H "X-JulOS-Person: $PERSON" -H "Content-Type: application/json" \
  -d '{"method":"PUT","path":"/v1/host/wol/targets/nas","body":{"mac":"aa:bb:cc:dd:ee:ff","broadcast":"192.0.2.255"},"timeout":10}'
```

The answer is `{"saved":true,"target":"nas","mac":"aa:bb:cc:dd:ee:ff"}` (`409 fixed_target` if the root-owned file already has that name, `409 too_many_targets` after 4). Then:

```
curl -X POST https://julos.example.com/api/agent/v1/hosts/$HOST/request \
  -H "Authorization: Bearer $KEY" -H "X-JulOS-Person: $PERSON" -H "Content-Type: application/json" \
  -d '{"method":"POST","path":"/v1/host/wol","body":{"target":"nas"},"timeout":10}'
```

The agent's answer is `{"sent":true,"target":"nas","mac":"aa:bb:cc:dd:ee:ff"}` (or a `403`, `429` as described there). Targets from the agent's permission file keep working and win on the same name.

## What JulOS does not do

It does not look at `path` or `body` beyond their shape, does not apply the person's `agents.control` level, and keeps no history of the calls. Keep your own history if the person should see what the app did on their machine. It sends nothing but one `req` per call: no update, no clipboard transfer.
