using SkyCD.Plugin.FileFormat.NativeSkyCD;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal static class NativeAscdReaderFixture
{
    private static readonly ITranslationProvider Translations = CreateTranslations();

    internal static NativeAscdPlugin CreateReader() => new(Translations);

    private static ITranslationProvider CreateTranslations()
    {
        var localizer = new LocalizationService();
        var namespaceName = TranslationNamespace.FromAssemblyName(
            typeof(NativeAscdPlugin).Assembly.GetName().Name, "SkyCD.Plugin.FileFormat.NativeSkyCD");
        var catalog = new EmbeddedTranslationCatalog(typeof(NativeAscdPlugin).Assembly,
            "SkyCD.Plugin.FileFormat.NativeSkyCD.Translations.");
        localizer.Register(namespaceName, catalog.GetCatalog);
        return new ScopedTranslationProvider(localizer.ForNamespace(namespaceName));
    }
}
