using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Documents.Collections;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.Catalog;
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
            NativeAscdReaderFixture.CreateReader()
        ]);
        var catalog = CreateCatalog(manager);
        var warnings = new List<SplitDataLossPreview>();
        var parts = await SplitAsync(workspace, catalog, formatId, warnings);

        var firstPart = await HostCatalogPayload.ReadRecordsAsync(manager, parts[0].Path, formatId);
        var secondPart = await HostCatalogPayload.ReadRecordsAsync(manager, parts[1].Path, formatId);
        Assert.Equal([("first", "root"), ("root", "")], firstPart.Select(Links).OrderBy(link => link.Id));
        Assert.Equal([("second", "subfolder"), ("subfolder", "")],
            secondPart.Select(Links).OrderBy(link => link.Id));
        Assert.Equal("root", catalog.Documents[2].ParentId);
        var warning = Assert.Single(warnings);
        Assert.Equal(1, warning.PromotedEntryCount);
        if (formatId == "legacy-ascd")
        {
            var file = Assert.Single(secondPart, record => record.Id == "second");
            var note = file.Properties["Note"];
            Assert.Equal("Contains <markup> & accents é", note is JsonElement json ? json.GetString() : note);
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
        var reopened = await HostCatalogPayload.ReadRecordsAsync(manager, parts[1].Path, "legacy-scd");
        Assert.Equal([@"Root", @"Root\Nested", @"Root\Nested\Second.txt"],
            reopened.Select(entry => entry.Path));
        Assert.Equal([true, true, false], reopened.Select(entry => entry.Kind == CatalogRecordKind.Folder));
        Assert.Equal(17, reopened[^1].Size);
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
        var format = catalog.WritableFormats.Single(format => format.FormatId == formatId);
        var result = await new SplitPlanner(catalog).SplitAsync(catalog.Entries(), new SplitRequest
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

    private static (string Id, string ParentId) Links(CatalogRecord record) =>
        (record.Id, record.ParentId ?? "");
}
