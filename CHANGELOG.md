# Changelog

All notable changes to DevBrain are tracked in this file. Versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [3.0.0] — 2026-12-09

DevBrain 3.0 removes its built-in OAuth server. MCP clients now sign in to Microsoft Entra ID directly with a pre-registered client ID, and the server only validates the tokens Entra issues. It also moves to .NET 11 and version 2.4.1 of the MCP C# SDK. Documents carry over unchanged, but this is a breaking release: it needs Entra and host-name changes, and every client has to be re-added. Follow "Upgrading from 2.x" in the README, and note that it deploys before it provisions.

### Security

- Pinned `Microsoft.Bcl.Cryptography` to 11.0.1, which fixes CVE-2026-128145, a .NET denial-of-service vulnerability. `Microsoft.IdentityModel.Tokens` otherwise brings in 10.0.2, which is affected, and the server ships that assembly. The same advisory covers the .NET 11.0.0 runtime; `azd deploy` rebuilds the image on the current `aspnet:11.0` base image.

### Added

- `azd provision` creates both Entra app registrations (the DevBrain server and the public MCP client) through the Microsoft Graph Bicep extension, and outputs `ENTRA_TENANT_ID`, `ENTRA_SERVER_CLIENT_ID`, `ENTRA_MCP_CLIENT_ID`, `ENTRA_APPLICATION_ID_URI`, and `ENTRA_SCOPE`. The scope it defines needs administrator consent, and the MCP client is pre-authorized for it. `ENTRA_CLIENT_REDIRECT_URIS` adds client redirect URIs. `ENTRA_TENANT_ID` and `ENTRA_CLIENT_ID` are now optional; setting `ENTRA_CLIENT_ID` keeps registrations you manage yourself and creates none, which is what an upgraded 2.x environment does by default.
- Added `scripts/get-access-token.ps1`, which signs in through the MCP client registration and returns an access token for checking a deployment or calling a local server.
- Added an optional `CUSTOM_DOMAIN_CERTIFICATE_ID` azd value. When the host name is bound directly to the Container App, it declares the binding in the template so later provisions keep it.
- The server logs the reason when it rejects a bearer token, and which check failed when it refuses a caller with a valid token. An expired token is logged at information level. The token itself is never logged.
- When `Cors:AllowedOrigins` is set, the CORS policy now covers the protected-resource metadata as well as `/mcp`, and exposes the `WWW-Authenticate` header so a browser-based client can read the sign-in challenge.

### Changed

