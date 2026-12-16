using SkyCD.App;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SkyCD.App.PluginHost;
using SkyCD.App.Views;
using SkyCD.Database.CouchbaseLite;
using SkyCD.Documents;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.Runtime.Discovery;
using SkyCD.Plugin.Runtime.Documents;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.Presentation.Catalog;
using SkyCD.Presentation.ViewModels;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Services;
using SkyCD.Plugin.Feature.Split;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.Feature.Split.ViewModels;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using SkyCD.UI.Localization;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

[Collection(nameof(SplitLocalizationCollection))]
public sealed class SplitLegacyPathCaseCollisionTests
{
    private const string FileFolderLoss = "File paths also needed as folders on reopen";
    private const string NormalizedLoss = "Entries merged on reopen because paths normalize to the same name";
    private const string ReservedLoss = "Entry names changed by legacy path syntax";
    private const string CaseLoss = "Paths merged on reopen because their capitalization differs";
    private const string SizeNameLoss = "Paths changed because names resemble legacy size prefixes";

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task LegacySaveAsAndSplitWarnAboutWhitespaceOnlyAncestors(
        string formatId, string extension)
    {
        const string blankAncestorLoss = "Entries whose paths lose a whitespace-only parent folder on reopen";
        using var workspace = new TestWorkspace();
        CatalogDocument[] documents =
        [
            new() { Id = "media", Name = "Disc", Type = CatalogDocumentType.Media },
            new() { Id = "blank", ParentId = "media", Name = " ", Type = CatalogDocumentType.Folder },
            new() { Id = "nested", ParentId = "blank", Name = "report.txt", Size = 24 },
            new() { Id = "sibling", ParentId = "media", Name = "report.txt", Size = 48 },
            new() { Id = "other", ParentId = "blank", Name = "notes.txt", Size = 12 }
        ];
        using var catalog = await CreateCatalog(workspace, documents);
        var saver = new CatalogSaveService(catalog.Formats);
        var destination = workspace.GetPath("save" + extension);
        Assert.False(await saver.SaveAsync(destination, documents, [], preview =>
        {
            AssertWarnings(preview.Items, collision: true);
            return Task.FromResult(false);
        }, selectedFormatId: formatId));
        Assert.False(File.Exists(destination));

        var planner = new SplitPlanner(catalog.Host.FileFormats);
        var output = workspace.GetPath("parts");
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(catalog.Entries,
            Request(output, formatId, extension, documents.Length), preview =>
            {
                AssertWarnings(preview.FormatLosses, collision: true);
                return Task.FromResult(false);
            }));
        Assert.False(Directory.Exists(output));

        Assert.True(await saver.SaveAsync(destination, documents, [], _ => Task.FromResult(true),
            selectedFormatId: formatId));
        var reopened = await Reopen(destination);
        Assert.Single(reopened, entry => entry.Name == "report.txt");
        AssertDirectlyUnderDisc(reopened, "notes.txt");

        // A detached part receives a stored path. The current reader can reconstruct the blank
        // ancestor from that path even though the writer reports it as a possible loss.
        var result = await planner.SplitAsync(catalog.Entries, Request(output, formatId, extension, 1), preview =>
        {
            AssertWarnings(preview.FormatLosses, collision: false);
            return Task.FromResult(true);
        });
        var notes = await Reopen(result.Parts[^1].Path);
        var detachedDisc = Assert.Single(notes, entry => entry.Name == "Disc");
        var detachedParent = Assert.Single(notes, entry => entry.ParentId == detachedDisc.Id);
        Assert.Equal(" ", detachedParent.Name);
        Assert.Equal(CatalogDocumentType.Folder, detachedParent.Type);
        Assert.Equal(detachedParent.Id, Assert.Single(notes, entry => entry.Name == "notes.txt").ParentId);

        static void AssertWarnings(IReadOnlyList<FileFormatDataLossItem> items, bool collision)
        {
            Assert.Equal(2, Assert.Single(items, item => item.Name == blankAncestorLoss).AffectedCount);
            if (collision)
            {
                // Both the blank folder and its report merge with their counterparts under Disc.
                Assert.Equal(4, Assert.Single(items, item => item.Name == NormalizedLoss).AffectedCount);
            }
            else
            {
                Assert.DoesNotContain(items, item => item.Name == NormalizedLoss);
            }
        }

        Task<IReadOnlyList<CatalogDocument>> Reopen(string path) => HostCatalogPayload.LoadAsync(catalog.Formats, path);

