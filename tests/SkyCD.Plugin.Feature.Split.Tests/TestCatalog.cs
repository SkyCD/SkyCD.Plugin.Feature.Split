using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.Documents;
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
/// <see cref="ICatalogSaveHostApi"/> using real format plugins, so every split writes files a loaded format reads back.
/// </summary>
internal sealed class TestCatalog
{
    public const string JsonFormatId = "skycd-json";
    public const string LegacyFormatId = "legacy-scd";

    private readonly Dictionary<string, CatalogDocument> byId;

    public TestCatalog(IReadOnlyList<CatalogDocument> documents, FileFormatManager? manager = null)
    {
        Documents = documents;
        byId = documents.ToDictionary(static document => document.Id, StringComparer.Ordinal);
        Manager = manager ?? new FileFormatManager([new LegacyScdPlugin(), new TestJsonFormat()]);
        Api = new TestCatalogApi(this);
        SaveHost = new TestSaveHost(this);
    }

    public IReadOnlyList<CatalogDocument> Documents { get; }

    public FileFormatManager Manager { get; }

    public ICatalogService Api { get; }

    public ICatalogSaveHostApi SaveHost { get; }

    public string? OpenedCatalogPath
    {
        get => ((TestCatalogApi)Api).OpenedCatalogPath;
        set => ((TestCatalogApi)Api).OpenedCatalogPath = value;
    }

    public IReadOnlyList<FileFormatDataLossItem> ScopeItems
    {
        get => ((TestSaveHost)SaveHost).ScopeItems;
        set => ((TestSaveHost)SaveHost).ScopeItems = value;
    }

    public IReadOnlyList<CatalogEntry> Entries() => Documents.Select(Project).ToArray();

    private CatalogEntry Project(CatalogDocument document) => CatalogEntryProjection.Project(document, byId);

    private IReadOnlyList<CatalogDocument> Resolve(IReadOnlyList<CatalogEntry> entries)
    {
        var documents = new List<CatalogDocument>(entries.Count);
        foreach (var entry in entries)
        {
            if (!byId.TryGetValue(entry.Id, out var document))
            {
                throw new InvalidOperationException($"Entry '{entry.Id}' is not in the test catalog.");
            }

            documents.Add(document);
        }

        return documents;
    }

    private sealed class TestJsonFormat : IFileFormatPluginCapability, IDataLossAwareFileFormatCapability
    {
        private readonly JsonCatalogPlugin plugin = new();

        public FileFormatDescriptor SupportedFormat => plugin.SupportedFormat with { CanRead = true };
        public bool PreservesCatalogScope => plugin.PreservesCatalogScope;

        public FileFormatDataLossAssessment AssessDataLoss(FileFormatDataLossRequest request) =>
            plugin.AssessDataLoss(request);

        public async Task<FileFormatReadResult> ReadAsync(FileFormatReadRequest request, CancellationToken cancellationToken = default)
        {
            using var json = await JsonDocument.ParseAsync(request.Source, cancellationToken: cancellationToken);
            return new FileFormatReadResult { Success = true, Payload = json.RootElement.GetProperty("payload").Clone() };
        }

        public Task<FileFormatWriteResult> WriteAsync(FileFormatWriteRequest request, CancellationToken cancellationToken = default) =>
            plugin.WriteAsync(request, cancellationToken);
    }

    private sealed class TestCatalogApi(TestCatalog catalog) : ICatalogService
    {
        public string? OpenedCatalogPath { get; set; } = "catalog.json";

        public IAsyncEnumerable<CatalogRecord> ReadDocumentsAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return catalog.Documents.Select(document =>
            {
                var entry = catalog.Project(document);
                return new CatalogRecord(entry.Id, entry.Name, (CatalogRecordKind)document.Type)
                {
                    ParentId = entry.ParentId,
                    Path = entry.Path,
                    Size = entry.Size,
                    Properties = entry.Properties.ToDictionary(property => property.Key,
                        property => (object?)property.Value, StringComparer.Ordinal)
                };
            }).ToAsyncEnumerable();
        }

        public Task ReplaceDocumentsAsync(IAsyncEnumerable<CatalogRecord> records,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task UpsertAsync(ICatalogMediaToken token, CatalogRecord record,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DeleteAsync(ICatalogMediaToken token, string sourceRecordId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class TestSaveHost(TestCatalog catalog) : ICatalogSaveHostApi
    {
        public IReadOnlyList<FileFormatDataLossItem> ScopeItems { get; set; } = [];

        public int MeasureCalls { get; private set; }

        public IReadOnlyList<FileFormatDescriptor> GetRewritableFormats() => catalog.Manager.GetRewritableFormats();

        public string ResolveRewritableFormatId(string? path)
        {
            var rewritable = GetRewritableFormats();
            if (rewritable.Count == 0)
            {
                return string.Empty;
            }

            var extension = Path.GetExtension(path ?? string.Empty);
            return rewritable.FirstOrDefault(format => format.Extensions.Any(candidate =>
                    ("." + candidate.Trim().TrimStart('.')).Equals(extension, StringComparison.OrdinalIgnoreCase)))
                ?.FormatId ?? rewritable[0].FormatId;
        }

        public IReadOnlyList<FileFormatDataLossItem> CollectCatalogScopeItems() => ScopeItems;

        public IReadOnlyList<FileFormatDataLossItem> AssessDataLoss(
            string formatId,
            string fileName,
            IReadOnlyList<CatalogEntry> entries,
            IReadOnlyList<FileFormatDataLossItem> catalogScopeItems)
        {
            return catalog.Manager.AssessDataLoss(formatId, fileName,
                CatalogSaveSnapshot.BuildEntries(catalog.Resolve(entries)), catalogScopeItems);
        }

        public async Task WriteAsync(
            string formatId,
            string fileName,
            Stream target,
            IReadOnlyList<CatalogEntry> entries,
            IReadOnlyList<FileFormatDataLossItem> catalogScopeItems,
            CancellationToken cancellationToken = default)
        {
            MeasureCalls++;
            await catalog.Manager.WriteAsync(new FileFormatWriteRequest
            {
                FormatId = formatId,
                FileName = fileName,
                Target = target,
                Payload = CatalogSaveSnapshot.BuildStandaloneRows(formatId, catalog.Resolve(entries), entries),
                CatalogScopeItems = catalogScopeItems
            }, cancellationToken);
        }

        public Task WriteFileAsync(
            string formatId,
            string path,
            IReadOnlyList<CatalogEntry> entries,
            IReadOnlyList<FileFormatDataLossItem> catalogScopeItems,
            CancellationToken cancellationToken = default)
        {
            return catalog.Manager.WriteFileAsync(
                formatId,
                path,
                CatalogSaveSnapshot.BuildStandaloneRows(formatId, catalog.Resolve(entries), entries),
                cancellationToken: cancellationToken,
                catalogScopeItems: catalogScopeItems);
        }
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

            LocalizationService.Current.Register(Namespace, new Provider());
            registered = true;
        }
    }

    private sealed class Provider : ITranslationProvider
    {
        public IReadOnlyDictionary<string, string> GetTranslations() => new SplitPlugin(TestHostDialogService.Instance, SplitTranslations.Provider).GetTranslations();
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
