using SkyCD.SDK.Services;
using System.Linq;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Plugin.FileFormat.Csv.Export;
using SkyCD.Plugin.FileFormat.Json.Export;
using SkyCD.Plugin.FileFormat.Toml.Export;
using SkyCD.Plugin.FileFormat.Yaml.Export;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitFormatCancellationTests
{
    [Theory]
    [InlineData("skycd-csv")]
    [InlineData("skycd-json")]
    [InlineData("skycd-toml")]
    [InlineData("skycd-yaml")]
    public async Task StructuredCatalogWriters_PropagateCancellationDuringARecordStream(string formatId)
    {
        var manager = new FileFormatManager([
            new CsvCatalogPlugin(), new JsonCatalogPlugin(new TestTranslationRegistry()), new TomlCatalogPlugin(),
            new YamlCatalogPlugin()
        ]);
        using var workspace = new TestWorkspace();
        using var cancellation = new CancellationTokenSource();
        var exception = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            manager.WriteCatalogAsync(formatId, workspace.GetPath("catalog"), new StreamingCatalogRepository(CancelDuringRead(cancellation)),
                cancellationToken: cancellation.Token));

        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(cancellation.Token, exception.CancellationToken);
    }

    private sealed class StreamingCatalogRepository(IAsyncEnumerable<CatalogRecord> records) : ICatalogReadRepository
    {
        public IQueryable<CatalogRecord> QueryDocuments() => throw new NotSupportedException();
        public IAsyncEnumerable<CatalogRecord> ReadDocumentsAsync(CancellationToken cancellationToken = default) => records;
    }

    private static async IAsyncEnumerable<CatalogRecord> CancelDuringRead(CancellationTokenSource cancellation,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new CatalogRecord("file", "readme.txt", CatalogRecordKind.File) { Size = 10 };
        await Task.Yield();
        cancellation.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
    }
}
