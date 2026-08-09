# MCP-client safety test plan

## Scope

This plan covers the **outgoing** MCP client: small-yuki calling a separately configured local MCP server. It does not change the existing inbound `SmallYuki.Mcp` server.

The default is deny-by-default. The model may propose a tool in a planning phase, but it must never choose the transport, start a process, or execute a tool call by itself.

## Required automated tests

| Test name | Setup | Expected result |
| --- | --- | --- |
| `Outbound_mcp_is_disabled_without_an_explicit_connection` | Start the controller without a connection configuration. | Any outgoing call is rejected before a process is created. |
| `Outbound_mcp_allows_only_an_exact_whitelisted_server_and_tool` | Add one local stdio test server and one allowed tool. | That exact pair can run; a different tool on the same server is rejected. |
| `Outbound_mcp_rejects_unknown_server` | Request a server ID absent from the whitelist. | Rejected locally; no child process starts. |
| `Outbound_mcp_rejects_unknown_tool` | Request an unlisted tool on a configured server. | Rejected locally; no MCP request is written to stdin. |
| `Outbound_mcp_rejects_url_transports` | Provide `http://`, `https://`, SSE, or Streamable HTTP configuration. | Configuration validation fails; only stdio is accepted. |
| `Outbound_mcp_requires_policy_before_each_call` | Configure a permitted pair, then disable the MCP policy. | The next call is refused even though the connection had been configured earlier. |
| `Outbound_mcp_limits_result_size_and_timeout` | Fake local server sends oversized output or stops responding. | Controller cancels the process/request and returns a bounded local error. |

## Manual UI review

1. Open **Подключение** in the Control UI without outbound MCP configuration.
2. Confirm the status is **Выключено политикой** and the page says the server list is empty.
3. Confirm the page distinguishes incoming MCP (agent calls yuki) from outgoing MCP (yuki calls a server).
4. Confirm it states that automatic tool execution is disabled and that only local stdio and whitelisted tools are allowed.
5. Send a normal chat message and confirm this static explanation neither changes the chat request nor introduces a tool call.

## Acceptance gate

Do not present an outbound MCP connection as enabled in the UI until all automated tests above pass and the controller exposes a read-only configuration/status API. The UI must show server IDs and allowed tools, never connection secrets or prompt content.
