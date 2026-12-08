# REST-to-MCP Governed Gateway: Enablement Kit

Expose existing internal REST APIs to AI agents (GitHub Copilot, Claude, Foundry agents, Copilot Studio)
as **MCP tools through Azure API Management**, with Entra auth, throttling, audit and no new MCP server code.

Reference implementation: a read-only **Reinsurance API** (treaty lookup, treaty search, claims search).

```
 MCP client (agent)                Azure API Management                         Backend
 ──────────────────  Entra JWT    ┌─────────────────────────────┐  MI token   ┌──────────────────────┐
 Copilot / Claude  ─────────────▶ │ MCP server: reinsurance-mcp │ ──────────▶ │ Reinsurance.Api      │
 Foundry agent      /…/mcp        │  • validate-azure-ad-token  │             │ (ASP.NET Core, .NET 8)│
 Smoke test (CI)    streamable    │  • rate-limit / quota by oid│             │  • JWT: APIM MI only  │
                    HTTP          │  • correlation id + trace   │             │  • GET-only, capped   │
                                  │ tools → REST operations     │             └──────────────────────┘
                                  │ Backing REST API (OpenAPI)  │
                                  └─────────────────────────────┘
```

## What's in the box

| Path | What it is |
|---|---|
| `contracts/reinsurance-api.openapi.yaml` | **Contract-first source of truth.** Operation summaries/descriptions are what the LLM reads. |
| `src/Reinsurance.Api` | Sample backend (.NET 8 minimal API). Validates that only APIM's managed identity calls it. Swap `InMemoryReinsuranceRepository` for your data source. |
| `infra/main.bicep` | Imports the REST API into APIM, creates named values, applies policies, and calls the MCP module. |
| `infra/modules/mcp-from-rest.bicep` | **Reusable module**: turns chosen operations of any APIM REST API into an MCP server + tools + policy. |
| `infra/policies/mcp-server-policy.xml` | MCP-scope policy pack: Entra validation, per-user rate limit and quota, correlation id, audit trace. |
| `infra/policies/backend-api-policy.xml` | Backing API policy: strip caller token, call backend with APIM managed identity, safe retries. |
| `tools/McpSmokeTest` | C# MCP client (official SDK). Lists tools, calls each one, checks a guardrail. Run in CI after deploy. |

## Prerequisites

- APIM instance on a tier that supports MCP servers: **Developer, Basic, Standard, Premium, Basic v2, Standard v2, Premium v2** (not workspaces). System-assigned managed identity enabled.
- Azure CLI with Bicep, .NET 8 SDK.
- Rights to create Entra app registrations (or a platform team that does it for you).

## Setup (first time, ~1 day including approvals)

### 1. Entra app registrations

