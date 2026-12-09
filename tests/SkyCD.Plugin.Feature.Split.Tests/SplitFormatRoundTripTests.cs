using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD.Models;
using SkyCD.Plugin.FileFormat.Csv.Export;
using SkyCD.Plugin.FileFormat.Json.Export;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD.Models;
using SkyCD.Plugin.Runtime.Managers;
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
        Assert.Contains(catalog.SaveHost.GetRewritableFormats(),
            format => format.FormatId == formatId && format.Extensions.Contains(extension));
        Assert.DoesNotContain(catalog.SaveHost.GetRewritableFormats(), format => format.FormatId == "skycd-csv-list");

        var result = await new SplitPlanner(catalog.SaveHost).SplitAsync(catalog.Entries(), new SplitRequest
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

        var split = await new SplitPlanner(catalog.SaveHost).SplitAsync(catalog.Entries(), new SplitRequest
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
