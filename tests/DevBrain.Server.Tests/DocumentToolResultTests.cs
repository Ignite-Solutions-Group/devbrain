using System.Text.Json;
using DevBrain.Core.Models;
using DevBrain.Core.Services;
using DevBrain.Server.Tools;
using Microsoft.AspNetCore.Http;

namespace DevBrain.Server.Tests;

/// <summary>
/// A tool result is JSON text inside an MCP "content" array. ChatGPT shows an empty result when
/// that JSON has a top-level "content" field of its own, so no tool may return one.
/// </summary>
public sealed class DocumentToolResultTests
{
    private const string Body = "# Title\n\nBody text.";

    private readonly SingleDocumentStore _store = new(new BrainDocument
    {
        Id = "ref:sample",
        Key = "ref:sample",
        Project = "default",
        Content = Body,
        Tags = ["reference"],
        UpdatedAt = DateTimeOffset.Parse("2026-01-02T03:04:05Z"),
        UpdatedBy = "user@contoso.com",
        ContentHash = "abc123",
        ContentLength = Body.Length,
    });

    private ServerDocumentTools CreateTools() => new(_store, null!, null!, new HttpContextAccessor());

    [Fact]
    public async Task GetDocument_ReturnsTheBodyAsText_NotContent()
    {
        using var result = JsonDocument.Parse(await CreateTools().GetDocument("ref:sample", "default"));
        var root = result.RootElement;

        Assert.False(root.TryGetProperty("content", out _));
        Assert.Equal(Body, root.GetProperty("text").GetString());
        Assert.Equal("ref:sample", root.GetProperty("key").GetString());
        Assert.Equal("default", root.GetProperty("project").GetString());
        Assert.Equal("reference", root.GetProperty("tags")[0].GetString());
        Assert.Equal("user@contoso.com", root.GetProperty("updatedBy").GetString());
        Assert.Equal("abc123", root.GetProperty("contentHash").GetString());
        Assert.Equal(Body.Length, root.GetProperty("contentLength").GetInt32());
    }

    [Fact]
    public async Task GetDocument_ReportsAMissingDocumentAsText()
    {
        var result = await CreateTools().GetDocument("ref:missing", "default");

        Assert.Equal("Document not found: 'ref:missing'", result);
    }

    [Fact]
    public async Task UpsertDocument_ReturnsMetadataWithoutTheBody()
    {
        var json = await CreateTools().UpsertDocument("ref:sample", "new body", ["a"], "default");
        using var result = JsonDocument.Parse(json);
        var root = result.RootElement;

        Assert.False(root.TryGetProperty("content", out _));
        Assert.False(root.TryGetProperty("text", out _));
        Assert.Equal("ref:sample", root.GetProperty("key").GetString());
        Assert.Equal("new body".Length, root.GetProperty("contentLength").GetInt32());
        Assert.Equal("new body", _store.Document.Content);
    }

    [Fact]
    public async Task ProjectSuggestion_IsReturnedAsText_NotContent()
    {
        _store.Listing = [new BrainDocument { Key = "_suggestion", Content = "Did you mean project 'default'?" }];

        using var listed = JsonDocument.Parse(await CreateTools().ListDocuments(null, "defualt"));
        using var searched = JsonDocument.Parse(await CreateTools().SearchDocuments("anything", "defualt"));

        foreach (var suggestion in new[] { listed.RootElement[0], searched.RootElement[0] })
        {
            Assert.False(suggestion.TryGetProperty("content", out _));
            Assert.Equal("_suggestion", suggestion.GetProperty("key").GetString());
            Assert.Equal("Did you mean project 'default'?", suggestion.GetProperty("text").GetString());
        }
    }

    internal sealed class SingleDocumentStore(BrainDocument document) : IDocumentStore
    {
        public BrainDocument Document { get; private set; } = document;

        public IReadOnlyList<BrainDocument> Listing { get; set; } = [];

        public Task<BrainDocument?> GetAsync(string key, string project) =>
            Task.FromResult(key == Document.Key && project == Document.Project ? Document : null);

        public Task<BrainDocument> UpsertAsync(BrainDocument document)
        {
            Document = document;
            return Task.FromResult(document);
        }

        public Task<ConditionalWriteResult> ReplaceIfHashMatchesAsync(BrainDocument document, string expectedContentHash) => throw new NotSupportedException();
        public Task<IReadOnlyList<BrainDocument>> ListAsync(string project, string? prefix = null) => Task.FromResult(Listing);
        public Task<IReadOnlyList<BrainDocument>> SearchAsync(string query, string project) => Task.FromResult(Listing);
        public Task<BrainDocument?> GetMetadataAsync(string key, string project) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string key, string project) => throw new NotSupportedException();
        public Task<BrainDocument> AppendAsync(string key, string project, string content, string separator, string[] tags, string updatedBy) => throw new NotSupportedException();
        public Task<ChunkedUpsertResult> UpsertChunkAsync(string key, string project, string content, int chunkIndex, int totalChunks, string[] tags, string updatedBy) => throw new NotSupportedException();
    }
}
