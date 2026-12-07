using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD.Models;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitBinaryScdNameLossTests
{
    private const string FormatId = "legacy-scd-binary";
    private const string NameLoss = "Entry names changed by Windows-1252 encoding";

    [Fact]
    public async Task Split_BinaryScdWarnsOnceAndUsesTheSameReplacementInTheWrittenPart()
    {
        using var workspace = new TestWorkspace();
        var output = workspace.GetPath("parts");
        var formats = new FileFormatManager([new LegacyScdPlugin(), new LegacyScdBinaryPlugin()]);
        var catalog = new TestCatalog([
            new CatalogDocument { Id = "lt", Name = "Čia.txt", Size = 24 },
            new CatalogDocument { Id = "emoji", Name = "Music 🎵.txt", Size = 24 },
            new CatalogDocument { Id = "ansi", Name = "Résumé €.txt", Size = 24 }
        ], formats);
        var request = new SplitRequest
        {
            SourceName = "catalog",
            OutputFolder = output,
            FormatId = FormatId,
            FileNamePattern = "part #N.scd",
            MaxEntriesPerPart = 1
        };
        var planner = new SplitPlanner(catalog.SaveHost);
        FileFormatDataLossItem? item = null;
        var confirmations = 0;
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            planner.SplitAsync(catalog.Entries(), request, preview =>
            {
                confirmations++;
                item = Assert.Single(preview.FormatLosses, candidate => candidate.Name is FileFormatDataLossFields.Windows1252Names or NameLoss);
                return Task.FromResult(false);
            }));
        Assert.Equal(1, confirmations);
        Assert.False(Directory.Exists(output));
        Assert.NotNull(item);
        Assert.Equal(2, item.AffectedCount);
        Assert.StartsWith(catalog.Documents[0].Name + " → ", item.Sample);

        var result = await planner.SplitAsync(catalog.Entries(), request, _ => Task.FromResult(true));
        Assert.Equal(3, result.Parts.Count);
        foreach (var (part, entry) in result.Parts.Zip(catalog.Documents))
        {
            await using var stream = File.OpenRead(part.Path);
            var reopened = await formats.ReadAsync(new FileFormatReadRequest
            {
                FormatId = "legacy-scd",
                FileName = Path.GetFileName(part.Path),
                Source = stream
            });
            Assert.True(reopened.Success, reopened.Error);
            var path = Assert.Single(Assert.IsType<LegacyScdCatalog>(reopened.Payload).Entries).Path;
            if (entry.Id == "ansi")
            {
                Assert.Equal(entry.Name, path);
            }
            else
            {
                Assert.NotEqual(entry.Name, path);
            }
        }
    }
}
