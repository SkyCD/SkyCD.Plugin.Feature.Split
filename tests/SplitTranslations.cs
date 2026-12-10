using SkyCD.Plugin.Feature.Split.Tests;
using SkyCD.TestSupport;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split;

internal static class SplitTranslations
{
    internal static ITranslationProvider Provider { get; } =
        new ScopedTranslationProvider(LocalizationService.Current.ForNamespace(SplitKeys.Namespace));

    internal static void Register(ILocalizationService service, string namespaceName)
    {
        var registry = new CatalogRegistry();
        _ = new SplitPlugin(TestHostDialogService.Instance, Provider, ClosedSplitCatalogService.Instance,
            ClosedSplitCatalogService.Instance, registry);
        service.Register(namespaceName, registry.Catalog!.GetCatalog);
    }

    private sealed class CatalogRegistry : ITranslationRegistry
    {
        public EmbeddedTranslationCatalog? Catalog { get; private set; }

        public void RegisterCatalog(EmbeddedTranslationCatalog catalog) => Catalog = catalog;
    }
}