- **Breaking:** Replaced the self-hosted OAuth server (Dynamic Client Registration, `/register`, `/authorize`, `/callback`, `/token`, and DevBrain-issued tokens) with direct Microsoft Entra sign-in, following Microsoft's guide for securing an MCP server with Entra ID. `/.well-known/oauth-protected-resource` now names the Entra tenant as the authorization server, and the `401` challenge carries the fully qualified scope. The server validates Entra v2 access tokens for one tenant: signature, issuer, audience, lifetime, the `documents.readwrite` scope, and the `DevBrain.User` app role.
- **Breaking:** MCP clients need the client ID of a public client app registration, because Entra doesn't support Dynamic Client Registration. The README lists the redirect URI and setup for Claude, ChatGPT, VS Code, OpenCode, and Codex CLI.
- **Breaking:** `GetDocument` returns the document body in a `text` field instead of `content`, and no longer returns `id`. ChatGPT shows an empty result for a tool whose JSON has a top-level `content` field. The "did you mean" suggestion that `ListDocuments` and `SearchDocuments` return for a near-miss project name uses `text` too.
- **Breaking:** `UpsertDocument` returns the saved document's metadata (`key`, `project`, `tags`, `updatedAt`, `updatedBy`, `contentHash`, `contentLength`) instead of echoing the whole document back, matching `AppendDocument`.
- **Breaking:** `CUSTOM_DOMAIN_NAME` is now required. The DevBrain app registration's Application ID URI must be the MCP URL, and Entra only accepts an `https` Application ID URI on a domain verified in the tenant, so the default Container Apps host name can't be used.
- **Breaking:** The DevBrain app registration needs an Application ID URI, a `documents.readwrite` delegated scope, and `requestedAccessTokenVersion` 2. It no longer needs a client secret or a redirect URI.
- Access-token lifetime and refresh are now Entra's. A role or assignment change takes effect when the client's current access token expires, about an hour by default, where 2.x re-checked on its own ten-minute tokens.
- An app-only token is accepted if it carries the `DevBrain.User` role. The documented role allows users and groups only, so this is off unless you add applications to the role.
- Updated to .NET 11 (`net11.0`, C# 15, and the `11.0` SDK and ASP.NET Core container images) and `ModelContextProtocol.AspNetCore` 2.4.1.
- The Front Door WAF path allow list now permits only `/mcp`, `/.well-known/*`, and `/healthz`.
- Updated `Microsoft.Azure.Cosmos` to 3.65.0 and lifted the packages the server depends on indirectly to their current releases: `Microsoft.IdentityModel.*` 8.25.0, `Microsoft.Identity.Client` 4.93.0, `Azure.Core` 1.65.0, `OpenTelemetry` 1.21.0 with `Azure.Monitor.OpenTelemetry.Exporter` 1.10.0, `Microsoft.Extensions.AI.Abstractions` 11.1.0, `System.ClientModel` 1.17.0, `Microsoft.Bcl.HashCode` 6.0.0, and the 11.0.1 releases of `Microsoft.Bcl.AsyncInterfaces`, `System.Configuration.ConfigurationManager`, `System.Memory.Data`, and `System.Security.Cryptography.ProtectedData`. NuGet otherwise resolves the oldest version each package accepts. `OpenTelemetry.PersistentStorage.FileSystem` is held at 1.2.0, one release behind: with 1.3.0 the Azure Monitor exporter can't create its offline storage directory in the Linux container, so telemetry is dropped instead of buffered when ingestion is unreachable. The server no longer ships the 6.0.0 `System.Drawing.Common`, `System.Security.Permissions`, `System.Windows.Extensions`, and `Microsoft.Win32.SystemEvents` assemblies.

### Fixed

- Optional tool parameters can now be left out of a call. The server published them as required in `tools/list` and refused a call that omitted one, so a client had to send `null` for each. This affected `project` on every tool, `tags`, `prefix`, `separator`, `expectedOccurrences`, `caseSensitive`, `add`, `remove`, and the `content` and `contentHash` parameters of `CompareDocument`.

### Removed

- Removed the Key Vault, the storage account and its Data Protection key ring, and the Cosmos DB `oauth_state` container from the template. The server no longer holds a client secret, a signing key, or any sign-in state. Existing deployments keep these resources until you delete them.
- Removed the `ENTRA_CLIENT_SECRET`, `JWT_SIGNING_SECRET`, `OAUTH_ACCESS_TOKEN_LIFETIME_MINUTES`, and `OAUTH_REFRESH_REPLAY_LIFETIME_MINUTES` azd values, the matching `OAuth__*` and `DataProtection__*` settings, and the `OAUTH_REDIRECT_URI`, `KEY_VAULT_NAME`, `KEY_VAULT_URI`, and `AZURE_KEY_VAULT_NAME` outputs.
- Removed the Front Door WAF rate-limit rule for the OAuth endpoints, which no longer exist.
- Removed the `Azure.Extensions.AspNetCore.DataProtection.*`, `Microsoft.AspNetCore.DataProtection`, `Microsoft.IdentityModel.*`, and `System.Security.Cryptography.Xml` package references. Token validation uses `Microsoft.AspNetCore.Authentication.JwtBearer`.

### Upgrade notes

- On an existing 2.x environment, run `azd deploy` before `azd provision`. Provisioning removes settings the 2.x image needs to start, so `azd up` or `azd provision` first leaves a revision that never becomes healthy.
- Tokens issued by 2.x stop working as soon as 3.0 is deployed. Re-add DevBrain in each client with the client ID.

## [2.1.0] — 2026-10-20

DevBrain 2.1.0 adds optional publishing through a custom domain and an existing Azure Front Door profile, an opt-in serverless Cosmos DB mode, and fixes for first-time provisioning. It also picks up the fixes for five .NET denial-of-service advisories in `System.Security.Cryptography.Xml` and `System.Security.Cryptography.Pkcs`; redeploy with `azd deploy` to get them. Every new option is off unless you set it.

### Security

- Updated `System.Security.Cryptography.Xml` from 10.0.12 to 10.0.13, which also resolves `System.Security.Cryptography.Pkcs` to 10.0.13. This fixes CVE-2026-96958, CVE-2026-96959, and CVE-2026-96960 in Xml, and CVE-2026-84008 and CVE-2026-70162 in Pkcs, all .NET denial-of-service vulnerabilities. On 10.0.12, `dotnet restore` now fails, because NuGet audit warnings are treated as errors.
- The server doesn't ship its own copies of these assemblies. It loads them from the ASP.NET Core runtime in its `mcr.microsoft.com/dotnet/aspnet:10.0` base image, which has the fixes from runtime 10.0.13 (released 2026-10-13). An existing deployment gets them only when `azd deploy` rebuilds the image on that runtime.

### Added

- Added an opt-in `COSMOS_SERVERLESS` azd value (`cosmosServerless` Bicep parameter) that creates the Cosmos DB account in serverless mode. It defaults to `false`, so existing and new provisioned deployments are unchanged.
- Added an optional `CUSTOM_DOMAIN_NAME` that sets the OAuth issuer, protected-resource URL, redirect URI, and `AllowedHosts` from a public host name, replacing the manual `main.bicep` edits the README previously described.
- Added optional publishing through an existing Azure Front Door Standard/Premium profile (`FRONT_DOOR_PROFILE_NAME`, `FRONT_DOOR_RESOURCE_GROUP`, `FRONT_DOOR_SKU`), with a dedicated endpoint, route, managed-certificate custom domain, and custom-rule WAF policy. The WAF includes a path allow list, per-IP rate limits for the OAuth endpoints and overall traffic, and an optional country allow list (`FRONT_DOOR_ALLOWED_COUNTRIES`). With `DNS_ZONE_NAME`, provisioning also writes the CNAME and domain-validation TXT records into an existing Azure DNS zone. The profile and the zone can each live in another subscription of the same tenant (`FRONT_DOOR_SUBSCRIPTION_ID`, `DNS_ZONE_SUBSCRIPTION_ID`).
- Added an opt-in `FrontDoor:Id` origin check. When it's set, the server rejects requests that lack the matching `X-Azure-FDID` header, except `/healthz`, so the Container Apps host name can't bypass the Front Door WAF. Provisioning sets it automatically when Front Door is enabled.
- Added `DEVBRAIN_PUBLIC_URL`, `DEVBRAIN_MCP_URL`, `FRONT_DOOR_ENDPOINT_HOST_NAME`, and `FRONT_DOOR_DOMAIN_VALIDATION_TOKEN` provisioning outputs.
- Documented that a Front Door origin response timeout shorter than a cold start (for example 30 seconds) can make the first request after a scale-to-zero idle period return `504`, and how to avoid it.

### Fixed

- Fixed first-time provisioning of a new environment, which stalled until the Container App operation expired. The Container App pulled from ACR with its system-assigned identity, which receives AcrPull only after the app exists, so the first revision could never start. Image pulls now use the user-assigned identity, which is granted AcrPull before the app is created.
- Replaced the first-provision placeholder image with `mcr.microsoft.com/dotnet/samples:aspnetapp`. The previous placeholder listened on port 80, so it failed the template's port-8080 `/healthz` startup probe and the first revision never became healthy.
- Fixed the README's Azure CLI app-role snippet, which wrapped the role in a nested array and cut it off at the default `ConvertTo-Json` depth, so `az ad app update --app-roles` failed.

### Changed

- Switched the README, the seed usage guide (`ref:devbrain-usage`), and `docs/project-init.md` to project-prefixed keys. A key identifies one document across the whole store, and `project` only filters reads, so the same unprefixed key used in two projects is one document that each project overwrites. Re-seed `ref:devbrain-usage` to pick up the updated guide.
- Replaced the usage guide's outdated "Never patch — always do full rewrites" advice with the narrowest write for each kind of change.
- Added a root-anchored `AGENTS.md` to `.gitignore`, so per-deployment agent instructions stay out of the repository.

### Validation

- `dotnet test --solution devbrain.slnx` passes 162 tests across `DevBrain.Core.Tests` and `DevBrain.Server.Tests`.
- `dotnet list devbrain.slnx package --vulnerable --include-transitive` reports no vulnerable packages in any project. `--deprecated --include-transitive` flags only `Microsoft.Testing.Platform.MSBuild` 2.4.0, a test-project dependency marked legacy.
- `az bicep build --file infra/main.bicep` succeeds.
- A build of `main` from just before the version bump is deployed and serving the production environment behind Front Door, on the .NET 10.0.13 runtime. It still reports `serverInfo` 2.0.0.

## [2.0.0] — 2026-09-29

DevBrain 2.0 replaces the Azure Functions host with a standalone ASP.NET Core host on Azure Container Apps. The MCP endpoint moves from `/runtime/webhooks/mcp` on the Function App to `/mcp` on the Container App. Existing documents carry over unchanged, and each client signs in once against the new endpoint. See "Upgrading from 1.x" in the README for the cutover and cleanup steps.

### Added

- Added `DevBrain.Server`, a .NET 10 Minimal API host using `ModelContextProtocol.AspNetCore` and the 2026-07-28 MCP specification revision. Its Streamable HTTP transport is stateless and exposed at `/mcp`.
- Added a shared `DevBrain.Core` library for the Cosmos document services and the OAuth/DCR implementation.
- Added application-owned ASP.NET Core authentication for the complete MCP protocol surface. Unauthenticated MCP requests receive `401` with a `WWW-Authenticate: Bearer resource_metadata="..."` challenge, which removes the Functions host-layer blocker for clients such as VS Code and GitHub Copilot. VS Code / GitHub Copilot now completes OAuth and works end to end.
- Added single-tenant `DevBrain.User` app-role enforcement. Validated Entra role claims are persisted with the local OAuth session and rehydrated into the caller principal.
- Added an anonymous `/healthz` process/readiness endpoint, configurable per-caller rate limiting, an explicit request-body limit, and optional explicit-origin CORS configuration.
- Added Azure Container Apps infrastructure with native HTTPS ingress, a Basic Azure Container Registry, managed identity, Key Vault secret references, Application Insights through Azure Monitor OpenTelemetry, and `0`–`3` replica defaults at `0.5` vCPU / `1 GiB`.
- Added optional secure `ENTRA_CLIENT_SECRET` and `JWT_SIGNING_SECRET` azd values that seed the two Key Vault secrets on first provision, so a new deployment needs no separate Key Vault data-plane step.
- Added an `OAUTH_REDIRECT_URI` provisioning output with the exact `/callback` URL to register on the Entra app.
- Added server integration tests for `/healthz`, protected-resource metadata, the MCP authentication challenge, app-role authorization, and all 12 published tool contracts. The RFC 6749/7591/8414/9728 wire-format guards now run against the server's OAuth response types.

### Removed

- **Removed the Azure Functions host.** Deleted the `DevBrain.Functions` project and its Function App, Flex Consumption plan, managed-identity role assignments, `deploymentpackage` and 1.x `dataprotection-keys` blob containers, the azd `api` service, and the post-provision Functions warm-up wait. `azd provision` is incremental, so existing 1.x environments must delete the old Function App and plan manually (see the README).
- Removed the Functions-only packages, including `Microsoft.ApplicationInsights.WorkerService`, `Microsoft.Azure.Functions.Worker.*`, `Microsoft.Azure.Functions.Worker.Extensions.Mcp`, and `Microsoft.Extensions.Azure`.
- Removed the Functions-vs-server tool contract parity test and the Functions-only `McpToolContextAccessor` tests.
- Removed the one-shot `/ops/touch` maintenance endpoint and its `TouchAllAsync` store operation.
- Removed the legacy function-key/SSE seed script; seed documents through any authenticated MCP client with `UpsertDocument`.

### Fixed

- Hardened OAuth diagnostics against log forging and accidental secret disclosure. Caller-controlled identifiers are now represented by fixed-length SHA-256 fingerprints or bounded structural flags, and Cosmos cleanup warnings no longer include raw OAuth keys or exception messages. Regression tests cover authorization, callback, registration, and token requests containing injected line breaks.
- Hardened the OAuth `refresh_token` grant for MCP clients that retry or restart while their local credential cache is catching up to token rotation. A successful refresh now leaves a short replay marker for the old refresh token, so an immediate retry returns the same replacement refresh token instead of forcing a reconnect. Wrong-client refresh attempts are rejected without consuming the legitimate client's token, and successful refresh/replay calls slide the upstream token vault TTL forward with the local refresh window.
- Restored upstream Entra refresh on the first use of each rotated local refresh token. Tenant ID, object ID, UPN, and `roles` claims are revalidated before the next local access token is accepted; a failed or identity-changing refresh revokes the local upstream session.
- Added the 2026-07-28 authorization hardening used by the DCR flow: `application_type` registration metadata, loopback-only HTTP redirects, RFC 8707 `resource` binding across authorization/token/refresh requests, and the RFC 9207 `iss` authorization-response parameter.
- Added Bicep validation for the required Entra tenant/client parameters so `azd provision` fails fast instead of blanking `OAuth__EntraTenantId` or `OAuth__EntraClientId`.
- Configured the Container App to use its system-assigned identity when pulling private images from ACR, so `azd deploy` no longer fails after a successful remote image build.
- Added a bounded, idempotent post-provision retry for the Container App's Cosmos DB data-role assignment. This handles the short Entra replication window that can otherwise reject a newly created managed identity during its first deployment.
- Preserved azd's last deployed Container App image during later infrastructure-only provisions instead of resetting a healthy revision to the public first-provision placeholder.

### Changed

- The release version now lives only in `Directory.Build.props`. The MCP `serverInfo` version and startup log read it from the assembly instead of a hard-coded string.
- Kept the `dataprotection-keys-v2` key ring container and the `v2:` OAuth-state key prefix names, so existing deployments keep their live sessions across the Functions retirement.
- Rewrote the README deploy guide as a step-by-step new-tenant runbook: Entra app registration (portal and CLI) including the `DevBrain.User` app role, user assignment, provision, redirect URI, deploy, verify, first-run seeding, upgrading from 1.x, and operating notes (secret rotation, cold starts, cost, purge-protected Key Vault on teardown). Local development now documents every required setting as .NET user secrets.
- Added reason-specific server-side diagnostics for OAuth refresh failures. The refresh handler logs a stable rejection reason (`missing`, `expired`, `replay_window_expired`, `wrong_client`, `upstream_missing_or_expired`, etc.) plus short SHA-256 refresh-token fingerprints, so stale per-session client credential generations can be correlated without logging token material.
- Added optional OAuth token-window settings for deployments that need a different refresh cadence or replay tolerance. `OAUTH_ACCESS_TOKEN_LIFETIME_MINUTES` and `OAUTH_REFRESH_REPLAY_LIFETIME_MINUTES` flow through Bicep to `OAuth__AccessTokenLifetimeMinutes` and `OAuth__RefreshReplayLifetimeMinutes`. Values must be whole minutes from 1 through 1,440. If they're unset, DevBrain uses its built-in defaults: 10 minutes for access tokens and 5 minutes for refresh replay markers.
- Updated the compatibility notes for the modern unified ChatGPT/Codex Windows app, which works well with DevBrain OAuth but remains under monitoring.
- Refreshed the runtime dependency stack to current releases: `ModelContextProtocol.AspNetCore` 2.2.0, `Microsoft.Azure.Cosmos` 3.63.1, IdentityModel 8.23.0, `Microsoft.AspNetCore.DataProtection` 10.0.12, `System.Security.Cryptography.Xml` 10.0.12, `Azure.Extensions.AspNetCore.DataProtection.Blobs` 1.5.4, and `Azure.Extensions.AspNetCore.DataProtection.Keys` 1.6.4.
- Migrated both test projects from the deprecated `xunit` 2.9.3 to `xunit.v3` 4.0.1 on Microsoft.Testing.Platform, opted in via a new root `global.json`. `Microsoft.NET.Test.Sdk` and `xunit.runner.visualstudio` are no longer referenced. Renamed `DevBrain.Functions.Tests` to `DevBrain.Core.Tests`.
- Bumped CI to `actions/checkout@v7` and `actions/setup-dotnet@v6` (Node 24 runtime).
- Added `.serena/` to `.gitignore` so local Serena workspace metadata stays out of the public repository.

### Validation

- `dotnet test --solution devbrain.slnx` passes 157 tests across `DevBrain.Core.Tests` and `DevBrain.Server.Tests`.
- `dotnet list devbrain.slnx package --outdated` reports every direct reference current.
- `dotnet list devbrain.slnx package --vulnerable --include-transitive` and `--deprecated --include-transitive` report no vulnerable or deprecated packages in any project.
- `az bicep build --file infra/main.bicep` succeeds, the post-provision hook parses cleanly, and the container image builds from `src/DevBrain.Server/Dockerfile`.
- The Container Apps host is deployed and serving the production environment. The unified ChatGPT/Codex Windows app completed OAuth with `DevBrain.User`, discovered all 12 tools, and read existing shared Cosmos documents. VS Code / GitHub Copilot completes OAuth and works end to end.

## [1.9.0] — 2026-04-15

A new `EditTags` tool lets callers adjust tag metadata on an existing document without re-emitting its content. Previously the only way to add or drop a tag was a full `UpsertDocument` round-trip that re-sent the entire body — wasteful for large documents whose content isn't changing.

### Added
- **`EditTags(key, add?, remove?, project?)`** — applies a tag diff to an existing document. `add` and `remove` are disjoint lists; a tag present in both is rejected. Already-present tags in `add` are no-ops; absent tags in `remove` are silently ignored (idempotent). Content is never touched — the call updates `tags`, `updatedAt`, and `updatedBy` only. Empty `add` and `remove` returns a "nothing to do" response without a write. A no-effective-change result (e.g. adding a tag that's already present) also short-circuits without a write.
- **`ITagEditService` + `TagEditService`** — encapsulates tag-diff computation, conflict detection, and the write decision. Mirrors the `DocumentEditService` pattern so tag edits are unit-testable against a fake store without touching Cosmos.
- **`TagEditResult`** — structured response with `Found`, `Changed`, `PreviousTags`, `Tags`, `Added`, `Removed`, `UpdatedAt`, `UpdatedBy`, and a human-readable `Message`. `Added`/`Removed` reflect the tags that actually changed, not the raw input lists — so idempotent no-ops are visible to the caller.

### Changed
- `README.md` now documents the new `EditTags` tool and the "edit tags without re-upserting" workflow.
- `docs/seed/ref-devbrain-usage.md` now teaches AI callers when and how to use `EditTags` in place of a full upsert for tag-only changes.
- `host.json` MCP `instructions` updated to mention `EditTags`.
- `host.json` `serverVersion` and `DevBrain.Functions.csproj` `<Version>` bumped to `1.9.0`. (Note: both files had drifted at `1.7.0` through the 1.8.0 release — this bump catches them up.)

### Notes
- **Concurrency.** `EditTags` uses a read-then-upsert path rather than a hash-guarded conditional write. A concurrent tag edit between the read and write could be clobbered. This matches the existing `UpsertDocument` concurrency posture and is acceptable for tag metadata in DevBrain's single-tenant deployment. If stronger guarantees are ever needed, the path can be promoted to `ReplaceIfHashMatchesAsync` without changing the tool surface.
- **Input normalization.** Blank / whitespace-only tags in `add` or `remove` are dropped before diffing. Duplicates within a single list are deduplicated. Tag comparison is ordinal (case-sensitive) — `"Draft"` and `"draft"` are distinct tags.

## [1.8.0] — 2026-04-14

Two new document-editing tools add a safe preview/apply workflow for exact text replacements. This keeps DevBrain's whole-document storage model intact while giving AI callers a deterministic way to edit without stale overwrites.

### Added
- **`PreviewEditDocument(key, oldText, newText, expectedOccurrences?, caseSensitive?, project?)`** — previews a literal text replacement without writing. Returns match count, before/after snippets, and the current `contentHash` for the caller to feed into apply.
- **`ApplyEditDocument(key, oldText, newText, expectedContentHash, expectedOccurrences?, caseSensitive?, project?)`** — applies the same literal replacement only if the stored document still matches the preview hash. Refuses ambiguous or stale edits.
- **`DocumentEditService`** — shared edit-planning/execution layer that finds literal matches, builds preview snippets, and computes the final whole-document replacement payload.
- **`ConditionalWriteResult` + `IDocumentStore.ReplaceIfHashMatchesAsync(...)`** — conditional write path used by apply to avoid overwriting a document that changed after preview.
- **`ContentHashing` helper** — centralizes content-hash computation and normalization so compare/edit flows share the same hash semantics.

### Changed
- `README.md` now documents the new edit tools and the recommended preview/apply workflow.
- `docs/seed/ref-devbrain-usage.md` now teaches AI callers how to edit existing documents safely using `PreviewEditDocument` followed by `ApplyEditDocument`.

## [1.7.0] — 2026-04-12

Two new read-only tools that let callers check whether a document has changed without pulling the full content into context. Every write now stamps a SHA-256 `contentHash` and `contentLength` on the document, enabling cheap staleness checks and import-or-skip decisions.

### Added
- **`GetDocumentMetadata(key, project?)`** — returns key, project, tags, updatedAt, updatedBy, contentHash, and contentLength without the content body. Use to check existence, size, and freshness without consuming tokens or Cosmos RU on the full document.
- **`CompareDocument(key, content | contentHash, project?)`** — compares candidate content against a stored document. Accepts either raw content (hashed server-side) or a precomputed SHA-256 hex hash. Returns `{ found, match, storedContentHash, candidateHash, ... }`. Use to decide whether an import or sync is needed before committing to a full upsert.
- **`contentHash` and `contentLength` fields on `BrainDocument`.** Computed server-side on every write (upsert, append, chunked finalize). Nullable — existing documents show `null` until their next write, at which point the fields are populated automatically.
- **Content normalization for hashing.** Before computing SHA-256, content is normalized: line endings are unified to `\n` (`ReplaceLineEndings`) and trailing whitespace is trimmed. This ensures documents with `\r\n` vs `\n` line endings or trailing newline differences produce identical hashes. The stored content is never modified — normalization only affects hash input.

### Changed
- **`CosmosDocumentStore.UpsertAsync`** now computes and stores `contentHash` + `contentLength` on every write. Since `AppendAsync` and `UpsertChunkAsync` both flow through `UpsertAsync` for their final write, all write paths are covered with a single touch point.
- **`IDocumentStore`** gains `GetMetadataAsync(key, project)` — a Cosmos projection query that excludes `c.content`, keeping RU cost and response size low.
- `host.json` MCP `instructions` updated to mention the two new tools.
- `host.json` `serverVersion` bumped to `1.7.0`.

### Notes
- **Backward compatibility.** Existing documents in Cosmos will have `contentHash: null` and `contentLength: null` until their next write. `GetDocumentMetadata` returns these nulls gracefully. `CompareDocument` against a pre-existing doc correctly reports `match: false` (null != any hash), which is the safe default — it triggers a re-import that populates the hash.
- **Hash normalization is hash-only.** The normalization (line-ending unification + trailing trim) is applied identically in both `CosmosDocumentStore.ComputeSha256` and `DocumentTools.ComputeSha256`, so server-computed hashes and client-precomputed hashes match when the same normalization is applied. Callers providing a precomputed `contentHash` should apply the same normalization for consistent results.

## [1.6.0] — 2026-04-11

Per-user OAuth replaces the function-key gate. DevBrain now acts as an RFC 7591 Dynamic Client Registration (DCR) facade in front of a single pre-registered Entra app, making it authenticatable from Claude Code CLI, Claude.ai web, VS Code, ChatGPT, and Cursor — all of which previously failed against Entra-direct MCP servers. Writes now record the real Entra UPN as `updatedBy` instead of `"unknown"`.

### Hard cutover — no rollback path

v1.6 is a one-way deploy. There is no dual-mode feature flag and no rollback runbook. If a v1.6 deployment fails its acceptance checks, the recovery path is a v1.6.1 forward-fix, not redeploying v1.5.0. The v1.5.0 tag remains in the back pocket as a worst-case escape hatch but is no longer treated as a routine smoke-test target. This is intentional — single-tenant posture + small known user population means the blast radius is small and the cost of a dual-mode rollback test surface exceeds the cost of a forward-fix. DevBrain remains "deploy once, it's yours" single-tenant by design.

### Deploy prerequisite — must complete BEFORE `azd up`

A tenant admin must create a single Entra app registration and wire its values through. Without this, the Function deploys successfully but every OAuth flow returns 500 at `/callback`.

1. Create app registration `DevBrain` in the target tenant. **Set `signInAudience: AzureADMyOrg` (single-tenant)** — do NOT pick the multi-tenant option in the portal wizard.
2. Add redirect URI: `https://{function-host}/callback`.
3. Expose API: `documents.readwrite` scope.
4. Set the `entraTenantId` and `entraClientId` Bicep parameters (e.g. `azd env set ENTRA_TENANT_ID <guid>` and `azd env set ENTRA_CLIENT_ID <guid>`).
5. `azd up` (or `az deployment group create`). Bicep provisions the Key Vault and the `oauth_state` Cosmos container.
6. Set the two Key Vault secrets manually — Bicep deliberately does not populate them:
   - `az keyvault secret set --vault-name <kv> --name jwt-signing-secret --value $(openssl rand -base64 32)`
   - `az keyvault secret set --vault-name <kv> --name entra-client-secret --value <secret from Entra app>`
7. Restart the Function app so it picks up the Key Vault references.

### Added

- **DCR facade endpoints** under `src/DevBrain.Functions/Auth/DcrFacade/`:
  - `POST /register` — RFC 7591 DCR. Returns an opaque `client_id` handle backed by the pre-registered Entra app. 90-day TTL on the registration record.
  - `GET /authorize` — validates the client, generates DevBrain's own upstream PKCE pair, persists an `AuthTransaction`, and redirects to Entra. S256-only; plain PKCE is rejected; redirect URIs match exactly.
  - `GET /callback` — exchanges the Entra code with DevBrain's own PKCE verifier (never the client's), mints a pre-committed JTI, creates the upstream token vault record at `upstream:{jti}`, and redirects back to the client's `redirect_uri` with a DevBrain code.
  - `POST /token` — handles both `authorization_code` and `refresh_token` grants. Atomic code redemption (single-take) and refresh token rotation (every use mints a new refresh and invalidates the old one).
  - `GET /.well-known/oauth-authorization-server` + `/.well-known/oauth-protected-resource` — DevBrain-hosted discovery documents. Everything points at DevBrain itself, never at Entra — claude-ai-mcp issue #82 requires this.
- **`McpJwtValidationMiddleware` + `JwtAuthenticator`** — the MCP webhook gate. The `webhookAuthorizationLevel` is now `anonymous`; the JWT middleware is the sole authentication path for tool invocations. Populates `FunctionContext.Features.Get<ClaimsPrincipal>()` so `DocumentTools.GetCallerIdentity` continues to work with **zero code changes** — the existing `preferred_username` / `oid` extraction now sees real values.
- **Single-tenant enforcement at the token layer.** Every issued JWT carries the configured `tid` claim. The middleware validates `tid` against `OAuth__EntraTenantId` **before** any Cosmos lookup, so cross-tenant tokens are rejected cheaply. This is a deliberate load-bearing decision — single-tenant is a permanent non-goal, not a current-phase simplification.
- **New Cosmos container `oauth_state`** (`/key`, TTL enabled) holding five record kinds: `client:{id}`, `txn:{state}`, `code:{code}`, `upstream:{jti}`, `refresh:{token}`. Cosmos native TTL is best-effort — every read defensively re-checks `expiresAt` against an injected `TimeProvider`.
- **Key Vault** (`kvdb{resourceToken}`) with soft-delete + purge protection. Function managed identity gets **both** `Key Vault Crypto User` and `Key Vault Secrets Officer` role assignments. Single-role configurations fail silently until the first key rotation — bake both in on day one.
- **Upstream token encryption at rest via ASP.NET Core Data Protection.** `IUpstreamTokenProtector` / `DataProtectionUpstreamTokenProtector` wraps the Entra access + refresh tokens (as an `UpstreamTokenEnvelope`) behind a stable purpose string (`DevBrain.OAuth.UpstreamToken`). The Data Protection key ring is persisted to a new `dataprotection-keys` blob container in the existing storage account and wrapped by a new Key Vault key (`data-protection-key`, RSA 2048). Both `CosmosOAuthStateStore` and `FakeOAuthStateStore` route every upstream record save and read through the protector — a state-store-level test asserts this with a `FakeUpstreamTokenProtector` call counter.
- **Full id_token JWKS validation in `EntraOAuthClient`.** Every Entra `id_token` is now fully validated (signature, issuer, audience, lifetime) against the tenant's OpenID Connect discovery document before any claim is read. Wired via `IConfigurationManager<OpenIdConnectConfiguration>` using the standard `Microsoft.IdentityModel.Protocols.OpenIdConnect` discovery infrastructure with its default 24-hour refresh. Validation failure raises the new `IdTokenValidationException`; `CallbackHandler` translates it into a local 400 with `invalid_grant` (a security event — the transaction is consumed but the client is not redirected, so the failure surfaces in logs rather than being papered over in the client's error UI).
- **Test project `tests/DevBrain.Functions.Tests/`** (xUnit, `Microsoft.Extensions.TimeProvider.Testing`). 102 tests cover all ten acceptance gates:
  1. **CVE-2025-69196** audience guard — JWTs with base-URL audience rejected
  2. **PKCE downgrade** — mismatched, empty, short, long verifiers all rejected
  3. **Authorization code replay** — atomic single-take, second redeem returns `invalid_grant`
  4. **Expired transaction** — transactions older than 600s rejected before any upstream call (uses `FakeTimeProvider`, no sleeping)
  5. **Refresh token rotation** — old refresh invalid after use, new refresh works
  6. **Per-user identity E2E** — rehydrated `ClaimsPrincipal` carries the real Entra UPN from `upstream:{jti}`
  7. **Audience-scoped cross-host** — token issued for host A rejected by host B
  8. **Cross-tenant rejection** — wrong `tid` rejected with **zero** state store reads
  9. **Upstream token encryption** — `EphemeralDataProtectionProvider`-backed unit tests cover round-trip preservation, ciphertext-not-equal-to-plaintext, single-byte-flip tamper detection, truncation rejection, cross-key-ring rejection, and stable purpose string. Plus a state-store-level test asserting every upstream write and read invokes the protector.
  10. **id_token JWKS validation** — happy path (correct signature, issuer, audience, unexpired) accepted; wrong signing key, wrong issuer, wrong audience, and expired tokens all rejected with the typed `IdTokenValidationException`. Discovery-fetch failures also surface as the typed exception.

