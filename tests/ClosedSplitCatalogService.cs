using SkyCD.Testing;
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

    public string? CurrentCatalogFilePath => null;
    public ICatalogRepository GetCatalogRepository(string? catalogId = null) => new InMemoryCatalogRepository();
    public ICatalogRepository CreateTemporaryCatalogRepository() => new InMemoryCatalogRepository();

    public IReadOnlyList<FileFormatDescriptor> WritableFormats => throw new NotSupportedException();

    public IReadOnlyList<FileFormatDescriptor> ReadableFormats => throw new NotSupportedException();

    public IReadOnlyList<FileFormatDescriptor> ExportOnlyFormats => throw new NotSupportedException();

    public string? DefaultWritingFormatId => throw new NotSupportedException();

    public string? DefaultExportFormatId => throw new NotSupportedException();

    public IFileReader GetReader(string fileName) => throw new NotSupportedException();

    public IFileWriter GetWriter(string formatId) => throw new NotSupportedException();

}
