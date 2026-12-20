using SkyCD.Testing;
using SkyCD.SDK.Collections;
using SkyCD.SDK.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Services;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal sealed class ClosedSplitCatalogService : ICatalogCollection, IFileFormatService
{
    event EventHandler<ICatalog>? IQueryableCollection<ICatalog, string>.Changed { add { } remove { } }
    internal static ClosedSplitCatalogService Instance { get; } = new();

    public string? CurrentCatalogFilePath => null;
    public ICatalog Active => new InMemoryCatalogRepository();
    public ICatalog CreateTemporary() => new InMemoryCatalogRepository();
    public ICatalog? FindById(string id) => null;
    public Type ElementType => typeof(ICatalog);
    public System.Linq.Expressions.Expression Expression => throw new NotSupportedException();
    public IQueryProvider Provider => throw new NotSupportedException();
    public IEnumerator<ICatalog> GetEnumerator() => Enumerable.Empty<ICatalog>().GetEnumerator();
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

    public IReadOnlyList<FileFormatDescriptor> WritableFormats => throw new NotSupportedException();

    public IReadOnlyList<FileFormatDescriptor> ReadableFormats => throw new NotSupportedException();

    public IReadOnlyList<FileFormatDescriptor> ExportOnlyFormats => throw new NotSupportedException();

    public string? DefaultWritingFormatId => throw new NotSupportedException();

    public string? DefaultExportFormatId => throw new NotSupportedException();

    public IFileReader GetReader(string fileName) => throw new NotSupportedException();

    public IFileWriter GetWriter(string formatId) => throw new NotSupportedException();

}
