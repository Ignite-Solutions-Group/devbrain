using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Threading.RateLimiting;
using Azure.Core;
using Azure.Identity;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using DevBrain.Core.Services;
using DevBrain.Server.Authentication;
using DevBrain.Server.Tools;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Primitives;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Protocol;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

EnsureConfig(configuration, "CosmosDb:AccountEndpoint");
EnsureConfig(configuration, "OAuth:BaseUrl");
EnsureConfig(configuration, "OAuth:EntraTenantId");
EnsureConfig(configuration, "OAuth:EntraClientId");
var entraResource = EntraResourceOptions.FromConfiguration(configuration);

var maxRequestBodySize = ReadPositiveInt(configuration, "Server:MaxRequestBodySizeBytes", 4 * 1024 * 1024);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = maxRequestBodySize);

var applicationInsightsConnectionString = configuration["APPLICATIONINSIGHTS_CONNECTION_STRING"];
if (!string.IsNullOrWhiteSpace(applicationInsightsConnectionString))
{
    builder.Services
        .AddOpenTelemetry()
        .UseAzureMonitor(options => options.ConnectionString = applicationInsightsConnectionString);
}

builder.Services.AddProblemDetails();
builder.Services.AddHttpContextAccessor();

builder.Services.AddSingleton(sp =>
{
    var endpoint = sp.GetRequiredService<IConfiguration>()["CosmosDb:AccountEndpoint"]!;
    return new CosmosClient(endpoint, (TokenCredential)new DefaultAzureCredential(), new CosmosClientOptions
    {
        UseSystemTextJsonSerializerWithOptions = new JsonSerializerOptions(),
    });
});

builder.Services.AddSingleton<IDocumentStore, CosmosDocumentStore>();
builder.Services.AddSingleton<IDocumentEditService, DocumentEditService>();
builder.Services.AddSingleton<ITagEditService, TagEditService>();

builder.Services.AddDevBrainEntraAuthentication(entraResource);

var rateLimitPermitCount = ReadPositiveInt(configuration, "RateLimit:PermitLimit", 120);
var rateLimitWindowSeconds = ReadPositiveInt(configuration, "RateLimit:WindowSeconds", 60);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("public", httpContext => RateLimitPartition.GetFixedWindowLimiter(
        partitionKey: httpContext.User.FindFirst("oid")?.Value
            ?? httpContext.Connection.RemoteIpAddress?.ToString()
            ?? "unknown",
        factory: _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = rateLimitPermitCount,
            Window = TimeSpan.FromSeconds(rateLimitWindowSeconds),
            QueueLimit = 0,
            AutoReplenishment = true,
        }));
});

var allowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
if (allowedOrigins.Length > 0)
{
    // The default policy covers every endpoint, including the metadata a browser-based client reads
    // before it has a token. WWW-Authenticate is exposed so that client can read the 401 challenge.
    builder.Services.AddCors(options => options.AddDefaultPolicy(
        policy => policy
            .WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders("WWW-Authenticate")));
}

builder.Services
    .AddMcpServer(options =>
    {
        options.ServerInfo = new Implementation
        {
            Name = "DevBrain",
            Title = "DevBrain",
            Version = ServerVersion(),
            Description = "Persistent developer knowledge shared across MCP clients.",
        };
        options.ServerInstructions =
            "Use colon-separated document keys. Use preview/apply for safe exact-text edits and metadata/compare before retrieving or rewriting large documents.";
    })
    .WithHttpTransport(options => options.Stateless = true)
    .WithTools<ServerDocumentTools>();

var frontDoorId = configuration["FrontDoor:Id"]?.Trim();

var app = builder.Build();

app.UseExceptionHandler();
if (!string.IsNullOrEmpty(frontDoorId))
{
    // Only accept traffic stamped by this deployment's Azure Front Door profile, so the platform host
    // name can't be used to bypass the edge WAF. /healthz stays reachable for Container Apps probes,
    // which connect to the replica directly.
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.Equals("/healthz", StringComparison.OrdinalIgnoreCase)
            || IsFromFrontDoor(context.Request.Headers["X-Azure-FDID"], frontDoorId))
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
    });
}
if (allowedOrigins.Length > 0)
{
    app.UseCors();
}
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/healthz", () => Results.Ok(new { status = "healthy" }))
    .AllowAnonymous();
app.MapProtectedResourceMetadata("public");

app.MapMcp("/mcp")
    .RequireAuthorization(DevBrainAuthenticationDefaults.UserPolicy)
    .RequireRateLimiting("public");

app.Logger.LogInformation(
    "DevBrain {Version} configured MCP stateless=true resource={Resource} authority={Authority} scope={Scope}",
    ServerVersion(),
    entraResource.Resource,
    entraResource.Authority,
    entraResource.QualifiedScope);

app.Run();

// X-Azure-FDID holds a comma-separated list when requests pass through more than one Front Door profile.
static bool IsFromFrontDoor(StringValues headerValues, string frontDoorId) =>
    headerValues
        .SelectMany(value => (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        .Any(value => string.Equals(value, frontDoorId, StringComparison.OrdinalIgnoreCase));

static void EnsureConfig(IConfiguration config, string key)
{
    if (string.IsNullOrWhiteSpace(config[key]))
    {
        throw new InvalidOperationException($"Required configuration value '{key}' is missing or empty.");
    }
}

static int ReadPositiveInt(IConfiguration config, string key, int defaultValue)
{
    var value = config[key];
    if (string.IsNullOrWhiteSpace(value))
    {
        return defaultValue;
    }

    if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed <= 0)
    {
        throw new InvalidOperationException($"Configuration value '{key}' must be a positive whole number.");
    }

    return parsed;
}

// The release version lives in Directory.Build.props. InformationalVersion carries a "+<commit>"
// suffix when source revision stamping is on, which serverInfo and logs don't need.
static string ServerVersion() =>
    typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
    ?? "0.0.0";

public partial class Program;
