using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SkyCD.App.PluginHost;
using SkyCD.Couchbase;
using SkyCD.Documents;
using SkyCD.Documents.Enum;
using SkyCD.Documents.Repository;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD.Models;
using SkyCD.Plugin.FileFormat.Csv.Export;
using SkyCD.Plugin.FileFormat.Json.Export;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD.Models;
using SkyCD.Plugin.Runtime.Documents;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Presentation.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitFormatRoundTripTests
{
    [Theory]
    [InlineData("legacy-ascd", ".ascd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task Split_ProducesReopenablePartsWithEveryEntryInOrder(string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        var documents = Enumerable.Range(1, 5).Select(index => new CatalogDocument
        {
            Id = $"file-{index}",
            Name = $"File{index}.txt",
            Type = CatalogDocumentType.File,
            Size = index
        }).ToArray();
        var manager = new FileFormatManager([
            new CsvCatalogPlugin(), new CsvListExportPlugin(), new JsonCatalogPlugin(),
            NativeAscdReaderFixture.CreateReader(), new LegacyCscdPlugin(), new LegacyScdPlugin(), new LegacyScdBinaryPlugin()
        ]);
        var catalog = new TestCatalog(documents, manager);
        Assert.Contains(catalog.WritableFormats,
            format => format.FormatId == formatId && format.Extensions.Contains(extension));

        var result = await new SplitPlanner(catalog).SplitAsync(catalog.Entries(), new SplitRequest
        {
            SourceName = "catalog",
            OutputFolder = workspace.Root,
            FileNamePattern = "part #N" + extension,
            FormatId = formatId,
            MaxEntriesPerPart = 2
        }, _ => Task.FromResult(true));

        Assert.Equal([2, 2, 1], result.Parts.Select(part => part.EntryCount));
        Assert.Equal(["part #1" + extension, "part #2" + extension, "part #3" + extension],
            result.Parts.Select(part => Path.GetFileName(part.Path)));

        var readFormatId = formatId == "legacy-scd-binary" ? "legacy-scd" : formatId;
        var expectedParts = documents.Chunk(2).ToArray();
        for (var index = 0; index < result.Parts.Count; index++)
        {
            var part = result.Parts[index];
            await using var stream = File.OpenRead(part.Path);
            if (formatId == "legacy-scd-binary")
            {
                var header = new byte[12];
                await stream.ReadExactlyAsync(header);
                Assert.Equal("# SkyCD File"u8.ToArray(), header);
                stream.Position = 0;
            }

            var reopened = await manager.ReadAsync(new FileFormatReadRequest
            {
                FormatId = readFormatId,
                FileName = Path.GetFileName(part.Path),
                Source = stream
            });
            Assert.True(reopened.Success, reopened.Error);
            Assert.Equal(expectedParts[index].Select(document => (document.Name, (long?)document.Size)),
                ReadEntries(reopened.Payload));
        }
    }

    [Theory]
    [InlineData("legacy-ascd", ".ascd", 1, 0)]
    [InlineData("legacy-ascd", ".ascd", 3, 1)]
    public async Task Split_ArchiveChildCountReflectsOnlyDirectChildrenInThePart(
        string formatId, string extension, int maxEntries, long expectedChildren)
    {
        using var workspace = new TestWorkspace();
        var manager = new FileFormatManager([new JsonCatalogPlugin(), NativeAscdReaderFixture.CreateReader()]);
        var catalog = new TestCatalog([
            new CatalogDocument
            {
                Id = "archive", Name = "Bundle.zip", Size = 200, ChildrenCount = 2,
                ContentsState = CatalogContentsState.Incomplete
            },
            new CatalogDocument
            {
                Id = "folder", ParentId = "archive", Name = "Nested", Type = CatalogDocumentType.Folder
            },
            new CatalogDocument { Id = "nested", ParentId = "folder", Name = "Nested.txt", Size = 500 },
            new CatalogDocument { Id = "outside", ParentId = "archive", Name = "Outside.txt" }
        ], manager);

        var split = await new SplitPlanner(catalog).SplitAsync(catalog.Entries(), new SplitRequest
        {
            SourceName = "catalog",
            OutputFolder = workspace.Root,
            FileNamePattern = "part #N" + extension,
            FormatId = formatId,
            MaxEntriesPerPart = maxEntries
        }, _ => Task.FromResult(true));

        Assert.True(split.Parts.Count > 1);
        var part = split.Parts[0];
        await using var stream = File.OpenRead(part.Path);
        var reopened = await manager.ReadAsync(new FileFormatReadRequest
        {
            FormatId = formatId,
            FileName = Path.GetFileName(part.Path),
            Source = stream
        });
        if (reopened.Payload is JsonElement json)
        {
            var archive = json.EnumerateArray().Single(row => row.GetProperty("id").GetString() == "archive");
            Assert.Equal(expectedChildren, archive.GetProperty("childrenCount").GetInt64());
            Assert.Equal(200L, archive.GetProperty("size").GetInt64());
            Assert.Equal("Incomplete", archive.GetProperty("contentsState").GetString());
        }
        else
        {
            var rows = Assert.IsType<List<Dictionary<string, object?>>>(reopened.Payload);
            var archive = Assert.Single(rows, row => (string?)row["id"] == "archive");
            Assert.Equal(expectedChildren, archive["childrenCount"]);
            Assert.Equal(200L, archive["size"]);
            Assert.Equal("Incomplete", archive["contentsState"]);
        }

        Assert.Equal(2L, catalog.Documents[0].ChildrenCount);
    }

    [Fact]
    public async Task Split_NativeFilesRetainMetadataAndReopenThroughHostRouting()
    {
        using var workspace = new TestWorkspace();
        using var databaseManager = new DatabaseManager();
        using var database = databaseManager.Connect("default", workspace.GetPath("catalog"));
        var repositories = new RepositoryManager(databaseManager);
        var repository = Assert.IsType<CatalogDocumentRepository>(repositories.For<CatalogDocument>());
        repository.Save("archive", new CatalogDocument
        {
            Id = "archive",
            Name = "Bundle.zip",
            Type = CatalogDocumentType.File,
            ChildrenCount = 2,
            ContentsState = CatalogContentsState.Incomplete,
            Properties = { ["Title"] = "retained metadata" }
        });
        repository.Save("first", new CatalogDocument
        {
            Id = "first", ParentId = "archive", Name = "First.txt", Type = CatalogDocumentType.File, Size = 24
        });
        repository.Save("second", new CatalogDocument
        {
            Id = "second", ParentId = "archive", Name = "Second.txt", Type = CatalogDocumentType.File, Size = 36
        });

        var formats = new FileFormatManager([NativeAscdReaderFixture.CreateReader()]);
        var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
            new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
            repositories.For<PluginDocument>());
        var state = new OpenCatalogState { Path = workspace.GetPath("catalog.ascd") };
        state.Attach(repository);
        var catalog = new CatalogServiceHost(state, () => throw new InvalidOperationException(), (_, error) => throw error)
            .ForPlugin("split.tests");
        var byId = await catalog.ReadDocumentsAsync().ToDictionaryAsync(record => record.Id);
        var records = new[] { byId["archive"], byId["first"], byId["second"] };
        var fileFormats = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats).FileFormats;
        Assert.Equal("legacy-ascd", fileFormats.DefaultWritingFormatId);

        var split = await new SplitPlanner(fileFormats).SplitAsync(records, new SplitRequest
        {
            SourceName = "catalog",
            OutputFolder = workspace.GetPath("parts"),
            FileNamePattern = "part #N.ascd",
            FormatId = "legacy-ascd",
            MaxEntriesPerPart = 2
        }, _ => Task.FromResult(true));

        Assert.Equal([2, 1], split.Parts.Select(part => part.EntryCount));
        var loader = new CatalogLoadService(formats);
        var progress = new Progress<int>(_ => { });
        var firstPart = await loader.LoadAsync(split.Parts[0].Path, (payload, _) => HostCatalogPayload.Extract(payload),
            progress);
        var root = Assert.Single(firstPart, document => document.Id == "archive");
        Assert.Equal("retained metadata", root.Properties["Title"]);
        Assert.Equal(CatalogContentsState.Incomplete, root.ContentsState);
        Assert.Equal(1L, root.ChildrenCount);
        var child = Assert.Single(firstPart, document => document.Id == "first");
        Assert.Equal(root.Id, child.ParentId);
        Assert.Equal(24L, child.Size);

        var secondPart = await loader.LoadAsync(split.Parts[1].Path, (payload, _) => HostCatalogPayload.Extract(payload),
            progress);
        var detached = Assert.Single(secondPart);
        Assert.Equal("second", detached.Id);
        Assert.Null(detached.ParentId);
        Assert.Equal(36L, detached.Size);
    }

    private static IEnumerable<(string Name, long? Size)> ReadEntries(object? payload) => payload switch
    {
        JsonElement json => json.EnumerateArray().Select(entry =>
            (entry.GetProperty("name").GetString()!, (long?)entry.GetProperty("size").GetInt64())),
        IReadOnlyList<Dictionary<string, object?>> rows => rows.Select(row =>
            ((string)row["name"]!, (long?)Convert.ToInt64(
                row.TryGetValue("sizeBytes", out var size) ? size : row["size"]))),
        LegacyScdCatalog scd => scd.Entries.Select(entry => (entry.Path, entry.SizeBytes)),
        LegacyCscdCatalog cscd => cscd.Entries.Select(entry => (entry.Path, entry.SizeBytes)),
        _ => throw new InvalidOperationException($"Unexpected split output payload type: {payload?.GetType()}.")
    };
}
