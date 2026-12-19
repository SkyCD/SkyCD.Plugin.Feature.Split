using System.Collections;
using System.Linq.Expressions;
using SkyCD.SDK.Collections;
using SkyCD.SDK.Properties;
using SkyCD.SDK.Services;
using SkyCD.SDK.Models;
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

    private sealed class StreamingCatalogRepository(IAsyncEnumerable<CatalogItem> records) : ICatalog, ICatalogItemsCollection
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public PropertiesCollection Properties { get; } = new();
        public ICatalogItemsCollection Items => this;
        public Type ElementType => typeof(CatalogItem);
        public Expression Expression => throw new NotSupportedException();
        public IQueryProvider Provider => throw new NotSupportedException();
        public IEnumerator<CatalogItem> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public IAsyncEnumerable<CatalogItem> GetAll(CancellationToken cancellationToken = default) => records;
        public Task SaveAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ReplaceAsync(IAsyncEnumerable<CatalogItem> documents, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task UpsertAsync(ICatalogMediaToken token, CatalogItem record, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(ICatalogMediaToken token, string sourceRecordId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private static async IAsyncEnumerable<CatalogItem> CancelDuringRead(CancellationTokenSource cancellation,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        yield return new CatalogItem("file", "readme.txt", CatalogItemKind.File) { Size = 10 };
        await Task.Yield();
        cancellation.Cancel();
        cancellationToken.ThrowIfCancellationRequested();
    }
}
