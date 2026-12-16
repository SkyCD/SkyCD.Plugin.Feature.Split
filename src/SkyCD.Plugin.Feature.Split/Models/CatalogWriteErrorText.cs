using System;
using System.IO;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Models;

/// <summary>Describes catalog write failures using the host translation catalogs.</summary>
internal static class CatalogWriteErrorText
{
    public static string Describe(Exception error)
    {
        var localizer = LocalizationService.Current;
        var assemblyName = error.GetType().Assembly.GetName().Name;
        ILocalizationScope? scope = null;
        if (assemblyName?.StartsWith("SkyCD.Plugin.", StringComparison.Ordinal) == true)
        {
            scope = localizer.ForNamespace(TranslationNamespace.FromAssemblyName(assemblyName, assemblyName));
        }
        return FindTranslation(localizer, error, scope) ?? error.Message;
    }

    private static string? FindTranslation(ILocalizationService localizer, Exception error, ILocalizationScope? scope)
    {
        var key = ExceptionTranslationKey.FromType(error.GetType());
        var arguments = ExceptionTranslationKey.GetArguments(error);
        var fileName = (error as FileNotFoundException)?.FileName;
        if (arguments.Length == 0 && fileName is { Length: > 0 })
        {
            arguments = [fileName];
        }
        if (scope is not null)
        {
            var pluginText = scope.Format(key, arguments);
            if (pluginText != key)
            {
                return pluginText;
            }
        }
        var core = localizer.ForNamespace("core");
        if (fileName is { Length: > 0 })
        {
            var detailedKey = key + "_with_file_name";
            var detailedText = core.Format(detailedKey, arguments);
            if (detailedText != detailedKey)
            {
                return detailedText;
            }
        }
        var coreText = core.Format(key, arguments);
        return coreText == key ? null : coreText;
    }
}
