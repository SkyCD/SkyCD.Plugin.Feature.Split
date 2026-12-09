using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Documents.Collections;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD.Models;
using SkyCD.Plugin.FileFormat.Csv.Export;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD.Models;
using SkyCD.Plugin.Feature.Split.Exceptions;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitPlannerTests
{
    [Fact]
    public async Task Split_CanWriteLegacyPartsUsingOnlyTheOriginalSdkHostContract()
    {
        Assert.DoesNotContain(typeof(SplitPlanner).Assembly.GetReferencedAssemblies(),
            assembly => assembly.Name == "SkyCD.Plugin.Host");

        using var workspace = new TestWorkspace();
        var catalog = new TestCatalog([
            new CatalogDocument { Id = "entry", Name = "Readme.txt", Size = 24 }
        ]);

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(workspace.Root, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 1),
            _ => Task.FromResult(true));

        Assert.Single(result.Parts);
        Assert.True(File.Exists(result.Parts[0].Path));
    }

    [Fact]
    public async Task Split_NamesPartsAndPreservesEveryEntryInOrder()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.json", TestCatalog.JsonFormatId, maxEntries: 5),
            _ => Task.FromResult(true), progress: null, cancellationToken: CancellationToken.None);

        Assert.Equal(13, catalog.Documents.Count);
        Assert.Equal(["part #1.json", "part #2.json", "part #3.json"],
            result.Parts.Select(part => Path.GetFileName(part.Path)));
        Assert.Equal([5, 5, 3], result.Parts.Select(part => part.EntryCount));
        Assert.Equal(13, result.TotalEntries);
        Assert.Equal(
            catalog.Documents.Select(Describe),
            (await ReadJsonBackAsync(catalog, result.Parts)).Select(Describe));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Split_JsonPartsKeepLocalParentsAndPromoteEntriesWithMissingParents(bool includeFormatLoss)
    {
        using var workspace = new TestWorkspace();
        var catalog = new TestCatalog([
            new CatalogDocument { Id = "root", Name = "Root", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "file", ParentId = "root", Name = "First.txt" },
            new CatalogDocument { Id = "child", ParentId = "root", Name = "Nested", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "leaf", ParentId = "child", Name = "Second.txt" }
        ]);
        var formatLosses = includeFormatLoss ? LossyScopeItems() : [];
        catalog.ScopeItems = formatLosses;
        var request = Request(workspace.Root, "part #N.json", TestCatalog.JsonFormatId, maxEntries: 2);

        var confirmations = new List<SplitDataLossPreview>();
        var result = await Planner(catalog).SplitAsync(catalog.Entries(), request, preview =>
        {
            confirmations.Add(preview);
            return Task.FromResult(true);
        });
        var rows = await ReadJsonBackAsync(catalog, result.Parts);

        Assert.Equal([null, "root", null, "child"], rows.Select(row => row.GetProperty("parentId").GetString()));
        var warning = Assert.Single(confirmations);
        Assert.Equal(1, warning.PromotedEntryCount);
        Assert.Equal(formatLosses, warning.FormatLosses);
        Assert.Equal("root", catalog.Documents[2].ParentId);

        var singleEntryParts = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(workspace.Root, "single #N.json", TestCatalog.JsonFormatId, maxEntries: 1),
            _ => Task.FromResult(true));
        Assert.All(await ReadJsonBackAsync(catalog, singleEntryParts.Parts),
            row => Assert.Equal(JsonValueKind.Null, row.GetProperty("parentId").ValueKind));
    }

    [Fact]
    public async Task Split_LegacyScdKeepsEntryBoundariesAndReopens()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 5),
            _ => Task.FromResult(true), progress: null, cancellationToken: CancellationToken.None);

        Assert.Equal(["part #1.scd", "part #2.scd", "part #3.scd"],
            result.Parts.Select(part => Path.GetFileName(part.Path)));
        Assert.Equal([5, 5, 3], result.Parts.Select(part => part.EntryCount));
        Assert.Equal(
            catalog.Documents.Select(static entry => entry.Name),
            (await ReadLegacyBackAsync(catalog, result.Parts))
                .SelectMany(static legacy => legacy.Entries)
                .Select(static entry => entry.Path));
    }

    [Fact]
    public async Task Split_LegacyScdKeepsPathsWhenAncestorsAreInAnotherPart()
    {
        using var workspace = new TestWorkspace();
        var catalog = new TestCatalog([
            new CatalogDocument { Id = "root", Name = "Root", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "folder", ParentId = "root", Name = "Folder", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "file", ParentId = "folder", Name = "child.txt", Type = CatalogDocumentType.File }
        ]);

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(workspace.Root, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 1),
            _ => Task.FromResult(true));

        var parts = await ReadLegacyBackAsync(catalog, result.Parts);
        Assert.Equal(3, parts.Count);
        Assert.Equal(@"Root\Folder\child.txt", Assert.Single(parts[2].Entries).Path);
    }

    [Theory]
    [InlineData("legacy-scd", ".scd", 1, "Library")]
    [InlineData("legacy-scd", ".scd", 3, "Library")]
    [InlineData("legacy-cscd", ".cscd", 1, "Library")]
    [InlineData("legacy-cscd", ".cscd", 3, "Library")]
    [InlineData("legacy-scd", ".scd", 1, "My renamed library")]
    [InlineData("legacy-scd", ".scd", 3, "My renamed library")]
    [InlineData("legacy-cscd", ".cscd", 1, "My renamed library")]
    [InlineData("legacy-cscd", ".cscd", 3, "My renamed library")]
    public async Task Split_LegacyPartsKeepMediaPathsRelativeToTheSyntheticLibrary(
        string formatId, string extension, int maxEntries, string libraryName)
    {
        using var workspace = new TestWorkspace();
        var catalog = new TestCatalog([
            new CatalogDocument { Id = "library", Name = libraryName, Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "disc", ParentId = "library", Name = "[Disc]", Type = CatalogDocumentType.Media },
            new CatalogDocument { Id = "folder", ParentId = "disc", Name = "Library", Type = CatalogDocumentType.Folder },
            new CatalogDocument { Id = "file", ParentId = "folder", Name = "Song.txt", Type = CatalogDocumentType.File }
        ], new FileFormatManager([new LegacyScdPlugin(), new LegacyCscdPlugin()]));
        var request = Request(workspace.Root, "part #N" + extension, formatId, maxEntries);

        var result = await Planner(catalog).SplitAsync(catalog.Entries(), request, _ => Task.FromResult(true));

        Assert.Equal(3, result.TotalEntries);
        Assert.Equal(maxEntries == 1 ? 3 : 1, result.Parts.Count);
        var paths = new List<string>();
        foreach (var part in result.Parts)
        {
            await using var stream = File.OpenRead(part.Path);
            var read = await catalog.Manager.ReadAsync(new FileFormatReadRequest
            {
                FormatId = formatId,
                FileName = Path.GetFileName(part.Path),
                Source = stream
            });
            Assert.True(read.Success, read.Error);
            var partPaths = read.Payload switch
            {
                LegacyScdCatalog text => text.Entries.Select(entry => entry.Path),
                LegacyCscdCatalog compressed => compressed.Entries.Select(entry => entry.Path),
                _ => throw new InvalidOperationException("The legacy reader returned an unexpected catalog.")
            };
            paths.AddRange(partPaths);
        }

        Assert.Equal([@"[Disc]\", @"[Disc]\Library\", @"[Disc]\Library\Song.txt"], paths);
        Assert.Equal(4, catalog.Documents.Count);
    }

    [Fact]
    public async Task Split_WarnsAboutMetadataOnTheOmittedLegacyLibraryRoot()
    {
        using var workspace = new TestWorkspace();
        var catalog = new TestCatalog([
            new CatalogDocument
            {
                Id = "library",
                Name = "Library",
                Type = CatalogDocumentType.Folder,
                Properties = new PropertiesCollection(new Dictionary<string, object?> { ["Note"] = "Keep this note" })
            },
            new CatalogDocument { Id = "file", ParentId = "library", Name = "readme.txt", Type = CatalogDocumentType.File }
        ]);
        var request = Request(workspace.Root, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 10);
        SplitDataLossPreview? preview = null;

        var result = await Planner(catalog).SplitAsync(catalog.Entries(), request, loss =>
        {
            preview = loss;
            return Task.FromResult(true);
        });

        Assert.NotNull(preview);
        Assert.Contains(preview.FormatLosses, item => item.Category == FileFormatDataLossCategories.Entries &&
            item.Name == FileFormatDataLossFields.PropertyKeyPrefix + "Note" && item.AffectedCount == 1);
        Assert.Equal(1, result.TotalEntries);
    }

    [Fact]
    public async Task Split_HonoursTheSizeLimitAgainstTheWrittenFiles()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.json", TestCatalog.JsonFormatId, maxEntries: 100, maxBytes: 900),
            _ => Task.FromResult(true), progress: null, cancellationToken: CancellationToken.None);

        Assert.True(result.Parts.Count > 1, "The size limit should force more than one part.");
        Assert.All(result.Parts, part =>
            Assert.True(new FileInfo(part.Path).Length <= 900, $"{part.Path} is over the size limit."));
        Assert.Equal(catalog.Documents.Select(Describe),
            (await ReadJsonBackAsync(catalog, result.Parts)).Select(Describe));
    }

    [Fact]
    public async Task Split_LeavesTheSourceCatalogUntouched()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var source = workspace.GetPath("source.json");
        await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(workspace.GetPath("seed"), "seed #N.json", TestCatalog.JsonFormatId, maxEntries: 100),
            _ => Task.FromResult(true), progress: null, cancellationToken: CancellationToken.None);
        File.Move(Path.Combine(workspace.GetPath("seed"), "seed #1.json"), source);
        var before = File.ReadAllBytes(source);
        var written = File.GetLastWriteTimeUtc(source);

        await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(workspace.CreateDirectory("parts"), "part #N.json", TestCatalog.JsonFormatId, maxEntries: 4),
            _ => Task.FromResult(true), progress: null, cancellationToken: CancellationToken.None);

        Assert.Equal(before, File.ReadAllBytes(source));
        Assert.Equal(written, File.GetLastWriteTimeUtc(source));
    }

    [Fact]
    public async Task Split_WritesOnlyInsideTheChosenOutputFolder()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");

        await Assert.ThrowsAsync<SplitPatternException>(() => Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, @"..\escape #N.json", TestCatalog.JsonFormatId, maxEntries: 4),
            _ => Task.FromResult(true), progress: null, cancellationToken: CancellationToken.None));

        Assert.Empty(Directory.GetFiles(output));
        Assert.False(File.Exists(workspace.GetPath("escape #1.json")));
    }

    [Fact]
    public async Task Split_RefusesToReplaceAnExistingPartAndWritesNothing()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");
        var occupied = workspace.CreateFile(Path.Combine("parts", "part #1.json"), "already here");

        await Assert.ThrowsAsync<SplitOutputConflictException>(() => Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.json", TestCatalog.JsonFormatId, maxEntries: 11),
            _ => Task.FromResult(true), progress: null, cancellationToken: CancellationToken.None));

        Assert.Equal("already here", File.ReadAllText(occupied));
        Assert.Equal(["part #1.json"], Directory.GetFiles(output).Select(Path.GetFileName));
    }

    [Theory]
    [InlineData("unavailable")]
    [InlineData("declined")]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("published")]
    public async Task Split_RetriesDeniedStagingWithTheSelectedFormat(string outcome)
    {
        using var workspace = new TestWorkspace();
        using var cancellation = new CancellationTokenSource();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");
        var denied = new UnauthorizedAccessException();
        var prompted = false;
        string? retryFolder = null;
        var planner = new SplitPlanner(catalog.SaveHost, File.Delete, createStagingFolder: _ => throw denied)
        {
            ConfirmElevation = () =>
            {
                prompted = true;
                return Task.FromResult(outcome != "declined");
            },
            RetryElevated = outcome == "unavailable" ? null : (staging, destination, names, token) =>
            {
                retryFolder = staging;
                Assert.Equal(output, destination);
                Assert.Equal(["part 1.scd", "part 2.scd"], names);
                Assert.Equal(2, Directory.GetFiles(staging).Length);
                Assert.Empty(Directory.GetFileSystemEntries(output));
                if (outcome == "cancelled")
                {
                    cancellation.Cancel();
                    token.ThrowIfCancellationRequested();
                }

                if (outcome == "published")
                {
                    for (var index = 0; index < names.Count; index++)
                    {
                        var staged = Path.Combine(staging, $"{index}.tmp");
                        Assert.NotEmpty(File.ReadAllBytes(staged));
                        File.Copy(staged, Path.Combine(output, names[index]));
                    }
                }

                return Task.FromResult((outcome == "published" ? names.Count : 0, false));
            }
        };

        Task<SplitResult> Run() => planner.SplitAsync(catalog.Entries(),
            Request(output, "part {n}.scd", TestCatalog.LegacyFormatId, maxEntries: 7),
            _ => Task.FromResult(true), cancellationToken: cancellation.Token);

        if (outcome == "published")
        {
            var result = await Run();
            Assert.Equal(2, result.Parts.Count);
            Assert.Equal(catalog.Documents.Select(entry => entry.Name),
                (await ReadLegacyBackAsync(catalog, result.Parts)).SelectMany(part => part.Entries)
                    .Select(entry => entry.Path));
        }
        else
        {
            if (outcome == "cancelled")
            {
                await Assert.ThrowsAnyAsync<OperationCanceledException>(Run);
            }
            else
            {
                await Assert.ThrowsAsync<SplitOutputFolderException>(Run);
            }

            Assert.Empty(Directory.GetFileSystemEntries(output));
        }

        Assert.Equal(outcome != "unavailable", prompted);
        Assert.Equal(outcome is "cancelled" or "failed" or "published", retryFolder is not null);
        Assert.False(Directory.Exists(retryFolder));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Split_RetriesOnlyUnpublishedPartsAfterPublicationIsDenied(bool publishRemaining)
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");
        var firstPart = Path.Combine(output, "part 1.scd");
        var secondPart = Path.Combine(output, "part 2.scd");
        var planner = new SplitPlanner(catalog.SaveHost, File.Delete, (source, target) =>
        {
            if (target == secondPart)
            {
                throw new UnauthorizedAccessException();
            }

            File.Move(source, target);
        })
        {
            ConfirmElevation = () => Task.FromResult(true),
            RetryElevated = (staging, destination, names, _) =>
            {
                Assert.Equal(["part 2.scd"], names);
                Assert.NotEmpty(File.ReadAllBytes(firstPart));
                Assert.Equal(["0.tmp"], Directory.GetFiles(staging).Select(Path.GetFileName));
                if (publishRemaining)
                {
                    File.Copy(Path.Combine(staging, "0.tmp"), Path.Combine(destination, names[0]));
                }

                return Task.FromResult((publishRemaining ? 1 : 0, false));
            }
        };

        Task<SplitResult> Run() => planner.SplitAsync(catalog.Entries(),
            Request(output, "part {n}.scd", TestCatalog.LegacyFormatId, maxEntries: 7),
            _ => Task.FromResult(true));

        if (publishRemaining)
        {
            Assert.Equal(2, (await Run()).Parts.Count);
            Assert.True(File.Exists(secondPart));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<SplitCleanupException>(Run);
            Assert.Equal([firstPart], failure.PublishedPaths);
            Assert.Empty(failure.Failures);
            Assert.False(File.Exists(secondPart));
        }

        Assert.NotEmpty(File.ReadAllBytes(firstPart));
        Assert.Empty(Directory.GetDirectories(output));
    }

    [Fact]
    public async Task Split_CancellingLeavesNoPartBehind()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");
        using var cancellation = new CancellationTokenSource();

        await Assert.ThrowsAsync<OperationCanceledException>(() => Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.json", TestCatalog.JsonFormatId, maxEntries: 4),
            _ => Task.FromResult(true), new CancelAfterFirstPart(cancellation), cancellation.Token));

        Assert.Empty(Directory.GetFileSystemEntries(output));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Split_PreservesPublishedPartsWhenPublicationStops(bool destinationConflict, bool replacePublishedPart)
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.CreateDirectory("parts");
        var firstPart = Path.Combine(output, "part 1.scd");
        var secondPart = Path.Combine(output, "part 2.scd");
        var renamedPart = Path.Combine(output, "renamed.scd");
        const string sentinel = "new external file";
        var moveFailure = new IOException("The second part could not be moved.");
        var planner = new SplitPlanner(catalog.SaveHost, File.Delete, (source, target) =>
        {
            if (target == firstPart)
            {
                Assert.Equal(2, Directory.GetFiles(Path.GetDirectoryName(source)!).Length);
            }

            if (target == secondPart)
            {
                Assert.True(File.Exists(firstPart));
                if (!destinationConflict)
                {
                    if (replacePublishedPart)
                    {
                        File.Move(firstPart, renamedPart);
                        File.WriteAllText(firstPart, sentinel);
                    }

                    throw moveFailure;
                }

                using var stream = new FileStream(secondPart, FileMode.CreateNew);
                using var writer = new StreamWriter(stream);
                writer.Write(sentinel);
            }

            File.Move(source, target);
        });

        var failure = await Assert.ThrowsAsync<SplitCleanupException>(() => planner.SplitAsync(
            catalog.Entries(), Request(output, "part {n}.scd", TestCatalog.LegacyFormatId, maxEntries: 7),
            _ => Task.FromResult(true)));

        Assert.Equal([firstPart], failure.PublishedPaths);
        Assert.Empty(failure.Failures);
        Assert.NotEmpty(File.ReadAllBytes(firstPart));
        if (destinationConflict)
        {
            var conflict = Assert.IsType<SplitOutputConflictException>(failure.OriginalFailure);
            Assert.Equal(secondPart, conflict.TargetPath);
            Assert.Equal(sentinel, File.ReadAllText(secondPart));
        }
        else
        {
            Assert.Same(moveFailure, failure.OriginalFailure);
        }

        var expectedPaths = new List<string> { firstPart };
        if (destinationConflict)
        {
            expectedPaths.Add(secondPart);
        }

        if (replacePublishedPart)
        {
            Assert.Equal(sentinel, File.ReadAllText(firstPart));
            Assert.NotEmpty(File.ReadAllBytes(renamedPart));
            expectedPaths.Add(renamedPart);
        }

        Assert.Equal(expectedPaths, Directory.GetFileSystemEntries(output).Order());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Split_PreflightsExistingTargetsBeforeConfirmingLoss(bool targetIsDirectory)
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        catalog.ScopeItems = LossyScopeItems();
        var output = workspace.CreateDirectory("parts");
        var target = Path.Combine("parts", "part #2.scd");
        if (targetIsDirectory)
        {
            workspace.CreateDirectory(target);
        }

        var sentinel = workspace.CreateFile(targetIsDirectory ? Path.Combine(target, "sentinel") : target, "taken");
        var confirmations = 0;
        var progress = new List<SplitProgress>();

        var conflict = await Assert.ThrowsAsync<SplitOutputConflictException>(() => Planner(catalog).SplitAsync(
            catalog.Entries(), Request(output, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 4),
            _ =>
            {
                confirmations++;
                return Task.FromResult(true);
            }, new CollectProgress(progress)));

        Assert.Contains(workspace.GetPath(target), conflict.Message);
        Assert.Equal(0, confirmations);
        var planned = Assert.Single(progress);
        Assert.True(planned.IsPreparing);
        Assert.Equal(4, planned.TotalParts);
        Assert.Equal(0, planned.PartsWritten);
        Assert.Equal("taken", File.ReadAllText(sentinel));
        Assert.Equal([workspace.GetPath(target)], Directory.GetFileSystemEntries(output));
    }

    [Fact]
    public async Task Split_CreatesAMissingOutputFolderAndReportsProgress()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        var output = workspace.GetPath(Path.Combine("deep", "parts", "dir"));
        var progress = new List<SplitProgress>();

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "{source}-{n}-of-{total}.json", TestCatalog.JsonFormatId, maxEntries: 8),
            _ => Task.FromResult(true), new CollectProgress(progress), CancellationToken.None);

        Assert.True(Directory.Exists(output));
        Assert.Equal(["gamez-1-of-2.json", "gamez-2-of-2.json"],
            result.Parts.Select(part => Path.GetFileName(part.Path)));
        Assert.True(progress[0].IsPreparing);
        Assert.Equal([0, 1, 2], progress.Skip(1).Select(value => value.PartsWritten));
        Assert.Equal(0, progress[1].Percent);
        Assert.Equal(50, progress[2].Percent);
        Assert.Equal(100, progress[^1].Percent);
        Assert.Equal(13, progress[^1].EntriesWritten);
    }

    [Fact]
    public async Task Split_ConfirmsLossyFormatOnceForTheWholeRun()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        catalog.ScopeItems = LossyScopeItems();
        var output = workspace.CreateDirectory("parts");
        var confirmations = 0;

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 5),
            preview =>
            {
                confirmations++;
                Assert.NotEmpty(preview.FormatLosses);
                return Task.FromResult(true);
            }, progress: null, cancellationToken: CancellationToken.None);

        Assert.Equal(1, confirmations);
        Assert.Equal(3, result.Parts.Count);
    }

    [Fact]
    public async Task Split_CsvWarnsOnceForEachAffectedEntryAcrossAllParts()
    {
        using var workspace = new TestWorkspace();
        var catalog = new TestCatalog([
            new CatalogDocument { Id = "known", Name = "Scanned disc", Type = CatalogDocumentType.Media },
            new CatalogDocument
            {
                Id = "unscanned", Name = "Unscanned disc", Type = CatalogDocumentType.Media,
                ContentsState = CatalogContentsState.NotScanned
            },
            new CatalogDocument
            {
                Id = "partial", Name = "Partial disc", Type = CatalogDocumentType.Media,
                ContentsState = CatalogContentsState.Incomplete
            }
        ], new FileFormatManager([new CsvCatalogPlugin()]));
        var warnings = new List<SplitDataLossPreview>();

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(workspace.Root, "part #N.csv", "skycd-csv", maxEntries: 1), preview =>
            {
                warnings.Add(preview);
                return Task.FromResult(true);
            });

        var warning = Assert.Single(Assert.Single(warnings).FormatLosses);
        Assert.Equal(new FileFormatDataLossItem(FileFormatDataLossCategories.Entries,
            FileFormatDataLossFields.ContentsState, 2, "Unscanned disc, Partial disc"), warning);
        Assert.Equal(3, result.Parts.Count);
        Assert.All(result.Parts, part =>
            Assert.Equal("NodeId,ParentId,Kind,Name,SizeBytes", File.ReadLines(part.Path).First()));
    }

    [Fact]
    public async Task Split_JsonWarnsOnceAboutCatalogScopeLoss()
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        catalog.ScopeItems = LossyScopeItems();
        var output = workspace.CreateDirectory("parts");
        var confirmations = 0;

        var result = await Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.json", TestCatalog.JsonFormatId, maxEntries: 5),
            preview =>
            {
                confirmations++;
                Assert.Equal(catalog.ScopeItems, preview.FormatLosses);
                return Task.FromResult(true);
            }, progress: null, cancellationToken: CancellationToken.None);

        Assert.Equal(1, confirmations);
        Assert.Equal(3, result.Parts.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Split_DecliningTheLossConfirmationLeavesOutputUnchanged(bool outputExists)
    {
        using var workspace = new TestWorkspace();
        var catalog = SampleCatalog();
        catalog.ScopeItems = LossyScopeItems();
        var parent = Path.Combine(workspace.Root, "new");
        var output = Path.Combine(parent, "nested", "parts");
        if (outputExists)
        {
            Directory.CreateDirectory(output);
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() => Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 5),
            _ =>
            {
                Assert.Equal(outputExists, Directory.Exists(output));
                return Task.FromResult(false);
            }));

        if (outputExists)
        {
            Assert.Empty(Directory.GetFileSystemEntries(output));
        }
        else
        {
            Assert.False(Directory.Exists(parent));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Split_TokenCanceledBeforeWritingDoesNotCreateOutputFolders(bool cancelBeforeSplit)
    {
        using var workspace = new TestWorkspace();
        using var cancellation = new CancellationTokenSource();
        var catalog = SampleCatalog();
        catalog.ScopeItems = LossyScopeItems();
        var parent = Path.Combine(workspace.Root, "new");
        var output = Path.Combine(parent, "nested", "parts");
        var confirmations = 0;
        if (cancelBeforeSplit)
        {
            cancellation.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Planner(catalog).SplitAsync(catalog.Entries(),
            Request(output, "part #N.scd", TestCatalog.LegacyFormatId, maxEntries: 5),
            _ =>
            {
                confirmations++;
                cancellation.Cancel();
                return Task.FromResult(true);
            }, cancellationToken: cancellation.Token));

        Assert.Equal(cancelBeforeSplit ? 0 : 1, confirmations);
        Assert.False(Directory.Exists(parent));
    }

    [Fact]
    public async Task Plan_RespectsBothLimitsAtEntryBoundaries()
    {
        var catalog = new TestCatalog(UniformEntries(100));
        var planner = new SplitPlanner(catalog.SaveHost);
        Task<long> Measure(string name, IReadOnlyList<CatalogEntry> slice, CancellationToken token) =>
            Task.FromResult(slice.Sum(static entry => entry.Size));

        var plans = await planner.PlanAsync(catalog.Entries(),
            BoundRequest("output", "part #N.json", maxEntries: 5, maxBytes: 450),
            Measure, CancellationToken.None);

        Assert.Equal([(0, 2), (2, 3), (5, 2), (7, 3), (10, 3)],
            plans.Select(plan => (plan.FirstEntry, plan.EntryCount)));
        Assert.Equal(
            ["part #1.json", "part #2.json", "part #3.json", "part #4.json", "part #5.json"],
            plans.Select(plan => plan.FileName));
        Assert.Equal([200L, 300L, 200L, 300L, 300L], plans.Select(plan => plan.Bytes));
    }

    [Fact]
    public async Task Plan_KeepsASingleOversizedEntryAlone()
    {
        var catalog = new TestCatalog(SkewedEntries());
        var planner = new SplitPlanner(catalog.SaveHost);
        Task<long> Measure(string name, IReadOnlyList<CatalogEntry> slice, CancellationToken token) =>
            Task.FromResult(slice.Sum(static entry => entry.Size));

        var plans = await planner.PlanAsync(catalog.Entries(),
            BoundRequest("output", "part #N.json", maxEntries: 13, maxBytes: 450),
            Measure, CancellationToken.None);

        Assert.Equal(13, plans.Sum(plan => plan.EntryCount));
        Assert.Equal(Enumerable.Range(0, 13),
            plans.SelectMany(plan => Enumerable.Range(plan.FirstEntry, plan.EntryCount)).OrderBy(index => index));
        Assert.All(plans, plan => Assert.True(plan.Bytes <= 450 || plan.EntryCount == 1));
        Assert.Contains(plans, plan => plan.EntryCount == 1 && plan.Bytes == 0);
    }

    [Fact]
    public async Task Plan_RejectsAMissingEntryLimit()
    {
        var catalog = SampleCatalog();
        var planner = new SplitPlanner(catalog.SaveHost);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => planner.PlanAsync(catalog.Entries(),
            BoundRequest("output", "part #N.json", maxEntries: 0, maxBytes: 0),
            null, CancellationToken.None));
    }

    private static SplitPlanner Planner(TestCatalog catalog) => new(catalog.SaveHost);

    private static SplitRequest Request(string output, string pattern, string formatId, int maxEntries,
        long maxBytes = 0) => new()
        {
            SourceName = "gamez",
            OutputFolder = output,
            FileNamePattern = pattern,
            FormatId = formatId,
            MaxEntriesPerPart = maxEntries,
            MaxPartSizeBytes = maxBytes
        };

    private static SplitRequest BoundRequest(string output, string pattern, int maxEntries, long maxBytes) => new()
    {
        SourceName = "gamez",
        OutputFolder = output,
        FileNamePattern = pattern,
        FormatId = TestCatalog.JsonFormatId,
        MaxEntriesPerPart = maxEntries,
        MaxPartSizeBytes = maxBytes
    };

    private static IReadOnlyList<FileFormatDataLossItem> LossyScopeItems() =>
        [new FileFormatDataLossItem("collections", "favorites", 2, "Fav")];

    private static TestCatalog SampleCatalog() => new(SampleEntries());

    private static IReadOnlyList<CatalogDocument> UniformEntries(long size) => Enumerable.Range(1, 13)
        .Select(index => new CatalogDocument
        {
            Id = $"file-{index}",
            Name = $"File{index:00}.dat",
            ParentId = null,
            Type = CatalogDocumentType.File,
            Size = size,
            ChildrenCount = 0
        }).ToArray();

    private static IReadOnlyList<CatalogDocument> SkewedEntries() => Enumerable.Range(1, 13)
        .Select(index => new CatalogDocument
        {
            Id = $"file-{index}",
            Name = $"File{index:00}.dat",
            ParentId = null,
            Type = CatalogDocumentType.File,
            Size = index == 6 ? 2000 : 100,
            ChildrenCount = 0
        }).ToArray();

    private static IReadOnlyList<CatalogDocument> SampleEntries() => Enumerable.Range(1, 13)
        .Select(index => new CatalogDocument
        {
            Id = $"file-{index}",
            Name = $"File{index:00}.dat",
            ParentId = null,
            Type = CatalogDocumentType.File,
            Size = index * 100,
            ChildrenCount = 0,
            Status = index % 4 == 0 ? "damaged" : "ok",
            Properties = new PropertiesCollection(new Dictionary<string, object?>
            {
                ["Tags"] = index % 3 == 0 ? new List<string> { "keep", $"tag-{index}" } : new List<string>(),
                ["Note"] = $"note-{index}"
            })
        }).ToArray();

    private static async Task<IReadOnlyList<JsonElement>> ReadJsonBackAsync(
        TestCatalog catalog, IReadOnlyList<SplitPart> parts)
    {
        var elements = new List<JsonElement>();
        foreach (var part in parts)
        {
            await using var stream = File.OpenRead(part.Path);
            var result = await catalog.Manager.ReadAsync(new FileFormatReadRequest
            {
                FormatId = TestCatalog.JsonFormatId,
                FileName = Path.GetFileName(part.Path),
                Source = stream
            });
            Assert.True(result.Success, result.Error);
            elements.AddRange(((JsonElement)result.Payload!).EnumerateArray());
        }

        return elements;
    }

    private static async Task<IReadOnlyList<LegacyScdCatalog>> ReadLegacyBackAsync(
        TestCatalog catalog, IReadOnlyList<SplitPart> parts)
    {
        var catalogs = new List<LegacyScdCatalog>();
        foreach (var part in parts)
        {
            await using var stream = File.OpenRead(part.Path);
            var result = await catalog.Manager.ReadAsync(new FileFormatReadRequest
            {
                FormatId = TestCatalog.LegacyFormatId,
                FileName = Path.GetFileName(part.Path),
                Source = stream
            });
            Assert.True(result.Success, result.Error);
            catalogs.Add((LegacyScdCatalog)result.Payload!);
        }

        return catalogs;
    }

    private static string Describe(CatalogDocument entry) =>
        $"{entry.Name}|{entry.Status}|{string.Join(",", TagIds(entry))}|{entry.Properties["Note"]}";

    private static string Describe(JsonElement element)
    {
        var tags = element.GetProperty("properties").TryGetProperty("Tags", out var tagElement) &&
            tagElement.ValueKind == JsonValueKind.Array
            ? string.Join(",", tagElement.EnumerateArray().Select(static tag => tag.GetString()))
            : string.Empty;
        var status = element.TryGetProperty("status", out var statusElement) &&
            statusElement.ValueKind == JsonValueKind.String
            ? statusElement.GetString()
            : null;
        var note = element.GetProperty("properties").TryGetProperty("Note", out var noteElement)
            ? noteElement.GetString()
            : null;
        return $"{element.GetProperty("name").GetString()}|{status}|{tags}|{note}";
    }

    private static IEnumerable<string> TagIds(CatalogDocument entry) =>
        entry.Properties.TryGetValue("Tags", out var raw) && raw is IEnumerable<string> ids ? ids : [];

    private sealed class CancelAfterFirstPart(CancellationTokenSource cancellation) : IProgress<SplitProgress>
    {
        public void Report(SplitProgress value)
        {
            if (value.PartsWritten == 1)
            {
                cancellation.Cancel();
            }
        }
    }

    private sealed class CollectProgress(List<SplitProgress> sink) : IProgress<SplitProgress>
    {
        public void Report(SplitProgress value) => sink.Add(value);
    }
}
