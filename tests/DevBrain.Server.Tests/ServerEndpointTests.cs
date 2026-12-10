using System.Collections.Concurrent;
using System.ComponentModel;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using DevBrain.Server.Authentication;
using DevBrain.Server.Tools;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol.Server;
using OpenTelemetry.Trace;

namespace DevBrain.Server.Tests;

public sealed class ServerEndpointTests : IClassFixture<DevBrainWebApplicationFactory>
{
    private const string FrontDoorId = "5f0c2a8e-1d3b-4c6a-9e7f-0a1b2c3d4e5f";
    private const string OtherTenantId = "99999999-9999-9999-9999-999999999999";

    private readonly HttpClient _client;
    private readonly DevBrainWebApplicationFactory _factory;

    public ServerEndpointTests(DevBrainWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
        });
    }

    [Fact]
    public void ServerPublishesAllTwelveDocumentToolContracts()
    {
        var toolNames = typeof(ServerDocumentTools)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(name => name is not null)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "AppendDocument",
                "ApplyEditDocument",
                "CompareDocument",
                "DeleteDocument",
                "EditTags",
                "GetDocument",
                "GetDocumentMetadata",
                "ListDocuments",
                "PreviewEditDocument",
                "SearchDocuments",
                "UpsertDocument",
                "UpsertDocumentChunked",
            },
            toolNames);
    }

    [Theory]
    [InlineData("DevBrain.User", "documents.readwrite", "pairwise-subject", null, true)]
    [InlineData("DevBrain.User", "openid documents.readwrite profile", "pairwise-subject", null, true)]
    // App-only tokens have no scp; the app role is their permission. Entra gives them sub == oid.
    [InlineData("DevBrain.User", null, "principal-1", null, true)]
    [InlineData("DevBrain.User", null, "pairwise-subject", "app", true)]
    // A user's ID token for this registration also has the role and no scp. It must not pass.
    [InlineData("DevBrain.User", null, "pairwise-subject", null, false)]
    [InlineData("DevBrain.User", null, "principal-1", "user", false)]
    [InlineData("DevBrain.User", null, null, null, false)]
    [InlineData(null, "documents.readwrite", "pairwise-subject", null, false)]
    [InlineData(null, null, "principal-1", null, false)]
    [InlineData("Some.Other.Role", "documents.readwrite", "pairwise-subject", null, false)]
    [InlineData("DevBrain.User", "documents.read", "pairwise-subject", null, false)]
    [InlineData("DevBrain.User", "Documents.ReadWrite", "pairwise-subject", null, false)]
    public async Task UserPolicy_RequiresTheAppRoleAndTheScopeOnDelegatedTokens(
        string? role,
        string? scope,
        string? subject,
        string? identityType,
        bool expected)
    {
        var claims = new List<Claim> { new("oid", "principal-1") };
        if (subject is not null)
        {
            claims.Add(new Claim("sub", subject));
        }
        if (identityType is not null)
        {
            claims.Add(new Claim("idtyp", identityType));
        }
        if (role is not null)
        {
            claims.Add(new Claim("roles", role));
        }
        if (scope is not null)
        {
            claims.Add(new Claim("scp", scope));
        }
        var user = new ClaimsPrincipal(new ClaimsIdentity(
            claims,
            JwtBearerDefaults.AuthenticationScheme,
            nameType: "preferred_username",
            roleType: "roles"));

        var authorization = _factory.Services.GetRequiredService<IAuthorizationService>();
        var result = await authorization.AuthorizeAsync(user, resource: null, DevBrainAuthenticationDefaults.UserPolicy);

        Assert.Equal(expected, result.Succeeded);
    }

    [Fact]
    public void CallerIdentity_PrefersTheSignInNameThenFallsBackToTheObjectId()
    {
        static ClaimsPrincipal User(params Claim[] claims) =>
            new(new ClaimsIdentity(claims, JwtBearerDefaults.AuthenticationScheme));

        Assert.Equal(
            "user@example.com",
            EntraAuthentication.ResolveCallerIdentity(User(new Claim("preferred_username", "user@example.com"), new Claim("oid", "object-1"))));
        Assert.Equal(
            "upn@example.com",
            EntraAuthentication.ResolveCallerIdentity(User(new Claim("upn", "upn@example.com"), new Claim("oid", "object-1"))));
        Assert.Equal("object-1", EntraAuthentication.ResolveCallerIdentity(User(new Claim("oid", "object-1"))));
        Assert.Equal("unknown", EntraAuthentication.ResolveCallerIdentity(new ClaimsPrincipal(new ClaimsIdentity())));
        Assert.Equal("unknown", EntraAuthentication.ResolveCallerIdentity(null));
    }

    [Theory]
    [InlineData("common", DevBrainWebApplicationFactory.ClientId, "https://devbrain.example.com")]
    [InlineData("organizations", DevBrainWebApplicationFactory.ClientId, "https://devbrain.example.com")]
    [InlineData(DevBrainWebApplicationFactory.TenantId, "not-a-guid", "https://devbrain.example.com")]
    [InlineData(DevBrainWebApplicationFactory.TenantId, DevBrainWebApplicationFactory.ClientId, "http://devbrain.example.com")]
    [InlineData(DevBrainWebApplicationFactory.TenantId, DevBrainWebApplicationFactory.ClientId, "https://devbrain.example.com/mcp")]
    [InlineData(DevBrainWebApplicationFactory.TenantId, DevBrainWebApplicationFactory.ClientId, "devbrain.example.com")]
    public void EntraResourceOptions_RejectsUnsupportedConfiguration(string tenantId, string clientId, string baseUrl)
    {
        Assert.Throws<InvalidOperationException>(
            () => new EntraResourceOptions(tenantId, clientId, baseUrl, "documents.readwrite"));
    }

    [Fact]
    public void EntraResourceOptions_DerivesTheResourceAndScopeFromThePublicOrigin()
    {
        var options = new EntraResourceOptions(
            DevBrainWebApplicationFactory.TenantId.ToUpperInvariant(),
            DevBrainWebApplicationFactory.ClientId.ToUpperInvariant(),
            "https://devbrain.example.com/",
            "documents.readwrite");

        Assert.Equal("https://devbrain.example.com/mcp", options.Resource);
        Assert.Equal("https://devbrain.example.com/mcp/documents.readwrite", options.QualifiedScope);
        Assert.Equal($"https://login.microsoftonline.com/{DevBrainWebApplicationFactory.TenantId}/v2.0", options.Authority);
        Assert.Equal(DevBrainWebApplicationFactory.ClientId, options.ClientId);
        // A loopback http origin is accepted so the server can run locally.
        Assert.Equal(
            "http://localhost:5000/mcp",
            new EntraResourceOptions(DevBrainWebApplicationFactory.TenantId, DevBrainWebApplicationFactory.ClientId, "http://localhost:5000", "documents.readwrite").Resource);
    }

    [Fact]
    public async Task Healthz_IsAnonymousAndHealthy()
    {
        using var response = await _client.GetAsync("/healthz", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<Dictionary<string, string>>(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("healthy", body!["status"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("22222222-2222-2222-2222-222222222222")]
    public async Task FrontDoorCheck_RejectsRequestsWithoutThisProfilesId(string? frontDoorIdHeader)
    {
        await using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("FrontDoor:Id", FrontDoorId));
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/.well-known/oauth-protected-resource");
        if (frontDoorIdHeader is not null)
        {
            request.Headers.Add("X-Azure-FDID", frontDoorIdHeader);
        }

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Theory]
    [InlineData(FrontDoorId)]
    [InlineData("33333333-3333-3333-3333-333333333333, " + FrontDoorId)]
    public async Task FrontDoorCheck_AllowsRequestsStampedWithThisProfilesId(string frontDoorIdHeader)
    {
        await using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("FrontDoor:Id", FrontDoorId));
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/.well-known/oauth-protected-resource");
        request.Headers.Add("X-Azure-FDID", frontDoorIdHeader);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task FrontDoorCheck_LeavesHealthzOpenForPlatformProbes()
    {
        await using var factory = _factory.WithWebHostBuilder(builder => builder.UseSetting("FrontDoor:Id", FrontDoorId));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/healthz", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task McpWithoutBearerToken_ChallengesWithMetadataUrlAndQualifiedScope()
    {
        using var response = await _client.PostAsync("/mcp", JsonContent.Create(new { }), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(
            "Bearer resource_metadata=\"https://devbrain.example.com/.well-known/oauth-protected-resource\", "
            + "scope=\"https://devbrain.example.com/mcp/documents.readwrite\"",
            Assert.Single(response.Headers.GetValues("WWW-Authenticate")));
    }

    [Theory]
    [InlineData("/.well-known/oauth-protected-resource")]
    [InlineData("/.well-known/oauth-protected-resource/mcp")]
    public async Task ProtectedResourceMetadata_NamesEntraAsTheAuthorizationServer(string path)
    {
        using var response = await _client.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!.AsObject();
        Assert.Equal("https://devbrain.example.com/mcp", body["resource"]!.GetValue<string>());
        Assert.Equal(
            [$"https://login.microsoftonline.com/{DevBrainWebApplicationFactory.TenantId}/v2.0"],
            body["authorization_servers"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Equal(
            ["https://devbrain.example.com/mcp/documents.readwrite"],
            body["scopes_supported"]!.AsArray().Select(node => node!.GetValue<string>()));
        Assert.Equal(["header"], body["bearer_methods_supported"]!.AsArray().Select(node => node!.GetValue<string>()));
    }

    [Theory]
    [InlineData("GET", "/.well-known/oauth-authorization-server")]
    [InlineData("POST", "/register")]
    [InlineData("GET", "/authorize")]
    [InlineData("GET", "/callback")]
    [InlineData("POST", "/token")]
    public async Task SelfHostedOAuthEndpoints_AreGone(string method, string path)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task EntraUserTokenWithRoleAndScope_ReachesTheMcpServer()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var responseText = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var jsonText = response.Content.Headers.ContentType?.MediaType == "text/event-stream"
            ? responseText.Split('\n', StringSplitOptions.TrimEntries)
                .Single(line => line.StartsWith("data: ", StringComparison.Ordinal))[6..]
            : responseText;
        var body = JsonNode.Parse(jsonText)!.AsObject();
        Assert.True(body["result"] is not null, responseText);
        Assert.Contains(
            "2026-07-28",
            body!["result"]!["supportedVersions"]!.AsArray().Select(node => node!.GetValue<string>()));
    }

    [Fact]
    public async Task AppOnlyTokenWithTheAppRole_ReachesTheMcpServer()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(
            scope: null,
            preferredUsername: null,
            subject: DevBrainWebApplicationFactory.ObjectId));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task IdTokenForTheRegistration_IsNotAcceptedAsAnAccessToken()
    {
        // Same issuer, audience, and roles as an access token, but no scp and a pairwise subject.
        using var response = await SendDiscoverAsync(_factory.CreateToken(scope: null));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task EntraV1Token_IsRejected()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(
            issuer: $"https://sts.windows.net/{DevBrainWebApplicationFactory.TenantId}/",
            audience: "https://devbrain.example.com/mcp"));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task TokenWithAV1IssuerButTheRightAudienceAndTenant_IsRejected()
    {
        // Only the issuer is wrong, so this fails only while issuer validation is on.
        using var response = await SendDiscoverAsync(_factory.CreateToken(
            issuer: $"https://sts.windows.net/{DevBrainWebApplicationFactory.TenantId}/"));

        AssertInvalidToken(response);
    }

    [Theory]
    [InlineData(SecurityAlgorithms.RsaSha384)]
    [InlineData(SecurityAlgorithms.RsaSsaPssSha256)]
    public async Task TokenSignedByTheTrustedKeyWithAnotherAlgorithm_IsRejected(string algorithm)
    {
        // The key is the trusted one, so this fails only while the algorithm is pinned to RS256.
        using var response = await SendDiscoverAsync(_factory.CreateToken(algorithm: algorithm));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task ConfiguredOrigin_CanReadTheChallengeAndTheMetadata()
    {
        const string origin = "https://app.example.com";
        using var client = _factory
            .WithWebHostBuilder(builder => builder.UseSetting("Cors:AllowedOrigins:0", origin))
            .CreateClient();

        using var challengeRequest = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = JsonContent.Create(new { }) };
        challengeRequest.Headers.Add("Origin", origin);
        using var challenge = await client.SendAsync(challengeRequest, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, challenge.StatusCode);
        Assert.Equal(origin, Assert.Single(challenge.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("WWW-Authenticate", string.Join(",", challenge.Headers.GetValues("Access-Control-Expose-Headers")));

        using var metadataRequest = new HttpRequestMessage(HttpMethod.Get, "/.well-known/oauth-protected-resource");
        metadataRequest.Headers.Add("Origin", origin);
        using var metadata = await client.SendAsync(metadataRequest, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, metadata.StatusCode);
        Assert.Equal(origin, Assert.Single(metadata.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Fact]
    public async Task TokenSignedWithASymmetricKey_IsRejected()
    {
        var symmetricKey = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) { KeyId = "test-key" };

        using var response = await SendDiscoverAsync(_factory.CreateToken(
            signingKey: symmetricKey,
            algorithm: SecurityAlgorithms.HmacSha256));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task TokenForAnotherAudience_IsRejected()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(audience: "33333333-3333-3333-3333-333333333333"));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task TokenWhoseAudienceIsTheResourceUrl_IsRejected()
    {
        // Entra v1 tokens use the Application ID URI as the audience. Only v2 tokens are supported.
        using var response = await SendDiscoverAsync(_factory.CreateToken(audience: "https://devbrain.example.com/mcp"));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task TokenFromAnotherTenant_IsRejected()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(
            issuer: $"https://login.microsoftonline.com/{OtherTenantId}/v2.0",
            tenantId: OtherTenantId));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task TokenWithAnotherTenantsTidClaim_IsRejected()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(tenantId: OtherTenantId));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task ExpiredToken_IsRejected()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(expires: DateTime.UtcNow.AddMinutes(-30)));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task TokenSignedWithAnUnknownKey_IsRejected()
    {
        using var otherKey = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(otherKey) { KeyId = "unknown-key" };

        using var response = await SendDiscoverAsync(_factory.CreateToken(signingKey: signingKey));

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task MalformedToken_IsRejected()
    {
        using var response = await SendDiscoverAsync("not-a-jwt");

        AssertInvalidToken(response);
    }

    [Fact]
    public async Task UserWithoutTheAppRole_IsForbidden()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(roles: []));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task DelegatedTokenWithoutTheScope_IsForbidden()
    {
        using var response = await SendDiscoverAsync(_factory.CreateToken(scope: "some.other.scope"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task ServerWithTelemetryEnabled_ExportsRequestTelemetry()
    {
        // A loopback stand-in for the Application Insights ingestion endpoint. Exporting a request to it runs
        // the whole OpenTelemetry and Azure Monitor path, which is where mismatched package versions fail.
        var cancellationToken = TestContext.Current.CancellationToken;
        var ingested = new ConcurrentQueue<string>();
        var ingestionBuilder = WebApplication.CreateSlimBuilder();
        ingestionBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        ingestionBuilder.Logging.ClearProviders();
        await using var ingestion = ingestionBuilder.Build();
        ingestion.Run(async context =>
        {
            using var body = new MemoryStream();
            await context.Request.Body.CopyToAsync(body, context.RequestAborted);
            if (body.Length > 0)
            {
                ingested.Enqueue($"{context.Request.Method} {context.Request.Path}");
            }

            await context.Response.WriteAsJsonAsync(
                new { itemsReceived = 1, itemsAccepted = 1, errors = Array.Empty<object>() },
                context.RequestAborted);
        });
        await ingestion.StartAsync(cancellationToken);
        var ingestionUrl = ingestion.Urls.Single();

        var connectionString =
            $"InstrumentationKey=00000000-0000-0000-0000-000000000000;IngestionEndpoint={ingestionUrl}/;LiveEndpoint={ingestionUrl}/";
        await using var factory = _factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("APPLICATIONINSIGHTS_CONNECTION_STRING", connectionString);
            builder.ConfigureTestServices(services => services.Configure<AzureMonitorOptions>(options =>
            {
                // Keep the test off the disk and off the timer-driven Live Metrics channel.
                options.DisableOfflineStorage = true;
                options.EnableLiveMetrics = false;
                options.TracesPerSecond = null;
                options.SamplingRatio = 1.0F;
            }));
        });
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        using var health = await client.GetAsync("/healthz", cancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        using var unauthenticated = await client.PostAsync("/mcp", JsonContent.Create(new { }), cancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        // The server records a request just after it sends the response, so flush until the export arrives.
        var tracerProvider = factory.Services.GetRequiredService<TracerProvider>();
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (!ingested.Contains("POST /v2.1/track") && DateTime.UtcNow < deadline)
        {
            Assert.True(tracerProvider.ForceFlush(10_000));
            await Task.Delay(50, cancellationToken);
        }

        Assert.Contains("POST /v2.1/track", ingested);
    }

    private static void AssertInvalidToken(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = Assert.Single(response.Headers.GetValues("WWW-Authenticate"));
        Assert.StartsWith(
            "Bearer resource_metadata=\"https://devbrain.example.com/.well-known/oauth-protected-resource\"",
            challenge,
            StringComparison.Ordinal);
        Assert.EndsWith(", error=\"invalid_token\"", challenge, StringComparison.Ordinal);
    }

    private async Task<HttpResponseMessage> SendDiscoverAsync(string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = 1,
                method = "server/discover",
                @params = new
                {
                    _meta = new Dictionary<string, object>
                    {
                        ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
                        ["io.modelcontextprotocol/clientCapabilities"] = new { },
                        ["io.modelcontextprotocol/clientInfo"] = new { name = "DevBrain.Server.Tests", version = "1.0.0" },
                    },
                },
            }),
        };
        request.Headers.Authorization = new("Bearer", token);
        request.Headers.Add("MCP-Protocol-Version", "2026-07-28");
        request.Headers.Add("Mcp-Method", "server/discover");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        return await _client.SendAsync(request, TestContext.Current.CancellationToken);
    }
}

/// <summary>
/// Hosts the server with its real token validation. Only the source of Entra's signing keys is replaced,
/// so issuer, audience, tenant, lifetime, role, and scope checks all run as they do in production.
/// </summary>
public sealed class DevBrainWebApplicationFactory : WebApplicationFactory<Program>
{
    public const string TenantId = "11111111-1111-1111-1111-111111111111";
    public const string ClientId = "22222222-2222-2222-2222-222222222222";
    public const string Issuer = $"https://login.microsoftonline.com/{TenantId}/v2.0";
    public const string ObjectId = "00000000-0000-0000-0000-000000000001";

    private readonly RSA _rsa = RSA.Create(2048);
    private readonly RsaSecurityKey _signingKey;

    public DevBrainWebApplicationFactory()
    {
        _signingKey = new RsaSecurityKey(_rsa) { KeyId = "test-key" };
    }

    public string CreateToken(
        string issuer = Issuer,
        string audience = ClientId,
        string tenantId = TenantId,
        string[]? roles = null,
        string? scope = "documents.readwrite",
        string? preferredUsername = "user@example.com",
        DateTime? expires = null,
        SecurityKey? signingKey = null,
        string subject = "pairwise-subject-for-this-app",
        string algorithm = SecurityAlgorithms.RsaSha256)
    {
        var expiresAt = expires ?? DateTime.UtcNow.AddMinutes(10);
        var claims = new Dictionary<string, object>
        {
            ["oid"] = ObjectId,
            ["sub"] = subject,
            ["tid"] = tenantId,
            ["ver"] = "2.0",
            ["roles"] = JsonSerializer.SerializeToElement(roles ?? [DevBrainAuthenticationDefaults.UserRole]),
        };
        if (scope is not null)
        {
            claims["scp"] = scope;
        }
        if (preferredUsername is not null)
        {
            claims["preferred_username"] = preferredUsername;
        }

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            NotBefore = expiresAt.AddMinutes(-20),
            IssuedAt = expiresAt.AddMinutes(-20),
            Expires = expiresAt,
            SigningCredentials = new SigningCredentials(signingKey ?? _signingKey, algorithm),
        });
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("AllowedHosts", "localhost");
        builder.UseSetting("CosmosDb:AccountEndpoint", "https://localhost:8081");
        builder.UseSetting("OAuth:BaseUrl", "https://devbrain.example.com");
        builder.UseSetting("OAuth:EntraTenantId", TenantId);
        builder.UseSetting("OAuth:EntraClientId", ClientId);
        builder.ConfigureServices(services =>
        {
            // Stand in for Entra's published signing keys so validation never calls out to the network.
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var entraConfiguration = new OpenIdConnectConfiguration { Issuer = Issuer };
                entraConfiguration.SigningKeys.Add(_signingKey);
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(entraConfiguration);
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _rsa.Dispose();
        }
    }
}
