using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using SkyCD.Documents;
using SkyCD.Plugin.Runtime.Managers;
using SkyCD.Presentation.Catalog;
using SkyCD.Presentation.ViewModels;
using SkyCD.SDK.Capabilities.Catalog;
using Xunit;

namespace SkyCD.Plugin.Feature.Split.Tests;

internal static class HostCatalogPayload
{
    internal static Task<CatalogRecord[]> ReadRecordsAsync(FileFormatManager formats, string path,
        string? formatId = null) =>
        formats.ReadCatalog(path, formatId).Records.ToArrayAsync().AsTask();

    internal static Task<IReadOnlyList<CatalogDocument>> LoadAsync(FileFormatManager formats, string path)
    {
        var formatId = formats.GetReaderFor(path).SupportedFormat.FormatId;
        return new CatalogLoadService(formats).LoadAsync(path, (payload, _) => Extract(payload, formatId),
            new Progress<int>(_ => { }));
    }

    private static IReadOnlyList<CatalogDocument> Extract(object? payload, string formatId)
    {
        // Use the host's format-aware import so legacy path records rebuild the original hierarchy.
        var importer = typeof(MainWindowViewModel).Assembly.GetType("SkyCD.Presentation.Catalog.CatalogImport", true)!;
        var extract = importer.GetMethod("ExtractCatalogEntriesForFormat", BindingFlags.NonPublic | BindingFlags.Static)!;
        return Assert.IsAssignableFrom<IReadOnlyList<CatalogDocument>>(
            extract.Invoke(null, [payload, formatId, (Action)(() => { }), null]));
    }
}
