using System;
using SkyCD.SDK.Localization;
using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Models;

internal static class CatalogWriteErrorText
{
    public static string Describe(Exception error)
    {
        var localizer = LocalizationService.Current;
        var assemblyName = error.GetType().Assembly.GetName().Name;
        return assemblyName?.StartsWith("SkyCD.Plugin.", StringComparison.Ordinal) == true
            ? localizer.DescribeExceptionInNamespace(error, TranslationNamespace.FromAssemblyName(assemblyName, assemblyName))
            : localizer.DescribeException(error);
    }
}
