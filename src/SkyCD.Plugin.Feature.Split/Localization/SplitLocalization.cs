using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SkyCD.Plugin.Feature.Split.Exceptions;

namespace SkyCD.Plugin.Feature.Split.Localization;

/// <summary>Serves the embedded per-language Split YAML catalogs.</summary>
/// <remarks>
/// Each language lives in its own embedded <c>&lt;culture&gt;-Split.yaml</c> document, following the
/// host core convention, so only the requested catalog is read. The dash (not a dot) keeps the files
/// as neutral main-assembly resources instead of satellite assemblies. Unknown cultures return null
/// so the host falls back to English, matching the per-culture <c>GetCatalog</c> contract proposed
/// in SkyCD/SkyCD.SDK#38.
/// </remarks>
internal static class SplitLocalization
{
    private const string ResourcePrefix = "SkyCD.Plugin.Feature.Split.Localization.";

    public static IReadOnlySet<string> GetSupportedCultures() =>
        new SortedSet<string>(AvailableCultures().Keys, StringComparer.OrdinalIgnoreCase);

    public static string? GetCatalog(string cultureName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(cultureName);
        var wanted = CultureInfo.GetCultureInfo(cultureName.Trim()).Name;
        return AvailableCultures().TryGetValue(wanted, out var resourceName)
            ? ReadCatalog(wanted, resourceName)
            : null;
    }

    public static IReadOnlyDictionary<string, string> Translations
    {
        get
        {
            var catalogs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var culture in AvailableCultures().Keys)
            {
                catalogs[culture] = GetCatalog(culture)
                    ?? throw new SplitLocalizationException($"embedded catalog '{culture}' is missing");
            }

            return catalogs;
        }
    }

    private static SortedDictionary<string, string> AvailableCultures()
    {
        var cultures = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in typeof(SplitLocalization).Assembly.GetManifestResourceNames())
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal)
                || !name.EndsWith(".yaml", StringComparison.Ordinal))
            {
                continue;
            }

            // The final dash separates the culture (including an optional region) from the catalog group.
            var fileName = name[ResourcePrefix.Length..^".yaml".Length];
            var separator = fileName.LastIndexOf('-');
            var candidate = separator < 0 ? fileName : fileName[..separator];
            try
            {
                cultures[CultureInfo.GetCultureInfo(candidate).Name] = name;
            }
            catch (CultureNotFoundException)
            {
                // Not a culture catalog; leave it for its own owner.
            }
        }

        return cultures;
    }

    private static string ReadCatalog(string cultureName, string resourceName)
    {
        using var stream = typeof(SplitLocalization).Assembly.GetManifestResourceStream(resourceName)
            ?? throw new SplitLocalizationException($"embedded catalog '{cultureName}' is missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
