using System.Collections.Generic;
using SkyCD.SDK.Capabilities.FileFormats;

namespace SkyCD.Plugin.Feature.Split.Models;

/// <summary>Changes the split would make, for the one confirmation per run.</summary>
/// <param name="FormatDisplayName">The saving format's display name, shown in the question.</param>
/// <param name="FormatLosses">The catalog data the format cannot store.</param>
/// <param name="PromotedEntryCount">Entries whose parent is assigned to another part.</param>
public sealed record SplitDataLossPreview(
    string FormatDisplayName,
    IReadOnlyList<FileFormatDataLossItem> FormatLosses,
    int PromotedEntryCount);
