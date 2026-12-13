using System;

using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Models;

/// <summary>Provides localized details for catalog writer errors shared across host and plugin assemblies.</summary>
internal static class CatalogWriteErrorText
{
    public static string Describe(Exception error) =>
        error.Data[LegacyWriteErrorData.HttpsDotSegment] is string segment && segment is "." or ".."
            ? LocalizationService.Current.Format(HostTextKeys.LegacyHttpsDotSegment, segment)
            : LocalizationService.Current.DescribeException(error);
}
