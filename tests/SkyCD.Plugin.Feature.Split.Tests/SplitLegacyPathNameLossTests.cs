using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Documents.Collections;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.Runtime.Exceptions;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitLegacyPathNameLossTests
{
    [Theory]
    [InlineData("legacy-scd", ".scd", false)]
    [InlineData("legacy-scd", ".scd", true)]
    [InlineData("legacy-cscd", ".cscd", false)]
    [InlineData("legacy-cscd", ".cscd", true)]
    [InlineData("legacy-scd-binary", ".scd", false)]
    [InlineData("legacy-scd-binary", ".scd", true)]
    public async Task Split_OnlyWarnsAboutPathSyntaxForWrittenEntries(string formatId, string extension, bool unsafeChild)
    {
        using var workspace = new TestWorkspace();
        var folder = workspace.GetPath("parts");
        var formats = new FileFormatManager([new LegacyScdPlugin(), new LegacyCscdPlugin(), new LegacyScdBinaryPlugin()]);
        var catalog = new TestCatalog([
            new CatalogDocument
            {
                Id = "library",
                Name = "Renamed/Library",
                Type = CatalogDocumentType.Folder,
                Properties = new PropertiesCollection(new Dictionary<string, object?> { ["Note"] = "Source root metadata" })
            },
            new CatalogDocument
            {
                Id = "child",
                ParentId = "library",
                Name = unsafeChild ? " Path/entry.txt " : "Ordinary name (1).txt",
                Size = 24
            }
        ], formats);
        var confirmations = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            new SplitPlanner(catalog.SaveHost).SplitAsync(catalog.Entries(), new SplitRequest
            {
                SourceName = "catalog",
                OutputFolder = folder,
                FormatId = formatId,
                FileNamePattern = "part #N" + extension,
                MaxEntriesPerPart = 1
            }, preview =>
            {
                confirmations++;
                Assert.Contains(preview.FormatLosses, item => item.Category == FileFormatDataLossCategories.Entries &&
                    item.Name == FileFormatDataLossFields.PropertyKeyPrefix + "Note" && item.AffectedCount == 1);
                var pathWarnings = preview.FormatLosses.Where(item => item.Name is FileFormatDataLossFields.LegacyReservedPathSyntax or "Entry names changed by legacy path syntax");
                if (unsafeChild)
                {
                    var item = Assert.Single(pathWarnings);
                    Assert.Equal(1, item.AffectedCount);
                    Assert.Equal("\" Path/entry.txt \"", item.Sample);
                }
                else
                {
                    Assert.Empty(pathWarnings);
                }
                return Task.FromResult(false);
            }));

        Assert.Equal(1, confirmations);
        Assert.False(Directory.Exists(folder));
    }

    [Theory]
    [InlineData("legacy-scd")]
    [InlineData("legacy-scd-binary")]
    public async Task Split_RollsBackAValidPartWhenALaterPartHasAnEmbeddedNul(string formatId)
    {
        using var workspace = new TestWorkspace();
        var formats = new FileFormatManager([new LegacyScdPlugin(), new LegacyScdBinaryPlugin()]);
        var catalog = new TestCatalog([
            new CatalogDocument { Id = "valid", Name = "normal.txt", Size = 24 },
            new CatalogDocument { Id = "invalid", Name = "bad\0name.txt", Size = 24 }
        ], formats);
        var request = new SplitRequest
        {
            SourceName = "catalog",
            OutputFolder = workspace.Root,
            FormatId = formatId,
            FileNamePattern = "part #N.scd",
            MaxEntriesPerPart = 1
        };

        var failure = await Assert.ThrowsAsync<FileFormatWriteFailedException>(() =>
            new SplitPlanner(catalog.SaveHost).SplitAsync(catalog.Entries(), request, _ => Task.FromResult(true)));

        Assert.Contains("NUL character", failure.Message);
        Assert.Empty(Directory.GetFileSystemEntries(workspace.Root));
    }

}
