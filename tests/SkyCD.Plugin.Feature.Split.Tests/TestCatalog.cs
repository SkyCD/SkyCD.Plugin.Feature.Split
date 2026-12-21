using SkyCD.SDK.FileFormats.DataLoss;
using SkyCD.SDK.UI;
using SkyCD.Testing;
using SkyCD.SDK.Database.Catalog;
using SkyCD.SDK.Database.Catalog.Items;
using SkyCD.SDK.Database.Collections;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.FileFormat.Json.Export;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Core.Catalog;
using SkyCD.Presentation.Catalog;

using SkyCD.SDK.FileFormats;
using SkyCD.SDK.FileFormats.Reading;
using SkyCD.SDK.FileFormats.Writing;
using SkyCD.SDK.UI.Menu;
using Avalonia.Controls;
using SkyCD.SDK.Localization;
using SkyCD.TestSupport;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Tests;

/// <summary>
/// Stands in for the host: exposes the catalog through <see cref="ICatalogCollection"/> and writes through
/// <see cref="IFileFormatService"/> using real format plugins, so every split writes files a loaded format reads back.
/// </summary>
internal sealed class TestCatalog : IFileFormatService
{
    public const string JsonFormatId = "skycd-json";
    public const string LegacyFormatId = "legacy-scd";

    private readonly Dictionary<string, CatalogDocument> byId;

    public TestCatalog(IReadOnlyList<CatalogDocument> documents, FileFormatManager? manager = null)
    {
        Documents = documents;
        byId = documents.ToDictionary(static document => document.Id, StringComparer.Ordinal);
        Manager = manager ?? new FileFormatManager([new LegacyScdPlugin(), new JsonCatalogPlugin(new TestTranslationRegistry())]);
        Api = new TestCatalogApi(this);
    }

    public IReadOnlyList<CatalogDocument> Documents { get; }

    public FileFormatManager Manager { get; }

    public ICatalogCollection Api { get; }

    public string? OpenedCatalogPath
    {
        get => ((TestCatalogApi)Api).OpenedCatalogPath;
        set => ((TestCatalogApi)Api).OpenedCatalogPath = value;
    }

    public string? CurrentCatalogFilePath => OpenedCatalogPath;

    public FileFormatDataLossCollection ScopeItems { get; set; } = new();

    public IReadOnlyList<CatalogItem> Entries() => ProjectPart(Documents.Select(document =>
        new CatalogItem(document.Id, document.Name, (CatalogItemKind)document.Type))).ToArray();

    private sealed class TestCatalogApi(TestCatalog catalog) : ICatalogCollection, ICatalog, ICatalogItemsCollection
    {
        event EventHandler<ICatalog>? IQueryableCollection<ICatalog, string>.Changed { add { } remove { } }
        event EventHandler<CatalogItem>? IQueryableCollection<CatalogItem, string>.Changed { add { } remove { } }
        public string? OpenedCatalogPath { get; set; } = "catalog.json";
        public string Id => "split-test";
        public ICatalog Active => this;
        public ICatalog CreateTemporary() => new InMemoryCatalogRepository();
        public ICatalogItemsCollection Items => this;

        public SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection Properties { get; } = new();
        public Task SaveAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        ICatalog? IQueryableCollection<ICatalog, string>.FindById(string id) => id == Id ? this : null;
        Type IQueryable.ElementType => typeof(CatalogItem);
        System.Linq.Expressions.Expression IQueryable.Expression => QueryDocuments().Expression;
        IQueryProvider IQueryable.Provider => QueryDocuments().Provider;
        IEnumerator<ICatalog> IEnumerable<ICatalog>.GetEnumerator() => ((IEnumerable<ICatalog>)new ICatalog[] { this }).GetEnumerator();
        IEnumerator<CatalogItem> IEnumerable<CatalogItem>.GetEnumerator() => QueryDocuments().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => QueryDocuments().GetEnumerator();
        public void Dispose() { }

        public IQueryable<CatalogItem> QueryDocuments() => catalog.Entries().AsQueryable();

        public IAsyncEnumerable<CatalogItem> GetAll(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return catalog.Entries().ToAsyncEnumerable();
        }

        public Task ReplaceAsync(IAsyncEnumerable<CatalogItem> records,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();


    }

    public Action<IReadOnlyList<CatalogItem>>? ObservePartRecords { get; set; }

    public IReadOnlyList<FileFormatDescriptor> WritableFormats => Manager.GetWritableFormats();

    public IReadOnlyList<FileFormatDescriptor> ReadableFormats => Manager.GetReadableFormats();

    public IReadOnlyList<FileFormatDescriptor> ExportOnlyFormats => Manager.GetExportFormats();

    public string? DefaultWritingFormatId => Manager.GetDefaultWritingFormatId(OpenedCatalogPath);

    public string? DefaultExportFormatId => ResolveDefault(ExportOnlyFormats);

    public IFileReaderCapability GetReader(string fileName) => ((IFileFormatService)Manager).GetReader(fileName);

