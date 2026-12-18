using SkyCD.Testing;
using KnownPropertyKeys = SkyCD.SDK.Properties.KnownPropertyKeys;
using SkyCD.App;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SkyCD.App.PluginHost;
using SkyCD.Database.CouchbaseLite;
using SkyCD.Documents;
using SkyCD.Documents.Enum;
using SkyCD.Documents.Repository;
using SkyCD.Plugin.Feature.Split.Models;
using SkyCD.Plugin.Feature.Split.Parsing;
using SkyCD.Plugin.FileFormat.CompressedTextSkyCD;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.Runtime.Discovery;
using SkyCD.Plugin.Runtime.Documents;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Presentation.Catalog;
using SkyCD.Presentation.ViewModels;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.TestSupport;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class LegacyNetworkSplitTests
{
    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task LegacySaveAndSplitWarnBeforeWritingAndReopenNetworkFoldersWithTheirChildren(
        string formatId, string extension)
    {
        using var workspace = new TestWorkspace();
        const string directUrl = "https://example.test/direct";
        CatalogDocument[] documents =
        [
            new() { Id = "library", Name = "Library", Type = CatalogDocumentType.Folder, Size = 999 },
            new() { Id = "001", Name = "Ordinary", Type = CatalogDocumentType.Folder, Size = 123 },
            new() { Id = "002", Name = "local.txt", ParentId = "001", Size = 12 },
            new() { Id = "003", Name = "Server", Type = CatalogDocumentType.NetworkFolder, Size = 41 },
            new() { Id = "004", Name = "remote.txt", ParentId = "003", Type = CatalogDocumentType.NetworkResource, Size = 41 },
            new() { Id = "005", Name = directUrl, Type = CatalogDocumentType.NetworkResource, Size = 16 },
            new() { Id = "006", Name = "Empty", Type = CatalogDocumentType.Folder }
        ];
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("catalog"));
        var repositories = new RepositoryManager(database);
        var source = Assert.IsType<CatalogDocumentRepository>(repositories.For<CatalogDocument>());
        foreach (var document in documents)
        {
            source.Save(document.Id, document);
        }
        var expectedSource = documents.OrderBy(entry => entry.Id, StringComparer.Ordinal).Select(Describe).ToArray();
        var formats = new FileFormatManager([new LegacyScdPlugin(), LegacyCscdFixture.Create(), new LegacyScdBinaryPlugin()]);
        var save = new CatalogSaveService(formats);
        var savePath = workspace.CreateFile("saved" + extension, "existing output");
        var saveConfirmations = 0;
        Task<bool> ConfirmSave(CatalogSavePreview preview, bool accept)
        {
            saveConfirmations++;
            AssertWarnings(preview.Items);
            return Task.FromResult(accept);
        }

        Assert.False(await save.SaveAsync(savePath, documents, [], preview => ConfirmSave(preview, false),
            selectedFormatId: formatId));
        Assert.Equal("existing output", await File.ReadAllTextAsync(savePath));
        Assert.True(await save.SaveAsync(savePath, documents, [], preview => ConfirmSave(preview, true),
            selectedFormatId: formatId));
        Assert.Equal(2, saveConfirmations);
        AssertReopened(await ReopenAsync(formats, savePath));

        var state = new OpenCatalogState();
        state.Attach(source);
        var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
            new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
            repositories.For<PluginDocument>());
        var host = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats);
        var records = await ReadCatalogRecordsAsync(state);
        var entries = records.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
        var planner = new SplitPlanner(host.FileFormats, new CatalogServiceHost(state, () => throw new NotSupportedException(), (_, _) => { }, catalogDatabases: database).ForPlugin("split-test"));
        var request = new SplitRequest
        {
            FormatId = formatId,
            SourceName = "catalog",
            OutputFolder = workspace.GetPath("parts"),
            FileNamePattern = "part {n}" + extension,
            MaxEntriesPerPart = 2
        };
        var splitConfirmations = 0;
        Task<bool> ConfirmSplit(SplitDataLossPreview preview, bool accept)
        {
            splitConfirmations++;
            AssertWarnings(preview.FormatLosses);
            return Task.FromResult(accept);
        }

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            planner.SplitAsync(entries, request, preview => ConfirmSplit(preview, false)));
        Assert.False(Directory.Exists(request.OutputFolder));
        var result = await planner.SplitAsync(entries, request, preview => ConfirmSplit(preview, true));
        Assert.Equal(2, splitConfirmations);
        Assert.Equal(4, result.Parts.Count);
        var parts = await Task.WhenAll(result.Parts.Select(part => ReopenAsync(formats, part.Path)));
        AssertReopened(parts.SelectMany(part => part).ToArray());
        source.InvalidateSnapshot();
        Assert.Equal(expectedSource, source.GetAll().OrderBy(entry => entry.Id, StringComparer.Ordinal).Select(Describe));

        void AssertReopened(IReadOnlyList<CatalogDocument> reopened)
        {
            var server = Assert.Single(reopened, entry => entry.Name == "Server");
            Assert.Equal(CatalogDocumentType.Folder, server.Type);
            Assert.Equal(0L, server.Size);
            var remote = Assert.Single(reopened, entry => entry.Name == "remote.txt");
            Assert.Equal(CatalogDocumentType.File, remote.Type);
            Assert.Equal(server.Id, remote.ParentId);
            Assert.Equal(41L, remote.Size);
            var ordinary = Assert.Single(reopened, entry => entry.Name == "Ordinary");
            Assert.Equal(0L, ordinary.Size);
            var local = Assert.Single(reopened, entry => entry.Name == "local.txt");
            Assert.Equal(ordinary.Id, local.ParentId);
            Assert.Equal(12L, local.Size);
            var direct = Assert.Single(reopened, entry => entry.Name == directUrl);
            Assert.Equal(CatalogDocumentType.NetworkResource, direct.Type);
            Assert.Equal(16L, direct.Size);
        }
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    [InlineData("legacy-scd-binary", ".scd")]
    public async Task LegacySaveLeavesAnAbsoluteHttpsFolderPathUnchanged(string formatId, string extension)
    {
        const string url = "https://example.test/branch";
        using var workspace = new TestWorkspace();
        var formats = new FileFormatManager([new LegacyScdPlugin(), LegacyCscdFixture.Create(), new LegacyScdBinaryPlugin()]);
        var path = workspace.GetPath("catalog" + extension);
        CatalogDocument[] entries =
        [
            new() { Id = "folder", Name = url, Type = CatalogDocumentType.NetworkFolder, Size = 24 },
            new() { Id = "file", Name = "remote.txt", ParentId = "folder", Type = CatalogDocumentType.NetworkResource, Size = 24 },
            new() { Id = "nested", Name = "Nested", ParentId = "folder", Type = CatalogDocumentType.NetworkFolder, Size = 32 },
            new() { Id = "local", Name = "Local", Type = CatalogDocumentType.Folder },
            new() { Id = "local-nested", Name = "LocalNested", ParentId = "local",
                Type = CatalogDocumentType.NetworkFolder, Size = 48 }
        ];
        Assert.True(await new CatalogSaveService(formats).SaveAsync(path, entries, [],
            preview =>
            {
                AssertSizeWarning(preview.Items);
                return Task.FromResult(true);
            }, selectedFormatId: formatId));
        await AssertReopenedAsync(path);

        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("catalog"));
        var repositories = new RepositoryManager(database);
        var source = Assert.IsType<CatalogDocumentRepository>(repositories.For<CatalogDocument>());
        foreach (var entry in entries)
        {
            source.Save(entry.Id, entry);
        }
        var state = new OpenCatalogState();
        state.Attach(source);
        var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
            new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
            repositories.For<PluginDocument>());
        var hostApi = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats);
        var sourceRecords = await ReadCatalogRecordsAsync(state);
        var records = sourceRecords.OrderBy(entry => entry.Id, StringComparer.Ordinal).ToArray();
        var split = await new SplitPlanner(hostApi.FileFormats, new CatalogServiceHost(state, () => throw new NotSupportedException(), (_, _) => { }, catalogDatabases: database).ForPlugin("split-test")).SplitAsync(records, new SplitRequest
        {
            FormatId = formatId,
            SourceName = "catalog",
            OutputFolder = workspace.GetPath("parts"),
            FileNamePattern = "part {n}" + extension,
            MaxEntriesPerPart = entries.Length
        }, preview =>
        {
            AssertSizeWarning(preview.FormatLosses);
            return Task.FromResult(true);
        });

        await AssertReopenedAsync(Assert.Single(split.Parts).Path);

        async Task AssertReopenedAsync(string outputPath)
        {
            var reopened = await ReopenAsync(formats, outputPath);
            var urlEntry = Assert.Single(reopened, entry => entry.Name == url);
            Assert.Equal(CatalogDocumentType.NetworkResource, urlEntry.Type);
            Assert.Equal(formatId == "legacy-scd-binary" ? 0L : 24L, urlEntry.Size);
            var host = Assert.Single(reopened, entry => entry.Name == "example.test");
            Assert.Equal(host.Id, urlEntry.ParentId);
            var remote = Assert.Single(reopened, entry => entry.Name.EndsWith("remote.txt", StringComparison.Ordinal));
            Assert.Equal(CatalogDocumentType.NetworkResource, remote.Type);
            Assert.Equal(24L, remote.Size);
            // Path-format import interprets each absolute HTTPS record independently.
            Assert.Equal(host.Id, remote.ParentId);
            var nested = Assert.Single(reopened, entry => entry.Name == url + "/Nested");
            Assert.Equal(CatalogDocumentType.NetworkResource, nested.Type);
            Assert.Equal(formatId == "legacy-scd-binary" ? 0L : 32L, nested.Size);
            Assert.Equal(host.Id, nested.ParentId);
            var local = Assert.Single(reopened, entry => entry.Name == "Local");
            var localNested = Assert.Single(reopened, entry => entry.Name == "LocalNested");
            Assert.Equal(CatalogDocumentType.Folder, localNested.Type);
            Assert.Equal(local.Id, localNested.ParentId);
            Assert.Equal(0L, localNested.Size);
        }

        void AssertSizeWarning(IReadOnlyList<FileFormatDataLossItem> items)
        {
            var loss = Assert.Single(items, item => item.Name is FileFormatDataLossFields.LegacyDirectorySizes or "Stored folder sizes");
            Assert.Equal(formatId == "legacy-scd-binary" ? 3 : 1, loss.AffectedCount);
            if (formatId != "legacy-scd-binary")
            {
                Assert.Contains("LocalNested", loss.Sample);
            }
        }
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    public async Task LegacyTextSplitReportsSizePrecisionOfAnHttpsFolderDetachedFromLibrary(
        string formatId, string extension)
    {
        const string url = "https://example.test/branch";
        const long sourceSize = 1_234_567_890_123L;
        const long roundedSize = 1_234_567_884_575L;
        using var workspace = new TestWorkspace();
        using var database = new DatabaseManager();
        using var connection = database.Connect("default", workspace.GetPath("catalog"));
        var repositories = new RepositoryManager(database);
        var source = Assert.IsType<CatalogDocumentRepository>(repositories.For<CatalogDocument>());
        source.Save("library", new CatalogDocument
        {
            Id = "library",
            Name = "Library",
            Type = CatalogDocumentType.Folder
        });
        source.Save("https-folder", new CatalogDocument
        {
            Id = "https-folder",
            ParentId = "library",
            Name = url,
            Type = CatalogDocumentType.NetworkFolder,
            Size = sourceSize
        });

        var state = new OpenCatalogState();
        state.Attach(source);
        var plugins = new PluginManager(NullLogger<PluginManager>.Instance,
            new AssembliesListFactory(NullLogger<AssembliesListFactory>.Instance), new DiscoveredPluginFactory(),
            repositories.For<PluginDocument>());
        var formats = new FileFormatManager([new LegacyScdPlugin(), LegacyCscdFixture.Create()]);
        var hostApi = new CatalogSaveHostApi(repositories, state, () => plugins, () => formats);
        var entries = await ReadCatalogRecordsAsync(state);
        var confirmationCount = 0;
        var result = await new SplitPlanner(hostApi.FileFormats, new CatalogServiceHost(state, () => throw new NotSupportedException(), (_, _) => { }, catalogDatabases: database).ForPlugin("split-test")).SplitAsync(entries, new SplitRequest
        {
            FormatId = formatId,
            SourceName = "catalog",
            OutputFolder = workspace.GetPath("parts"),
            FileNamePattern = "part {n}" + extension,
            MaxEntriesPerPart = 1
        }, preview =>
        {
            confirmationCount++;
            Assert.DoesNotContain(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.LegacyDirectorySizes or "Stored folder sizes");
            var precision = Assert.Single(preview.FormatLosses, item => item.Name is FileFormatDataLossFields.SizePrecision or "Size precision");
            Assert.Equal(1, precision.AffectedCount);
            Assert.Contains(url, precision.Sample);
            return Task.FromResult(true);
        });

        Assert.Equal(1, confirmationCount);
        Assert.Equal(2, result.Parts.Count);
        var parts = await Task.WhenAll(result.Parts.Select(part => ReopenAsync(formats, part.Path)));
        var reopened = parts.SelectMany(part => part).ToArray();
        var urlEntry = Assert.Single(reopened, entry => entry.Type == CatalogDocumentType.NetworkResource);
        Assert.Equal(url, urlEntry.Name);
        Assert.Equal(roundedSize, urlEntry.Size);
        var host = Assert.Single(reopened, entry => entry.Type == CatalogDocumentType.NetworkFolder);
        Assert.Equal("example.test", host.Name);
        Assert.Equal(host.Id, urlEntry.ParentId);
    }

    [Theory]
    [InlineData("legacy-scd", ".scd")]
    [InlineData("legacy-cscd", ".cscd")]
    public async Task DirectLegacyTextProviderUsesOnlyAuthoritativeHttpsSourcePaths(string formatId, string extension)
    {
        const string url = "https://example.test/branch?mode=x#part";
        const string fileUrl = "https://files.example.test/report?version=1";
        const string literalUrl = "https://literal.example.test/payload";
        using var workspace = new TestWorkspace();
        var formats = new FileFormatManager([new LegacyScdPlugin(), LegacyCscdFixture.Create()]);
        var output = workspace.GetPath("direct" + extension);
        await formats.WriteCatalogAsync(formatId, output, new InMemoryCatalogRepository(new CatalogRecord[]
        {
            new("network", "branch", CatalogRecordKind.NetworkFolder)
            {
                ParentId = "missing", Path = "/branch", Size = 24,
                Properties = new SkyCD.SDK.Properties.PropertiesCollection { [KnownPropertyKeys.FullName] = url }
            },
            new("file", "report", CatalogRecordKind.File)
            {
                ParentId = "missing", Path = "/report", Size = 12,
                Properties = new SkyCD.SDK.Properties.PropertiesCollection { [KnownPropertyKeys.FullName] = fileUrl }
            },
            new("literal", literalUrl, CatalogRecordKind.File)
            {
                ParentId = "missing", Path = literalUrl, Size = 48
            },
            new("tagged", "tagged", CatalogRecordKind.NetworkFolder)
            {
                ParentId = "missing", Path = "https://tagged.example.test/tagged", Size = 96
            }
        }));
        var reopened = await ReopenAsync(formats, output);
        var resources = reopened.Where(entry => entry.Type == CatalogDocumentType.NetworkResource).ToArray();
        Assert.Equal(2, resources.Length);
        Assert.Equal(24L, Assert.Single(resources, entry => entry.Name == url).Size);
        Assert.Equal(12L, Assert.Single(resources, entry => entry.Name == fileUrl).Size);
        var literal = Assert.Single(reopened, entry => entry.Name == "payload");
        Assert.Equal(CatalogDocumentType.File, literal.Type);
        Assert.Equal(48L, literal.Size);
        Assert.Equal(CatalogDocumentType.Folder, Assert.Single(reopened, entry => entry.Name == "tagged").Type);
    }

    private static void AssertWarnings(IReadOnlyList<FileFormatDataLossItem> warnings)
    {
        var kinds = Assert.Single(warnings, item => item.Name is FileFormatDataLossFields.LegacyNetworkKinds or "Network entry kinds cannot be reliably retained");
        Assert.Equal(3, kinds.AffectedCount);
        Assert.Contains("Server", kinds.Sample);
        var sizes = Assert.Single(warnings, item => item.Name is FileFormatDataLossFields.LegacyDirectorySizes or "Stored folder sizes");
        Assert.Equal(3, sizes.AffectedCount);
        Assert.Contains("Library", sizes.Sample);
    }

    private static (string Id, string Name, string? ParentId, CatalogDocumentType Type, long Size)
        Describe(CatalogDocument document) => (document.Id, document.Name, document.ParentId, document.Type, document.Size);

    private static Task<IReadOnlyList<CatalogDocument>> ReopenAsync(FileFormatManager formats, string path) =>
        HostCatalogPayload.LoadAsync(formats, path);

    private static async Task<CatalogRecord[]> ReadCatalogRecordsAsync(OpenCatalogState state)
    {
        var catalog = new CatalogServiceHost(state, () => throw new NotSupportedException(), (_, _) => { })
            .ForPlugin("split.tests");
        return await catalog.GetCatalogRepository().ReadDocumentsAsync().ToArrayAsync();
    }
}
