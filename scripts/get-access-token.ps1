#!/usr/bin/env pwsh
#Requires -Version 7.0
<#
.SYNOPSIS
    Signs in to Entra through the DevBrain MCP client registration and writes an access token to the pipeline.

.DESCRIPTION
    Runs the same authorization code + PKCE sign-in an MCP client does, on a loopback redirect, and
    returns the access token for the DevBrain server. Use it to call a locally running server, or to
    check a deployment without configuring an MCP client.

    The client registration needs the http://localhost/callback redirect URI, which the template adds.
    Only the token is written to the pipeline; progress goes to the host.

.EXAMPLE
    $token = ./scripts/get-access-token.ps1 -TenantId <tenant-guid> -ClientId <mcp-client-id> -McpUrl https://devbrain.contoso.com/mcp
#>
[CmdletBinding()]
param(
    # The Entra tenant ID (azd env get-value ENTRA_TENANT_ID).
    [Parameter(Mandatory)] [string] $TenantId,
    # The client ID of the DevBrain MCP client registration (azd env get-value ENTRA_MCP_CLIENT_ID).
    [Parameter(Mandatory)] [string] $ClientId,
    # The deployment's public MCP URL (azd env get-value DEVBRAIN_MCP_URL).
    [Parameter(Mandatory)] [string] $McpUrl,
    # The scope name defined on the server registration.
    [string] $Scope = 'documents.readwrite',
    # How long to wait for the browser sign-in.
    [int] $TimeoutSeconds = 300
)

$ErrorActionPreference = 'Stop'

function ConvertTo-Base64Url([byte[]] $Bytes) {
    [Convert]::ToBase64String($Bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

# Entra ignores the port on http://localhost redirect URIs, so any free port works.
$probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
$probe.Start()
$port = $probe.LocalEndpoint.Port
$probe.Stop()

$qualifiedScope = "$($McpUrl.TrimEnd('/'))/$Scope"
$redirectUri = "http://localhost:$port/callback"
$verifier = ConvertTo-Base64Url ([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
$challenge = ConvertTo-Base64Url ([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($verifier)))
$state = ConvertTo-Base64Url ([Security.Cryptography.RandomNumberGenerator]::GetBytes(16))

$listener = [Net.HttpListener]::new()
$listener.Prefixes.Add("http://localhost:$port/")
$listener.Start()
try {
    $authorizeUrl = "https://login.microsoftonline.com/$TenantId/oauth2/v2.0/authorize" +
        "?client_id=$ClientId&response_type=code" +
        "&redirect_uri=$([Uri]::EscapeDataString($redirectUri))" +
        "&scope=$([Uri]::EscapeDataString($qualifiedScope))" +
        "&code_challenge=$challenge&code_challenge_method=S256&state=$state"
    Write-Host "Complete the sign-in in your browser (waiting up to $TimeoutSeconds seconds)."
    Write-Host "If no browser opens, open this URL on this machine:`n$authorizeUrl"
    try { Start-Process $authorizeUrl } catch { Write-Host "Could not open a browser: $($_.Exception.Message)" }

    # Wait in short slices so Ctrl+C stops the script promptly.
    $pending = $listener.GetContextAsync()
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while (-not $pending.Wait(250)) {
        if ([DateTime]::UtcNow -ge $deadline) {
            throw 'Timed out waiting for the sign-in to finish.'
        }
    }

    $context = $pending.Result
    $query = [Web.HttpUtility]::ParseQueryString($context.Request.Url.Query)
    $succeeded = -not $query['error'] -and $query['state'] -eq $state -and $query['code']
    $message = $succeeded ? 'DevBrain sign-in finished. You can close this tab.' : 'DevBrain sign-in failed. See the terminal for details.'
    $page = [Text.Encoding]::UTF8.GetBytes("<html><body><p>$message</p></body></html>")
    $context.Response.ContentType = 'text/html'
    $context.Response.OutputStream.Write($page, 0, $page.Length)
    $context.Response.Close()
}
finally {
    $listener.Stop()
}

if ($query['error']) {
    throw "Entra returned $($query['error']): $($query['error_description'])"
}
if ($query['state'] -ne $state) {
    throw 'The sign-in response did not match this request.'
}
if (-not $query['code']) {
    throw 'The sign-in response carried no authorization code.'
}

$response = Invoke-RestMethod -Method Post -Uri "https://login.microsoftonline.com/$TenantId/oauth2/v2.0/token" -Body @{
    client_id     = $ClientId
    grant_type    = 'authorization_code'
    code          = $query['code']
    redirect_uri  = $redirectUri
    code_verifier = $verifier
    scope         = $qualifiedScope
}

$response.access_token