    private string? ResolveDefault(IReadOnlyList<FileFormatDescriptor> formats)
    {
        var extension = Path.GetExtension(OpenedCatalogPath);
        return formats.OrderByDescending(format => format.Extensions.Any(candidate =>
                ("." + candidate.Trim().TrimStart('.')).Equals(extension, StringComparison.OrdinalIgnoreCase)))
            .ThenByDescending(format => format.Priority)
            .FirstOrDefault()?.FormatId;
    }

    private async Task<FileFormatDataLossCollection> AssessDataLossAsync(string formatId, string fileName,
        IAsyncEnumerable<CatalogItem> records,
        CancellationToken cancellationToken)
    {
        var selection = await records.ToArrayAsync(cancellationToken);
        ObservePartRecords?.Invoke(selection);
        var projected = ProjectPart(selection).Select(record => record with { ParentId = byId[record.Id].ParentId });
        var losses = await Manager.AssessDataLossAsync(formatId, fileName, new InMemoryCatalogRepository(projected),
            ScopeItems, cancellationToken);
        return losses;
    }

    public Func<string, IReadOnlyList<CatalogItem>, string, CancellationToken, Task<long>>? WritePart { get; set; }

    public int WriterSelections { get; private set; }

    public IFileWriterCapability GetWriter(string formatId)
    {
        WriterSelections++;
        return new Writer(this, WritableFormats.Single(format =>
            string.Equals(format.FormatId, formatId, StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class Writer(TestCatalog catalog, FileFormatDescriptor format) : IFileWriterCapability
    {
        public FileFormatDescriptor SupportedFormat => format;

        public Task<long> WriteAsync(string destinationPath, ICatalog repository,
            CancellationToken cancellationToken = default) =>
            catalog.WriteCatalogPartAsync(format.FormatId, destinationPath, repository.Items.GetAll(cancellationToken), repository.Properties, cancellationToken);

        public Task<FileFormatDataLossCollection> AssessDataLossAsync(string fileName,
            ICatalog repository,
            CancellationToken cancellationToken = default)
        {
            return catalog.AssessDataLossAsync(format.FormatId, fileName, repository.Items.GetAll(cancellationToken), cancellationToken);
        }
    }

    private async Task<long> WriteCatalogPartAsync(string formatId, string destinationPath,
        IAsyncEnumerable<CatalogItem> records, IReadOnlyDictionary<string, object?>? metadata,
        CancellationToken cancellationToken)
    {
        var selection = await records.ToArrayAsync(cancellationToken);
        if (WritePart is { } write)
        {
            return await write(Path.GetFileName(destinationPath), selection, destinationPath, cancellationToken);
        }

        ObservePartRecords?.Invoke(selection);
        return await Manager.WriteCatalogAsync(formatId, destinationPath,
            new InMemoryCatalogRepository(ProjectPart(selection), metadata is null ? null : new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection(metadata)), cancellationToken);
    }

    private IEnumerable<CatalogItem> ProjectPart(IEnumerable<CatalogItem> selection)
    {
        var documents = selection.Select(record => byId[record.Id]).ToArray();
        var rows = CatalogSaveSnapshot.BuildStandaloneRows(documents);
        return documents.Select((document, index) =>
        {
            var row = rows[index];
            var properties = (Dictionary<string, object?>)row["properties"]!;
            return new CatalogItem(document.Id, document.Name, (CatalogItemKind)document.Type)
            {
                ParentId = row["parentId"] as string,
                Path = row.GetValueOrDefault("path") as string,
                Size = document.Size,
                ChildrenCount = (long)row["childrenCount"]!,
                ContentsState = (CatalogItemContentsState)document.ContentsState,
                Status = document.Status,
                UnresolvedStatusName = document.UnresolvedAscdStatus,
                Properties = new SkyCD.SDK.Database.Catalog.Properties.PropertiesCollection(properties)
            };
        });
    }

}

/// <summary>Registers the plugin catalogs so dialog and notification assertions see real messages.</summary>
internal static class SplitTestLocalization
{
    public const string Namespace = "plugins.feature.split";

    private static readonly object Gate = new();
    private static bool registered;

    public static void EnsureRegistered()
    {
        lock (Gate)
        {
            if (registered)
            {
                return;
            }

            SplitTranslations.Register(LocalizationService.Current, Namespace);
            TranslationCatalogRegistration.Register(LocalizationService.Current, "plugins.fileformat.legacyskycd",
                TestTranslationRegistry.Collect(translations => new LegacyScdPlugin(translations)));
            registered = true;
        }
    }

}

internal sealed class RecordingUserInterfaceService : TestUserInterfaceService
{
    public List<string> Messages { get; } = [];

    public override Task NotifyAsync(string message, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Messages.Add(message);
        return Task.CompletedTask;
    }
}

internal sealed class RecordingDialogService
{
    public List<(string Title, double Width, double Height)> Requests { get; } = [];

    public Task ShowAsync(string title, double width, double height, Func<Action, Control> createContent)
    {
        Requests.Add((title, width, height));
        return Task.CompletedTask;
    }
}