        static void AssertDirectlyUnderDisc(IReadOnlyList<CatalogDocument> entries, string name)
        {
            var disc = Assert.Single(entries, entry => entry.Name == "Disc");
            Assert.Equal(disc.Id, Assert.Single(entries, entry => entry.Name == name).ParentId);
        }
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task SplitDeclinedSizeNameWarningDoesNotCreateOutput(string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "file", Name = "[1 Bytes] report", Size = -1 }
        ]);
        var output = workspace.GetPath("parts");
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(
            catalog.Entries, Request(output, formatId, extension, 1), preview =>
            {
                Assert.Equal(1, Assert.Single(preview.FormatLosses, item => item.Name == SizeNameLoss).AffectedCount);
                return Task.FromResult(false);
            }));
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData(2, 0)]
    [InlineData(1, 1)]
    public async Task BinarySplitWarnsOnlyWhenSizeShapedFolderBecomesALeaf(int limit, int expected)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "folder", Name = "[1 Bytes] report", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "child", ParentId = "folder", Name = "file.txt", Size = 24 }
        ]);
        var result = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.Root, "legacy-scd-binary", ".scd", limit), preview =>
            {
                var warning = preview.FormatLosses.Where(item => item.Name == SizeNameLoss).ToArray();
                if (expected == 0) Assert.Empty(warning);
                else Assert.Equal(expected, Assert.Single(warning).AffectedCount);
                return Task.FromResult(true);
            });
        Assert.Equal(2 / limit, result.Parts.Count);
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task SplitChecksOnlyThePartsItWillActuallyWrite(string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "mixed", Name = "Readme.txt", Size = 24 },
            new CatalogDocument { Id = "upper", Name = "README.txt", Size = 24 }
        ]);
        var output = workspace.GetPath("together");
        var entries = catalog.Entries;
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(entries,
            Request(output, formatId, extension, 2), preview =>
            {
                var caseLosses = preview.FormatLosses.Where(item => item.Name == CaseLoss);
                if (formatId == "legacy-scd-binary")
                {
                    Assert.All(caseLosses, item => Assert.Equal(2, item.AffectedCount));
                }
                else
                {
                    Assert.Empty(caseLosses);
                }
                return Task.FromResult(false);
            }));
        Assert.False(Directory.Exists(output));

        var byCount = await planner.SplitAsync(entries,
            Request(workspace.GetPath("by-count"), formatId, extension, 1), NoCaseCollision);
        Assert.Equal(2, byCount.Parts.Count);

        var trialPath = workspace.GetPath("trial" + extension);
        await catalog.Host.FileFormats.GetWriter(formatId).WriteAsync(trialPath,
            new[] { entries[0] }.ToAsyncEnumerable());
        var measuredSize = new FileInfo(trialPath).Length;
        var bySize = await planner.SplitAsync(entries,
            Request(workspace.GetPath("by-size"), formatId, extension, 2, measuredSize), NoCaseCollision);
        Assert.Equal(2, bySize.Parts.Count);
    }

    [Theory]
    [InlineData("legacy-scd", ".scd", "games", 0)]
    [InlineData("legacy-cscd", ".cscd", "games", 0)]
    [InlineData("legacy-scd-binary", ".scd", "games", 2)]
    [InlineData("legacy-scd", ".scd", "Other", 0)]
    public async Task SplitDetectsAncestorAliasesWhenBothParentRowsAreInOtherParts(
        string formatId, string extension, string secondDirectoryName, int expectedCount)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "a", ParentId = "games-upper", Name = "A.txt", Size = 24 },
            new CatalogDocument { Id = "b", ParentId = "games-lower", Name = "B.txt", Size = 24 },
            new CatalogDocument { Id = "games-upper", Name = "Games", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "filler", Name = "Unrelated.txt", Size = 24 },
            new CatalogDocument { Id = "games-lower", Name = secondDirectoryName, Type = CatalogDocumentType.Folder }
        ]);
        catalog.AddVirtualCollection();
        var confirmations = 0;
        var result = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.Root, formatId, extension, 2), preview =>
            {
                confirmations++;
                Assert.Equal(1, Assert.Single(preview.FormatLosses, item =>
                    item.Category == FileFormatDataLossCategories.Collections && item.Name == "virtualCollections")
                    .AffectedCount);
                var collisions = preview.FormatLosses.Where(item => item.Name == CaseLoss);
                if (expectedCount > 0)
                {
                    Assert.All(collisions, item => Assert.Equal(expectedCount, item.AffectedCount));
                }
                else
                {
                    Assert.Empty(collisions);
                }

                return Task.FromResult(true);
            });

        Assert.Equal(1, confirmations);
        Assert.Equal([2, 2, 1], result.Parts.Select(part => part.EntryCount));
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task SplitDoesNotFoldCaseSensitiveHttpsResourcePaths(string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "mixed", Name = "https://example.com/Readme", Size = 24 },
            new CatalogDocument { Id = "upper", Name = "https://example.com/README", Size = 24 }
        ]);
        var result = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.Root, formatId, extension, 2), NoCaseCollision);
        Assert.Single(result.Parts);
    }

    [Fact]
    public async Task SplitBinaryUsesTheDecodedLeafNamesOfTheFinalPart()
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "ambiguous", Name = "[1MB] README.txt", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "file", Name = "Readme.txt", Size = 24 }
        ]);
        var result = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.Root, "legacy-scd-binary", ".scd", 2), preview =>
            {
                Assert.All(preview.FormatLosses.Where(item => item.Name == CaseLoss),
                    item => Assert.Equal(2, item.AffectedCount));
                return Task.FromResult(true);
            });
        Assert.Single(result.Parts);
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task SplitWarnsOnlyWhenFinalPartsMergeNormalizedNames(string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "media", Name = "[Disk]", Type = CatalogDocumentType.Media },
            new CatalogDocument { Id = "space", Name = " ", ParentId = "media", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "nested", Name = "report", ParentId = "space", Size = 24 },
            new CatalogDocument { Id = "sibling", Name = "report", ParentId = "media", Size = 48 }
        ]);
        var output = workspace.GetPath("together");
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        var request = Request(output, formatId, extension, 4);
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(catalog.Entries, request,
            preview => Confirm(preview, false)));
        Assert.False(Directory.Exists(output));

        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => planner.SplitAsync(catalog.Entries, request,
            preview =>
            {
                cancellation.Cancel();
                return Confirm(preview, true);
            }, cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(output));

        var result = await planner.SplitAsync(catalog.Entries, request, preview => Confirm(preview, true));
        var part = Assert.Single(result.Parts);
        var opened = await HostCatalogPayload.LoadAsync(catalog.Formats, part.Path);
        Assert.Equal(24L, Assert.Single(opened, entry => entry.Name == "report").Size);
        Assert.DoesNotContain(opened, entry => entry.Name == " ");

        var separated = await planner.SplitAsync(catalog.Entries,
            Request(workspace.GetPath("separate"), formatId, extension, 1), preview =>
            {
                Assert.DoesNotContain(preview.FormatLosses, item => item.Name == NormalizedLoss);
                return Task.FromResult(true);
            });
        Assert.Equal(4, separated.Parts.Count);

        static Task<bool> Confirm(SplitDataLossPreview preview, bool accept)
        {
            // The folder also collapses into the media root, so both merged paths affect two entries.
            Assert.Equal(4, Assert.Single(preview.FormatLosses, item => item.Name == NormalizedLoss).AffectedCount);
            Assert.Equal(1, Assert.Single(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.LegacyReservedPathSyntax or ReservedLoss).AffectedCount);
            Assert.DoesNotContain(preview.FormatLosses, item => item.Name == CaseLoss);
            return Task.FromResult(accept);
        }
    }

    [Fact]
    public async Task SplitDoesNotCountNormalizedCollisionsAgainAsCaseCollisions()
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "media", Name = "[Disk]", Type = CatalogDocumentType.Media },
            new CatalogDocument { Id = "space", Name = " ", ParentId = "media", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "nested", Name = "report", ParentId = "space", Size = 24 },
            new CatalogDocument { Id = "sibling", Name = "report", ParentId = "media", Size = 48 },
            new CatalogDocument { Id = "upper", Name = "REPORT", ParentId = "media", Size = 96 }
        ]);
        var output = workspace.GetPath("together");
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(
            catalog.Entries, Request(output, "legacy-scd", ".scd", 5), preview =>
            {
                Assert.Equal(4, Assert.Single(preview.FormatLosses, item => item.Name == NormalizedLoss).AffectedCount);
                Assert.DoesNotContain(preview.FormatLosses, item => item.Name == CaseLoss);
                return Task.FromResult(false);
            }));
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task SplitWarnsWhenAFilePathIsAlsoNeededByADescendantInTheSamePart(
        string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "item", Name = "branch", Size = 24 },
            new CatalogDocument { Id = "child", Name = "child", ParentId = "directory", Size = 48 },
            new CatalogDocument { Id = "directory", Name = "branch", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "other", Name = "other", Size = 96 }
        ]);
        var output = workspace.GetPath("together");
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        var request = Request(output, formatId, extension, 2);
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(catalog.Entries, request,
            preview => Confirm(preview, false)));
        Assert.False(Directory.Exists(output));

        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => planner.SplitAsync(catalog.Entries, request,
            preview =>
            {
                cancellation.Cancel();
                return Confirm(preview, true);
            }, cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(output));

        var result = await planner.SplitAsync(catalog.Entries, request, preview => Confirm(preview, true));
        Assert.Equal(2, result.Parts.Count);
        var opened = await HostCatalogPayload.LoadAsync(catalog.Formats, result.Parts[0].Path);
        var child = Assert.Single(opened, entry => entry.Name == "child");
        var parent = Assert.Single(opened, entry => entry.Id == child.ParentId);
        if (formatId == "legacy-scd-binary")
        {
            Assert.Equal(CatalogDocumentType.Folder, parent.Type);
            Assert.EndsWith("branch", parent.Name);
            Assert.DoesNotContain(opened, entry => entry.Name == "branch" && entry.Type == CatalogDocumentType.File);
        }
        else
        {
            Assert.Equal("branch", parent.Name);
            Assert.Equal(CatalogDocumentType.File, parent.Type);
            Assert.Equal(24L, parent.Size);
            Assert.Equal(1L, parent.ChildrenCount);
        }

        var separated = await planner.SplitAsync(catalog.Entries,
            Request(workspace.GetPath("separate"), formatId, extension, 1), preview =>
            {
                Assert.DoesNotContain(preview.FormatLosses, item => item.Name == FileFolderLoss);
                return Task.FromResult(true);
            });
        Assert.Equal(4, separated.Parts.Count);

        static Task<bool> Confirm(SplitDataLossPreview preview, bool accept)
        {
            var loss = Assert.Single(preview.FormatLosses, item => item.Name == FileFolderLoss);
            Assert.Equal(1, loss.AffectedCount);
            Assert.Contains("branch", loss.Sample);
            Assert.DoesNotContain(preview.FormatLosses, item => item.Name == NormalizedLoss);
            return Task.FromResult(accept);
        }
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task SplitOmitsFileFolderConflictWhenUnknownSizeFileReopensAsFolder(
        string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "item", Name = "branch", Size = -1 },
            new CatalogDocument { Id = "child", Name = "child", ParentId = "directory", Size = 48 },
            new CatalogDocument { Id = "directory", Name = "branch", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "other", Name = "other", Size = 96 }
        ]);

        var planner = new SplitPlanner(catalog.Host.FileFormats);
        var result = await planner.SplitAsync(catalog.Entries,
            Request(workspace.GetPath("together"), formatId, extension, 2), preview =>
            {
                Assert.DoesNotContain(preview.FormatLosses, item => item.Name == FileFolderLoss);
                return Task.FromResult(true);
            });
        Assert.Equal(2, result.Parts.Count);
        var opened = await HostCatalogPayload.LoadAsync(catalog.Formats, result.Parts[0].Path);
        var child = Assert.Single(opened, entry => entry.Name == "child");
        var parent = Assert.Single(opened, entry => entry.Id == child.ParentId);
        Assert.Equal("branch", parent.Name);
        Assert.Equal(CatalogDocumentType.Folder, parent.Type);
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task HttpsPathsAndCollisionWarningsFollowTheActualSplitParts(string formatId, string extension)
    {
        const string firstParent = "https://example.test/branch//?mode=a#first";
        const string secondParent = "https://example.test/branch//?mode=b#second";
        const string mergedPath = "https://example.test/branch//report%20%3F%23";
        const string explicitPath = "https://other.example.test/report?mode=c#selection";
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "a", Name = firstParent, Type = CatalogDocumentType.NetworkFolder, Size = 24 },
            new CatalogDocument { Id = "a-child", ParentId = "a", Name = "report ?#", Type = CatalogDocumentType.NetworkResource, Size = 48 },
            new CatalogDocument { Id = "b", Name = secondParent, Type = CatalogDocumentType.NetworkFolder, Size = 24 },
            new CatalogDocument { Id = "b-child", ParentId = "b", Name = "report ?#", Type = CatalogDocumentType.NetworkResource, Size = 96 },
            new CatalogDocument { Id = "domain", Name = "other.example.test", Type = CatalogDocumentType.NetworkFolder },
            new CatalogDocument { Id = "explicit", ParentId = "domain", Name = explicitPath, Type = CatalogDocumentType.NetworkResource, Size = 12 },
            new CatalogDocument { Id = "local", Name = "Local", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "literal", ParentId = "local", Name = "https://literal.example.test/payload", Size = 128 },
            new CatalogDocument { Id = "library", Name = "Library", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "bare-literal", ParentId = "library", Name = "https://bare.example.test/literal-name", Size = 256 }
        ]);
        var destination = workspace.CreateFile("existing" + extension, "original");
        var documents = catalog.Repositories.For<CatalogDocument>().GetAll();
        Assert.False(await new CatalogSaveService(catalog.Formats).SaveAsync(destination, documents, [], preview =>
        {
            Assert.Equal(2, Assert.Single(preview.Items, item => item.Name == NormalizedLoss).AffectedCount);
            return Task.FromResult(false);
        }, selectedFormatId: formatId));
        Assert.Equal("original", File.ReadAllText(destination));

        var output = workspace.GetPath("together");
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        var request = Request(output, formatId, extension, catalog.Entries.Count);
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(catalog.Entries, request,
            preview =>
            {
                Assert.Equal(2, Assert.Single(preview.FormatLosses, item => item.Name == NormalizedLoss).AffectedCount);
                return Task.FromResult(false);
            }));
        Assert.False(Directory.Exists(output));

        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => planner.SplitAsync(catalog.Entries, request,
            preview =>
            {
                Assert.Contains(preview.FormatLosses, item => item.Name == NormalizedLoss);
                cancellation.Cancel();
                return Task.FromResult(true);
            }, cancellationToken: cancellation.Token));
        Assert.False(Directory.Exists(output));

        foreach (var limit in new[] { 2, 1 })
        {
            var result = await planner.SplitAsync(catalog.Entries,
                Request(workspace.GetPath($"separate-{limit}"), formatId, extension, limit),
                preview =>
                {
                    Assert.DoesNotContain(preview.FormatLosses, item => item.Name == NormalizedLoss);
                    Assert.Contains(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.LegacyReservedPathSyntax or ReservedLoss);
                    return Task.FromResult(true);
                });

            var resources = new List<CatalogDocument>();
            var literalFiles = new List<CatalogDocument>();
            foreach (var part in result.Parts)
            {
                var reopened = await HostCatalogPayload.LoadAsync(catalog.Formats, part.Path);
                resources.AddRange(reopened.Where(entry => entry.Type == CatalogDocumentType.NetworkResource));
                literalFiles.AddRange(reopened.Where(entry => entry.Name is "payload" or "literal-name"));
            }

            Assert.Contains(resources, entry => entry.Name == firstParent);
            Assert.Contains(resources, entry => entry.Name == secondParent);
            Assert.Equal(new[] { 48L, 96L }, resources.Where(entry => entry.Name == mergedPath)
                .Select(entry => entry.Size).Order());
            Assert.Contains(resources, entry => entry.Name == explicitPath && entry.Size == 12);
            Assert.Equal(2, literalFiles.Count);
            Assert.All(literalFiles, entry => Assert.Equal(CatalogDocumentType.File, entry.Type));
            Assert.DoesNotContain(resources, entry => entry.Name.Contains("literal.example.test", StringComparison.Ordinal) ||
                entry.Name.Contains("bare.example.test", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("legacy-scd", ".scd", ".", "en")]
    [InlineData("legacy-cscd", ".cscd", "..", "en")]
    [InlineData("legacy-scd-binary", ".scd", ".", "en")]
    [InlineData("legacy-scd", ".scd", ".", "lt")]
    [InlineData("legacy-cscd", ".cscd", "..", "lt")]
    [InlineData("legacy-scd-binary", ".scd", ".", "lt")]
    public async Task LegacySaveAndSplitExplainAmbiguousHttpsDotSegmentsBeforeWriting(
        string formatId, string extension, string name, string cultureName)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "parent", Name = "https://example.test/branch", Type = CatalogDocumentType.NetworkFolder },
            new CatalogDocument { Id = "dot", ParentId = "parent", Name = name, Type = CatalogDocumentType.NetworkResource },
        ]);
        var localization = LocalizationService.Current;
        var previousCulture = localization.CurrentCulture;
        SplitTestLocalization.EnsureRegistered();
        try
        {
            localization.SetCulture(CultureInfo.GetCultureInfo(cultureName));
            var expected = cultureName == "lt"
                ? $"Senaisiais SCD ir CSCD formatais negalima įrašyti elemento „{name}“ po HTTPS adresu. Pervadinkite elementą arba pasirinkite kitą formatą."
                : $"Legacy SCD and CSCD cannot save the entry ‘{name}’ below an HTTPS address. Rename the entry or choose another format.";
            var destination = workspace.CreateFile("existing" + extension, "original");
            var documents = catalog.Repositories.For<CatalogDocument>().GetAll();
            var saver = new CatalogSaveService(catalog.Formats);
            var saveFailure = await Assert.ThrowsAnyAsync<Exception>(() =>
                saver.SaveAsync(destination, documents, [], _ => Task.FromResult(true),
                    selectedFormatId: formatId));
            Assert.NotNull(saveFailure);
            Assert.Equal("original", File.ReadAllText(destination));

            foreach (var (limit, size) in new[] { (1, ""), (2, ""), (2, "1") })
            {
                var output = workspace.GetPath($"parts-{limit}-{size}");
                var planner = new SplitPlanner(catalog.Host.FileFormats);
                var viewModel = new SplitDialogViewModel(
                    SplitTranslations.Provider, "catalog", catalog.Entries.Count, output,
                    [new SplitFormatOption(formatId, "Legacy", extension, [extension])], formatId,
                    (request, progress, token) => planner.SplitAsync(catalog.Entries, request,
                        _ => Task.FromResult(true), progress, token))
                {
                    EntriesPerPart = limit.ToString(CultureInfo.InvariantCulture),
                    PartSize = size,
                    FileNamePattern = "part {n}" + extension
                };
                viewModel.NextCommand.Execute(null);
                viewModel.NextCommand.Execute(null);
                await viewModel.SplitCommand.ExecuteAsync(null);

                Assert.Equal(expected, viewModel.ErrorText);
                Assert.Null(viewModel.OutcomeMessage);
                Assert.False(Directory.Exists(output));
            }
        }
        finally
        {
            localization.SetCulture(previousCulture);
        }
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task LegacySaveAsAndSplitKeepLiteralFileKindAndHttpsQueryIdentity(string formatId, string extension)
    {
        const string literal = "https://bare.example.test/literal-name";
        const string explicitPath = @"https://other.example.test/report?mode=a\b#frag\ment";
        const string canonical = "https://other.example.test/report?mode=a%5Cb#frag%5Cment";
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "library", Name = "Library", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "literal", ParentId = "library", Name = literal, Size = 24 },
            new CatalogDocument { Id = "remote", Name = explicitPath, Type = CatalogDocumentType.NetworkResource, Size = 48 }
        ]);
        var destination = workspace.GetPath("save" + extension);
        var documents = catalog.Repositories.For<CatalogDocument>().GetAll();
        Assert.True(await new CatalogSaveService(catalog.Formats).SaveAsync(destination, documents, [], preview =>
        {
            AssertReservedWarning(preview.Items);
            return Task.FromResult(true);
        }, selectedFormatId: formatId));
        await AssertReopened(destination);

        var split = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.GetPath("parts"), formatId, extension, 3), preview =>
            {
                AssertReservedWarning(preview.FormatLosses);
                return Task.FromResult(true);
            });
        await AssertReopened(Assert.Single(split.Parts).Path);

        async Task AssertReopened(string path)
        {
            var entries = await HostCatalogPayload.LoadAsync(catalog.Formats, path);
            var local = Assert.Single(entries, entry => entry.Name == "literal-name");
            Assert.Equal(CatalogDocumentType.File, local.Type);
            Assert.Equal(24L, local.Size);
            var expected = formatId == "legacy-scd-binary" ? canonical : explicitPath;
            var remote = Assert.Single(entries, entry => entry.Type == CatalogDocumentType.NetworkResource);
            Assert.Equal(expected, remote.Name);
            Assert.Equal(canonical, new Uri(remote.Name).AbsoluteUri);
            Assert.Equal(48L, remote.Size);
        }

        static void AssertReservedWarning(IReadOnlyList<FileFormatDataLossItem> items) =>
            Assert.Equal(2, Assert.Single(items, item => item.Name is FileFormatDataLossFields.LegacyReservedPathSyntax or ReservedLoss).AffectedCount);
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    public async Task SplitUsesActualOutputPathWhenWarningAboutAnOrphanFoldersSize(string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument
            {
                Id = "orphan", ParentId = "missing", Name = "branch", Type = CatalogDocumentType.NetworkFolder,
                Size = 24, Properties = new SkyCD.Documents.Collections.PropertiesCollection
                {
                    ["Path"] = "https://example.test/branch"
                }
            }
        ]);
        var result = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.GetPath("orphan"), formatId, extension, 1), preview =>
            {
                Assert.Equal(1, Assert.Single(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.LegacyDirectorySizes or "Stored folder sizes").AffectedCount);
                Assert.DoesNotContain(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.SizePrecision or "Size precision");
                return Task.FromResult(true);
            });
        var reopened = await HostCatalogPayload.LoadAsync(catalog.Formats, Assert.Single(result.Parts).Path);
        var orphan = Assert.Single(reopened, entry => entry.Name == "branch");
        Assert.Equal(CatalogDocumentType.Folder, orphan.Type);
        Assert.Equal(0L, orphan.Size);
    }

    [Fact]
    public async Task SplitRetainsBaselineSizeWarningWhenExactAssessmentIsUnavailable()
    {
        using var workspace = new TestWorkspace();
        var formats = new FileFormatManager([new AlternateLegacyWriter()]);
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument
            {
                Id = "folder",
                Name = "branch", Type = CatalogDocumentType.Folder, Size = 24
            }
        ], formats);
        var output = workspace.GetPath("fallback");
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        await Assert.ThrowsAsync<OperationCanceledException>(() => planner.SplitAsync(
            catalog.Entries, Request(output, "legacy-scd", ".scd", 1), preview =>
            {
                Assert.Equal(7, Assert.Single(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.LegacyDirectorySizes or "Stored folder sizes").AffectedCount);
                return Task.FromResult(false);
            }));
        Assert.False(Directory.Exists(output));
    }


    [Fact]
    public async Task SplitRejectsALegacyParentCycleBeforeWriting()
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument
            {
                Id = "folder", ParentId = "folder",
                Name = "branch", Type = CatalogDocumentType.Folder, Size = 24
            }
        ]);
        var output = workspace.GetPath("cycle");
        var planner = new SplitPlanner(catalog.Host.FileFormats);
        var confirmed = false;
        await Assert.ThrowsAsync<InvalidDataException>(() => planner.SplitAsync(
            catalog.Entries, Request(output, "legacy-scd", ".scd", 1), _ =>
            {
                confirmed = true;
                return Task.FromResult(true);
            }));
        Assert.False(confirmed);
        Assert.False(Directory.Exists(output));
    }

    [Fact]
    public async Task SplitUsesTheMeasuredAndAssessedHttpsAncestryAfterSourceMutation()
    {
        const string original = "https://example.test/original";
        using var workspace = new TestWorkspace();
        var originalFormats = new FileFormatManager([new LegacyScdPlugin()]);
        var activeFormats = originalFormats;
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "parent", Name = original, Type = CatalogDocumentType.NetworkFolder, Size = 24 },
            new CatalogDocument { Id = "child", Name = "report", ParentId = "parent",
                Type = CatalogDocumentType.NetworkResource, Size = 48 }
        ], originalFormats, () => activeFormats);
        var documents = catalog.Repositories.For<CatalogDocument>();
        var confirmations = 0;
        var result = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.GetPath("parts"), "legacy-scd", ".scd", 1, maxBytes: 1024 * 1024), preview =>
            {
                confirmations++;
                Assert.DoesNotContain(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.LegacyDirectorySizes or "Stored folder sizes");
                documents.Save("parent", new CatalogDocument
                {
                    Id = "parent",
                    Name = "Local",
                    Type = CatalogDocumentType.Folder,
                    Size = 999
                });
                activeFormats = new FileFormatManager([new AlternateLegacyWriter(failOnWrite: true)]);
                return Task.FromResult(true);
            });
        Assert.Equal(1, confirmations);
        Assert.Equal(2, result.Parts.Count);
        var parent = await HostCatalogPayload.LoadAsync(catalog.Formats, result.Parts[0].Path);
        var child = await HostCatalogPayload.LoadAsync(catalog.Formats, result.Parts[1].Path);
        Assert.Contains(parent, entry => entry.Name == original && entry.Size == 24);
        Assert.Contains(child, entry => entry.Name == original + "/report" && entry.Size == 48);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FileFormatServiceKeepsItsSourceAfterTheCatalogSwitches(bool wasMissing)
    {
        using var firstWorkspace = new TestWorkspace();
        using var secondWorkspace = new TestWorkspace();
        using var first = await CreateCatalog(firstWorkspace, [new CatalogDocument { Id = "entry", Name = "First" }]);
        using var second = await CreateCatalog(secondWorkspace, [new CatalogDocument { Id = "entry", Name = "Second" }]);
        if (wasMissing)
        {
            first.State.Attach(null);
        }

        var records = await first.Catalog.ReadDocumentsAsync().ToArrayAsync();
        if (!wasMissing)
        {
            _ = await first.Host.FileFormats.GetWriter("legacy-scd").AssessDataLossAsync("part.scd", records.ToAsyncEnumerable());
        }

        first.State.Attach(Assert.IsType<SkyCD.Documents.Repository.CatalogDocumentRepository>(
            second.Repositories.For<CatalogDocument>()));
        if (wasMissing)
        {
            Assert.Empty(records);
            return;
        }

        var path = firstWorkspace.GetPath("part.scd");
        await first.Host.FileFormats.GetWriter("legacy-scd").WriteAsync(path, records.ToAsyncEnumerable());

        var reopened = await HostCatalogPayload.LoadAsync(first.Formats, path);
        Assert.Contains(reopened, entry => entry.Name == "First");
        Assert.DoesNotContain(reopened, entry => entry.Name == "Second");
    }

    private sealed class AlternateLegacyWriter(bool failOnWrite = false) : IFileReader, IFileWriter
    {
        private readonly LegacyScdPlugin provider = new();
        public FileFormatDescriptor SupportedFormat => provider.SupportedFormat;
        public Task<IReadOnlyList<FileFormatDataLossItem>> AssessDataLossAsync(string fileName,
            IAsyncEnumerable<CatalogRecord> records,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<FileFormatDataLossItem>>(
                [new(FileFormatDataLossCategories.Entries, "Stored folder sizes", 7, null)]);
        public FileReadResult ReadAsync(string sourcePath, CancellationToken cancellationToken = default) =>
            provider.ReadAsync(sourcePath, cancellationToken);
        public Task<long> WriteAsync(string destinationPath, IAsyncEnumerable<CatalogRecord> records,
            IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default) => failOnWrite
                ? throw new InvalidOperationException("The selected writer changed after confirmation.")
                : provider.WriteAsync(destinationPath, records, metadata, cancellationToken);
    }

    private static Task<bool> NoCaseCollision(SplitDataLossPreview preview)
    {
        Assert.DoesNotContain(preview.FormatLosses, item => item.Name == CaseLoss);
        return Task.FromResult(true);
    }

    [Fact]
    public async Task SplitBinaryPreservesFoldersThatDifferOnlyByCase()
    {
        using var workspace = new TestWorkspace();
        using var catalog = await CreateCatalog(workspace, [
            new CatalogDocument { Id = "network", Name = "Library", Type = CatalogDocumentType.NetworkFolder, Size = 24 },
            new CatalogDocument { Id = "network-child", Name = "x.txt", ParentId = "network", Size = 24 },
            new CatalogDocument { Id = "folder", Name = "LIbrary", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "folder-child", Name = "x.txt", ParentId = "folder", Size = 24 }
        ]);
        var result = await new SplitPlanner(catalog.Host.FileFormats).SplitAsync(catalog.Entries,
            Request(workspace.Root, "legacy-scd-binary", ".scd", 4), preview =>
            {
                Assert.All(preview.FormatLosses.Where(item => item.Name == CaseLoss),
                    item => Assert.Equal(4, item.AffectedCount));
                return Task.FromResult(true);
            });
        var part = Assert.Single(result.Parts);
        var entries = await HostCatalogPayload.LoadAsync(catalog.Formats, part.Path);

        var upper = Assert.Single(entries, entry => entry.Name == "Library");
        var lower = Assert.Single(entries, entry => entry.Name == "LIbrary");
        Assert.Contains(entries, entry => entry.Name == "x.txt" && entry.ParentId == upper.Id);
        Assert.Contains(entries, entry => entry.Name == "x.txt" && entry.ParentId == lower.Id);
    }

    private static async Task<SplitCatalog> CreateCatalog(TestWorkspace workspace, CatalogDocument[] documents,
        FileFormatManager? formatsOverride = null, Func<FileFormatManager>? getFormats = null)
    {
        var database = new DatabaseManager();
        try
        {
            database.Connect("default", workspace.GetPath("catalog-profile"));
            var repositories = new RepositoryManager(database);
            var catalog = Assert.IsType<SkyCD.Documents.Repository.CatalogDocumentRepository>(
                repositories.For<CatalogDocument>());
            foreach (var document in documents)
            {
                catalog.Save(document.Id, document);
            }

            var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
                new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
                repositories.For<PluginDocument>());
            var formats = formatsOverride ?? new FileFormatManager([new LegacyScdPlugin(), LegacyCscdFixture.Create(), new LegacyScdBinaryPlugin()]);
            var state = new OpenCatalogState();
            state.Attach(catalog);
            var host = new CatalogSaveHostApi(repositories, state, () => plugins, getFormats ?? (() => formats));
            var catalogService = new CatalogServiceHost(state, () => throw new NotSupportedException(), (_, _) => { })
                .ForPlugin("split.tests");
            var entryById = await catalogService.ReadDocumentsAsync().ToDictionaryAsync(entry => entry.Id);
            return new SplitCatalog(database, repositories, formats, host, catalogService, state,
                documents.Select(document => entryById[document.Id]).ToArray());
        }
        catch
        {
            database.Dispose();
            throw;
        }
    }

    private sealed record SplitCatalog(DatabaseManager Database, RepositoryManager Repositories,
        FileFormatManager Formats, CatalogSaveHostApi Host, ICatalogService Catalog, OpenCatalogState State,
        IReadOnlyList<CatalogRecord> Entries) : IDisposable
    {
        public void AddVirtualCollection() =>
            Repositories.For<VirtualCollectionDocument>().Save("custom",
                new VirtualCollectionDocument { Id = "custom", Name = "Example" });

        public void Dispose() => Database.Dispose();
    }

    private static SplitRequest Request(string output, string formatId, string extension, int maxEntries, long maxBytes = 0) =>
        new()
        {
            SourceName = "catalog",
            OutputFolder = output,
            FormatId = formatId,
            FileNamePattern = "part #N" + extension,
            MaxEntriesPerPart = maxEntries,
            MaxPartSizeBytes = maxBytes
        };
}

[CollectionDefinition(nameof(SplitLocalizationCollection), DisableParallelization = true)]
public sealed class SplitLocalizationCollection;
