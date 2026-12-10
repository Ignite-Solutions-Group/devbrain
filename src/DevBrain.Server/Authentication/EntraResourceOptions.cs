namespace DevBrain.Server.Authentication;

/// <summary>
/// Describes DevBrain as an OAuth protected resource in a single Microsoft Entra tenant. Clients sign
/// in to Entra directly; DevBrain only publishes where to sign in and validates the resulting tokens.
/// </summary>
public sealed class EntraResourceOptions
{
    public EntraResourceOptions(string tenantId, string clientId, string baseUrl, string scope)
    {
        // Single-tenant only: a tenant GUID, never "common" or "organizations".
        if (!Guid.TryParse(tenantId, out var tenantGuid))
        {
            throw new InvalidOperationException(
                "Configuration value 'OAuth:EntraTenantId' must be a tenant GUID. DevBrain is single-tenant; 'common' and 'organizations' aren't supported.");
        }

        if (!Guid.TryParse(clientId, out var clientGuid))
        {
            throw new InvalidOperationException(
                "Configuration value 'OAuth:EntraClientId' must be the application (client) ID GUID of the DevBrain app registration.");
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttps && !(baseUri.Scheme == Uri.UriSchemeHttp && baseUri.IsLoopback))
            || baseUri.AbsolutePath != "/"
            || !string.IsNullOrEmpty(baseUri.Query)
            || !string.IsNullOrEmpty(baseUri.Fragment))
        {
            throw new InvalidOperationException(
                "Configuration value 'OAuth:BaseUrl' must be the server's public origin, for example https://devbrain.contoso.com, with no path.");
        }

        if (string.IsNullOrWhiteSpace(scope) || scope.Any(char.IsWhiteSpace))
        {
            throw new InvalidOperationException(
                "Configuration value 'OAuth:Scope' must be a single delegated scope name, for example documents.readwrite.");
        }

        // Entra writes GUIDs in lower case in the issuer and audience claims, and both are compared exactly.
        TenantId = tenantGuid.ToString("D");
        ClientId = clientGuid.ToString("D");
        BaseUrl = baseUrl.TrimEnd('/');
        Scope = scope;
    }

    public string TenantId { get; }

    /// <summary>Client ID of the DevBrain app registration. Entra v2 access tokens carry it as <c>aud</c>.</summary>
    public string ClientId { get; }

    public string BaseUrl { get; }

    /// <summary>Short scope name, as it appears in the token's <c>scp</c> claim.</summary>
    public string Scope { get; }

    /// <summary>The MCP endpoint URL. It must equal the app registration's Application ID URI.</summary>
    public string Resource => $"{BaseUrl}/mcp";

    public string Authority => $"https://login.microsoftonline.com/{TenantId}/v2.0";

    /// <summary>The scope clients request from Entra: the Application ID URI plus the scope name.</summary>
    public string QualifiedScope => $"{Resource}/{Scope}";

    public string MetadataUrl => $"{BaseUrl}/.well-known/oauth-protected-resource";

    public static EntraResourceOptions FromConfiguration(IConfiguration configuration) =>
        new(
            configuration["OAuth:EntraTenantId"] ?? string.Empty,
            configuration["OAuth:EntraClientId"] ?? string.Empty,
            configuration["OAuth:BaseUrl"] ?? string.Empty,
            configuration["OAuth:Scope"] is { Length: > 0 } scope ? scope : DevBrainAuthenticationDefaults.DefaultScope);
}
