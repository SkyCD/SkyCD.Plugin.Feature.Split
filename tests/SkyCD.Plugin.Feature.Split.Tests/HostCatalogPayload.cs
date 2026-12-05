using System.Collections.Generic;
using System.Reflection;
using SkyCD.Documents;
using SkyCD.Presentation.ViewModels;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal static class HostCatalogPayload
{
    internal static IReadOnlyList<CatalogDocument> Extract(object? payload)
    {
        // Verify that the produced format can still be imported at the pinned host revision.
        var importer = typeof(MainWindowViewModel).Assembly.GetType("SkyCD.Presentation.Catalog.CatalogImport", true)!;
        var extract = importer.GetMethod("ExtractCatalogEntries", BindingFlags.NonPublic | BindingFlags.Static)!;
        return Assert.IsAssignableFrom<IReadOnlyList<CatalogDocument>>(extract.Invoke(null, [payload]));
    }
}
