using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using SkyCD.Documents;
using SkyCD.Documents.Collections;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.Csv.Export;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD.Models;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitHierarchyRoundTripTests
{
    [Theory]
    [InlineData("legacy-ascd")]
    public async Task Split_PreservesLocalParentLinksAndReportsTheDetachedFolder(string formatId)
    {
        using var workspace = new TestWorkspace();
        var manager = new FileFormatManager([
            new LegacyAscdPlugin()
        ]);
        var catalog = CreateCatalog(manager);
        var warnings = new List<SplitDataLossPreview>();
        var parts = await SplitAsync(workspace, catalog, formatId, warnings);

        var firstPart = Assert.IsType<List<Dictionary<string, object?>>>(await ReadAsync(manager, parts[0], formatId));
        var secondPart = Assert.IsType<List<Dictionary<string, object?>>>(await ReadAsync(manager, parts[1], formatId));
        Assert.Equal([("first", "root"), ("root", "")], firstPart.Select(Links).OrderBy(link => link.Id));
        Assert.Equal([("second", "subfolder"), ("subfolder", "")],
            secondPart.Select(Links).OrderBy(link => link.Id));
        Assert.Equal("root", catalog.Documents[2].ParentId);
        var warning = Assert.Single(warnings);
        Assert.Equal(1, warning.PromotedEntryCount);
        if (formatId == "legacy-ascd")
        {
            var file = Assert.Single(secondPart, row => Links(row).Id == "second");
            var properties = Assert.IsType<string>(file["properties"]);
            var note = Assert.Single(XElement.Parse(properties).Elements("property"));
            Assert.Equal("Note", (string?)note.Attribute("name"));
            Assert.Equal("Contains <markup> & accents é", (string?)note.Attribute("value"));
        }
    }

    [Fact]
    public async Task Split_BinaryScdReconstructsAncestorsForDetachedEntries()
    {
        using var workspace = new TestWorkspace();
        var manager = new FileFormatManager([new LegacyScdPlugin(), new LegacyScdBinaryPlugin()]);
        var catalog = CreateCatalog(manager);
        var parts = await SplitAsync(workspace, catalog, "legacy-scd-binary", []);

        Assert.Equal([2, 2], parts.Select(part => part.EntryCount));
        var reopened = Assert.IsType<LegacyScdCatalog>(await ReadAsync(manager, parts[1], "legacy-scd"));
        Assert.Equal([@"Root", @"Root\Nested", @"Root\Nested\Second.txt"],
            reopened.Entries.Select(entry => entry.Path));
        Assert.Equal([true, true, false], reopened.Entries.Select(entry => entry.IsDirectory));
        Assert.Equal(17, reopened.Entries[^1].SizeBytes);
    }

    private static TestCatalog CreateCatalog(FileFormatManager manager) => new([
        new CatalogDocument { Id = "root", Name = "Root", Type = CatalogDocumentType.Folder },
        new CatalogDocument { Id = "first", ParentId = "root", Name = "First.txt", Size = 11 },
        new CatalogDocument
        {
            Id = "subfolder", ParentId = "root", Name = "Nested", Type = CatalogDocumentType.Folder
        },
        new CatalogDocument
        {
            Id = "second", ParentId = "subfolder", Name = "Second.txt", Size = 17,
            Properties = new PropertiesCollection(new Dictionary<string, object?>
            {
                ["Note"] = "Contains <markup> & accents é"
            })
        }
    ], manager);

    private static async Task<IReadOnlyList<SplitPart>> SplitAsync(TestWorkspace workspace, TestCatalog catalog,
        string formatId, List<SplitDataLossPreview> warnings)
    {
        var format = catalog.SaveHost.GetRewritableFormats().Single(format => format.FormatId == formatId);
        var result = await new SplitPlanner(catalog.SaveHost).SplitAsync(catalog.Entries(), new SplitRequest
        {
            FormatId = formatId,
            SourceName = "catalog",
            OutputFolder = workspace.Root,
            FileNamePattern = "part #N" + format.Extensions.First(),
            MaxEntriesPerPart = 2
        }, preview =>
        {
            warnings.Add(preview);
            return Task.FromResult(true);
        });
        Assert.Equal(2, result.Parts.Count);
        return result.Parts;
    }

    private static async Task<object?> ReadAsync(FileFormatManager manager, SplitPart part, string formatId)
    {
        await using var stream = File.OpenRead(part.Path);
        var result = await manager.ReadAsync(new FileFormatReadRequest
        {
            FormatId = formatId,
            FileName = Path.GetFileName(part.Path),
            Source = stream
        });
        return result.Payload;
    }

    private static (string Id, string ParentId) Links(Dictionary<string, object?> row) =>
        ((string)(row.TryGetValue("id", out var id) ? id : row["nodeId"])!, row["parentId"]?.ToString() ?? "");
}