### Changed

- **`webhookAuthorizationLevel`** → `anonymous` in `host.json`. The MCP extension's implicit system key is no longer the gate; the JWT middleware is. Attempting to replay a v1.5 function key at v1.6 returns 401.
- **`DocumentTools.cs`**: **unchanged**. `GetCallerIdentity` already read `ClaimsPrincipal` from `FunctionContext.Features`; v1.6 just populates that feature with real identity instead of leaving it empty.
- **`Program.cs`**: startup fail-fast on all required OAuth config (`OAuth:BaseUrl`, `OAuth:JwtSigningSecret`, `OAuth:EntraTenantId`, `OAuth:EntraClientId`, `OAuth:EntraClientSecret`, `CosmosDb:AccountEndpoint`). Tenant ID must parse as a GUID. Missing values throw before the host starts.
- **`infra/main.bicep`**: new `oauth_state` Cosmos container, new Key Vault with both role assignments, new `dataprotection-keys` blob container on the existing storage account, new Key Vault key (`data-protection-key`) for wrapping the DP key ring, new OAuth + Data Protection app settings (double-underscore form for Linux hosting: `OAuth__*`, `KeyVault__Name`, `CosmosDb__OAuthContainerName`, `DataProtection__BlobUri`, `DataProtection__KeyVaultKeyUri`).
- **`DevBrain.Functions.csproj`** `<Version>` bumped to `1.6.0`. Added `Microsoft.IdentityModel.JsonWebTokens 8.3.0`, `Microsoft.IdentityModel.Protocols.OpenIdConnect 8.3.0`, `Microsoft.AspNetCore.DataProtection 10.0.0`, `Azure.Extensions.AspNetCore.DataProtection.Blobs 1.5.0`, `Azure.Extensions.AspNetCore.DataProtection.Keys 1.5.0`.
- **`host.json`** `serverVersion` bumped to `1.6.0`.

