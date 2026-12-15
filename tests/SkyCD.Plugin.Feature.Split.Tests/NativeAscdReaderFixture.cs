using SkyCD.SDK.Services;
using SkyCD.TestSupport;
using SkyCD.Plugin.FileFormat.NativeSkyCD;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal static class NativeAscdReaderFixture
{
    private static readonly ITranslationService Translations = CreateTranslations();

    internal static NativeAscdPlugin CreateReader() => new(Translations);

    private static ITranslationService CreateTranslations()
    {
        var localizer = new LocalizationService();
        var namespaceName = TranslationNamespace.FromAssemblyName(
            typeof(NativeAscdPlugin).Assembly.GetName().Name, "SkyCD.Plugin.FileFormat.NativeSkyCD");
        var catalog = TestTranslationRegistry.Collect(registry => new NativeAscdTranslations(registry));
        TranslationCatalogRegistration.Register(localizer, namespaceName, catalog);
        var scope = localizer.ForNamespace(namespaceName);
        return new TestTranslationRegistry(key => scope.Get(key), (key, arguments) => scope.Format(key, arguments));
    }
}
