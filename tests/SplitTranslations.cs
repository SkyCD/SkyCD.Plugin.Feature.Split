using SkyCD.Plugin.Feature.Split.Localization;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split;

internal static class SplitTranslations
{
    internal static ITranslationProvider Provider { get; } =
        new ScopedTranslationProvider(LocalizationService.Current.ForNamespace(SplitKeys.Namespace));
}