| App registration | App ID URI | App role(s) | Assigned to |
|---|---|---|---|
| **MCP gateway** (what clients call) | `api://mcp-gateway` | `Mcp.Tools.Invoke` | Users/groups allowed to use agent tools, and client apps (e.g. a Foundry agent's identity) |
| **Reinsurance API** (backend) | `api://reinsurance-api` | `Gateway.Invoke` (Application) | APIM's system-assigned managed identity |

Assign the backend role to APIM's identity (principal id is a deployment output):

```bash
az rest --method POST \
  --uri "https://graph.microsoft.com/v1.0/servicePrincipals/<apim-principal-id>/appRoleAssignments" \
  --body '{"principalId":"<apim-principal-id>","resourceId":"<reinsurance-api-sp-object-id>","appRoleId":"<Gateway.Invoke-role-id>"}'
```

### 2. Deploy the backend

Deploy `src/Reinsurance.Api` to App Service or Container Apps (ideally private endpoint / VNet-integrated, reachable only from APIM). Set:

```
Entra__TenantId=<tenant-guid>
Entra__Audience=api://reinsurance-api
Entra__RequiredAppRole=Gateway.Invoke
```

### 3. Deploy the gateway

```bash
az deployment group create -g <apim-rg> \
  -f infra/main.bicep -p infra/main.parameters.json
# output: mcpEndpoint = https://<apim>.azure-api.net/reinsurance-mcp/mcp
```

### 4. Verify

```bash
az login
export MCP_ENDPOINT=https://<apim>.azure-api.net/reinsurance-mcp/mcp
export MCP_SCOPE=api://mcp-gateway/.default
dotnet run --project tools/McpSmokeTest
```

### 5. Connect a client (VS Code / GitHub Copilot example, `.vscode/mcp.json`)

```json
{
  "servers": {
    "reinsurance": { "type": "http", "url": "https://<apim>.azure-api.net/reinsurance-mcp/mcp" }
  }
}
```

## Onboarding a new API (target: under an hour once the API is in APIM)

1. **Contract.** Make sure the API's OpenAPI has a kebab-case `operationId`, plus a `summary` and `description` written for a model: *when* to use it, id formats, limits, how to recover from errors.
2. **Pick tools.** Expose read-only, bounded operations first. Leave out bulk exports, unbounded lists and writes (see "Write operations" below).
3. **Add a module call** in `main.bicep`:
   ```bicep
   module policyMcp 'modules/mcp-from-rest.bicep' = {
     name: 'mcp-policy-admin'
     params: {
       apimName: apimName
       backingApiId: 'policy-admin-api'
       mcpServerId: 'policy-admin-mcp'
       displayName: 'Policy Admin MCP (read-only)'
       mcpDescription: 'Look up insurance policies and endorsements.'
       policyXml: loadTextContent('policies/mcp-server-policy.xml')
       tools: [
         { name: 'get-policy', operation: 'get-policy', description: 'Get one policy by policy number.' }
       ]
     }
   }
   ```
4. **Backend trust.** The backend accepts only APIM's managed identity (copy `backend-api-policy.xml`).
5. **Deploy, then run the smoke test** with the new expected tool names.
6. **Register** the server in Azure API Center so other teams can discover it.

### Review checklist (gate before production)

- [ ] Every tool is read-only, or a write path has human approval (below)
- [ ] Responses are bounded (`top` capped, required filters) and contain no fields the caller's role shouldn't see
- [ ] Errors return a `detail` that tells the agent how to recover
- [ ] Backend rejects any caller other than APIM
- [ ] Rate limit and quota set for the expected agent load
- [ ] Smoke test passes in CI; dashboard shows calls per tool and per caller
- [ ] Data owner has signed off on exposing these fields to LLM context

## Operational rules (things that break MCP)

- **Never read `context.Response.Body` in an MCP server policy.** It buffers the response and breaks MCP streaming.
- If diagnostics log payloads at **global** scope, set **Frontend Response payload bytes = 0**. Enable payload logging per API if needed.
- APIM MCP servers built from REST APIs expose **tools only**. MCP resources and prompts aren't supported.
- APIM MCP features aren't available in **workspaces**.

## Production hardening (next steps)

- **Private networking:** APIM in an internal VNet (or v2 with private endpoint) + backend private endpoint; public access only through Front Door/App Gateway with WAF if external clients need it.
- **Per-user data entitlements:** today the backend trusts the gateway. If row-level security matters (e.g. underwriters see only their cedents), forward the caller `oid` as a signed header or use on-behalf-of, and filter in the repository.
- **MCP auth discovery:** add a Protected Resource Metadata document (`/.well-known/oauth-protected-resource`) and reference it in the 401 `WWW-Authenticate` header so MCP clients can auto-discover the sign-in flow.
- **Observability:** attach an Application Insights logger to APIM; build a workbook for calls per tool, p95 latency, 4xx/5xx rate, top callers, throttled calls.
- **Write operations:** keep them on a separate MCP server with a stricter role, require client-side human approval, and make them idempotent (idempotency key header).
- **CI/CD:** lint the OpenAPI (Spectral rule: every operation has `operationId`, `summary`, `description`), `bicep build`, `what-if`, deploy, then smoke test.
