# DevBrain

An Azure-native remote MCP server built on ASP.NET Core, Azure Container Apps, and Cosmos DB. DevBrain gives AI tools persistent, shared access to developer knowledge across projects and clients.

DevBrain uses the official [Model Context Protocol (MCP) C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) and implements the [2026-07-28 revision of the MCP specification](https://modelcontextprotocol.io/specification/2026-07-28). The protocol revision is intentionally pinned here: informal references to “MCP v2” can otherwise be confused with the C# SDK’s own 2.x package version.

## The Problem

Every AI tool starts from zero. You paste the same sprint doc into Claude, copy architecture notes into Copilot, re-explain project state to Cursor. Each tool is an island. Your knowledge lives in scattered markdown files, and every conversation begins with a 6,000-character upload ritual.

DevBrain eliminates this. Deploy once, point any MCP client at the endpoint, and every AI tool you use shares the same persistent knowledge store.

## Why DevBrain over alternatives

**One instance. Every project. Any AI tool.**

Deploy DevBrain once and every project you work on shares the same knowledge store. Load context from multiple projects in a single session — no workspace switching, no separate deployments, no file uploads.

```
# Morning session — three projects, three tool calls
GetDocument(key="acme-platform:state:current", project="acme-platform")
GetDocument(key="devbrain:state:current", project="devbrain")
GetDocument(key="client-abc:state:current", project="client-abc")
```

Compare that to alternatives:

- **Serena** — per-repo MCP server, requires workspace switching between projects
- **Claude Project Knowledge** — manual file uploads, single project scope, resets between sessions
- **Local markdown files** — not shared across AI tools, no persistence

DevBrain is the only approach that gives every AI tool (Claude, Copilot, Codex, Cursor) shared persistent access across all your projects from a single deployed endpoint.

## How It Works

```
┌──────────────────┐   ┌──────────────────┐   ┌──────────────────┐
│      Claude      │   │     ChatGPT      │   │ VS Code, Codex,  │
│ apps, Claude Code│   │                  │   │ OpenCode, others │
└─────────┬────────┘   └─────────┬────────┘   └─────────┬────────┘
          │                      │                      │
          └──────────────────────┼──────────────────────┘
                                 │                 ┌──────────────────────┐
                                 │◄── sign-in ────►│  Microsoft Entra ID  │
                                 │                 └──────────────────────┘
                                 │  MCP (Streamable HTTP), Entra access token
                        ┌────────▼─────────┐
                        │   Front Door     │ ← Optional: WAF in front of your host name
                        └────────┬─────────┘
                        ┌────────▼─────────┐
                        │ Container Apps   │ ← ASP.NET Core + MCP SDK
                        │  (DevBrain 3.0)  │   Validates Microsoft Entra tokens
                        └────────┬─────────┘
                                 │  Managed Identity
                        ┌────────▼─────────┐
                        │    Cosmos DB     │
                        │     (NoSQL)      │
                        └──────────────────┘
```

Clients sign in to Microsoft Entra ID directly. DevBrain tells them where to sign in and validates the access token on every request. It doesn't issue tokens or hold a client secret.

### Hosting defaults

The MCP transport is stateless, so requests do not require session affinity or a distributed protocol-state cache. The template therefore does not provision Redis. It exposes a separate anonymous `/healthz` process/readiness endpoint rather than treating MCP JSON-RPC traffic as a health probe.

| Setting | Default |
|---------|---------|
| Container Apps replicas | Minimum `0`, maximum `3` |
| Container resources | `0.5` vCPU, `1 GiB` memory |
| Public endpoint rate limit | `120` requests per `60` seconds per replica and authenticated object ID (IP fallback) |
| Request body limit | `4 MiB` |
| CORS | Disabled; configure explicit origins only when a browser client requires them |
| Public edge | Your own host name, bound to the Container App or published through an existing Front Door profile with a WAF |

Minimum replicas are a latency/cost choice. This repository defaults to zero; latency-sensitive interactive deployments should consider one or more warm replicas, consistent with [Microsoft’s stateless MCP hosting guidance](https://techcommunity.microsoft.com/blog/appsonazureblog/mcp-just-went-stateless-%E2%80%94-what-the-2026-spec-changes-about-scaling-on-app-servic/4530222).

## Prerequisites

- An Azure subscription where you can create resources and role assignments (Owner, or Contributor + User Access Administrator)
- Permission to create app registrations in the Entra tenant whose users will sign in (Application Developer or higher), and to assign users to an enterprise application. `azd provision` creates the registrations as you.
- A host name for DevBrain on a domain that's [verified in that Entra tenant](https://learn.microsoft.com/entra/identity/users/domains-manage), for example `devbrain.contoso.com`. Entra requires it; see [Authentication](#authentication).
- [Azure Developer CLI (`azd`)](https://learn.microsoft.com/azure/developer/azure-developer-cli/install-azd)
- [Azure CLI (`az`)](https://learn.microsoft.com/cli/azure/install-azure-cli), used for the Entra and verification commands below
- [PowerShell 7 (`pwsh`)](https://learn.microsoft.com/powershell/scripting/install/installing-powershell), which runs the cross-platform post-provision hook
- [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0)

Docker isn't required locally, because `azd` builds the container image remotely in Azure Container Registry.

## Deploy

DevBrain is single-tenant: one deployment serves one Entra tenant. These steps take a fresh tenant from nothing to a working MCP endpoint. The Entra setup follows Microsoft's guide, [Secure a Model Context Protocol server with Microsoft Entra ID](https://learn.microsoft.com/entra/agent-id/secure-mcp-server-with-entra-id).

Decide the public host name first. The examples use `devbrain.contoso.com`, which makes the MCP URL `https://devbrain.contoso.com/mcp`.

### 1. Provision

```powershell
azd init -t Ignite-Solutions-Group/devbrain
azd auth login --tenant-id <tenant-guid>
azd env new <env-name>                        # e.g. devbrain-prod; drives resource naming
azd env set CUSTOM_DOMAIN_NAME devbrain.contoso.com
azd provision
```

`azd provision` creates the Container App and its environment, Azure Container Registry, Cosmos DB, and Log Analytics with Application Insights, along with the managed-identity role assignments. There are no secrets to supply: the server holds none.

It also creates two Entra app registrations, through the [Microsoft Graph Bicep extension](https://learn.microsoft.com/graph/templates/bicep/overview-bicep-templates-for-graph):

| Registration | What it is |
|--------------|------------|
| `DevBrain (<env-name>)` | The server. Its Application ID URI is the MCP URL, and it defines the `documents.readwrite` scope and the `DevBrain.User` app role. It has no secret and no redirect URI, and its enterprise application requires user assignment. |
| `DevBrain MCP Client (<env-name>)` | A public client with no secret that every MCP client signs in through. MCP clients can't register themselves with Entra, so you give them this registration's client ID. It's pre-authorized for the scope, so users aren't asked to consent. |

The client registration starts with the redirect URIs for Claude (`https://claude.ai/api/mcp/auth_callback`), VS Code (`http://127.0.0.1:33418/`), and clients that receive the sign-in on a local `/callback` address, such as OpenCode and `scripts/get-access-token.ps1` (`http://localhost/callback`). It also includes a bare `http://localhost` for clients that listen on the loopback root. To add others, such as the callback URL ChatGPT shows for its app, set them before provisioning and provision again whenever the list changes:

```powershell
azd env set ENTRA_CLIENT_REDIRECT_URIS "https://chatgpt.com/connector/oauth/<id>"   # comma-separated
```

Add redirect URIs this way rather than in the portal. The template owns both registrations, so the next provision resets what it manages: the client's redirect URIs, and the server's Application ID URI, scope, app role, and pre-authorized client. Role assignments on the enterprise application are yours and are left alone.

The post-provision hook finalizes the Container App's Cosmos DB data-role assignment. It retries while a newly created managed identity propagates through Entra, so the first deployment doesn't need a manual second provision. It's safe to rerun.

The registrations are created in the tenant of the Azure subscription. `azd provision --preview` doesn't list them, because the preview only covers Azure resources. To use registrations you create yourself, or a different tenant, see [Managing the Entra registrations yourself](#managing-the-entra-registrations-yourself).

### 2. Choose who can connect

Entra ID → **Enterprise applications** → `DevBrain (<env-name>)` → **Users and groups** → **Add user/group** → select the people or security groups (group assignment requires Entra ID P1 or higher) → role **DevBrain User**.

Nobody can sign in until they're assigned. A role change takes effect when a client's current access token expires. Entra access tokens last about an hour by default.

### 3. Point the host name at DevBrain

Either publish through Azure Front Door (see [Optional: Azure Front Door](#optional-azure-front-door), and set its values before `azd provision`), or [bind the host name to the Container App](https://learn.microsoft.com/azure/container-apps/custom-domains-managed-certificates) with a managed certificate.

If you bind it to the Container App, record the certificate afterwards. Provisioning replaces the app's ingress settings, so without this the next `azd provision` or `azd up` removes the binding:

```powershell
$certificateId = az containerapp hostname list --name <container-app> --resource-group <resource-group> --query "[?name=='devbrain.contoso.com'].certificateId | [0]" -o tsv
azd env set CUSTOM_DOMAIN_CERTIFICATE_ID $certificateId
```

### 4. Deploy the server

```powershell
azd deploy
```

After the first deployment, `azd up` (provision + deploy) is fine for later updates.

### 5. Verify

```powershell
$url = azd env get-value DEVBRAIN_PUBLIC_URL
Invoke-RestMethod "$url/healthz"                                  # status: healthy
Invoke-RestMethod "$url/.well-known/oauth-protected-resource"     # resource is your MCP URL; authorization_servers is your Entra tenant
azd env get-value ENTRA_MCP_CLIENT_ID                             # the client ID your MCP clients use
```

To check the sign-in before you configure a client, get a token the way a client does and list the tools. A browser opens for the Entra sign-in:

```powershell
$token = ./scripts/get-access-token.ps1 -TenantId (azd env get-value ENTRA_TENANT_ID) -ClientId (azd env get-value ENTRA_MCP_CLIENT_ID) -McpUrl "$url/mcp"
$headers = @{ Authorization = "Bearer $token"; Accept = 'application/json, text/event-stream'; 'MCP-Protocol-Version' = '2025-06-18' }
Invoke-WebRequest "$url/mcp" -Method Post -Headers $headers -ContentType 'application/json' -Body '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}' | Select-Object -ExpandProperty Content
```

Then connect a client (see [Configure Your MCP Client](#configure-your-mcp-client)) at `$url/mcp` (also available as `azd env get-value DEVBRAIN_MCP_URL`). The client opens an Entra sign-in, and every write records the signed-in user's UPN in `updatedBy`.

### Managing the Entra registrations yourself

Create the registrations by hand when the identity that runs `azd provision` can't create app registrations, when users sign in from a tenant other than the subscription's, or when you're keeping a registration from DevBrain 2.x. Then tell the template to use yours, and it creates none:

```powershell
azd env set ENTRA_CLIENT_ID <devbrain-server-app-client-id>
azd env set ENTRA_TENANT_ID <tenant-guid>     # only when it isn't the subscription's tenant
```

#### The DevBrain server registration

This registration represents the DevBrain server. It has no client secret and no redirect URI.

**Portal:** Entra ID → App registrations → New registration

| Setting | Value |
|---------|-------|
| Name | `DevBrain` (any name works) |
| Supported account types | **Accounts in this organizational directory only** (single tenant). Don't pick a multi-tenant option. |
| Redirect URI | Leave blank |

Then, on the new registration:

1. Copy the **Application (client) ID** and **Directory (tenant) ID** from the Overview page.
2. **Manifest** → set `requestedAccessTokenVersion` (under `api`) to `2`, and save. DevBrain accepts v2 access tokens only, and some tenants require this before they allow the next step.
3. **Expose an API** → **Application ID URI** → **Add**, and set it to the MCP URL, `https://devbrain.contoso.com/mcp`, with no trailing slash. Entra rejects the URI unless the domain is verified in the tenant.
4. **Expose an API** → **Add a scope**: scope name **`documents.readwrite`**, who can consent **Admins only**, and any display names and descriptions.
5. **App roles** → **Create app role**: display name `DevBrain User`, allowed member types **Users/Groups**, value **`DevBrain.User`**, enabled. `/mcp` rejects any caller without this role.

Keep this registration a pure API: don't add redirect URIs or a client secret to it. Clients sign in through the separate client registration.

#### The MCP client registration

Every MCP client signs in through this one public client registration. It has no secret.

**Portal:** Entra ID → App registrations → New registration, named `DevBrain MCP Client`, single tenant.

1. **Authentication** → **Add a platform** → **Mobile and desktop applications**, and add the redirect URI of each client you plan to use. Don't add them under **Web**: Entra then expects a client secret.

   | Client | Redirect URI |
   |--------|--------------|
   | Claude (claude.ai, desktop, mobile, Claude Code) | `https://claude.ai/api/mcp/auth_callback` |
   | OpenCode and `scripts/get-access-token.ps1` | `http://localhost/callback` |
   | Clients that listen on the loopback root | `http://localhost` |
   | VS Code / GitHub Copilot | `http://127.0.0.1:33418/`. The portal's redirect URI box rejects it, so add it in the registration's **Manifest**. |
   | ChatGPT / Codex app | The **Callback URL** ChatGPT shows when you create the app, of the form `https://chatgpt.com/connector/oauth/<id>`. Each ChatGPT app has its own. |
   | Codex CLI | The URI Entra names when the first sign-in fails, of the form `http://127.0.0.1:<port>/callback/<id>`. Add it in the **Manifest**. |

   Entra ignores the port on `http://localhost` redirect URIs, so clients that listen on a random port work.
2. Copy this registration's **Application (client) ID**. It's the client ID your MCP clients use.
3. Back on the **DevBrain** registration: **Expose an API** → **Add a client application**, paste the client app's ID, and tick the `documents.readwrite` scope. Pre-authorizing the client means users aren't asked to consent.

**Azure CLI equivalent of both registrations:**

```powershell
az login --tenant <tenant-guid>
$mcpUrl = 'https://devbrain.contoso.com/mcp'
$scopeId = [guid]::NewGuid().ToString()

# The DevBrain server registration
$api = az ad app create --display-name DevBrain --sign-in-audience AzureADMyOrg | ConvertFrom-Json
az ad sp create --id $api.appId | Out-Null   # creates the enterprise application used for role assignment
@{
    identifierUris = @($mcpUrl)
    api = @{
        requestedAccessTokenVersion = 2
        oauth2PermissionScopes = @(@{
            id = $scopeId; value = 'documents.readwrite'; type = 'Admin'; isEnabled = $true
            adminConsentDisplayName = 'Read and write DevBrain documents'
            adminConsentDescription = 'Read and write DevBrain documents as the signed-in user.'
            userConsentDisplayName = 'Read and write DevBrain documents'
            userConsentDescription = 'Read and write DevBrain documents on your behalf.'
        })
    }
    appRoles = @(@{
        id = [guid]::NewGuid().ToString(); value = 'DevBrain.User'; isEnabled = $true
        displayName = 'DevBrain User'; description = 'Can connect to DevBrain'; allowedMemberTypes = @('User')
    })
} | ConvertTo-Json -Depth 6 | Set-Content api.json
az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$($api.id)" --headers 'Content-Type=application/json' --body '@api.json'

# The public client registration that MCP clients sign in through
$client = az ad app create --display-name 'DevBrain MCP Client' --sign-in-audience AzureADMyOrg `
    --public-client-redirect-uris 'http://localhost/callback' 'http://localhost' 'http://127.0.0.1:33418/' 'https://claude.ai/api/mcp/auth_callback' | ConvertFrom-Json
az ad sp create --id $client.appId | Out-Null

# Pre-authorize the client for the scope
@{ api = @{ preAuthorizedApplications = @(@{ appId = $client.appId; delegatedPermissionIds = @($scopeId) }) } } |
    ConvertTo-Json -Depth 6 | Set-Content preauthorize.json
az rest --method PATCH --uri "https://graph.microsoft.com/v1.0/applications/$($api.id)" --headers 'Content-Type=application/json' --body '@preauthorize.json'
Remove-Item api.json, preauthorize.json

$api.appId      # ENTRA_CLIENT_ID for azd
$client.appId   # the client ID your MCP clients use
```

Then assign the **DevBrain User** role to people on the server registration's enterprise application (deploy step 2). Recommended: on that enterprise application, set **Properties** → **Assignment required?** to **Yes**, so Entra stops unassigned users at sign-in.

### Optional: Azure Front Door

DevBrain can publish through an Azure Front Door Standard or Premium profile you already have. The template adds a dedicated endpoint, route, origin, custom domain with a managed certificate, and a WAF policy to that profile. It doesn't change the profile's existing routes, WAF policies, or security policies. Set these values before `azd provision`:

```powershell
azd env set FRONT_DOOR_PROFILE_NAME <front-door-profile>
azd env set FRONT_DOOR_RESOURCE_GROUP <front-door-resource-group>
azd env set FRONT_DOOR_SUBSCRIPTION_ID <subscription-id>  # only when the profile is in another subscription
azd env set DNS_ZONE_NAME contoso.com                     # optional: Azure DNS zone that hosts the domain
azd env set DNS_ZONE_RESOURCE_GROUP <dns-zone-resource-group>
azd env set DNS_ZONE_SUBSCRIPTION_ID <subscription-id>    # only when the zone is in another subscription
azd env set FRONT_DOOR_ALLOWED_COUNTRIES US               # optional: comma-separated country allow list
azd env set FRONT_DOOR_SKU Premium_AzureFrontDoor         # only for a Premium profile
azd provision
```

The Front Door profile and DNS zone can be in other subscriptions of the same tenant. The Front Door resource group and subscription default to DevBrain's own, and the DNS zone's default to the Front Door profile's. The identity that runs `azd provision` needs to be able to deploy into each of those resource groups.

Front Door serves the host name in `CUSTOM_DOMAIN_NAME`. With `DNS_ZONE_NAME` set, provisioning creates the CNAME and the `_dnsauth` validation TXT record. Without it, create both records yourself, using the `FRONT_DOOR_ENDPOINT_HOST_NAME` and `FRONT_DOOR_DOMAIN_VALIDATION_TOKEN` outputs. Front Door issues the managed certificate after it validates the domain, which can take several minutes.

To move an existing deployment behind Front Door, keep its host name and repoint the DNS record at Front Door. As soon as provisioning finishes, the app rejects MCP traffic that doesn't come through Front Door.

The WAF policy uses custom rules only, so it works on the Standard tier:

| Rule | Behavior |
|------|----------|
| Country allow list | Blocks clients outside `FRONT_DOOR_ALLOWED_COUNTRIES` when set |
| Path allow list | Blocks anything other than `/mcp`, `/.well-known/*`, and `/healthz` |
| Overall rate limit | `1000` requests per five minutes per client IP |

With Front Door enabled, the app also sets `FrontDoor__Id` to the profile's ID and rejects any request without the matching `X-Azure-FDID` header. As a result, the `*.azurecontainerapps.io` host name can't be used to bypass the WAF. `/healthz` stays open for Container Apps health probes.

Front Door returns `504` when the origin doesn't respond within the profile's origin response timeout. With the default of zero minimum replicas, the first request after an idle period waits for a container to start, which can take 30 seconds or more. If the profile's timeout is close to or shorter than that, the first call can fail while later calls succeed. Set the timeout to at least 60 seconds (the allowed range is 16–240), or set `containerAppMinReplicas` to `1` in `infra/main.bicep`. The timeout is a profile-wide setting that also applies to the profile's other sites, and the template doesn't change it. To check the current value and raise it:

```powershell
az afd profile show --subscription <subscription-id> --resource-group <front-door-resource-group> --profile-name <front-door-profile> --query originResponseTimeoutSeconds
az afd profile update --subscription <subscription-id> --resource-group <front-door-resource-group> --profile-name <front-door-profile> --origin-response-timeout-seconds 60
```

A write that returned `504` might still have been applied. Before retrying an `AppendDocument`, which isn't idempotent, check the document with `GetDocumentMetadata` or `CompareDocument`.

## First Run

After a fresh deployment, seed the shared usage guide so any AI tool connecting to the new instance knows how to use DevBrain.

1. Edit the **Known Projects** list in [`docs/seed/ref-devbrain-usage.md`](docs/seed/ref-devbrain-usage.md) to name your organization's projects.
2. From any connected MCP client (for example, Claude Code running in a clone of this repo), ask:

   > Read `docs/seed/ref-devbrain-usage.md` and store it in DevBrain with `UpsertDocument`, key `ref:devbrain-usage`, project `default`, tags `meta`, `instructions`, `usage`.

Re-running is safe because every upsert is a full overwrite. Seeding goes through a signed-in client because every DevBrain tool call requires an Entra access token with the `DevBrain.User` role.

## Upgrading from 2.x

DevBrain 3.0 removes its built-in OAuth server. Clients now sign in to Entra directly, so every client has to be re-added with a client ID. Documents carry over unchanged. On an existing 2.x environment:

1. **Host name.** If the deployment uses the default `*.azurecontainerapps.io` host name, pick a host name on a domain verified in your tenant. Entra requires it for the Application ID URI. After step 3 below, point it at DevBrain (deploy step 3).
2. **Entra.** Choose one:
   - **Keep the existing registration.** `ENTRA_CLIENT_ID` is already set in the azd environment, so the template leaves Entra alone. On the existing DevBrain registration, set the token version to `2`, set the Application ID URI, and add the `documents.readwrite` scope. Then create the client registration and pre-authorize it. [Managing the Entra registrations yourself](#managing-the-entra-registrations-yourself) has each step. The `DevBrain.User` role and its assignments stay as they are.
   - **Let the template create new ones.** Run `azd env set ENTRA_CLIENT_ID ""`. Provisioning then creates both registrations in the subscription's tenant and points the server at that tenant, whatever `ENTRA_TENANT_ID` holds. You then assign people the **DevBrain User** role on the new enterprise application (deploy step 2). Delete the old registration during cleanup.
3. **Deploy before you provision.** Run `azd deploy` first, then `azd env set CUSTOM_DOMAIN_NAME <host>` if it isn't set, then `azd provision`. If the host name is bound directly to the Container App rather than served by Front Door, set `CUSTOM_DOMAIN_CERTIFICATE_ID` before that provision (deploy step 3), or the provision removes the binding. Don't run `azd up` or `azd provision` first: provisioning removes settings the 2.x image needs to start, so a 2.x revision created by it never becomes healthy. The 2.x revision keeps answering for about a minute after `azd deploy` finishes, while the new revision takes over.
4. **Clients.** Remove DevBrain from each MCP client and add it again with the client ID (see [Configure Your MCP Client](#configure-your-mcp-client)). In Claude Code, remove the 2.x server entry and add nothing: the Claude connector covers it. Tokens issued by 2.x stop working as soon as 3.0 is deployed.
5. **Cleanup.** Provisioning is incremental, so it doesn't delete what it no longer manages. Once clients are connected, delete:
   - the `kvdevbrain<token>` Key Vault. It has purge protection, so it stays soft-deleted for 90 days.
   - the `sadevbrain<token>` storage account
   - the `oauth_state` container in the Cosmos DB `devbrain` database
   - on the 2.x DevBrain app registration, the client secret and the **Web** redirect URI ending in `/callback`, or the whole registration if the template created new ones

You can also clear the azd values that 3.0 no longer reads: `ENTRA_CLIENT_SECRET`, `JWT_SIGNING_SECRET`, `OAUTH_ACCESS_TOKEN_LIFETIME_MINUTES`, and `OAUTH_REFRESH_REPLAY_LIFETIME_MINUTES`.

To upgrade from 1.x (Azure Functions), move to 2.1 first by following the [2.1.0 README](https://github.com/Ignite-Solutions-Group/devbrain/blob/v2.1.0/README.md#upgrading-from-1x-azure-functions).

## Operating notes

- **Nothing to rotate.** The server holds no client secret or signing key. It validates tokens with the signing keys Entra publishes.
- **Removing access.** Remove a user's `DevBrain User` assignment in Entra. Their client keeps working until its current access token expires, about an hour by default. To cut a user off at the next token refresh, also revoke their sign-in sessions in Entra.
- **Cold starts.** The template defaults to zero minimum replicas, so the first request after an idle period waits for a container to start. Set `containerAppMinReplicas` to `1` in `infra/main.bicep` if interactive latency matters more than idle cost. Behind Front Door, keep the profile's origin response timeout longer than a cold start, or that first request can return `504` (see [Optional: Azure Front Door](#optional-azure-front-door)).
- **Cost profile.** The main fixed costs are Cosmos DB, which uses standard provisioned throughput by default, and the Basic Azure Container Registry. Container Apps compute scales to zero by default. Check the Cosmos throughput settings against your budget before a long-running trial.
- **Serverless Cosmos DB.** If the subscription's one free-tier Cosmos account is already in use, run `azd env set COSMOS_SERVERLESS true` before the first `azd provision`. Cosmos DB then bills per request and per GB stored, which is usually far cheaper for a small team's knowledge store, at the cost of no throughput or latency guarantees. Cosmos DB fixes the capacity mode when it creates the account, so set this before the first provision.

## Configure Your MCP Client

Every client needs two values: the MCP URL (`azd env get-value DEVBRAIN_MCP_URL`) and the client ID of the **DevBrain MCP Client** registration (`azd env get-value ENTRA_MCP_CLIENT_ID`). The client ID isn't a secret. No client needs a client secret, an API key, or a local proxy.

Each client's redirect URI must be on that registration. If sign-in fails with a redirect URI error from Entra (`AADSTS50011`), add the URI the error shows: through `ENTRA_CLIENT_REDIRECT_URIS` and `azd provision` when the template created the registration, or under **Mobile and desktop applications** in the portal when you manage it yourself. The portal rejects `http://127.0.0.1` URIs, so add those in the registration's **Manifest**.

### Claude (claude.ai, desktop, mobile, and Claude Code)

Add a custom connector with the MCP URL. Open **Advanced settings**, enter the client ID, and leave the client secret empty. Then connect and sign in.

The connector belongs to your Claude account, so every Claude client signed in to that account uses it, Claude Code included. There's nothing to add in the Claude Code CLI.

### ChatGPT / Codex app

Create an app with the MCP URL and **OAuth** authentication. In **Advanced settings**, choose a user-defined OAuth client, enter the client ID, and leave the client secret empty. ChatGPT generates a **Callback URL** when the app is created, of the form `https://chatgpt.com/connector/oauth/<id>`. It's specific to that app, so an app you delete and create again gets a new one. Add it to the client registration as a redirect URI before you sign in, and remove the URIs of apps you've deleted.

### VS Code / GitHub Copilot

Add the server to `mcp.json` (**MCP: Open User Configuration**):

```json
{
  "servers": {
    "devbrain": {
      "type": "http",
      "url": "https://devbrain.contoso.com/mcp",
      "oauth": {
        "clientId": "<CLIENT_ID>"
      }
    }
  }
}
```

Start the server from `mcp.json` and sign in. VS Code receives the sign-in on `http://127.0.0.1:33418/`, which the template registers. If Entra reports a redirect URI mismatch, add the URI it names. The portal's redirect URI box doesn't accept `http://127.0.0.1` URIs; `ENTRA_CLIENT_REDIRECT_URIS` and the registration's manifest do.

### OpenCode

Add the server to `opencode.json`:

```json
{
  "mcp": {
    "servers": {
      "devbrain": {
        "type": "remote",
        "url": "https://devbrain.contoso.com/mcp",
        "oauth": {
          "client_id": "<CLIENT_ID>",
          "redirect_uri": "http://localhost:19876/callback",
          "callback_port": 19876
        }
      }
    }
  }
}
```

Then run `opencode mcp auth devbrain` and sign in. The `redirect_uri` matters: OpenCode's default callback isn't on the client registration, and `http://localhost/callback` on any port is. Older OpenCode configurations put the server directly under `mcp` and name the keys `clientId`, `redirectUri`, and `callbackPort`.

### Codex CLI

Add the server to `~/.codex/config.toml`:

```toml
[mcp_servers.devbrain]
url = "https://devbrain.contoso.com/mcp"
scopes = ["https://devbrain.contoso.com/mcp/documents.readwrite"]

[mcp_servers.devbrain.oauth]
client_id = "<CLIENT_ID>"
callback_port = 9876
```

`scopes` is the MCP URL followed by `/documents.readwrite`, so the host name appears in both `url` and `scopes`. Then run `codex mcp login devbrain`. Codex receives the sign-in on `http://127.0.0.1:<callback_port>/callback/<id>`, where the ID is one Codex derives for this server, so the URI can't be registered ahead of time. The first sign-in fails with `AADSTS50011`. Add the URI that error names to the client registration and sign in again. Keep `callback_port` set, so the URI stays the same.

### Other clients

Any MCP client that supports OAuth with a pre-registered client ID can connect. Give it the MCP URL and the client ID, and add its redirect URI to the client registration. Clients that only support Dynamic Client Registration can't sign in, because Entra doesn't offer it.

## Session Startup / AGENTS.md

DevBrain is only as useful as the context your AI tools actually load. The recommended pattern is a small `AGENTS.md` file at the repo root that tells any AI tool how to pull context from DevBrain at the start of a session.

**Why AGENTS.md:** GitHub Copilot, Cursor, and Codex all read `AGENTS.md`. Claude Code reads `CLAUDE.md` but can `@import` other files — so a one-line `@AGENTS.md` in `CLAUDE.md` keeps a single source of truth across every tool.

### `AGENTS.md`

```markdown
## DevBrain Session Startup

At the start of every session, load project context from DevBrain:

1. GetDocument(key="{your-project}:state:current", project="{your-project}")
2. If a sprint is active: GetDocument(key="{your-project}:sprint:{sprint-name}", project="{your-project}")

Before ending a session, write back any significant changes:
- UpsertDocument key="{your-project}:state:current" if project state changed
- UpsertDocument key="{your-project}:sprint:{name}" if sprint progress changed

Every key starts with the project name, and every call also passes the project.

DevBrain is the canonical source of truth. Do not ask the user to upload
files or paste context — read it directly from DevBrain.
```

### `CLAUDE.md`

```markdown
@AGENTS.md
```

New to a project? See [docs/project-init.md](docs/project-init.md) for the recommended first documents to seed.

## Tools Reference

All tools accept an optional `project` parameter (defaults to `"default"`) to isolate documents by project.

| Tool | Inputs | Purpose |
|------|--------|---------|
| `UpsertDocument` | `key` (required), `content` (required), `tags`, `project` | Create or replace a document by key |
| `AppendDocument` | `key` (required), `content` (required), `separator`, `tags`, `project` | Append content to an existing document (or create it). Server-side concatenation; tag union. |
| `UpsertDocumentChunked` | `key` (required), `content` (required), `chunkIndex` (required), `totalChunks` (required), `tags`, `project` | Upload a document in multiple chunks when it is too large to emit in a single LLM turn. |
| `GetDocument` | `key` (required), `project` | Retrieve a document by key. The body is in the `text` field of the result |
| `GetDocumentMetadata` | `key` (required), `project` | Retrieve document metadata (tags, timestamps, contentHash, contentLength) without the content body |
| `CompareDocument` | `key` (required), `content` or `contentHash` (one required), `project` | Check whether candidate content matches a stored document by SHA-256 hash |
| `PreviewEditDocument` | `key` (required), `oldText` (required), `newText` (required), `expectedOccurrences`, `caseSensitive`, `project` | Preview a literal text replacement without writing; returns match count, before/after preview, and the current content hash |
| `ApplyEditDocument` | `key` (required), `oldText` (required), `newText` (required), `expectedContentHash` (required), `expectedOccurrences`, `caseSensitive`, `project` | Apply a literal text replacement only if the document still matches the preview hash |
| `EditTags` | `key` (required), `add`, `remove`, `project` | Add and/or remove tags on a document without re-emitting content. A tag in both `add` and `remove` is rejected. |
| `ListDocuments` | `prefix`, `project` | List document keys, optionally filtered by prefix |
| `SearchDocuments` | `query` (required), `project` | Substring search across keys and content |
| `DeleteDocument` | `key` (required), `project` | Delete a document by key. Idempotent on missing keys. |

### Editing Documents Safely

DevBrain still stores documents as whole values, but it now supports a safe two-step edit flow for exact text changes:

1. Call `PreviewEditDocument` with the literal `oldText` and `newText`
2. Inspect the returned `matchCount`, preview snippets, and `currentContentHash`
3. Call `ApplyEditDocument` with the same edit inputs and `expectedContentHash`

Why two steps:

- **Ambiguity guard.** Preview refuses edits when the number of matches differs from `expectedOccurrences` (defaults to `1`).
- **Concurrency guard.** Apply fails if the stored content hash changed after preview, preventing stale overwrites.
- **Agent-friendly ergonomics.** Exact snippet replacement is more reliable than offsets or regex for most AI callers.

Example:

```text
PreviewEditDocument(
  key="devbrain:state:current",
  project="devbrain",
  oldText="Status: draft",
  newText="Status: in progress"
)
```

```text
ApplyEditDocument(
  key="devbrain:state:current",
  project="devbrain",
  oldText="Status: draft",
  newText="Status: in progress",
  expectedContentHash="<hash from preview>"
)
```

### Editing Tags Without Re-Upserting

`EditTags` applies a tag diff to a document, leaving `content` untouched. Pass `add` and/or `remove` as disjoint lists — a tag that appears in both is rejected. Already-present tags in `add` are no-ops; absent tags in `remove` are silently ignored (idempotent). Both lists empty returns a "nothing to do" message without a write.

```text
EditTags(
  key="ref:devbrain-usage",
  project="default",
  add=["workflow"],
  remove=["draft"]
)
```

Use `EditTags` whenever you only need to adjust tag metadata — it avoids the overhead of sending the entire document body through `UpsertDocument`.

### When to use Append vs Chunked

Both tools exist to work around the LLM-client per-turn output budget, but they solve different problems:

- **`AppendDocument`** — for **growing logs** (session history, decision logs, audit trails). Each call adds a short entry to a document whose existing body the caller doesn't need to re-emit. Concurrent appenders are serialized via Cosmos ETag concurrency with bounded retry.
- **`UpsertDocumentChunked`** — for **a single document that's too big to emit atomically**. Callers split the content across calls with `(chunkIndex, totalChunks)`; chunks may arrive out of order. The server concatenates on the final chunk and upserts the real key in one step. Abandoned uploads expire automatically.

Pick Append when the doc grows over time. Pick Chunked when you already have the whole thing and just can't fit it in one call.

## Key Conventions

Documents are organized by key prefix. These conventions are recommended but not enforced:

A key identifies one document across the whole store; `project` filters reads but isn't part of a document's identity. Start every project document's key with its project name (for example `acme-platform:state:current`), and still pass `project` on every call. Unprefixed keys belong to the `default` project, which holds general DevBrain material such as `ref:devbrain-usage`.

Keys use colon as the separator (e.g. `acme-platform:sprint:license-sync`). **Writes** (`UpsertDocument`, `AppendDocument`, `UpsertDocumentChunked`) reject keys containing `/` with a "did you mean" error suggesting the colon form. **Reads** (`GetDocument`, `ListDocuments`, `SearchDocuments`) and `DeleteDocument` continue to accept slash keys so legacy data and cleanup operations keep working.

| Prefix | Use |
|--------|-----|
| `{project}:sprint:{name}` | Sprint specs, e.g. `acme-platform:sprint:license-sync` |
| `{project}:state:current` | Current project state document |
| `{project}:arch:{name}` | Architecture docs |
| `{project}:decision:{name}` | Architecture decision records |
| `{project}:ref:{name}` | Project reference material, infra constants |
| `ref:{name}` | General DevBrain reference material in the `default` project |

## Local Development

1. Install the .NET 11 SDK and Azure CLI.

2. Sign in to Azure so `DefaultAzureCredential` can reach Cosmos DB:
   ```powershell
   az login
   ```
   Point local runs at a **dev** DevBrain environment, not production. Your identity needs **Cosmos DB Built-in Data Contributor** (a Cosmos SQL role assignment) on the account.

3. Configure the required settings with .NET user secrets. The server fails fast at startup if any of these is missing:
   ```powershell
   $p = 'src/DevBrain.Server'
   dotnet user-secrets --project $p set CosmosDb:AccountEndpoint 'https://<cosmos-account>.documents.azure.com:443/'
   dotnet user-secrets --project $p set OAuth:BaseUrl 'http://localhost:5000'
   dotnet user-secrets --project $p set OAuth:EntraTenantId '<tenant-guid>'
   dotnet user-secrets --project $p set OAuth:EntraClientId '<dev-devbrain-app-client-id>'
   ```

4. Run the server:
   ```powershell
   dotnet run --project src/DevBrain.Server
   ```
   The local MCP endpoint is `http://localhost:5000/mcp`, and `/healthz` is anonymous.

5. Call it with a token. An MCP client can't complete the sign-in against `localhost`, because Entra only issues tokens for the registration's Application ID URI, which is the dev environment's public MCP URL. The local server accepts any token issued for that registration, so get one and send it as a bearer token. `scripts/get-access-token.ps1` signs you in through the dev environment's MCP client registration, the way an MCP client does, and returns the access token:
   ```powershell
   $token = ./scripts/get-access-token.ps1 -TenantId '<tenant-guid>' -ClientId '<dev-mcp-client-id>' -McpUrl 'https://<dev-host>/mcp'
   $headers = @{ Authorization = "Bearer $token"; Accept = 'application/json, text/event-stream'; 'MCP-Protocol-Version' = '2025-06-18' }
   Invoke-WebRequest http://localhost:5000/mcp -Method Post -Headers $headers -ContentType 'application/json' -Body '{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}' | Select-Object -ExpandProperty Content
   ```
   The token lasts about an hour. Run the script again for a new one.

6. Run the tests. They use xUnit v3 on Microsoft.Testing.Platform, which `global.json` opts into:
   ```powershell
   dotnet test --solution devbrain.slnx
   ```

7. Optional dependency health checks from the repository root:
   ```powershell
   dotnet list devbrain.slnx package --vulnerable --include-transitive
   dotnet list devbrain.slnx package --outdated
   dotnet list devbrain.slnx package --deprecated --include-transitive
   ```

## Authentication

DevBrain is an OAuth 2.0 protected resource, and Microsoft Entra ID is its authorization server. The server doesn't run OAuth endpoints, issue tokens, or store anything about a sign-in.

1. A client calls `/mcp` without a token. DevBrain answers `401` with a `WWW-Authenticate` header that names its protected-resource metadata and the scope to request.
2. The client reads `/.well-known/oauth-protected-resource`, which names your Entra tenant as the authorization server.
3. The client signs the user in at Entra with the pre-registered client ID and PKCE, and gets an access token for DevBrain.
4. DevBrain validates the token on every request: Entra's signature, your tenant as issuer, the DevBrain registration as audience, the lifetime, the `documents.readwrite` scope, and the `DevBrain.User` app role.

Three things follow from using Entra directly:

- **A pre-registered client ID.** Entra doesn't support Dynamic Client Registration, so clients can't register themselves. One public client registration, shared by all your MCP clients, takes its place. Give each MCP server its own client registration rather than sharing one across servers, so a sign-in for one can't be used to reach another.
- **A verified host name.** Clients tell Entra which resource they want by its URL, and Entra only issues the token if that URL is the registration's Application ID URI. Entra accepts an `https` Application ID URI only on a domain verified in the tenant, which rules out the default `*.azurecontainerapps.io` host name.
- **Entra's token lifetimes.** Access tokens last about an hour by default, and Entra handles refresh. A role or assignment change takes effect when the current access token expires.

Every write operation records the authenticated user's Entra UPN in the `updatedBy` field.

The server reads the scope name from the `OAuth:Scope` setting, which defaults to `documents.readwrite`. The template always uses the default; change the setting only if you host the server yourself against a registration whose scope has another name.

The deployment is intentionally single-tenant: tokens from any other tenant are rejected. There is no application-level administrator role or maintenance endpoint; administration is performed through Azure and Entra control planes.

The scope is consentable by administrators only, and the MCP client registration is pre-authorized for it, so no other client application can get a DevBrain token through user consent. The server doesn't check which client application a token was issued to; restrict that in Entra by not granting the scope to other applications.

An ID token is never accepted in place of an access token. An app-only token (client credentials) is accepted only if it carries the `DevBrain.User` role. The role as documented allows users and groups only, so no application can get it unless you add **Applications** to the role's allowed member types and grant it. Writes made with such a token record the application's object ID in `updatedBy`.

Before 3.0, DevBrain ran its own OAuth server with Dynamic Client Registration in front of Entra. See [Upgrading from 2.x](#upgrading-from-2x).

## Client compatibility

DevBrain 3.0 changed how clients sign in, so the 2.x results no longer apply. This table records what has been checked against 3.0.

| Client | Sign-in | Status |
|--------|---------|--------|
| Claude (claude.ai, desktop, mobile, Claude Code) | Client ID | Confirmed on 3.0 with a claude.ai connector, including from Claude Code |
| ChatGPT / Codex app | Client ID | Confirmed on 3.0 with ChatGPT |
| VS Code / GitHub Copilot | Client ID | Confirmed on 3.0 with VS Code on Windows |
| OpenCode | Client ID | Confirmed on 3.0 with the `redirect_uri` shown above |
| Codex CLI | Client ID | Confirmed on 3.0, after registering the redirect URI its first sign-in names |
| Cursor | Client ID | Not validated |

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for guidelines, PR process, and local dev setup.

## License

[MIT](LICENSE) — Ignite Solutions Group