### Notes

- **JWT signing intentionally uses a plain Key Vault HMAC secret, not Data Protection.** Data Protection's API is Protect/Unprotect — it is *not* appropriate for HMAC signing key derivation. JWT signing reads `OAuth__JwtSigningSecret` (a Key Vault reference) directly as HMAC material. Data Protection is reserved exclusively for upstream token encryption (`DevBrain.OAuth.UpstreamToken` purpose). Both still depend on the same Key Vault — one KV dependency covers both concerns — but they use different secret surfaces inside it.
- **Single-tenant is a permanent non-goal, not a deferral.** If a SaaS-style multi-tenant DevBrain ever exists, it is a fork under a different name in a different repo — not a DevBrain v2. The code leans on this: `OAuth__EntraTenantId` is hard-required, the authority URL is a baked constant, the JWT issuer stamps `tid` into every token, the middleware validates `tid` before any store lookup, and the Entra app manifest must be single-tenant (`AzureADMyOrg`).
- **FastMCP OAuthProxy architecture inspired this but we avoided the two bugs they shipped:** CVE-2025-69196 (audience must be the webhook URL, not the base URL — see gate #1) and issue #1713 (client PKCE must not be forwarded upstream — see the independent `AuthTransaction.UpstreamPkceVerifier` / `ClientCodeChallenge` pair).
- **Consent screen** is deferred to `sprint:devbrain-v1.7-consent-screen`. The `consent:{client_id}:{user_oid}` Cosmos key shape is reserved. With single-tenant Entra as a permanent non-goal, the confused-deputy threat model essentially evaporates as long as DevBrain is deployed by the org that owns the tenant — v1.7's existence is now contingent on a future change in deployment posture (e.g., publishing DevBrain as a turnkey OSS artifact other orgs deploy), not on multi-tenancy.

## [1.5.0] — 2026-04-10

Three new write primitives — `DeleteDocument`, `AppendDocument`, `UpsertDocumentChunked` — plus key-hygiene enforcement on the write path. Additive, no breaking API changes.

### Added
- **`DeleteDocument(key, project?)`** — point-delete by key within a project. Idempotent: deleting a missing key returns `{ deleted: false }` with a "not found" note, not an error. Resolves the target via the project-scoped `GetAsync` query first (so it never deletes across project boundaries) and then deletes by the stored id (encoded form, URL-safe) and raw key (partition key). Accepts both colon and slash keys so legacy slash-orphans can be cleaned up through the tool.
- **`AppendDocument(key, content, separator?, tags?, project?)`** — append-only primitive for growing logs (session history, decision logs, audit trails). Creates the document if absent; otherwise concatenates `existing + separator + content` server-side. Default separator is two newlines. Tags are unioned with any existing tags. Concurrent appenders are serialized via Cosmos ETag optimistic concurrency with up to 5 retries. Refuses cross-project key collisions explicitly (never silently appends to another project's doc).
- **`UpsertDocumentChunked(key, content, chunkIndex, totalChunks, tags?, project?)`** — multi-part upload for documents too big to emit in a single LLM turn. Each call stages its chunk in a `_staging:{realKey}` document; the final chunk triggers server-side concatenation, a normal upsert to the real key, and deletion of the staging doc. Chunks may arrive out of order. A changed `totalChunks` mid-upload resets the staging buffer. Staging documents self-clean via Cosmos per-item TTL (currently 4 hours) so abandoned uploads don't linger.
- **Slash-key rejection on write paths.** `UpsertDocument`, `AppendDocument`, and `UpsertDocumentChunked` now reject keys containing `/` with an actionable error: *"Keys must use ':' as separator. Got 'X' — did you mean 'Y'?"*. Reads and `DeleteDocument` continue to accept slash keys so legacy data and cleanup operations keep working.
- **Per-item TTL enabled on the Cosmos container.** `infra/main.bicep` now sets `defaultTtl: -1` on the `documents` container, enabling the TTL feature without imposing a default expiration. Real documents have no `ttl` field and live forever; only chunked-upload staging docs set it explicitly.

### Changed
- `README.md` "Tools Reference" table adds the three new tools. A new "When to use Append vs Chunked" subsection explains the distinction (growing logs vs. one-shot large docs).
- `README.md` "Key Conventions" note now states explicitly that writes reject slash keys while reads accept them.
- `host.json` MCP `instructions` mentions the three new tools and the "writes require colon keys" rule.
- `host.json` `serverVersion` bumped to `1.5.0`.
- `DevBrain.Functions.csproj` `<Version>` bumped to `1.5.0`.

### Notes
- The Cosmos container's partition key path is `/key` (not `/project`), so two documents with the same key in different projects would physically collide. This is a pre-existing latent issue unrelated to v1.5. `AppendDocument` refuses cross-project collisions by raising an explicit error rather than silently clobbering; `UpsertDocument` retains its historical clobber-on-collision behavior for parity with v1.4 callers.
- `DeleteDocument` uses `DeleteItemAsync(EncodeId(key), PartitionKey(key))`. Because `EncodeId` strips `/` from the id, the `ReadItemAsync` URL-path-separator problem that affected v1.2's `GetDocument` does not apply — the old "future: delete needs query-then-delete" note in `ref:known-issues` is therefore moot.
- `ChunkedStaging.cs` models the staging payload as an order-agnostic `{ totalChunks, chunks: [{ index, content }] }` JSON blob stored in the staging doc's `content` field. No schema changes were needed on the container beyond enabling TTL.

## [1.4.0] — 2026-04-09

Colon keys are now the canonical user-facing convention. No breaking API changes — slash keys continue to work via the SQL-query fallback.

### Added
- **"Did you mean?" project suggestions.** When `ListDocuments` or `SearchDocuments` return zero results, `CosmosDocumentStore` now runs a `SELECT DISTINCT VALUE c.project FROM c` and looks for a similar known project name (case-insensitive startsWith / contains / reverse-contains). If one is found, a single synthetic entry with `key: "_suggestion"` is returned carrying a "Did you mean project 'X'?" message. Skips the suggestion when the requested project already exists (empty result is then a legitimate miss, not a typo). The extra query only runs on the empty-result path, so the hot path is unaffected. Tool descriptions on `ListDocuments` and `SearchDocuments` updated to note the behavior.

### Changed
- `host.json` MCP `instructions` now tells clients that keys use colon as separator, with examples (`state:current`, `sprint:my-feature`, `ref:notes`).
- `host.json` `serverVersion` bumped to `1.4.0`.
- `DevBrain.Functions.csproj` `<Version>` bumped to `1.4.0`.
- README "Key Conventions" table flipped from slash to colon; added a line noting slash keys remain accepted for backward compatibility.
- README "Session Startup / AGENTS.md" example (`AGENTS.md` / `CLAUDE.md` blocks) now shows colon keys.
- README "Why DevBrain" morning-session snippet now shows `state:current` instead of `state/current`.
- README "First Run" paragraph updated to reference `ref:devbrain-usage`.
- `docs/seed/ref-devbrain-usage.md` key-conventions table and session-startup examples flipped to colons; added guidance that colons are canonical.
- `scripts/seed-devbrain.ps1` now seeds the `ref:devbrain-usage` key instead of `ref/devbrain-usage`.
- DevBrain documents across the `devbrain` and `default` projects re-upserted under colon keys; legacy slash-keyed originals removed.

### Notes
- `CosmosDocumentStore.EncodeId` (`key.Replace('/', ':')`) is unchanged and is effectively a no-op for well-formed colon keys. It stays as a safety net for any slash keys that slip through.
- The `GetAsync` query-by-`c.key` fallback is unchanged, so any external integrations still using slash keys continue to work.
- `docs/devbrain-spec-v1.md` is left as-is — it is the historical v1 spec.

## [1.3.0] — 2026-04-09

Documentation, onboarding, and convention updates. No breaking API changes.

### Added
- "Why DevBrain over alternatives" README section calling out cross-project access (single deployed endpoint, shared across every AI tool) as the key differentiator vs. Serena, Claude Project Knowledge, and local markdown files.
- "Session Startup / AGENTS.md" README section with the recommended cross-tool pattern: `AGENTS.md` for Copilot/Cursor/Codex, `@AGENTS.md` import from `CLAUDE.md` for Claude Code.
- `docs/project-init.md` — starter-doc guide for new DevBrain projects (`state:current`, `sprint:{name}`, `arch:overview`) with section templates.
- `docs/seed/ref-devbrain-usage.md` — canonical usage guide for AI assistants, seeded as the baseline `ref/devbrain-usage` document.
- `scripts/seed-devbrain.ps1` — post-`azd up` bootstrap script that speaks MCP over SSE transport to seed baseline documents. Reads `AZURE_FUNCTION_URL` from the active azd environment and the key from `$env:DEVBRAIN_KEY` (prompts for either if missing).
- "First Run" README section pointing deployers at the new seed script.

### Changed
- Tool parameter descriptions in `DocumentTools.cs` now show colon-separated key examples (`sprint:license-sync`, `sprint:`) instead of slash-separated. Backend continues to accept both shapes.
- `host.json` `serverVersion` bumped to `1.3.0`.
- `DevBrain.Functions.csproj` now has an explicit `<Version>1.3.0</Version>`.

## [1.2.0] — 2026-04

Infrastructure, auth, and platform hardening.

### Added
- App Insights and Storage Queue Data Contributor role assignments for the Function App managed identity ([`2e99030`](../../commit/2e99030)).
- `postprovision` wait hook and Flex Consumption-specific deployment container in Bicep ([`2c9e8ed`](../../commit/2c9e8ed), [`6fb3295`](../../commit/6fb3295)).
- Cosmos doc id encoding so keys with separators round-trip cleanly ([`2e99030`](../../commit/2e99030), [`4a218e9`](../../commit/4a218e9)).

### Changed
- **Hosting plan:** Linux Consumption replaced with Flex Consumption Function App ([`9f28f22`](../../commit/9f28f22)).
- **Authentication:** Easy Auth (Entra ID OAuth) disabled; function key auth via `x-functions-key` header is now the only supported path due to upstream Entra/MCP OAuth incompatibilities (see README "Known Limitations").
- Cosmos doc ids now encode `/` as `:` instead of `Uri.EscapeDataString`, fixing round-trip for nested keys ([`4a218e9`](../../commit/4a218e9)).
- Monitoring Metrics Publisher role definition id corrected in Bicep ([`c5d48e7`](../../commit/c5d48e7)).
- README switched to PowerShell examples throughout ([`38d4a35`](../../commit/38d4a35)).
- Infra resources renamed to `devbrain`-prefixed pattern ([`38d4a35`](../../commit/38d4a35), [`6fb3295`](../../commit/6fb3295)).

### Fixed
- `GetDocument` slash bug — keys containing `/` failed point-reads; now handled via query ([`ff6e7b0`](../../commit/ff6e7b0)).
- Added explicit `Newtonsoft.Json 13.0.3` dependency to satisfy the Cosmos SDK transitive requirement ([`69ba65c`](../../commit/69ba65c)).
- Added `Microsoft.Azure.Functions.Worker.Sdk` reference and warm-up hook to unblock Flex Consumption deploys ([`2c9e8ed`](../../commit/2c9e8ed)).

## [1.1.0] — 2026-03

### Added
- **Project encapsulation.** `UpsertDocument`, `GetDocument`, `ListDocuments`, and `SearchDocuments` all accept an optional `project` parameter (defaults to `"default"`) that isolates documents by project scope ([`b31039c`](../../commit/b31039c)).

## [1.0.0] — 2026-03

Initial release.

### Added
- Azure Functions MCP server exposing `UpsertDocument`, `GetDocument`, `ListDocuments`, `SearchDocuments` tools.
- Cosmos DB NoSQL backing store with managed-identity access.
- `azd`-based deployment template.
- Entra ID Easy Auth (later removed in 1.2.0 due to MCP OAuth incompatibilities).
