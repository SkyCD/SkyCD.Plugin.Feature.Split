using SkyCD.Plugin.Feature.Split.Tests;
using SkyCD.TestSupport;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.SDK.Services;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split;

internal static class SplitTranslations
{
    internal static ITranslationService Provider
    {
        get
        {
            var scope = LocalizationService.Current.ForNamespace(SplitKeys.Namespace);
            return new TestTranslationRegistry(key => scope.Get(key), (key, arguments) => scope.Format(key, arguments));
        }
    }

    internal static void Register(ILocalizationService service, string namespaceName)
    {
        var catalogs = TestTranslationRegistry.Collect(translations =>
            new SplitPlugin(translations, ClosedSplitCatalogService.Instance, ClosedSplitCatalogService.Instance));
        TranslationCatalogRegistration.Register(service, namespaceName, catalogs);
    }
}
