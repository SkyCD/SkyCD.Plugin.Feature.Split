using SkyCD.TestSupport;
using SkyCD.SDK.Services;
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
using SkyCD.Plugin.FileFormat.Csv.Export;
using SkyCD.Plugin.FileFormat.LegacySkyCD;
using SkyCD.Plugin.Runtime.Factories;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Presentation.Localization;
using SkyCD.Core.Localization;
using SkyCD.SDK.Capabilities.Catalog;
using SkyCD.SDK.Capabilities.FileFormats;
using SkyCD.SDK.Capabilities.Menu;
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
        var contribution = Assert.Single(new SplitPlugin(SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance).GetMenuContributions());

        Assert.Equal(SplitPlugin.SplitCommandId, contribution.CommandId);
        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.MenuTitle), contribution.Title);
        Assert.NotEqual(SplitKeys.MenuTitle, contribution.Title);
        Assert.Equal("File", contribution.Location);
        Assert.Equal(140, contribution.Order);
        Assert.True(contribution.RequiresWritableFormat);
        Assert.True(contribution.CanExecute!(new([], true)));
        Assert.False(contribution.CanExecute(new([], false)));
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
            ILocalizationScope? injected = null;
            var catalog = SampleCatalog();
            var factory = new DiscoveredPluginFactory(resolveTranslations: namespaceName =>
            {
                Assert.Equal(SplitKeys.Namespace, namespaceName);
                injected = localizer.ForNamespace(namespaceName);
                return ((Func<string, string>)(key => injected.Get(key)), (key, arguments) => injected.Format(key, arguments));
            }, resolveCatalogCollection: _ => catalog.Api, resolveFileFormatService: () => catalog);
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
    public void HeadlessHostWithoutCatalogServiceSkipsThePlugin()
    {
        Assert.Throws<SkyCD.Plugin.Runtime.Exceptions.PluginAssemblyCapabilitiesMissingException>(() =>
            new DiscoveredPluginFactory().BuildFromAssembly(typeof(SplitPlugin).Assembly));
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
        var plugin = new SplitPlugin(SplitTranslations.Provider, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance);

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.NoOpenCatalog), Assert.Single(host.Messages));
    }

    [Fact]
    public async Task AnEmptyCatalogIsReported()
    {
        var catalog = new TestCatalog([]);
        var host = new RecordingHostCommandApi();
        var plugin = CreatePlugin(catalog);

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.NoEntries), Assert.Single(host.Messages));
    }

    [Fact]
    public async Task ARealLibraryRootIsNotAnEmptyCatalog()
    {
        var catalog = new TestCatalog([new CatalogDocument
        {
            Id = "library", Name = "Library", Type = CatalogDocumentType.Folder
        }]);
        var host = new RecordingHostCommandApi();
        var dialogs = new RecordingDialogService();

        await CreatePlugin(catalog, dialogs).ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Empty(host.Messages);
        Assert.Single(dialogs.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WithoutACatalogSaveFormatTheCommandIsReported(bool includeCsvExporter)
    {
        var host = new RecordingHostCommandApi();
        var dialogs = new RecordingDialogService();
        var catalog = new TestCatalog(SampleCatalog().Documents,
            new FileFormatManager(includeCsvExporter ? [new CsvListExportPlugin(new TestTranslationRegistry())] : []));
        var plugin = CreatePlugin(catalog, dialogs);

        await plugin.ExecuteMenuCommandAsync(SplitPlugin.SplitCommandId, Context(host));

        Assert.Equal(SplitTranslations.Provider.Get(SplitKeys.NoWritableFormat), Assert.Single(host.Messages));
        Assert.Empty(dialogs.Requests);
        Assert.Equal(0, catalog.WriterSelections);
    }

    [Theory]
    [InlineData("catalog.scd")]
    [InlineData(null)]
    public async Task APopulatedCatalogShowsTheSplitFormInAHostOwnedWindow(string? sourcePath)
    {
        var catalog = new TestCatalog(SampleCatalog().Documents,
            new FileFormatManager([new LegacyScdPlugin(), new CsvListExportPlugin(new TestTranslationRegistry())]));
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

    private static SplitPlugin CreatePlugin(TestCatalog catalog, RecordingDialogService? dialogs = null)
    {
        return new SplitPlugin(SplitTranslations.Provider, catalog.Api, catalog)
        {
            ShowWizardAsync = (dialogs ?? new RecordingDialogService()).ShowAsync
        };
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
}
