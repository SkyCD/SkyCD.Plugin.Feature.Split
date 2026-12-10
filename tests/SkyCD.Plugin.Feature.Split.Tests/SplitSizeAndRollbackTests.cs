using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitSizeAndRollbackTests
{
    [Theory]
    [InlineData("legacy-ascd", ".ascd", 440L)]
    [InlineData("legacy-cscd", ".cscd", 300L)]
    [InlineData("legacy-scd", ".scd", 420L)]
    [InlineData("legacy-scd-binary", ".scd", 6000L)]
    public async Task Split_LegacyWriterUsesActualFileLengthsAndKeepsOneOversizedEntryAlone(
        string formatId, string extension, long limit)
    {
        using var workspace = new TestWorkspace();
        var random = new Random(2178);
        var documents = Enumerable.Range(0, 17).Select(index =>
        {
            // Vary the serialized file names even when the writer compresses its output.
            var entropy = new byte[index == 7 ? 400 : 70];
            random.NextBytes(entropy);
            return new CatalogDocument
            {
                Id = $"entry-{index:D2}",
                Name = Convert.ToHexString(entropy),
                Size = index + 1
            };
        }).ToArray();
        var manager = new FileFormatManager([
            NativeAscdReaderFixture.CreateReader(), new LegacyCscdPlugin(), new LegacyScdPlugin(), new LegacyScdBinaryPlugin()
        ]);
        var catalog = new TestCatalog(documents, manager);
        var result = await new SplitPlanner(catalog).SplitAsync(catalog.Entries(), new SplitRequest
        {
            FormatId = formatId,
            SourceName = "catalog",
            OutputFolder = workspace.Root,
            FileNamePattern = "part {n} of {total}" + extension,
            MaxEntriesPerPart = documents.Length,
            MaxPartSizeBytes = limit
        }, _ => Task.FromResult(true));

        Assert.Equal(documents.Length, result.Parts.Sum(part => part.EntryCount));
        Assert.Contains(result.Parts, part => part.EntryCount > 1);
        Assert.Equal(1, Assert.Single(result.Parts, part => part.Bytes > limit).EntryCount);

        for (var index = 0; index < result.Parts.Count; index++)
        {
            var part = result.Parts[index];
            Assert.Equal($"part {index + 1} of {result.Parts.Count}{extension}", Path.GetFileName(part.Path));
            Assert.Equal(new FileInfo(part.Path).Length, part.Bytes);
        }
    }

    [Fact]
    public async Task Split_PartialWriterFailureCleansStagingWithoutPublishing()
    {
        using var workspace = new TestWorkspace();
        const string sentinelText = "unrelated file";
        var sentinel = workspace.CreateFile("keep.txt", sentinelText);
        var writer = new FailingSecondPartWriter(workspace.Root);
        CatalogDocument[] documents =
        [
            new CatalogDocument { Id = "a", Name = "First", Size = 1 },
            new CatalogDocument { Id = "b", Name = "Second", Size = 2 }
        ];
        var catalog = new TestCatalog(documents, new FileFormatManager([writer]));
        var before = documents.Select(document => (document.Id, document.Name, document.Size)).ToArray();

        var error = await Record.ExceptionAsync(() =>
            new SplitPlanner(catalog).SplitAsync(catalog.Entries(), new SplitRequest
            {
                FormatId = writer.SupportedFormat.FormatId,
                SourceName = "catalog",
                OutputFolder = workspace.Root,
                FileNamePattern = "part {n}.test",
                MaxEntriesPerPart = 1
            }, _ => Task.FromResult(true)));

        Assert.Same(writer.WriteException, error);

        Assert.Equal(before, documents.Select(document => (document.Id, document.Name, document.Size)));
        Assert.Equal(sentinelText, await File.ReadAllTextAsync(sentinel));
        Assert.Equal([sentinel], Directory.GetFileSystemEntries(workspace.Root));
    }

    private sealed class FailingSecondPartWriter(string outputFolder) : IFileWriter
    {
        internal IOException WriteException { get; } =
            new("Test writer failed after writing part of the second file");

        public FileFormatDescriptor SupportedFormat { get; } =
            new("test-partial-writer", "Test writer", [".test"], ["application/test"], false, true);

        public async Task<long> WriteAsync(string destinationPath, IAsyncEnumerable<CatalogRecord> records,
            IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default)
        {
            await using var target = new FileStream(destinationPath, FileMode.CreateNew);
            await target.WriteAsync("partial contents"u8.ToArray(), cancellationToken);
            if (Path.GetFileName(destinationPath) == "part 2.test")
            {
                await target.FlushAsync(cancellationToken);
                Assert.False(File.Exists(Path.Combine(outputFolder, "part 1.test")));
                Assert.False(File.Exists(Path.Combine(outputFolder, "part 2.test")));
                Assert.True(target.Length > 0);
                throw WriteException;
            }

            return target.Length;
        }
    }
}
