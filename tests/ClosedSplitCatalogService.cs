using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Services;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal sealed class ClosedSplitCatalogService : ICatalogService, IFileFormatService
{
    internal static ClosedSplitCatalogService Instance { get; } = new();

    public string? OpenedCatalogPath => null;

    public IAsyncEnumerable<CatalogRecord> ReadDocumentsAsync(CancellationToken cancellationToken = default) =>
        AsyncEnumerable.Empty<CatalogRecord>();

    public IQueryable<CatalogRecord> QueryDocuments() => Array.Empty<CatalogRecord>().AsQueryable();

    public IReadOnlyList<FileFormatDescriptor> WritableFormats => throw new NotSupportedException();

    public IReadOnlyList<FileFormatDescriptor> ReadableFormats => throw new NotSupportedException();

    public IReadOnlyList<FileFormatDescriptor> ExportOnlyFormats => throw new NotSupportedException();

    public string? DefaultWritingFormatId => throw new NotSupportedException();

    public string? DefaultExportFormatId => throw new NotSupportedException();

    public IFileReader GetReader(string fileName) => throw new NotSupportedException();

    public IFileWriter GetWriter(string formatId) => throw new NotSupportedException();

    public Task ReplaceDocumentsAsync(IAsyncEnumerable<CatalogRecord> documents,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task UpsertAsync(ICatalogMediaToken token, CatalogRecord record,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task DeleteAsync(ICatalogMediaToken token, string sourceRecordId,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();
}
