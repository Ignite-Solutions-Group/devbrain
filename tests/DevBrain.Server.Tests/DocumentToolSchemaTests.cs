using System.Net.Http.Json;
using System.Text.Json;
using DevBrain.Core.Models;
using DevBrain.Core.Services;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace DevBrain.Server.Tests;

/// <summary>
/// The input schema each tool publishes in tools/list, read over HTTP from the running server. A parameter
/// the documentation calls optional must not be listed as required: the server refuses a call that leaves
/// a required parameter out.
/// </summary>
public sealed class DocumentToolSchemaTests(DevBrainWebApplicationFactory factory) : IClassFixture<DevBrainWebApplicationFactory>
{
    public static TheoryData<string, string[], string[]> Tools => new()
    {
        { "UpsertDocument", ["key", "content"], ["tags", "project"] },
        { "GetDocument", ["key"], ["project"] },
        { "GetDocumentMetadata", ["key"], ["project"] },
        { "CompareDocument", ["key"], ["content", "contentHash", "project"] },
        { "PreviewEditDocument", ["key", "oldText", "newText"], ["expectedOccurrences", "caseSensitive", "project"] },
        { "ApplyEditDocument", ["key", "oldText", "newText", "expectedContentHash"], ["expectedOccurrences", "caseSensitive", "project"] },
        { "ListDocuments", [], ["prefix", "project"] },
        { "DeleteDocument", ["key"], ["project"] },
        { "AppendDocument", ["key", "content"], ["separator", "tags", "project"] },
        { "UpsertDocumentChunked", ["key", "content", "chunkIndex", "totalChunks"], ["tags", "project"] },
        { "SearchDocuments", ["query"], ["project"] },
        { "EditTags", ["key"], ["add", "remove", "project"] },
    };

    [Theory]
    [MemberData(nameof(Tools))]
    public async Task Tool_RequiresOnlyItsMandatoryParameters(string toolName, string[] required, string[] optional)
    {
        var tools = await ListToolsAsync();
        var schema = tools.Single(tool => tool.GetProperty("name").GetString() == toolName).GetProperty("inputSchema");

        var published = schema.TryGetProperty("required", out var requiredElement)
            ? requiredElement.EnumerateArray().Select(name => name.GetString()!).Order(StringComparer.Ordinal).ToArray()
            : [];
        Assert.Equal(required.Order(StringComparer.Ordinal), published);

        var properties = schema.GetProperty("properties").EnumerateObject().Select(property => property.Name);
        Assert.Equal(required.Concat(optional).Order(StringComparer.Ordinal), properties.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EveryPublishedToolIsCovered()
    {
        var published = (await ListToolsAsync()).Select(tool => tool.GetProperty("name").GetString()!);

        Assert.Equal(published.Order(StringComparer.Ordinal), Tools.Select(row => (string)row.Data.Item1).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task ToolCall_ThatOmitsOptionalParameters_UsesTheirDefaults()
    {
        using var client = CreateClient(new DocumentToolResultTests.SingleDocumentStore(SampleDocument()));

        var result = await SendAsync(client, "tools/call", new { name = "GetDocument", arguments = new { key = "ref:sample" } });

        Assert.False(result.TryGetProperty("isError", out var isError) && isError.GetBoolean());
        using var document = JsonDocument.Parse(result.GetProperty("content")[0].GetProperty("text").GetString()!);
        Assert.Equal("default", document.RootElement.GetProperty("project").GetString());
        Assert.Equal("Body text.", document.RootElement.GetProperty("text").GetString());
    }

    private static BrainDocument SampleDocument() => new()
    {
        Id = "ref:sample",
        Key = "ref:sample",
        Project = "default",
        Content = "Body text.",
        Tags = [],
        UpdatedAt = DateTimeOffset.Parse("2026-01-02T03:04:05Z"),
        UpdatedBy = "user@contoso.com",
    };

    private async Task<JsonElement[]> ListToolsAsync()
    {
        using var client = CreateClient(new DocumentToolResultTests.SingleDocumentStore(SampleDocument()));

        var result = await SendAsync(client, "tools/list", new { });

        return [.. result.GetProperty("tools").EnumerateArray()];
    }

    private HttpClient CreateClient(IDocumentStore store) =>
        factory
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton(store)))
            .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    private async Task<JsonElement> SendAsync(HttpClient client, string method, object parameters)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method, @params = parameters }),
        };
        request.Headers.Authorization = new("Bearer", factory.CreateToken());
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {body}");

        // The server answers with JSON or with a single server-sent event, depending on the transport's choice.
        var json = response.Content.Headers.ContentType?.MediaType == "text/event-stream"
            ? body.Split('\n').Last(line => line.StartsWith("data:", StringComparison.Ordinal))["data:".Length..]
            : body;
        using var message = JsonDocument.Parse(json);
        Assert.False(message.RootElement.TryGetProperty("error", out var error), error.ToString());
        return message.RootElement.GetProperty("result").Clone();
    }
}
