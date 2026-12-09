using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using SkyCD.App;
using SkyCD.Documents;
using SkyCD.Documents.Enum;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.Presentation.Localization;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Capabilities.Menu;
using SkyCD.SDK.Capabilities.Ui;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

public sealed class SplitPluginTests
{
    static SplitPluginTests() => SplitTestLocalization.EnsureRegistered();

    [Fact]
    public void ContributesOneFileMenuEntryThatNeedsAWritableFormat()
    {
        var contribution = Assert.Single(new SplitPlugin(new RecordingDialogService(), SplitTranslations.Provider).GetMenuContributions());

        Assert.Equal(SplitPlugin.SplitCommandId, contribution.CommandId);
        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.MenuTitle), contribution.Title);
        Assert.NotEqual(SplitKeys.MenuTitle, contribution.Title);
        Assert.Equal("File", contribution.Location);
        Assert.Equal(140, contribution.Order);
        Assert.True(contribution.RequiresWritableFormat);
        Assert.False(contribution.RequiresLocalFile);
    }

    [Fact]
    public void HostInjectsLiveTranslationsInTheSplitNamespace()
    {
        var localizer = new LocalizationService();
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        var defaultCulture = CultureInfo.DefaultThreadCurrentCulture;
        var defaultUiCulture = CultureInfo.DefaultThreadCurrentUICulture;
        try
        {
            localizer.SetCulture(CultureInfo.GetCultureInfo("en"));
            ITranslationProvider? injected = null;
            var factory = new DiscoveredPluginFactory(resolveTranslations: namespaceName =>
            {
                Assert.Equal(SplitKeys.Namespace, namespaceName);
                injected = new ScopedTranslationProvider(localizer.ForNamespace(namespaceName));
                return injected;
            });
            var discovered = factory.BuildFromAssembly(typeof(SplitPlugin).Assembly);
            var plugin = Assert.Single(discovered.Capabilities.OfType<SplitPlugin>());
            Assert.Equal(SplitKeys.MenuTitle, Assert.Single(plugin.GetMenuContributions()).Title);

            var registry = new PluginTranslationRegistry(localizer, NullLogger<PluginTranslationRegistry>.Instance);
            registry.Refresh([discovered]);
            Assert.Equal("S_plit...", Assert.Single(plugin.GetMenuContributions()).Title);

            localizer.SetCulture(CultureInfo.GetCultureInfo("lt"));
            Assert.Equal("S_kaidyti...", Assert.Single(plugin.GetMenuContributions()).Title);
            Assert.NotNull(injected);
            Assert.Equal("dialog.split.missing", injected.Format("dialog.split.missing", 42));

            registry.Refresh([]);
            Assert.Equal(SplitKeys.MenuTitle, Assert.Single(plugin.GetMenuContributions()).Title);
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = uiCulture;
            CultureInfo.DefaultThreadCurrentCulture = defaultCulture;
            CultureInfo.DefaultThreadCurrentUICulture = defaultUiCulture;
        }
    }

    [Fact]
    public void HeadlessHostActivatesThePluginWithKeyFallback()
    {
        var discovered = new DiscoveredPluginFactory().BuildFromAssembly(typeof(SplitPlugin).Assembly);
        var plugin = Assert.Single(discovered.Capabilities.OfType<SplitPlugin>());

        Assert.Equal(SplitKeys.MenuTitle, Assert.Single(plugin.GetMenuContributions()).Title);
    }

    [Fact]
    public void TranslationsCoverBothLanguages()
    {
        var translations = new SplitPlugin(new RecordingDialogService(), SplitTranslations.Provider).GetTranslations();

        Assert.Contains("en", translations.Keys);
        Assert.Contains("lt", translations.Keys);
    }

    [Fact]
    public async Task UnknownCommandsAreIgnored()
    {
        var host = new RecordingHostCommandApi();
        var plugin = CreatePlugin(SampleCatalog());

        await plugin.ExecuteMenuCommandAsync("skycd.split.other", Context(host));

        Assert.Empty(host.Messages);
    }

    [Fact]
    public async Task WithoutAnOpenCatalogTheCommandIsReported()
    {
        var host = new RecordingHostCommandApi();
        var plugin = new SplitPlugin(new RecordingDialogService(), SplitTranslations.Provider);

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.NoOpenCatalog), Assert.Single(host.Messages));
    }

    [Fact]
    public async Task WithoutTheHostSaveSurfaceTheCommandIsReported()
    {
        var catalog = SampleCatalog();
        var host = new RecordingHostCommandApi();
        var plugin = new SplitPlugin(new RecordingDialogService(), SplitTranslations.Provider);
        plugin.InitializeCatalogApi(catalog.Api);

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.HostUnavailable), Assert.Single(host.Messages));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Library")]
    [InlineData("My renamed library")]
    public async Task AnEmptyCatalogIsReported(string? libraryName)
    {
        var catalog = new TestCatalog(libraryName is not null
            ? [new CatalogDocument { Id = "library", Name = libraryName, Type = CatalogDocumentType.Folder }]
            : []);
        var host = new RecordingHostCommandApi();
        var plugin = CreatePlugin(catalog);

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.NoEntries), Assert.Single(host.Messages));
    }

    [Fact]
    public async Task WithoutAWritableFormatTheCommandIsReported()
    {
        var host = new RecordingHostCommandApi();
        var plugin = new SplitPlugin(new RecordingDialogService(), SplitTranslations.Provider);
        plugin.InitializeCatalogApi(SampleCatalog().Api);
        plugin.InitializeCatalogSaveHost(new NoFormatsSaveHost());

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.NoWritableFormat), Assert.Single(host.Messages));
    }

    [Theory]
    [InlineData("catalog.scd")]
    [InlineData(null)]
    public async Task APopulatedCatalogShowsTheSplitFormInAHostOwnedWindow(string? sourcePath)
    {
        var catalog = SampleCatalog();
        catalog.OpenedCatalogPath = sourcePath;
        var host = new RecordingHostCommandApi();
        var dialogs = new RecordingDialogService();
        var plugin = CreatePlugin(catalog, dialogs);

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        var request = Assert.Single(dialogs.Requests);
        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.DialogTitle), request.Title);
        Assert.Equal(560, request.Width);
        Assert.Equal(400, request.Height);
        Assert.Empty(host.Messages);
    }

    private static SplitPlugin CreatePlugin(TestCatalog catalog, IHostDialogService? dialogs = null)
    {
        var plugin = new SplitPlugin(dialogs ?? new RecordingDialogService(), SplitTranslations.Provider);
        plugin.InitializeCatalogApi(catalog.Api);
        plugin.InitializeCatalogSaveHost(catalog.SaveHost);
        return plugin;
    }

    private static TestCatalog SampleCatalog() =>
        new(Enumerable.Range(1, 3).Select(index => new CatalogDocument
        {
            Id = $"file-{index}",
            Name = $"File{index:00}.dat",
            ParentId = null,
            Type = CatalogDocumentType.File,
            Size = index * 100,
            ChildrenCount = 0
        }).ToArray());

    private static MenuCommandContext Context(IHostCommandApi host) => new() { HostApi = host };

    private sealed class NoFormatsSaveHost : ICatalogSaveHostApi
    {
        public IReadOnlyList<FileFormatDescriptor> GetRewritableFormats() => [];

        public string ResolveRewritableFormatId(string? path) => string.Empty;

        public IReadOnlyList<FileFormatDataLossItem> CollectCatalogScopeItems() => [];

        public IReadOnlyList<FileFormatDataLossItem> AssessDataLoss(string formatId, string fileName,
            IReadOnlyList<CatalogEntry> entries, IReadOnlyList<FileFormatDataLossItem> catalogScopeItems) => [];

        public Task WriteAsync(string formatId, string fileName, System.IO.Stream target,
            IReadOnlyList<CatalogEntry> entries, IReadOnlyList<FileFormatDataLossItem> catalogScopeItems,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task WriteFileAsync(string formatId, string path, IReadOnlyList<CatalogEntry> entries,
            IReadOnlyList<FileFormatDataLossItem> catalogScopeItems,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
