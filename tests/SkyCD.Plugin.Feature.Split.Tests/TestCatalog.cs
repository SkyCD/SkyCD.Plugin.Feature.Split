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
using SkyCD.Presentation.Catalog;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Services;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Capabilities.Menu;
using SkyCD.SDK.Capabilities.Ui;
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
        Manager = manager ?? new FileFormatManager([new LegacyScdPlugin(), new JsonCatalogPlugin()]);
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

    private sealed class TestCatalogApi(TestCatalog catalog) : ICatalogService
    {
        public string? OpenedCatalogPath { get; set; } = "catalog.json";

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
        bool includeOmittedLibrary, CancellationToken cancellationToken)
    {
        var selection = await records.ToArrayAsync(cancellationToken);
        ObservePartRecords?.Invoke(selection);
        var losses = await Manager.AssessDataLossAsync(formatId, fileName, ProjectPart(formatId, selection)
            .ToAsyncEnumerable(), ScopeItems, cancellationToken);
        if (includeOmittedLibrary && IsLegacyPathFormat(formatId) && byId.TryGetValue("library", out var library) &&
            !selection.Any(record => record.Id == library.Id))
        {
            var rootLosses = await Manager.AssessDataLossAsync(formatId, fileName,
                ProjectPart(formatId, Entries().Where(record => record.Id == library.Id)).ToAsyncEnumerable(),
                [], cancellationToken);
            return [.. losses, .. rootLosses.Where(loss =>
                loss.Category == FileFormatDataLossCategories.Entries &&
                loss.Name.StartsWith(FileFormatDataLossFields.PropertyKeyPrefix, StringComparison.Ordinal))];
        }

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

        private bool assessOmittedLibrary = true;

        public Task<long> WriteAsync(string destinationPath, IAsyncEnumerable<CatalogRecord> records,
            IReadOnlyDictionary<string, object?>? metadata = null, CancellationToken cancellationToken = default) =>
            catalog.WriteCatalogPartAsync(format.FormatId, destinationPath, records, metadata, cancellationToken);

        public Task<IReadOnlyList<FileFormatDataLossItem>> AssessDataLossAsync(string fileName,
            IAsyncEnumerable<CatalogRecord> records,
            CancellationToken cancellationToken = default)
        {
            var includeOmittedLibrary = assessOmittedLibrary;
            assessOmittedLibrary = false;
            return catalog.AssessDataLossAsync(format.FormatId, fileName, records,
                includeOmittedLibrary, cancellationToken);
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
            ProjectPart(formatId, selection).ToAsyncEnumerable(), metadata, cancellationToken);
    }

    private IEnumerable<CatalogRecord> ProjectPart(string formatId, IEnumerable<CatalogRecord> selection)
    {
        var documents = selection.Select(record => byId[record.Id]).ToArray();
        var entries = documents.Select(document =>
        {
            var entry = Project(document);
            if (IsLegacyPathFormat(formatId) && byId.TryGetValue("library", out var library) &&
                entry.Path.StartsWith("/" + library.Name + "/", StringComparison.Ordinal))
            {
                return entry with { Path = entry.Path[(library.Name.Length + 1)..] };
            }

            return entry;
        }).ToArray();
        var rows = CatalogSaveSnapshot.BuildStandaloneRows(formatId, documents, entries, byId,
            preserveExactProperties: true);
        return documents.Select((document, index) =>
        {
            var row = rows[index];
            var properties = (Dictionary<string, object?>)row["properties"]!;
            if (row.TryGetValue("legacyHttpsPath", out var detachedPath))
            {
                properties["skycd.legacy_https_path"] = detachedPath;
            }

            return new CatalogRecord(document.Id, document.Name, (CatalogRecordKind)document.Type)
            {
                ParentId = row["parentId"] as string,
                Path = row.GetValueOrDefault("path") as string,
                Size = document.Size,
                ChildrenCount = (long)row["childrenCount"]!,
                ContentsState = (CatalogRecordContentsState)document.ContentsState,
                Status = document.Status,
                UnresolvedStatusName = document.UnresolvedAscdStatus,
                Properties = properties
            };
        });
    }

    private static bool IsLegacyPathFormat(string formatId) =>
        formatId is "legacy-scd" or "legacy-cscd" or "legacy-scd-binary";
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

            LocalizationService.Current.Register(Namespace, new Provider());
            registered = true;
        }
    }

    private sealed class Provider : ITranslationProvider
    {
        public IReadOnlyDictionary<string, string> GetTranslations() => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance).GetTranslations();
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

internal sealed class RecordingDialogService : IHostDialogService
{
    public List<(string Title, int Width, int Height)> Requests { get; } = [];

    public Queue<QuestionResult> Answers { get; } = new();

    public List<QuestionRequest> Questions { get; } = [];

    public Task<QuestionResult> ShowAsync(string title, int width, int height,
        Func<Action<QuestionResult>, object> createContent)
    {
        Requests.Add((title, width, height));
        return Task.FromResult(QuestionResult.Cancel);
    }

    public Task<QuestionResult> AskAsync(QuestionRequest request)
    {
        Questions.Add(request);
        return Task.FromResult(Answers.Count > 0 ? Answers.Dequeue() : QuestionResult.Cancel);
    }
}
