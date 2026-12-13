using System;
using System.Collections.Generic;
using System.Linq;
using SkyCD.SDK.Capabilities.FileFormats;

using SkyCD.UI.Localization;

namespace SkyCD.Plugin.Feature.Split.Models;

/// <summary>
/// Renders loss-assessment items as localized, user-facing dialog lines.
/// </summary>
internal static class CatalogDataLossText
{
    private const string OlderReaderCompatibility = "propertyNameOlderReaderCompatibility";
    private const string OlderReaderCompatibilityUnchecked = "propertyNameOlderReaderCompatibilityUnchecked";

    public static bool HasCompatibilityAdvisory(IReadOnlyList<FileFormatDataLossItem> items) =>
        items.Any(item => item.Category == FileFormatDataLossCategories.Entries &&
            item.Name is OlderReaderCompatibility or OlderReaderCompatibilityUnchecked);
    public static IReadOnlyList<string> BuildLines(IReadOnlyList<FileFormatDataLossItem> items)
    {
        var localization = LocalizationService.Current;
        var lines = new List<string>(items.Count);
        foreach (var item in items)
        {
            var category = DescribeCategory(item.Category);
            var name = DescribeName(item.Category, item.Name);
            lines.Add(string.IsNullOrWhiteSpace(item.Sample)
                ? localization.Format(HostTextKeys.DataLossItemLine, category, name, item.AffectedCount)
                : localization.Format(HostTextKeys.DataLossItemLineWithSample, category, name, item.AffectedCount,
                    item.Sample));
        }

        return lines;
    }

    private static string DescribeCategory(string category) => category switch
    {
        FileFormatDataLossCategories.Entries => LocalizationService.Current.Get(HostTextKeys.DataLossCategoryEntries),
        FileFormatDataLossCategories.Collections => LocalizationService.Current.Get(HostTextKeys.DataLossCategoryCollections),
        "tags" => LocalizationService.Current.Get(HostTextKeys.DataLossCategoryTags),
        FileFormatDataLossCategories.Statuses => LocalizationService.Current.Get(HostTextKeys.DataLossCategoryStatuses),
        FileFormatDataLossCategories.Loans => LocalizationService.Current.Get(HostTextKeys.DataLossCategoryLoans),
        FileFormatDataLossCategories.Borrowers => LocalizationService.Current.Get(HostTextKeys.DataLossCategoryBorrowers),
        "locations" => LocalizationService.Current.Get(HostTextKeys.PhysicalLocation),
        FileFormatDataLossCategories.ScanExclusions =>
            LocalizationService.Current.Get(HostTextKeys.DataLossCategoryScanExclusions),
        FileFormatDataLossCategories.AiScanExclusions =>
            LocalizationService.Current.Get(HostTextKeys.DataLossCategoryAiScanExclusions),
        _ => category
    };

    private static string DescribeName(string category, string name)
    {
        if (category == FileFormatDataLossCategories.Entries)
        {
            return DescribeEntryField(name);
        }

        var localization = LocalizationService.Current;
        return name switch
        {
            "virtualCollections" => localization.Get(HostTextKeys.DataLossVirtualCollections),
            "tagDefinitions" => localization.Get(HostTextKeys.DataLossTagDefinitions),
            "statusDefinitions" => localization.Get(HostTextKeys.DataLossStatusDefinitions),
            "locationDefinitions" => localization.Get(HostTextKeys.DataLossLocationDefinitions),
            "customRules" => localization.Get(HostTextKeys.DataLossScanRules),
            "customMimeTypes" => localization.Get(HostTextKeys.DataLossAiExclusions),
            "activeLoans" => localization.Get(HostTextKeys.DataLossActiveLoans),
            "contacts" => localization.Get(HostTextKeys.DataLossContacts),
            _ => name
        };
    }

    private static string DescribeEntryField(string name)
    {
        var localization = LocalizationService.Current;
        if (name.StartsWith(FileFormatDataLossFields.PropertyKeyPrefix, StringComparison.Ordinal))
        {
            return localization.Format(HostTextKeys.DataLossFieldProperty,
                name[FileFormatDataLossFields.PropertyKeyPrefix.Length..]);
        }

        return name switch
        {
            FileFormatDataLossFields.Id => localization.Get(HostTextKeys.DataLossFieldId),
            FileFormatDataLossFields.ParentId => localization.Get(HostTextKeys.DataLossFieldParentId),
            FileFormatDataLossFields.Kind => localization.Get(HostTextKeys.DataLossFieldKind),
            FileFormatDataLossFields.Size => localization.Get(HostTextKeys.DataLossFieldSize),
            LegacyCaseLossNames.FileFolderConflict => localization.Get(HostTextKeys.DataLossFieldLegacyFileFolderConflict),
            LegacyCaseLossNames.NormalizedPathCollision => localization.Get(HostTextKeys.DataLossFieldLegacyNormalizedPathCollision),
            LegacyCaseLossNames.BlankAncestor => localization.Get(HostTextKeys.DataLossFieldLegacyBlankAncestor),
            LegacyCaseLossNames.PathCaseCollision => localization.Get(HostTextKeys.DataLossFieldLegacyPathCaseCollision),
            LegacyCaseLossNames.SizeShapedPath => localization.Get(HostTextKeys.DataLossFieldLegacySizeShapedPath),
            // Older providers used English labels as identifiers.
            FileFormatDataLossFields.Windows1252Names or "Entry names changed by Windows-1252 encoding" => localization.Get(HostTextKeys.DataLossFieldWindows1252Names),
            FileFormatDataLossFields.LegacyNetworkKinds or "Network entry kinds cannot be reliably retained" => localization.Get(HostTextKeys.DataLossFieldLegacyNetworkKinds),
            FileFormatDataLossFields.LegacyDirectorySizes or "Stored folder sizes" => localization.Get(HostTextKeys.DataLossFieldLegacyDirectorySizes),
            FileFormatDataLossFields.SizePrecision or "Size precision" => localization.Get(HostTextKeys.DataLossFieldSizePrecision),
            FileFormatDataLossFields.LegacyReservedPathSyntax or "Entry names changed by legacy path syntax" => localization.Get(HostTextKeys.DataLossFieldLegacyPathNames),
            FileFormatDataLossFields.Status => localization.Get(HostTextKeys.DataLossFieldStatus),
            FileFormatDataLossFields.ContentsState => localization.Get(HostTextKeys.DataLossFieldContentsState),
            FileFormatDataLossFields.Properties => localization.Get(HostTextKeys.DataLossFieldProperties),
            "propertyNameCollisions" => localization.Get(HostTextKeys.DataLossFieldPropertyNameCollisions),
            OlderReaderCompatibility => localization.Get(HostTextKeys.DataLossFieldPropertyNameOlderReaderCompatibility),
            OlderReaderCompatibilityUnchecked => localization.Get(HostTextKeys.DataLossFieldPropertyNameOlderReaderCompatibilityUnchecked),
            _ => name
        };
    }
}
