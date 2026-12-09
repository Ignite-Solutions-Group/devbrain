using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace DevBrain.Server.Authentication;

public static class DevBrainAuthenticationDefaults
{
    public const string UserPolicy = "DevBrain.User";

    /// <summary>App role every caller must hold. Assigning it in Entra is how a deployment chooses who can connect.</summary>
    public const string UserRole = "DevBrain.User";

    public const string DefaultScope = "documents.readwrite";
}

public static class EntraAuthentication
{
    /// <summary>
    /// Validates Microsoft Entra v2 access tokens issued by one tenant for the DevBrain app registration,
    /// and requires the <see cref="DevBrainAuthenticationDefaults.UserRole"/> app role.
    /// </summary>
    public static IServiceCollection AddDevBrainEntraAuthentication(
        this IServiceCollection services,
        EntraResourceOptions resource)
    {
        services.AddSingleton(resource);

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.Authority = resource.Authority;
                // Keep Entra's claim names (oid, tid, scp, roles, preferred_username) as issued.
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = resource.Authority,
                    ValidateAudience = true,
                    ValidAudience = resource.ClientId,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
                    NameClaimType = "preferred_username",
                    RoleClaimType = "roles",
                };
                options.Events = new JwtBearerEvents
                {
                    OnAuthenticationFailed = context =>
                    {
                        // Without this, a misconfigured registration (for example one still issuing v1
                        // tokens) shows up only as clients looping on sign-in. The token is never logged.
                        // An expired token is routine: the client refreshes it and retries.
                        var level = context.Exception is SecurityTokenExpiredException
                            ? LogLevel.Information
                            : LogLevel.Warning;
                        CreateLogger(context.HttpContext).Log(
                            level,
                            "Rejected bearer token: {Reason}: {Detail}",
                            context.Exception.GetType().Name,
                            context.Exception.Message);
                        return Task.CompletedTask;
                    },
                    OnForbidden = context =>
                    {
                        // The token is valid but the caller may not use DevBrain. Say which check failed,
                        // so an operator can tell a missing role assignment from a missing scope.
                        var user = context.HttpContext.User;
                        CreateLogger(context.HttpContext).LogWarning(
                            "Refused caller {Caller}: hasRole={HasRole} hasPermission={HasPermission}",
                            user.FindFirst("oid")?.Value ?? "unknown",
                            user.IsInRole(DevBrainAuthenticationDefaults.UserRole),
                            HasRequiredPermission(user, resource.Scope));
                        return Task.CompletedTask;
                    },
                    OnTokenValidated = context =>
                    {
                        // The issuer already names the tenant. Checking tid as well keeps the single-tenant
                        // rule explicit and independent of how the issuer is configured.
                        var tokenTenant = context.Principal?.FindFirst("tid")?.Value;
                        if (!string.Equals(tokenTenant, resource.TenantId, StringComparison.OrdinalIgnoreCase))
                        {
                            context.Fail("Token tenant does not match the configured tenant.");
                        }

                        return Task.CompletedTask;
                    },
                    OnChallenge = context =>
                    {
                        // Point the client at the protected-resource metadata and name the scope to request.
                        // Entra needs the fully qualified scope, and clients read it from this header.
                        context.HandleResponse();
                        var challenge =
                            $"Bearer resource_metadata=\"{resource.MetadataUrl}\", scope=\"{resource.QualifiedScope}\"";
                        if (context.AuthenticateFailure is not null)
                        {
                            challenge += ", error=\"invalid_token\"";
                        }

                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        context.Response.Headers.WWWAuthenticate = challenge;
                        return Task.CompletedTask;
                    },
                };
            });

        services.AddAuthorization(options =>
        {
            options.AddPolicy(
                DevBrainAuthenticationDefaults.UserPolicy,
                policy => policy
                    .AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
                    .RequireAuthenticatedUser()
                    .RequireRole(DevBrainAuthenticationDefaults.UserRole)
                    .RequireAssertion(context => HasRequiredPermission(context.User, resource.Scope)));
        });

        return services;
    }

    private static ILogger CreateLogger(HttpContext context) =>
        context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("DevBrain.Server.Authentication");

    /// <summary>
    /// Publishes RFC 9728 protected-resource metadata that names Entra as the authorization server.
    /// Served at the origin and at the path-specific location, because clients probe both.
    /// </summary>
    public static IEndpointRouteBuilder MapProtectedResourceMetadata(
        this IEndpointRouteBuilder endpoints,
        string rateLimitPolicy)
    {
        foreach (var pattern in (string[])["/.well-known/oauth-protected-resource", "/.well-known/oauth-protected-resource/mcp"])
        {
            endpoints.MapGet(pattern, (HttpContext context, EntraResourceOptions resource) =>
                {
                    context.Response.Headers.CacheControl = "public, max-age=3600";
                    return Results.Json(new ProtectedResourceMetadataResponse(
                        Resource: resource.Resource,
                        AuthorizationServers: [resource.Authority],
                        ScopesSupported: [resource.QualifiedScope],
                        BearerMethodsSupported: ["header"],
                        ResourceName: "DevBrain"));
                })
                .AllowAnonymous()
                .RequireRateLimiting(rateLimitPolicy);
        }

        return endpoints;
    }

    /// <summary>
    /// A token issued on behalf of a user carries <c>scp</c> and must include the DevBrain scope. An
    /// app-only token has no <c>scp</c>; the app role, which the policy also requires, is its permission.
    /// </summary>
    internal static bool HasRequiredPermission(ClaimsPrincipal user, string scope)
    {
        var scopeClaims = user.FindAll("scp").ToArray();
        return scopeClaims.Length > 0
            ? scopeClaims.Any(claim => claim.Value
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains(scope, StringComparer.Ordinal))
            : IsAppOnlyToken(user);
    }

    /// <summary>
    /// A missing <c>scp</c> alone doesn't make a token app-only. An ID token issued to this registration
    /// has the same issuer, audience, and roles as an access token and no <c>scp</c>, and it must not
    /// work as a bearer token. Entra marks a real app-only token with <c>idtyp</c> = <c>app</c> when that
    /// optional claim is configured, and always gives it the same value for <c>sub</c> and <c>oid</c>.
    /// </summary>
    private static bool IsAppOnlyToken(ClaimsPrincipal user)
    {
        var identityType = user.FindFirst("idtyp")?.Value;
        if (!string.IsNullOrEmpty(identityType))
        {
            return string.Equals(identityType, "app", StringComparison.Ordinal);
        }

        var objectId = user.FindFirst("oid")?.Value;
        return !string.IsNullOrEmpty(objectId)
            && string.Equals(objectId, user.FindFirst("sub")?.Value, StringComparison.Ordinal);
    }

    /// <summary>The identity recorded in a document's <c>updatedBy</c>: the user's sign-in name, or the object ID.</summary>
    internal static string ResolveCallerIdentity(ClaimsPrincipal? user)
    {
        if (user?.Identity?.IsAuthenticated == true)
        {
            foreach (var claimType in (string[])["preferred_username", "upn", "oid"])
            {
                var value = user.FindFirst(claimType)?.Value;
                if (!string.IsNullOrEmpty(value))
                {
                    return value;
                }
            }
        }

        return "unknown";
    }

    internal sealed record ProtectedResourceMetadataResponse(
        [property: JsonPropertyName("resource")] string Resource,
        [property: JsonPropertyName("authorization_servers")] string[] AuthorizationServers,
        [property: JsonPropertyName("scopes_supported")] string[] ScopesSupported,
        [property: JsonPropertyName("bearer_methods_supported")] string[] BearerMethodsSupported,
        [property: JsonPropertyName("resource_name")] string ResourceName);
}
