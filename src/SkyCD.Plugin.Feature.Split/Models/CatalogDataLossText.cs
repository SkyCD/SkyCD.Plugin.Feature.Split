using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SkyCD.SDK.FileFormats.DataLoss;
using SkyCD.SDK.Localization;
using SkyCD.SDK.Localization.AutomaticTranslation;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Models;

internal static class CatalogDataLossText
{
    public static IReadOnlyList<string> BuildLines(FileFormatDataLossCollection loss) =>
        loss.GetTranslatedItems(new LossTranslationService()).ToArray();

    private sealed class LossTranslationService : ITranslationService
    {
        public string Get(string key) => LocalizationService.Current.Get(key);
        public string Format(string key, params object[] arguments) => LocalizationService.Current.Format(key, arguments);
        public IReadOnlyList<ConfiguredAutomaticTranslator> ConfiguredAutomaticTranslators => [];
        public void RegisterCatalog(EmbeddedTranslationCatalog catalog) => throw new NotSupportedException();
        public Task<string> DoAutomaticTranslatationAsync(string serviceId, string text, string? langFrom, string langTo,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
