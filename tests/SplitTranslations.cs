using System.Collections.Generic;
using System.Linq;
using SkyCD.Plugin.Feature.Split.Tests;
using SkyCD.TestSupport;
using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.SDK.Localization;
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

/// <summary>Local replacement for the catalog registration helper removed from SkyCD.UI.Localization 0.1.0-alpha.6.</summary>
internal static class TranslationCatalogRegistration
{
    internal static void Register(
        ILocalizationService localizer, string namespaceName, IReadOnlyList<EmbeddedTranslationCatalog> catalogs)
    {
        var registered = catalogs.ToArray();
        localizer.Register(namespaceName, culture =>
        {
            var documents = registered.Select(catalog => catalog.GetCatalog(culture)).OfType<string>().ToArray();
            return documents.Length == 0 ? null : string.Join("\n", documents);
        });
    }
}
