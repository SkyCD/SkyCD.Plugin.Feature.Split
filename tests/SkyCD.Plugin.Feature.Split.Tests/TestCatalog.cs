using SkyCD.Testing;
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
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Services;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Capabilities.Menu;
using Avalonia.Controls;
using SkyCD.SDK.Localization;
using SkyCD.TestSupport;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Tests;

/// <summary>
/// Stands in for the host: exposes the catalog through <see cref="ICatalogService"/> and writes through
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

    public ICatalogService Api { get; }

    public string? OpenedCatalogPath
    {
        get => ((TestCatalogApi)Api).OpenedCatalogPath;
        set => ((TestCatalogApi)Api).OpenedCatalogPath = value;
    }

    public string? CurrentCatalogFilePath => OpenedCatalogPath;

    public IReadOnlyList<FileFormatDataLossItem> ScopeItems { get; set; } = [];

    public IReadOnlyList<CatalogRecord> Entries() => Documents.Select(document =>
    {
        var entry = Project(document);
        return new CatalogRecord(entry.Id, entry.Name, (CatalogRecordKind)document.Type)
        {
            ParentId = entry.ParentId,
            Path = entry.Path,
            Size = entry.Size
        };
    }).ToArray();

    private CatalogEntry Project(CatalogDocument document) => CatalogEntryProjection.Project(document, byId);

    private sealed class TestCatalogApi(TestCatalog catalog) : ICatalogService, ICatalogRepository
    {
        public string? OpenedCatalogPath { get; set; } = "catalog.json";
        public string Id => "split-test";
        public ICatalogRepository GetCatalogRepository(string? catalogId = null) => this;
        public ICatalogRepository CreateTemporaryCatalogRepository() => new InMemoryCatalogRepository();
        public void Dispose() { }

        public IQueryable<CatalogRecord> QueryDocuments() => catalog.Entries().AsQueryable();

        public IAsyncEnumerable<CatalogRecord> ReadDocumentsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return catalog.Entries().ToAsyncEnumerable();
        }

        public Task ReplaceDocumentsAsync(IAsyncEnumerable<CatalogRecord> records,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task UpsertAsync(ICatalogMediaToken token, CatalogRecord record,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(ICatalogMediaToken token, string sourceRecordId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    public Action<IReadOnlyList<CatalogRecord>>? ObservePartRecords { get; set; }

    public IReadOnlyList<FileFormatDescriptor> WritableFormats => Manager.GetWritableFormats();

    public IReadOnlyList<FileFormatDescriptor> ReadableFormats => Manager.GetReadableFormats();

    public IReadOnlyList<FileFormatDescriptor> ExportOnlyFormats => Manager.GetExportFormats();

    public string? DefaultWritingFormatId => Manager.GetDefaultWritingFormatId(OpenedCatalogPath);

    public string? DefaultExportFormatId => ResolveDefault(ExportOnlyFormats);

    public IFileReader GetReader(string fileName) => ((IFileFormatService)Manager).GetReader(fileName);

    private string? ResolveDefault(IReadOnlyList<FileFormatDescriptor> formats)
    {
        var extension = Path.GetExtension(OpenedCatalogPath);
        return formats.OrderByDescending(format => format.Extensions.Any(candidate =>
                ("." + candidate.Trim().TrimStart('.')).Equals(extension, StringComparison.OrdinalIgnoreCase)))
            .ThenByDescending(format => format.Priority)
            .FirstOrDefault()?.FormatId;
    }

    private async Task<IReadOnlyList<FileFormatDataLossItem>> AssessDataLossAsync(string formatId, string fileName,
        IAsyncEnumerable<CatalogRecord> records,
        CancellationToken cancellationToken)
    {
        var selection = await records.ToArrayAsync(cancellationToken);
        ObservePartRecords?.Invoke(selection);
        var projected = ProjectPart(selection).Select(record => record with { ParentId = byId[record.Id].ParentId });
        var losses = await Manager.AssessDataLossAsync(formatId, fileName, new InMemoryCatalogRepository(projected),
            ScopeItems, cancellationToken);
        return losses;
    }

    public Func<string, IReadOnlyList<CatalogRecord>, string, CancellationToken, Task<long>>? WritePart { get; set; }

    public int WriterSelections { get; private set; }

    public IFileWriter GetWriter(string formatId)
    {
        WriterSelections++;
        return new Writer(this, WritableFormats.Single(format =>
            string.Equals(format.FormatId, formatId, StringComparison.OrdinalIgnoreCase)));
    }

    private sealed class Writer(TestCatalog catalog, FileFormatDescriptor format) : IFileWriter
    {
        public FileFormatDescriptor SupportedFormat => format;

        public Task<long> WriteAsync(string destinationPath, ICatalogReadRepository repository,
            IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default) =>
            catalog.WriteCatalogPartAsync(format.FormatId, destinationPath, repository.ReadDocumentsAsync(cancellationToken), metadata, cancellationToken);

        public Task<IReadOnlyList<FileFormatDataLossItem>> AssessDataLossAsync(string fileName,
            ICatalogReadRepository repository,
            CancellationToken cancellationToken = default)
        {
            return catalog.AssessDataLossAsync(format.FormatId, fileName, repository.ReadDocumentsAsync(cancellationToken), cancellationToken);
        }
    }

    private async Task<long> WriteCatalogPartAsync(string formatId, string destinationPath,
        IAsyncEnumerable<CatalogRecord> records, IReadOnlyDictionary<string, object?>? metadata,
        CancellationToken cancellationToken)
    {
        var selection = await records.ToArrayAsync(cancellationToken);
        if (WritePart is { } write)
        {
            return await write(Path.GetFileName(destinationPath), selection, destinationPath, cancellationToken);
        }

        ObservePartRecords?.Invoke(selection);
        return await Manager.WriteCatalogAsync(formatId, destinationPath,
            new InMemoryCatalogRepository(ProjectPart(selection)), metadata, cancellationToken);
    }

    private IEnumerable<CatalogRecord> ProjectPart(IEnumerable<CatalogRecord> selection)
    {
        var documents = selection.Select(record => byId[record.Id]).ToArray();
        var rows = CatalogSaveSnapshot.BuildStandaloneRows(documents);
        return documents.Select((document, index) =>
        {
            var row = rows[index];
            var properties = (Dictionary<string, object?>)row["properties"]!;
            return new CatalogRecord(document.Id, document.Name, (CatalogRecordKind)document.Type)
            {
                ParentId = row["parentId"] as string,
                Path = row.GetValueOrDefault("path") as string,
                Size = document.Size,
                ChildrenCount = (long)row["childrenCount"]!,
                ContentsState = (CatalogRecordContentsState)document.ContentsState,
                Status = document.Status,
                UnresolvedStatusName = document.UnresolvedAscdStatus,
                Properties = new SkyCD.SDK.Properties.PropertiesCollection(properties)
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

internal sealed class RecordingHostCommandApi : IHostCommandApi
{
    public List<string> Messages { get; } = [];

    public Task NavigateToNodeAsync(long nodeId, CancellationToken cancellationToken = default) =>
        Task.CompletedTask;

    public Task NotifyAsync(string message, CancellationToken cancellationToken = default)
    {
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
